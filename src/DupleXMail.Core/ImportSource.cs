using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using MimeKit;
using MimeKit.Utils;

namespace DupleXMail.Core;

/// <summary>Mail on this PC that can be put into an account.</summary>
public interface IImportSource : IMailSource, IDisposable
{
    /// <summary>Changes when the files do, because messages are found by their position in them.</summary>
    string Key { get; }
    /// <summary>Short name for the person: a file, a folder, or "3 files".</summary>
    string Label { get; }
    /// <summary>The size of everything, for formats that can't say how big each folder is.</summary>
    long? Size { get; }
}

public static class ImportSource
{
    /// <summary>Opens one folder, or one or more files. Several paths are separated by "|", which Windows doesn't allow in names.</summary>
    public static IImportSource Open(string paths)
    {
        var all = paths.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (all.Any(p => p.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("A CSV is only a list of messages, with no mail inside, so there is nothing to import. Choose a PST, MBOX or EML file.");
        // A finished export, or a folder of PST parts, is opened as the mail it holds.
        var files = all.SelectMany(p => PstsIn(p) ?? [p]).ToList();
        var others = files.Where(p => !IsPst(p)).ToArray();
        var open = new List<IImportSource>();
        try
        {
            foreach (var p in files.Where(IsPst)) open.Add(PstMailSource.Open(p));
            if (others.Length > 0) open.Add(FileMailSource.Open(others));
            return open.Count == 1 && all.Length == files.Count && all[0] == files[0] ? open[0]
                : CombinedSource.OpenAsync(open, all.Length > 1 ? $"{all.Length:N0} files" : Path.GetFileName(all[0].TrimEnd('\\', '/'))).GetAwaiter().GetResult();
        }
        catch { foreach (var s in open) s.Dispose(); throw; }
    }

    /// <summary>The format to read back from one of our own exports. MBOX is exact and remembers what was read, PST remembers it too, and EML doesn't.</summary>
    internal static string? BestOf(string export) => new[] { "MBOX", "PST", "EML" }.Select(n => Path.Combine(export, n)).FirstOrDefault(Directory.Exists);
    /// <summary>Whether a finished export has something in it that can be imported.</summary>
    public static bool CanImport(string? export) => export != null && BestOf(export) != null;

    static List<string>? PstsIn(string p)
    {
        if (!Directory.Exists(p)) return null;
        var dir = File.Exists(Path.Combine(p, "Report.txt")) && BestOf(p) is { } best ? best : p;
        var psts = Directory.GetFiles(dir, "*.pst").Order(StringComparer.OrdinalIgnoreCase).ToList();
        return psts.Count > 0 ? psts : null;
    }
    static bool IsPst(string p) => Path.GetExtension(p).ToLowerInvariant() is ".pst" or ".ost" && !Directory.Exists(p);

    internal static FolderKind KindOf(string name) => name.ToLowerInvariant() switch
    {
        "inbox" => FolderKind.Inbox, "sent items" or "sent" or "sent mail" or "sent messages" => FolderKind.Sent, "drafts" => FolderKind.Drafts, "archive" => FolderKind.Archive,
        "deleted items" or "deleted messages" or "trash" => FolderKind.Deleted, "junk email" or "junk e-mail" or "junk" or "spam" => FolderKind.Junk, _ => FolderKind.Normal,
    };
}

/// <summary>Reads mail from MBOX and EML files. They are opened for reading only and never changed.</summary>
public sealed partial class FileMailSource : IImportSource
{
    const int Page = 200, Largest = 512 * 1024 * 1024;
    record Item(string File, long Start, long Length, bool Mbox);
    readonly SortedDictionary<string, List<Item>> _items = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, SafeFileHandle> _open = [];
    readonly List<MailFolder> _folders = [];
    readonly StringBuilder _key = new();

    public string Key { get; private set; } = "";
    public string Label { get; private set; } = "";
    public long? Size => null;
    public Activity? Activity { get; set; }

    public static FileMailSource Open(string[] paths)
    {
        var s = new FileMailSource();
        try
        {
            foreach (var p in paths)
                if (Directory.Exists(p)) s.AddFolder(p);
                else if (File.Exists(p)) s.AddFile(p, "");
                else throw new InvalidDataException($"That isn't there any more: {p}");
            if (s._items.Count == 0) throw new InvalidDataException("There is no PST, MBOX or EML mail in there.");
            s.Label = paths.Length > 1 ? $"{paths.Length:N0} files" : Path.GetFileName(paths[0].TrimEnd('\\', '/')) is { Length: > 0 } n ? n : paths[0];
            s.Key = string.Join("|", paths).ToLowerInvariant() + "|" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s._key.ToString())));
            foreach (var (path, items) in s._items)
            {
                var kind = path.Contains('/') ? FolderKind.Normal : ImportSource.KindOf(path);
                s._folders.Add(new("f" + s._folders.Count, path[(path.LastIndexOf('/') + 1)..], path, items.Count, items.Sum(i => i.Length), kind is FolderKind.Deleted or FolderKind.Junk, kind));
            }
            return s;
        }
        catch (Exception e)
        {
            s.Dispose();
            if (ExportEngine.IsVirusBlock(e)) throw new InvalidDataException("Security software on this PC won't let DupleXMail read one of those files. Its history shows what it found.");
            if (e is IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) }) throw new InvalidDataException("One of those files is open in another program. Close it there, then try again.");
            throw;
        }
    }

    void AddFolder(string root)
    {
        // One of our own exports can hold the same mail in several formats. Take it once; MBOX also remembers what was read.
        if (File.Exists(Path.Combine(root, "Report.txt")) && ImportSource.BestOf(root) is { } ours) root = ours;
        Walk(root, "", 0);

        void Walk(string dir, string at, int depth)
        {
            if (depth > 40) return;
            foreach (var f in Directory.EnumerateFiles(dir).Order(StringComparer.OrdinalIgnoreCase)) AddFile(f, at, inside: true);
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories().OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (d.Name.StartsWith('.') || (d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) != 0) continue;
                // Thunderbird keeps subfolders in "Name.sbd"; Apple Mail exports "Name.mbox" as a folder.
                var name = d.Name.EndsWith(".sbd", StringComparison.OrdinalIgnoreCase) ? d.Name[..^4] : d.Name.EndsWith(".mbox", StringComparison.OrdinalIgnoreCase) ? d.Name[..^5] : d.Name;
                Walk(d.FullName, Join(at, name), depth + 1);
            }
        }
    }
    static string Join(string at, string name) => (at.Length > 0 ? at + "/" : "") + SafeNames.Clean(name, "Unnamed folder");

    void AddFile(string file, string at, bool inside = false)
    {
        var info = new FileInfo(file); var ext = info.Extension.ToLowerInvariant(); var loose = at.Length > 0 ? at : "Imported mail";
        if (ext == ".eml") Add(loose, new(file, 0, info.Length, false));
        else if (ext is ".mbox" or ".mbx" || (ext is "" or not (".msf" or ".dat" or ".txt" or ".pst" or ".csv") && StartsLikeMbox(file)))
        {
            // Apple Mail's file is called just "mbox"; its folder has the real name.
            var path = info.Name.Equals("mbox", StringComparison.OrdinalIgnoreCase) && at.Length > 0 ? at : Join(at, ext is ".mbox" or ".mbx" ? Path.GetFileNameWithoutExtension(file) : info.Name);
            int before = _items.Values.Sum(l => l.Count);
            Split(file, i => Add(path, i));
            if (!inside && info.Length > 0 && before == _items.Values.Sum(l => l.Count)) throw new InvalidDataException($"{info.Name} doesn't look like an MBOX file.");
        }
        else { if (!inside) throw new InvalidDataException($"{info.Name} isn't a kind of file that can be imported. Choose a PST, MBOX or EML file."); return; }
        _key.Append(file.ToLowerInvariant()).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
    }
    void Add(string path, Item i) { if (!_items.TryGetValue(path, out var l)) _items[path] = l = []; l.Add(i); }

    static bool StartsLikeMbox(string file)
    {
        try { using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); var b = new byte[5]; return f.ReadAtLeast(b, 5, false) == 5 && b.AsSpan().SequenceEqual("From "u8); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"\b([A-Z][a-z]{2}) +(\d{1,2}) +(\d{1,2}:\d{2}(?::\d{2})?)(?: +([+-]\d{4}|[A-Z]{2,5}))? +(\d{4})(?: +([+-]\d{4}))?\s*$")] private static partial Regex Stamp();

    /// <summary>Finds where each message starts. A separator is a "From " line after an empty line, ending in a date.</summary>
    static void Split(string file, Action<Item> found)
    {
        using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, FileOptions.SequentialScan);
        var buf = new byte[1 << 20]; int have = 0; long at = 0, start = -1; bool blank = true, whole = true;
        while (true)
        {
            int got = f.Read(buf, have, buf.Length - have); have += got;
            int i = 0;
            while (i < have)
            {
                int e = buf.AsSpan(i, have - i).IndexOf((byte)'\n');
                if (e < 0 && got > 0 && !(i == 0 && have == buf.Length)) break;   // wait for the rest of the line
                bool ends = e >= 0; int len = ends ? e : have - i;
                var line = buf.AsSpan(i, len);
                if (whole && blank && line.StartsWith("From "u8) && line.Length < 1000 && Stamp().IsMatch(Encoding.Latin1.GetString(line)))
                {
                    if (start >= 0) found(new(file, start, at + i - start, true));
                    start = at + i;
                }
                blank = whole && line.TrimEnd((byte)'\r').Length == 0; whole = ends;
                i += ends ? len + 1 : len;
            }
            buf.AsSpan(i, have - i).CopyTo(buf); at += i; have -= i;
            if (got == 0 && have == 0) break;
        }
        if (start >= 0) found(new(file, start, at - start, true));
    }

    byte[] Read(Item i, int most = Largest)
    {
        var h = i.Mbox ? _open.GetOrAdd(i.File, Handle) : Handle(i.File);
        try
        {
            var b = new byte[(int)Math.Min(i.Length, most)]; int n = 0;
            while (n < b.Length) { int got = RandomAccess.Read(h, b.AsSpan(n), i.Start + n); if (got == 0) break; n += got; }
            return n == b.Length ? b : b[..n];
        }
        finally { if (!i.Mbox) h.Dispose(); }
        static SafeFileHandle Handle(string f) => File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    static int NextLine(ReadOnlySpan<byte> b) => b.IndexOf((byte)'\n') is >= 0 and var e ? e + 1 : b.Length;

    /// <summary>What an MBOX keeps beside each message: the arrival time and whether it was read.</summary>
    record Extra(DateTime? Received, bool Read, bool Draft, bool Deleted, HeaderList Headers);
    static readonly string[] Marks = ["Status", "X-Status", "X-Mozilla-Status", "X-Mozilla-Status2"];

    static Extra Look(byte[] raw, Item i)
    {
        int skip = raw.AsSpan().StartsWith("From "u8) ? NextLine(raw) : 0;
        var headers = HeaderList.Load(new MemoryStream(raw, skip, raw.Length - skip));
        DateTime? got = null;
        if (skip > 0 && Stamp().Match(Encoding.Latin1.GetString(raw, 0, skip)) is { Success: true } m)
        {
            var g = m.Groups; var zone = g[4].Value.StartsWith('+') || g[4].Value.StartsWith('-') ? g[4].Value : g[6].Success ? g[6].Value : "+0000";
            if (DateTimeOffset.TryParseExact($"{g[1].Value} {g[2].Value} {g[5].Value} {(g[3].Value.Count(c => c == ':') == 1 ? g[3].Value + ":00" : g[3].Value)} {zone[..3]}:{zone[3..]}", "MMM d yyyy H:mm:ss zzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) got = t.UtcDateTime;
        }
        if (got == null && headers[HeaderId.Received] is { } r && DateUtils.TryParse(r[(r.LastIndexOf(';') + 1)..].Trim(), out var d)) got = d.UtcDateTime;
        string? status = headers["Status"], moz = headers["X-Mozilla-Status"], labels = headers["X-Gmail-Labels"]; string x = headers["X-Status"] ?? "";
        int flags = int.TryParse(moz?.Trim(), NumberStyles.HexNumber, null, out var v) ? v : 0;
        // With nothing to go by, call it read: an old archive shouldn't arrive as thousands of unread messages.
        bool read = status != null || moz != null ? status?.Contains('R') == true || (flags & 1) != 0 : labels == null || !labels.Split(',').Any(l => l.Trim().Equals("Unread", StringComparison.OrdinalIgnoreCase));
        return new(got, read || !i.Mbox, x.Contains('T'), i.Mbox && ((flags & 8) != 0 || x.Contains('D')), headers);
    }

    static string? OwnId(HeaderList h) => ImapTarget.Normal(h[HeaderId.MessageId]) is { } id && !id.Any(c => c <= ' ' || c > '~') ? $"<{id}>" : null;
    /// <summary>The message's own ID, or one worked out from its headers and size so that running an import twice doesn't double it.</summary>
    static string IdOf(HeaderList h, Item i) => OwnId(h) ?? $"<{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', h.Select(x => x.Field + ":" + x.Value)) + i.Length)))[..32].ToLowerInvariant()}@import.duplexmail>";

    HeaderList Headers(Item i, out Extra x)
    {
        // Headers are nearly always short, so don't read a large attachment just to list the message.
        for (int most = 65536; ; most *= 8)
        {
            var raw = Read(i, most);
            if (raw.Length >= i.Length || most >= Largest / 8 || raw.AsSpan().IndexOf("\n\n"u8) >= 0 || raw.AsSpan().IndexOf("\n\r\n"u8) >= 0) { x = Look(raw, i); return x.Headers; }
        }
    }

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MailFolder>>(_folders);

    public async IAsyncEnumerable<MailPage> ListAsync(MailFolder folder, DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken ct)
    {
        await Task.Yield();
        int n = 0, deleted = 0;
        foreach (var chunk in _items[folder.Path].Chunk(Page))
        {
            ct.ThrowIfCancellationRequested();
            var page = new List<MessageInfo>();
            foreach (var i in chunk)
            {
                var id = $"{folder.Id}/{n++}";
                MessageInfo m;
                try
                {
                    var h = Headers(i, out var x);
                    if (x.Deleted) { deleted++; continue; }
                    DateTime? sent = h[HeaderId.Date] is { } d && DateUtils.TryParse(d, out var t) ? t.UtcDateTime : null;
                    var got = x.Received ?? sent ?? File.GetLastWriteTimeUtc(i.File);
                    m = new(id, folder.Path, h[HeaderId.Subject] ?? "", h[HeaderId.From] ?? "", h[HeaderId.To] ?? "", got, sent ?? got, x.Read, x.Draft, IdOf(h, i), false);
                }
                // Keep it in the list, so it is reported when copying fails rather than vanishing here.
                catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { m = new(id, folder.Path, i.Mbox ? "(damaged message)" : Path.GetFileName(i.File), "", "", DateTime.UnixEpoch, DateTime.UnixEpoch, true, false, null, false); }
                if (!(m.ReceivedUtc < from || m.ReceivedUtc >= to)) page.Add(m);
            }
            if (page.Count > 0) yield return new(page, null);
        }
        if (deleted > 0) Activity?.Say($"{folder.Path}: left out {deleted:N0} messages that were already deleted in the mail program that made this file.");
    }

    public async Task DownloadAsync(string id, Stream destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int slash = id.LastIndexOf('/');
        var i = _items[_folders.First(f => f.Id == id[..slash]).Path][int.Parse(id[(slash + 1)..])];
        if (i.Length > Largest) throw new MessageUnavailableException("This message is too large to copy");
        byte[] raw; Extra x;
        try { raw = Read(i); x = Look(raw, i); }
        catch (FormatException) { throw new MessageUnavailableException("This message is damaged and could not be read"); }
        catch (Exception e) when (ExportEngine.IsVirusBlock(e)) { throw new MessageUnavailableException("Blocked by security software on this PC"); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException) { throw new MessageUnavailableException("This file is no longer there, or can't be opened"); }
        if (x.Headers.Count == 0) throw new MessageUnavailableException("This file has no email in it");
        var mail = Unwrap(raw, i, OwnId(x.Headers) == null ? IdOf(x.Headers, i) : null);
        await destination.WriteAsync(mail, ct);
        Activity?.Received(mail.Length);
    }

    /// <summary>The message as it was sent: without what the MBOX added, and otherwise byte for byte, so signatures stay valid.</summary>
    static ReadOnlyMemory<byte> Unwrap(byte[] raw, Item item, string? newId)
    {
        int at = raw.AsSpan().StartsWith("From "u8) ? NextLine(raw) : 0;
        if (!item.Mbox && newId == null) return raw.AsMemory(at);
        var o = new MemoryStream(raw.Length + 1024);
        if (newId != null) o.Write(Encoding.ASCII.GetBytes($"Message-Id: {newId}\r\n"));
        bool head = true, drop = false;
        while (at < raw.Length)
        {
            int next = at + NextLine(raw.AsSpan(at)); var line = raw.AsSpan(at, next - at).TrimEnd("\r\n"u8); bool last = next >= raw.Length;
            at = next;
            if (last && item.Mbox && line.Length == 0 && !head) break;   // the empty line that belongs to the MBOX
            if (head)
            {
                if (line.Length == 0) (head, drop) = (false, false);
                else if (line[0] is not ((byte)' ' or (byte)'\t')) { var l = Encoding.Latin1.GetString(line); drop = item.Mbox && Marks.Any(m => l.StartsWith(m + ":", StringComparison.OrdinalIgnoreCase)); }
                if (drop) continue;
            }
            else if (item.Mbox && line.Length > 5 && line[0] == '>' && line.TrimStart((byte)'>').StartsWith("From "u8)) line = line[1..];
            o.Write(line); o.Write("\r\n"u8);
        }
        return o.GetBuffer().AsMemory(0, (int)o.Length);
    }

    public void Dispose() { foreach (var h in _open.Values) h.Dispose(); _open.Clear(); }
}
