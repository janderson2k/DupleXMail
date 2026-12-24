using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PstBuilder.Messaging;

namespace DupleXMail.Core;

/// <summary>
/// Downloads every message once into a working folder, then builds each format from those files.
/// Stopping at any point is safe: running the same request again picks up where it left off.
/// </summary>
public sealed class ExportEngine(IMailSource source, Activity? activity = null,
    Func<MessageInfo, CancellationToken, Task<bool>>? onBlocked = null, Func<string, byte[]>? read = null)
{
    // Security software can block or remove the copy of a message on this PC. That is its job, so the message is left out
    // and reported, never worked around. "onBlocked" asks the person; it returns true to skip any others without asking.
    readonly SemaphoreSlim _asking = new(1, 1);
    readonly HashSet<int> _blocked = [];
    readonly Func<string, byte[]> _read = read ?? File.ReadAllBytes;
    bool _skipAll; string _blockedFile = "";

    public static bool IsVirusBlock(Exception e) => e.HResult is unchecked((int)0x800700E1) or unchecked((int)0x800700E2);
    static bool IsBlocked(Exception e) => IsVirusBlock(e) || e is FileNotFoundException;

    async Task SkipBlockedAsync(int i, MessageInfo m, Dictionary<int, ExportFailure> failures, CancellationToken ct)
    {
        await _asking.WaitAsync(ct);
        try
        {
            if (onBlocked != null && !_skipAll) _skipAll = await onBlocked(m, ct);
            ct.ThrowIfCancellationRequested();
            _blocked.Add(i); File.AppendAllText(_blockedFile, i + "\n");
            lock (failures) failures[i] = new(m.Subject, m.FolderPath, BlockedReason);
            activity?.Say($"Skipped \"{m.Subject}\" in {m.FolderPath}: blocked by security software on this PC.", "bad");
        }
        finally { _asking.Release(); }
    }
    const string BlockedReason = "Blocked by security software on this PC. It is still in your Outlook mailbox.";

    const string WorkName = ".duplexmail";
    record Job(string Key, string Account);

    public async Task<ExportResult> RunAsync(ExportRequest req, CancellationToken ct, bool retryBlocked = false)
    {
        if (req.Folders.Count == 0) throw new InvalidOperationException("Choose at least one folder.");
        if (req.Formats.Count == 0) throw new InvalidOperationException("Choose at least one file type.");
        Directory.CreateDirectory(req.TargetFolder);
        var outDir = FindOrCreate(req);
        var work = Path.Combine(outDir, WorkName);
        var mail = Directory.CreateDirectory(Path.Combine(work, "mail")).FullName;

        // Messages skipped earlier stay skipped when a job carries on, unless the person asks to try them again.
        _blockedFile = Path.Combine(work, "blocked.txt");
        if (retryBlocked) File.Delete(_blockedFile);
        else if (File.Exists(_blockedFile)) foreach (var l in File.ReadLines(_blockedFile)) if (int.TryParse(l, out var n)) _blocked.Add(n);
        source.Activity = activity;
        activity?.Begin(["list", "download", .. req.Formats.Order().Select(f => f.ToString().ToLowerInvariant())], req.Folders);
        var failures = new Dictionary<int, ExportFailure>();
        var messages = await FetchAsync(req, work, mail, failures, ct);

        var stage = Path.Combine(work, "out");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        Directory.CreateDirectory(stage);
        await Task.Run(() => Build(req, messages, mail, stage, failures, ct), ct);

        // Everything is checked, so replace any earlier output of ours with the finished files.
        var files = new List<string>();
        foreach (var d in Directory.GetDirectories(stage))
        {
            var final = Path.Combine(outDir, Path.GetFileName(d));
            if (Directory.Exists(final)) Directory.Delete(final, true);
            Directory.Move(d, final);
            files.Add(final);
        }
        var list = failures.OrderBy(x => x.Key).Select(x => x.Value).ToList();
        var bytes = files.Sum(d => new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
        var result = new ExportResult(outDir, messages.Count - failures.Count, messages.Count, list, files, bytes);
        File.WriteAllText(Path.Combine(outDir, "Report.txt"), Report(req, result, messages), new UTF8Encoding(true));
        // Keep the working copy only while there is something left to retry.
        if (failures.Count == 0) DeleteWork(outDir);
        return result;
    }

    public static void DeleteWork(string outputFolder)
    {
        var w = Path.Combine(outputFolder, WorkName);
        if (File.Exists(Path.Combine(w, "job.json"))) Directory.Delete(w, true);
    }

    /// <summary>Space needed: one working copy, plus one copy for each of PST and MBOX.</summary>
    public static long SpaceNeeded(long mailBytes, IReadOnlySet<ExportFormat> f) =>
        mailBytes * (1 + (f.Contains(ExportFormat.Pst) ? 1 : 0) + (f.Contains(ExportFormat.Mbox) ? 1 : 0));

    static string FindOrCreate(ExportRequest req)
    {
        var text = JsonSerializer.Serialize(new { req.Account, F = req.Folders.Select(f => f.Id), req.FromUtc, req.ToUtc, X = req.Formats.Order() });
        var key = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        foreach (var d in Directory.GetDirectories(req.TargetFolder, "DupleXMail export *"))
        {
            var j = Path.Combine(d, WorkName, "job.json");
            try { if (File.Exists(j) && JsonSerializer.Deserialize<Job>(File.ReadAllText(j))?.Key == key) return d; }
            catch (JsonException) { }
        }
        var baseName = $"DupleXMail export {DateTime.Now:yyyy-MM-dd HHmm}";
        var dir = Path.Combine(req.TargetFolder, baseName);
        for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(req.TargetFolder, $"{baseName} ({i})");
        var w = Directory.CreateDirectory(Path.Combine(dir, WorkName));
        w.Attributes |= FileAttributes.Hidden;
        File.WriteAllText(Path.Combine(w.FullName, "job.json"), JsonSerializer.Serialize(new Job(key, req.Account)));
        return dir;
    }

    static string MailFile(string dir, int i) => Path.Combine(dir, (i / 1000).ToString("0000"), i.ToString("0000000") + ".eml");

    /// <summary>Lists and downloads at the same time. Microsoft allows four requests at once per mailbox: one lists, the rest download.</summary>
    async Task<List<MessageInfo>> FetchAsync(ExportRequest req, string work, string mail, Dictionary<int, ExportFailure> failures, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var queue = Channel.CreateUnbounded<(int I, MessageInfo M)>();

        async Task<List<MessageInfo>> List()
        {
            try
            {
                return await MailIndex.BuildAsync(source, activity, req.Folders, req.FromUtc, req.ToUtc, work, (i, m) =>
                {
                    if (_blocked.Contains(i))
                    {
                        lock (failures) failures[i] = new(m.Subject, m.FolderPath, BlockedReason);
                        activity?.Got("download", m.FolderPath, ok: false, earlier: true);
                    }
                    else if (File.Exists(MailFile(mail, i))) activity?.Got("download", m.FolderPath, earlier: true); else queue.Writer.TryWrite((i, m));
                }, stop.Token);
            }
            catch { stop.Cancel(); throw; }
            finally { queue.Writer.TryComplete(); }
        }
        async Task Download(Task? first)
        {
            try
            {
                if (first != null) await first;
                await foreach (var (i, m) in queue.Reader.ReadAllAsync(stop.Token))
                {
                    var path = MailFile(mail, i);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    bool ok = true; long bytes = 0;
                    try
                    {
                        await using (var f = File.Create(path + ".part")) await source.DownloadAsync(m.Id, f, stop.Token);
                        File.Move(path + ".part", path, true);
                        bytes = new FileInfo(path).Length;
                    }
                    catch (Exception e) when (IsBlocked(e)) { ok = false; await SkipBlockedAsync(i, m, failures, stop.Token); }
                    catch (MessageUnavailableException e)
                    {
                        ok = false; File.Delete(path + ".part");
                        lock (failures) failures[i] = new(m.Subject, m.FolderPath, e.Message);
                        activity?.Say($"Could not get \"{m.Subject}\" in {m.FolderPath}: {e.Message}", "bad");
                    }
                    if (ok) activity?.Feed(m.Subject.Length == 0 ? "(no subject)" : m.Subject, "get", Activity.Size(bytes));
                    activity?.Got("download", m.FolderPath, ok);
                }
            }
            catch { stop.Cancel(); throw; }
        }

        var list = Task.Run(List, CancellationToken.None);
        Task[] all = [list, Task.Run(() => Download(null)), Task.Run(() => Download(null)), Task.Run(() => Download(null)), Task.Run(() => Download(list))];
        try { await Task.WhenAll(all); }
        catch (Exception)
        {
            ct.ThrowIfCancellationRequested();
            // One failure stops the others, so report the cause and not the stopping.
            var cause = all.Where(t => t.IsFaulted).SelectMany(t => t.Exception!.InnerExceptions).FirstOrDefault(e => e is not OperationCanceledException);
            if (cause != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cause);
            throw;
        }
        activity?.Finish("download");
        activity?.Say($"Finished downloading: {(list.Result.Count - failures.Count):N0} messages.", "good");
        return list.Result;
    }

    void Build(ExportRequest req, List<MessageInfo> messages, string mail, string stage, Dictionary<int, ExportFailure> failures, CancellationToken ct)
    {
        var have = Enumerable.Range(0, messages.Count).Where(i => !failures.ContainsKey(i)).ToList();
        void Each(string name, Action<int, byte[]> act)
        {
            int n = 0;
            foreach (var i in have)
            {
                ct.ThrowIfCancellationRequested();
                if (_blocked.Contains(i)) continue;
                byte[] eml;
                try { eml = _read(MailFile(mail, i)); }
                catch (Exception e) when (IsBlocked(e) || e is UnauthorizedAccessException) { SkipBlockedAsync(i, messages[i], failures, ct).GetAwaiter().GetResult(); continue; }
                act(i, eml);
                if (n % 500 == 499) activity?.Feed($"{name.ToUpperInvariant()}: added {n + 1:N0} of {have.Count:N0}", "build");
                if (++n % 50 == 0 || n == have.Count) activity?.Set(name, n, have.Count, messages[i].FolderPath);
            }
        }

        void Built(string key, int count) { activity?.Finish(key); activity?.Say($"{key.ToUpperInvariant()} finished: {count:N0} messages.", "good"); }

        if (req.Formats.Contains(ExportFormat.Pst))
        {
            var dir = Directory.CreateDirectory(Path.Combine(stage, "PST")).FullName;
            int written = 0;
            using (var s = PstExportSession.CreateSplit(Path.Combine(dir, "Mail.pst"), PstWriter.PartSize, "DupleXMail - " + req.Account, 16))
            {
                foreach (var f in req.Folders) s.EnsureFolder(f.Path, "IPF.Note");
                Each("pst", (i, eml) =>
                {
                    MessageItem item;
                    try { item = PstWriter.Convert(eml, messages[i]); }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        // Never lose a message because Outlook's format can't hold it: keep the original beside the PST.
                        var keep = Directory.CreateDirectory(Path.Combine(dir, "Could not convert")).FullName;
                        File.WriteAllBytes(Path.Combine(keep, $"{i}.eml"), eml);
                        failures[i] = new(messages[i].Subject, messages[i].FolderPath, "Could not be converted for the PST. The original is in \"PST\\Could not convert\".");
                        return;
                    }
                    s.AddMessage(messages[i].FolderPath, item);
                    written++;
                });
                s.Complete();
            }
            activity?.Set("pst", have.Count, have.Count, "Checking"); activity?.Say("Checking the PST: counting every message in it.", "build");
            Expect("PST", written, Directory.GetFiles(dir, "*.pst").Sum(PstChecker.CountMessages));
            Built("pst", written);
        }
        if (req.Formats.Contains(ExportFormat.Mbox))
        {
            var dir = Directory.CreateDirectory(Path.Combine(stage, "MBOX")).FullName;
            FileStream? cur = null; string? path = null; MboxWriter? w = null;
            var files = new HashSet<string>(); int boxed = 0;
            try
            {
                Each("mbox", (i, eml) =>
                {
                    if (path != messages[i].FolderPath)
                    {
                        cur?.Dispose();
                        path = messages[i].FolderPath;
                        var file = Path.Combine(dir, path.Replace('/', Path.DirectorySeparatorChar) + ".mbox");
                        Directory.CreateDirectory(Path.GetDirectoryName(Long(file))!);
                        cur = new FileStream(Long(file), files.Add(file) ? FileMode.Create : FileMode.Append);
                        w = new MboxWriter(cur);
                    }
                    w!.Add(eml, messages[i]); boxed++;
                });
            }
            finally { cur?.Dispose(); }
            activity?.Set("mbox", have.Count, have.Count, "Checking");
            Expect("MBOX", boxed, files.Sum(f => MboxWriter.Count(Long(f))));
            Built("mbox", boxed);
        }
        if (req.Formats.Contains(ExportFormat.Eml))
        {
            var dir = Directory.CreateDirectory(Path.Combine(stage, "EML")).FullName;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int n = 0;
            foreach (var i in have)
            {
                ct.ThrowIfCancellationRequested();
                if (_blocked.Contains(i)) continue;
                var m = messages[i];
                var stem = Path.Combine(dir, m.FolderPath.Replace('/', Path.DirectorySeparatorChar), $"{m.ReceivedUtc:yyyy-MM-dd HHmm} {SafeNames.Clean(m.Subject, "(no subject)")}");
                var file = Long(SafeNames.Unique(stem, used) + ".eml");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var src = MailFile(mail, i);
                try { if (!CreateHardLink(file, Long(src), 0)) File.Copy(Long(src), file); }   // no extra space where links work
                catch (Exception e) when (IsBlocked(e)) { SkipBlockedAsync(i, m, failures, ct).GetAwaiter().GetResult(); continue; }
                if (++n % 50 == 0 || n == have.Count) activity?.Set("eml", n, have.Count, m.FolderPath);
            }
            Expect("EML", n, Directory.EnumerateFiles(Long(dir), "*.eml", SearchOption.AllDirectories).Count());
            Built("eml", n);
        }
        if (req.Formats.Contains(ExportFormat.Csv))
        {
            var dir = Directory.CreateDirectory(Path.Combine(stage, "CSV")).FullName;
            File.WriteAllLines(Path.Combine(dir, "Messages.csv"), have.Where(i => !_blocked.Contains(i)).Select(i => Csv.Row(messages[i])).Prepend(Csv.Header), new UTF8Encoding(true));
            Built("csv", have.Count(i => !_blocked.Contains(i)));
        }
    }

    static void Expect(string what, int want, int got)
    {
        if (want != got) throw new InvalidDataException($"The {what} check failed: {want:N0} messages went in but {got:N0} were found. Nothing was replaced, and your download is kept.");
    }

    // Deep folders and long subjects can pass Windows' old 260-character limit.
    static string Long(string p) => OperatingSystem.IsWindows() && !p.StartsWith(@"\\") ? @"\\?\" + p : p;

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool CreateHardLink(string link, string existing, nint security);

    static string Report(ExportRequest req, ExportResult r, List<MessageInfo> messages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("DupleXMail export report").AppendLine($"Account: {req.Account}").AppendLine($"Finished: {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Folders: {string.Join(", ", req.Folders.Select(f => f.Path))}");
        if (req.FromUtc != null || req.ToUtc != null) sb.AppendLine($"Dates: {req.FromUtc?.ToLocalTime():yyyy-MM-dd} up to, not including, {req.ToUtc?.ToLocalTime():yyyy-MM-dd}");
        sb.AppendLine($"File types: {string.Join(", ", req.Formats.Order().Select(f => f.ToString().ToUpperInvariant()))}");
        sb.AppendLine($"Messages saved: {r.Saved:N0} of {r.Total:N0}").AppendLine();
        if (r.Failures.Count == 0) sb.AppendLine("Every message was saved.");
        else { sb.AppendLine("These messages need attention:"); foreach (var f in r.Failures) sb.AppendLine($"- [{f.FolderPath}] {(f.Subject.Length == 0 ? "(no subject)" : f.Subject)}: {f.Reason}"); }
        // Mail can move while a long export runs, so say so if the numbers don't match what the folder showed at the start.
        if (req.FromUtc == null && req.ToUtc == null)
        {
            var found = messages.GroupBy(m => m.FolderPath).ToDictionary(g => g.Key, g => g.Count());
            foreach (var f in req.Folders.Where(f => found.GetValueOrDefault(f.Path) != f.Count))
                sb.AppendLine().AppendLine($"Note: {f.Path} showed {f.Count:N0} messages when you chose it, and {found.GetValueOrDefault(f.Path):N0} were found. New, moved or deleted mail can cause this.");
        }
        return sb.AppendLine().AppendLine("Made with DupleXMail, https://fullduplextech.com").ToString();
    }
}
