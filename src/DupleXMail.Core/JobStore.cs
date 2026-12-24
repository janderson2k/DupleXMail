using System.Text.Json;

namespace DupleXMail.Core;

/// <summary>What was asked for, so a stopped job can carry on after a restart.</summary>
public record Choices(string[] Folders, string? From, string? To, string[] Formats, string Target);
public record CopyTo(string Host, int Port, string User, bool Separate);
public record Unfinished(string Account, Choices Choices, CopyTo? Copy = null, string? Id = null, bool Import = false);

/// <summary>One unfinished job for each account.</summary>
public sealed class JobStore(string file)
{
    static readonly JsonSerializerOptions Js = new(JsonSerializerDefaults.Web);

    public List<Unfinished> All()
    {
        if (!File.Exists(file)) return [];
        try
        {
            var text = File.ReadAllText(file);
            // Version 0.3 and earlier kept a single job, not a list.
            return text.TrimStart().StartsWith('{') ? [JsonSerializer.Deserialize<Unfinished>(text, Js)!] : JsonSerializer.Deserialize<List<Unfinished>>(text, Js)!;
        }
        catch (JsonException) { return []; }
    }
    static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    public Unfinished? For(string account) => All().FirstOrDefault(u => Same(u.Account, account));
    public void Save(Unfinished job) => Write([.. All().Where(u => !Same(u.Account, job.Account)), job]);
    public void Remove(string account) => Write([.. All().Where(u => !Same(u.Account, account))]);
    void Write(List<Unfinished> jobs)
    {
        if (jobs.Count == 0) { File.Delete(file); return; }
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(jobs, Js));
        File.Move(file + ".new", file, true);
    }
}

/// <summary>One line in the list of prior jobs. It holds names, dates and counts, never anything from the messages.</summary>
public record Job(string Id, string Kind, string From, string To, DateTime Started, DateTime? Finished = null, double Progress = 0,
    int Saved = 0, int Total = 0, int Failed = 0, long Bytes = 0, string? Folder = null, string? Report = null, string? Work = null);

/// <summary>The list of prior jobs, newest first.</summary>
public sealed class JobLog(string file)
{
    const int Limit = 100;
    static readonly JsonSerializerOptions Js = new(JsonSerializerDefaults.Web);
    public bool Started => File.Exists(file);

    public List<Job> All()
    {
        if (!File.Exists(file)) return [];
        try { return JsonSerializer.Deserialize<List<Job>>(File.ReadAllText(file), Js) ?? []; } catch (JsonException) { return []; }
    }
    public Job? Get(string id) => All().FirstOrDefault(j => j.Id == id);
    public void Save(Job job) => Write(All().Where(j => j.Id != job.Id).Append(job));
    public void Remove(Func<Job, bool> which) => Write(All().Where(j => !which(j)));
    void Write(IEnumerable<Job> jobs)
    {
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(jobs.OrderByDescending(j => j.Finished ?? j.Started).Take(Limit), Js));
        File.Move(file + ".new", file, true);
    }

    /// <summary>Exports finished before the list existed can still be found by the report each one left in its folder.</summary>
    public static List<Job> FindOld(string folder)
    {
        var found = new List<Job>();
        if (!Directory.Exists(folder)) return found;
        foreach (var dir in Directory.GetDirectories(folder, "DupleXMail export *"))
            try
            {
                var report = Path.Combine(dir, "Report.txt");
                if (!File.Exists(report)) continue;
                var lines = File.ReadLines(report).Take(12).ToList();
                string Of(string name) => lines.FirstOrDefault(l => l.StartsWith(name + ": "))?[(name.Length + 2)..] ?? "";
                var counts = Of("Messages saved").Replace(",", "").Split(" of ");
                if (counts.Length != 2 || !int.TryParse(counts[0], out var saved) || !int.TryParse(counts[1], out var total) || !DateTime.TryParseExact(Of("Finished"), "yyyy-MM-dd HH:mm", null, System.Globalization.DateTimeStyles.AssumeLocal, out var when)) continue;
                long bytes = new DirectoryInfo(dir).EnumerateFiles("*.pst", SearchOption.AllDirectories).Sum(f => f.Length);
                found.Add(new(Guid.NewGuid().ToString("N"), "export", Of("Account"), Of("File types"), when.ToUniversalTime(), when.ToUniversalTime(), 1, saved, total, total - saved, bytes, dir, report));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return found;
    }
}
