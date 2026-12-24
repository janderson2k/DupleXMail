using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Bodu.Formats.Outlook;

namespace DupleXMail.Core;

/// <summary>Reads mail out of a PST file. The file is opened for reading only and never changed.</summary>
public sealed class PstMailSource : IImportSource
{
    const int Page = 500;
    readonly FileStream _file; readonly OutlookMailStore _store;
    readonly Lock _gate = new();   // the reader works through one position in the file, so one thing at a time
    readonly Dictionary<string, OutlookMailFolder> _byId = [];
    readonly List<MailFolder> _folders = [];
    readonly ConcurrentQueue<ExportFailure> _notes = [];
    string _at = ""; int _next; IEnumerator<OutlookMailMessage>? _walk; readonly Dictionary<int, OutlookMailMessage> _passed = [];

    public string FilePath { get; }
    public long? Size => _file.Length;
    public string Label => Path.GetFileName(FilePath);
    /// <summary>Changes when the file does, because messages are found by their position in it.</summary>
    public string Key { get; }
    public Activity? Activity { get; set; }
    public IReadOnlyCollection<ExportFailure> Notes => _notes;

    PstMailSource(string path, FileStream file, OutlookMailStore store)
    {
        (FilePath, _file, _store) = (path, file, store);
        Key = $"{path.ToLowerInvariant()}|{file.Length}|{File.GetLastWriteTimeUtc(path).Ticks}";
    }

    public static PstMailSource Open(string path)
    {
        FileStream? f = null;
        try
        {
            f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            var store = OutlookMailStore.Open(f, new OutlookMailStoreReaderOptions { OmitUnresolvableValues = true }, true);
            // A password in a PST is only a lock on the door, but it is still the owner's lock.
            if (store.Properties.GetInt32(0x67FF) is { } locked and not 0) { store.Dispose(); throw new InvalidDataException("That file is protected with a password. Remove the password in Outlook, then import it."); }
            var s = new PstMailSource(path, f, store);
            s.FindFolders();
            return s;
        }
        catch (Exception e)
        {
            f?.Dispose();
            throw e switch
            {
                FileNotFoundException or DirectoryNotFoundException => new InvalidDataException($"That file isn't there any more: {path}"),
                IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => new InvalidDataException("That file is open in another program, probably Outlook. Close it there, then try again."),
                InvalidDataException or IOException or UnauthorizedAccessException => e,
                _ when IsDamage(e) => new InvalidDataException(path.EndsWith(".ost", StringComparison.OrdinalIgnoreCase) || e.InnerException?.GetType().Name == "PstUnsupportedFormatException"
                    ? "That kind of Outlook file can't be read. Only PST files work here." : "That file isn't a PST, or it is too damaged to open."),
                _ => e,
            };
        }
    }
    static bool IsDamage(Exception e) => e is FormatException or InvalidDataException or EndOfStreamException or ArgumentException or OverflowException or InvalidOperationException or KeyNotFoundException or NotSupportedException or IndexOutOfRangeException;

    void FindFolders()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var top in _store.RootFolder.EnumerateSubfolders())
            // Outlook keeps everything inside one unnamed-looking folder ("Top of Outlook data file"). People never see it, so leave it out.
            if (string.IsNullOrEmpty(top.ContainerClass) && (top.MessageCount ?? 0) == 0 && top.HasSubfolders) foreach (var f in top.EnumerateSubfolders()) Add(f, "", names, 0);
            else if ((top.MessageCount ?? 0) > 0 || top.HasSubfolders) Add(top, "", names, 0);   // the rest are Outlook's own empty search folders
    }

    void Add(OutlookMailFolder f, string parent, HashSet<string> taken, int depth)
    {
        if (depth > 40) return;
        var name = string.IsNullOrWhiteSpace(f.DisplayName) ? "Unnamed folder" : f.DisplayName;
        var path = parent + SafeNames.Unique(SafeNames.Clean(name, "Unnamed folder"), taken);
        // Contacts, calendars and tasks have folders of their own, and an email account has nowhere to put them.
        if (string.IsNullOrEmpty(f.ContainerClass) || f.ContainerClass.StartsWith("IPF.Note", StringComparison.OrdinalIgnoreCase) || f.ContainerClass.StartsWith("IPF.Imap", StringComparison.OrdinalIgnoreCase))
        {
            var kind = parent.Length > 0 ? FolderKind.Normal : ImportSource.KindOf(name);
            var id = "f" + _folders.Count;
            _byId[id] = f;
            _folders.Add(new(id, name, path, f.MessageCount ?? 0, null, kind is FolderKind.Deleted or FolderKind.Junk, kind));
        }
        var inner = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in f.EnumerateSubfolders()) Add(k, path + "/", inner, depth + 1);
    }

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MailFolder>>(_folders);

    static readonly string[] NotMail = ["IPM.Appointment", "IPM.Contact", "IPM.DistList", "IPM.Task", "IPM.StickyNote", "IPM.Activity"];

    public async IAsyncEnumerable<MailPage> ListAsync(MailFolder folder, DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        int n = 0, other = 0; bool more = true;
        IEnumerator<OutlookMailMessage> walk;
        lock (_gate) walk = _byId[folder.Id].EnumerateMessages().GetEnumerator();
        while (more)
        {
            ct.ThrowIfCancellationRequested();
            var page = new List<MessageInfo>();
            lock (_gate)
                for (int i = 0; i < Page; i++)
                {
                    try { if (!(more = walk.MoveNext())) break; }
                    catch (Exception e) when (IsDamage(e))
                    {
                        more = false;
                        _notes.Enqueue(new($"Part of the folder {folder.Path}", folder.Path, $"The PST file is damaged here. Messages after number {n:N0} in this folder could not be read."));
                        Activity?.Say($"{folder.Path} is damaged after message {n:N0}. The rest of it can't be read.", "bad");
                        break;
                    }
                    var id = $"{folder.Id}/{n++}";
                    MessageInfo info;
                    try
                    {
                        var m = walk.Current;
                        if (NotMail.Any(c => m.MessageClass?.StartsWith(c, StringComparison.OrdinalIgnoreCase) == true)) { other++; continue; }
                        info = MapiToMime.Describe(m, id, folder.Path);
                    }
                    // Keep it in the list, so it is reported when copying fails rather than vanishing here.
                    catch (Exception e) when (IsDamage(e)) { info = new(id, folder.Path, "(damaged message)", "", "", DateTime.UnixEpoch, DateTime.UnixEpoch, true, false, null, false); }
                    if (!(info.ReceivedUtc < from || info.ReceivedUtc >= to)) page.Add(info);
                }
            if (page.Count > 0) yield return new(page, null);
        }
        if (other > 0) Activity?.Say($"{folder.Path}: left out {other:N0} contacts, calendar entries or tasks, which aren't mail.");
    }

    public Task DownloadAsync(string id, Stream destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int slash = id.LastIndexOf('/');
        lock (_gate)
        {
            try
            {
                var m = Find(id[..slash], int.Parse(id[(slash + 1)..]));
                var mime = MapiToMime.Convert(m, lost => { _notes.Enqueue(lost with { FolderPath = _folders.First(f => f.Id == id[..slash]).Path }); Activity?.Say($"\"{lost.Subject}\": {lost.Reason}", "bad"); });
                mime.WriteTo(destination, ct);
            }
            catch (Exception e) when (IsDamage(e)) { _walk = null; throw new MessageUnavailableException("This message is damaged in the PST file"); }
        }
        Activity?.Received(destination.Length);
        return Task.CompletedTask;
    }

    // Copying goes through a folder in order, with a few messages in progress at once, so walk forward and remember the last few passed.
    OutlookMailMessage Find(string folder, int number)
    {
        if (_walk != null && _at == folder && _passed.Remove(number, out var kept)) return kept;
        if (_walk == null || _at != folder || number < _next) { _walk = _byId[folder].EnumerateMessages().GetEnumerator(); (_at, _next) = (folder, 0); _passed.Clear(); }
        while (_walk.MoveNext())
        {
            if (_next++ == number) return _walk.Current;
            _passed[_next - 1] = _walk.Current; _passed.Remove(_next - 17);
        }
        _walk = null;
        throw new MessageUnavailableException("This message is no longer in the PST file");
    }

    public void Dispose() { lock (_gate) { _store.Dispose(); _file.Dispose(); } }
}
