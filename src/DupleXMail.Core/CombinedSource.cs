using System.Runtime.CompilerServices;

namespace DupleXMail.Core;

/// <summary>Several files read as one, such as a mailbox that was split into PST parts. Folders with the same name are joined.</summary>
sealed class CombinedSource : IImportSource
{
    readonly IReadOnlyList<IImportSource> _all;
    readonly List<MailFolder> _folders = [];
    readonly Dictionary<string, List<(int Source, MailFolder Folder)>> _parts = [];

    public string Key => string.Join("|", _all.Select(s => s.Key));
    public string Label { get; }
    // Only useful when every part can say; otherwise the folders carry their own sizes.
    public long? Size => _all.All(s => s.Size != null) ? _all.Sum(s => s.Size) : null;
    public Activity? Activity { set { foreach (var s in _all) s.Activity = value; } }
    public IReadOnlyCollection<ExportFailure> Notes => [.. _all.SelectMany(s => s.Notes)];

    CombinedSource(IReadOnlyList<IImportSource> all, string label) => (_all, Label) = (all, label);

    public static async Task<CombinedSource> OpenAsync(IReadOnlyList<IImportSource> all, string label)
    {
        var c = new CombinedSource(all, label);
        for (int i = 0; i < all.Count; i++)
            foreach (var f in await all[i].GetFoldersAsync(default))
            {
                int at = c._folders.FindIndex(x => x.Path.Equals(f.Path, StringComparison.OrdinalIgnoreCase));
                if (at < 0) { at = c._folders.Count; c._folders.Add(f with { Id = "c" + at, Count = 0, SizeBytes = null }); c._parts["c" + at] = []; }
                var known = c._folders[at];
                c._folders[at] = known with { Count = known.Count + f.Count, SizeBytes = f.SizeBytes == null ? known.SizeBytes : (known.SizeBytes ?? 0) + f.SizeBytes };
                c._parts[known.Id].Add((i, f));
            }
        return c;
    }

    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MailFolder>>(_folders);

    public async IAsyncEnumerable<MailPage> ListAsync(MailFolder folder, DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var (i, f) in _parts[folder.Id])
            await foreach (var page in _all[i].ListAsync(f, from, to, ct))
                yield return new([.. page.Messages.Select(m => m with { Id = $"{i}:{m.Id}", FolderPath = folder.Path })], null);
    }

    public Task DownloadAsync(string id, Stream destination, CancellationToken ct)
    {
        int colon = id.IndexOf(':');
        return _all[int.Parse(id[..colon])].DownloadAsync(id[(colon + 1)..], destination, ct);
    }

    public void Dispose() { foreach (var s in _all) s.Dispose(); }
}
