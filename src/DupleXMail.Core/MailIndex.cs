using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DupleXMail.Core;

/// <summary>
/// The numbered list of messages in a job. It is written to disk page by page, so a stopped listing carries on
/// from the last page instead of starting over. A message's number never changes once it has been written.
/// </summary>
static class MailIndex
{
    record Line(MessageInfo? M = null, string? F = null, DateTime? After = null, bool Done = false);
    static readonly JsonSerializerOptions Js = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>"found" is called for each message once its number is safely on disk.</summary>
    public static async Task<List<MessageInfo>> BuildAsync(IMailSource source, Activity? activity, IReadOnlyList<MailFolder> folders, DateTime? from, DateTime? to,
        string work, Action<int, MessageInfo>? found, CancellationToken ct)
    {
        var list = new List<MessageInfo>(); var seen = new HashSet<string>(); var after = new Dictionary<string, DateTime>(); var done = new HashSet<string>();
        var file = Path.Combine(work, "index.jsonl");
        await using var fs = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        Load();
        ImportOld();
        if (list.Count > 0) activity?.Say($"Carrying on: {list.Count:N0} messages were already listed.");
        foreach (var g in list.GroupBy(m => m.FolderPath)) activity?.Listed(g.Key, g.Count());
        foreach (var f in folders.Where(f => done.Contains(f.Id))) activity?.FolderListed(f.Path);
        for (int i = 0; i < list.Count; i++) found?.Invoke(i, list[i]);

        foreach (var f in folders)
        {
            if (done.Contains(f.Id)) continue;
            ct.ThrowIfCancellationRequested();
            activity?.Listed(f.Path, 0);
            // Pages come oldest first. Going back to the last time seen, and skipping what is already listed,
            // stays right even if mail was deleted while the job was stopped.
            DateTime? start = after.TryGetValue(f.Id, out var a) && !(from > a) ? a : from;
            var clock = System.Diagnostics.Stopwatch.StartNew(); int inFolder = list.Count(m => m.FolderPath == f.Path);
            await foreach (var page in source.ListAsync(f, start, to, ct))
            {
                int first = list.Count;
                foreach (var m in page.Messages) if (seen.Add(m.Id)) { list.Add(m); Write(new(M: m)); }
                if (page.After is { } p) Write(new(F: f.Id, After: p));
                fs.Flush(true);
                inFolder += list.Count - first;
                activity?.Listed(f.Path, list.Count - first);
                activity?.Say($"{f.Path}: found {inFolder:N0}{(from == null && to == null ? $" of about {Math.Max(f.Count, inFolder):N0}" : "")} found", "list", $"{clock.Elapsed.TotalSeconds:0.0} s");
                for (int i = first; i < list.Count; i++) found?.Invoke(i, list[i]);
                clock.Restart();
            }
            Write(new(F: f.Id, Done: true)); fs.Flush(true);
            activity?.FolderListed(f.Path);
        }
        activity?.Finish("list");
        activity?.Say($"Finished listing: {list.Count:N0} messages.", "good");
        return list;

        void Write(Line l) { fs.Write(JsonSerializer.SerializeToUtf8Bytes(l, Js)); fs.WriteByte((byte)'\n'); }
        // Jobs started with version 0.2 or earlier kept the whole list in one file.
        void ImportOld()
        {
            var old = Path.Combine(work, "index.json");
            if (!File.Exists(old)) return;
            if (list.Count == 0 && done.Count == 0)
            {
                foreach (var m in JsonSerializer.Deserialize<List<MessageInfo>>(File.ReadAllText(old))!) { list.Add(m); seen.Add(m.Id); Write(new(M: m)); }
                foreach (var f in folders) { done.Add(f.Id); Write(new(F: f.Id, Done: true)); }
                fs.Flush(true);
            }
            File.Delete(old);
        }
        void Load()
        {
            var bytes = new byte[fs.Length]; fs.ReadExactly(bytes);
            int end = Array.LastIndexOf(bytes, (byte)'\n') + 1;   // a half-written last line was never used, so drop it
            fs.SetLength(end); fs.Position = end;
            try
            {
                foreach (var text in Encoding.UTF8.GetString(bytes, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var l = JsonSerializer.Deserialize<Line>(text, Js)!;
                    if (l.M != null) { list.Add(l.M); seen.Add(l.M.Id); }
                    else if (l.F != null && l.Done) done.Add(l.F);
                    else if (l.F != null && l.After is { } t) after[l.F] = t;
                }
            }
            // The numbers name the downloaded files, so guessing here could mix messages up.
            catch (JsonException) { throw new InvalidDataException($"The working copy of this job is damaged. Delete the folder \"{work}\" and start again."); }
        }
    }
}
