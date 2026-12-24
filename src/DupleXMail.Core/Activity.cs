namespace DupleXMail.Core;

public record StepView(string Key, int Done, int Total, string State, string Detail);
public record FolderView(string Path, int Expected, int Listed, int Done, int Failed, bool ListingDone);
public record LogLine(int N, DateTime At, string Kind, string Text, string End = "");
public record ActivityView(string Stage, string Detail, int Done, int Total, double Overall, IReadOnlyList<StepView> Steps, IReadOnlyList<FolderView> Folders,
    int Failed, long Bytes, double PerSecond, double BytesPerSecond, int? SecondsLeft, int Elapsed, int QuietFor, int WaitingFor, string WaitingOn);

/// <summary>What a running job is doing right now, for the progress screens. Safe to call from any thread.</summary>
public sealed class Activity(Action<ExportProgress>? onChange = null, Func<DateTime>? now = null)
{
    const int LogLimit = 1000, FeedLimit = 300;
    sealed class Step { public string Key = "", State = "waiting", Detail = ""; public int Done, Total; }
    sealed class Folder { public string Path = ""; public int Expected, Listed, Done, Failed; public bool ListingDone; }

    readonly object _gate = new();
    readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);
    List<Step> _steps = [];
    List<Folder> _folders = [];
    readonly Queue<LogLine> _log = new(), _feed = new();
    readonly Queue<(DateTime At, long Work, long Bytes)> _samples = new();
    string _sampled = "", _waitingOn = "";
    DateTime _began, _lastNews; DateTime? _waitUntil;
    long _bytes, _worked; int _lines;

    public void Begin(IEnumerable<string> steps, IReadOnlyList<MailFolder> folders)
    {
        lock (_gate)
        {
            _steps = [.. steps.Select(k => new Step { Key = k })];
            _folders = [.. folders.Select(f => new Folder { Path = f.Path, Expected = f.Count })];
            _began = _lastNews = _now();
        }
    }

    Step? Find(string key) => _steps.FirstOrDefault(s => s.Key == key);
    Folder? At(string path) => _folders.FirstOrDefault(f => f.Path == path);
    void News() { _lastNews = _now(); _waitUntil = null; }

    public void Listed(string path, int count)
    {
        ExportProgress p;
        lock (_gate)
        {
            News();
            if (At(path) is { } f) f.Listed += count;
            var s = Find("list"); if (s != null) { s.State = "working"; s.Detail = path; s.Done = _folders.Sum(x => x.Listed); s.Total = Expected(); }
            p = new("list", path, _folders.Sum(x => x.Listed), 0);
        }
        onChange?.Invoke(p);
    }
    public void FolderListed(string path) { lock (_gate) if (At(path) is { } f) f.ListingDone = true; }
    // The best total known so far: real numbers where a folder is finished, Microsoft's own count where it isn't.
    int Expected() => _folders.Sum(f => f.ListingDone ? f.Listed : Math.Max(f.Expected, f.Listed));

    /// <summary>Records one message as done. "earlier" means a previous run had already done it, so it doesn't count towards speed.</summary>
    public void Got(string step, string path, bool ok = true, bool earlier = false)
    {
        ExportProgress p;
        lock (_gate)
        {
            if (!earlier) { News(); _worked++; }
            if (At(path) is { } f) { if (ok) f.Done++; else f.Failed++; }
            int done = _folders.Sum(x => x.Done + x.Failed);
            if (Find(step) is { } s) { s.State = "working"; s.Detail = path; s.Done = done; }
            p = new(step, path, done, Expected());
        }
        onChange?.Invoke(p);
    }

    public void Set(string key, int done, int total, string detail = "")
    {
        lock (_gate) { News(); if (Find(key) is { } s) { s.State = "working"; s.Done = done; s.Total = total; s.Detail = detail; } }
        onChange?.Invoke(new(key, detail, done, total));
    }
    public void Finish(string key) { lock (_gate) { News(); if (Find(key) is { } s) { s.State = "done"; s.Detail = ""; } } }
    public void Received(long bytes) { lock (_gate) { _bytes += bytes; News(); } }

    public void Wait(string on, TimeSpan time)
    {
        lock (_gate) { var until = _now() + time; if (_waitUntil == null || until > _waitUntil) _waitUntil = until; _waitingOn = on; }
        onChange?.Invoke(new("waiting", on, 0, 0));
    }

    /// <summary>Something worth keeping. Shown in the live feed and included when the log is copied.</summary>
    public void Say(string text, string kind = "info", string end = "") => Add(text, kind, end, true);
    /// <summary>One passing line for the live feed only. Subjects go here, so they never end up in a copied log.</summary>
    public void Feed(string text, string kind, string end = "") => Add(text, kind, end, false);
    void Add(string text, string kind, string end, bool keep)
    {
        lock (_gate)
        {
            var l = new LogLine(++_lines, _now(), kind, text, end);
            _feed.Enqueue(l); if (_feed.Count > FeedLimit) _feed.Dequeue();
            if (keep) { _log.Enqueue(l); if (_log.Count > LogLimit) _log.Dequeue(); }
        }
    }
    public IReadOnlyList<LogLine> FeedAfter(int n) { lock (_gate) return [.. _feed.Where(l => l.N > n)]; }
    public IReadOnlyList<LogLine> LogAfter(int n) { lock (_gate) return [.. _log.Where(l => l.N > n)]; }

    public static string Size(long b) => b >= 1_000_000 ? $"{b / 1e6:0.0} MB" : $"{Math.Max(1, b / 1000)} KB";

    public ActivityView View()
    {
        lock (_gate)
        {
            var t = _now();
            foreach (var k in new[] { "download", "copy" }) if (Find(k) is { } d) d.Total = Expected();
            var main = _steps.FirstOrDefault(s => s.State == "working" && s.Key != "list") ?? _steps.FirstOrDefault(s => s.State == "working") ?? _steps.LastOrDefault(s => s.State == "done") ?? _steps.FirstOrDefault() ?? new Step();
            long work = main.Key is "download" or "copy" ? _worked : main.Done;
            if (_sampled != main.Key) { _samples.Clear(); _sampled = main.Key; }
            _samples.Enqueue((t, work, _bytes));
            while (_samples.Count > 2 && t - _samples.Peek().At > TimeSpan.FromSeconds(60)) _samples.Dequeue();
            var first = _samples.Peek(); var secs = (t - first.At).TotalSeconds;
            double rate = secs >= 2 ? (work - first.Work) / secs : 0, speed = secs >= 2 ? (_bytes - first.Bytes) / secs : 0;
            int? left = secs >= 10 && rate > 0 && main.Total > main.Done ? (int)Math.Min(int.MaxValue / 2, (main.Total - main.Done) / rate) : null;
            return new(main.Key, main.Detail, main.Done, main.Total, Overall(),
                [.. _steps.Select(s => new StepView(s.Key, s.Done, s.Total, s.State, s.Detail))],
                [.. _folders.Select(f => new FolderView(f.Path, f.Expected, f.Listed, f.Done, f.Failed, f.ListingDone))],
                _folders.Sum(f => f.Failed), _bytes, rate, speed, left, (int)(t - _began).TotalSeconds, (int)(t - _lastNews).TotalSeconds,
                _waitUntil is { } w && w > t ? (int)Math.Ceiling((w - t).TotalSeconds) : 0, _waitingOn);
        }
    }

    // Moving the mail is nearly all of the time, so it gets most of the bar.
    double Overall()
    {
        static double Part(Step s) => s.State == "done" ? 1 : s.Total > 0 ? Math.Min(1, (double)s.Done / s.Total) : 0;
        double total = 0, sum = 0;
        foreach (var s in _steps) { double w = s.Key switch { "list" => 3, "download" => 77, "copy" => 92, "csv" => 1, "verify" => 5, _ => 10 }; total += w; sum += w * Part(s); }
        return total == 0 ? 0 : sum / total;
    }
}
