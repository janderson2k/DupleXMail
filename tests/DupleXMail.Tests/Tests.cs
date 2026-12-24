using System.Text;
using System.Text.Json;
using DupleXMail.Core;
using MimeKit;

namespace DupleXMail.Tests;

public class ExportTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dxm-" + Guid.NewGuid().ToString("N"));
    readonly FakeGraph _graph = new();
    readonly List<TimeSpan> _waits = [];
    readonly GraphMailSource _source;
    static readonly HashSet<ExportFormat> All = [ExportFormat.Pst, ExportFormat.Mbox, ExportFormat.Eml, ExportFormat.Csv];
    public ExportTests() => _source = new(new HttpClient(_graph), _ => Task.FromResult("token"), (t, _) => { lock (_waits) _waits.Add(t); return Task.CompletedTask; });
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    async Task<ExportRequest> Request(HashSet<ExportFormat>? f = null, DateTime? from = null, DateTime? to = null) =>
        new("alex@example.com", await _source.GetFoldersAsync(default), from, to, f ?? All, _dir);

    [Fact]
    public async Task Folders_include_children_with_safe_unique_paths()
    {
        var f = await _source.GetFoldersAsync(default);
        Assert.Equal(["Inbox", "Inbox/A-B- test", "Inbox/A-B- test (2)", "Deleted Items"], f.Select(x => x.Path));
        Assert.Equal([false, false, false, true], f.Select(x => x.OffByDefault));
        Assert.All(f, x => Assert.Equal(5000, x.SizeBytes));
    }

    [Fact]
    public async Task Exports_every_format_despite_throttling_errors_and_cut_connections()
    {
        _graph.Add("Inbox", 57); _graph.Add("Kid", 23);
        _graph.Throttle = 8; _graph.Flaky = 3; _graph.CutShort = 3;
        var r = await new ExportEngine(_source).RunAsync(await Request(), default);
        Assert.Equal((80, 80), (r.Saved, r.Total)); Assert.Empty(r.Failures);
        Assert.Contains(TimeSpan.FromSeconds(7), _waits);                       // waited as long as Microsoft asked
        Assert.True(_graph.MaxActive <= 4, $"{_graph.MaxActive} at once");
        Assert.All(_graph.Requests, q => Assert.StartsWith("GET https://graph.microsoft.com/", q));
        Assert.Equal(80, Directory.GetFiles(Path.Combine(r.OutputFolder, "PST"), "*.pst").Sum(PstChecker.CountMessages));
        Assert.Equal(81, File.ReadAllLines(Path.Combine(r.OutputFolder, "CSV", "Messages.csv")).Length);
        // EML files are byte-for-byte what the server sent
        var got = Directory.GetFiles(Path.Combine(r.OutputFolder, "EML"), "*.eml", SearchOption.AllDirectories).Select(f => Convert.ToHexString(File.ReadAllBytes(f))).Order();
        Assert.Equal(_graph.Messages.Select(m => Convert.ToHexString(m.Eml)).Order(), got);
        Assert.False(Directory.Exists(Path.Combine(r.OutputFolder, ".duplexmail")));
        // an independent reader (MimeKit) finds the same messages in the MBOX
        using var s = File.OpenRead(Path.Combine(r.OutputFolder, "MBOX", "Inbox.mbox"));
        var p = new MimeParser(s, MimeFormat.Mbox); var ids = new List<string?>();
        while (!p.IsEndOfStream) ids.Add((await p.ParseMessageAsync()).MessageId);
        Assert.Equal(_graph.Messages.Where(m => m.Folder == "Inbox").Select(m => m.Subject.Replace(" ", "") + "@t.example"), ids);
        Assert.Contains("\n>From the start\n>>From quoted\n", File.ReadAllText(Path.Combine(r.OutputFolder, "MBOX", "Inbox.mbox")));
    }

    [Fact]
    public async Task Reports_failures_then_retry_fetches_only_what_is_missing()
    {
        _graph.Add("Inbox", 20); _graph.Broken.Add("Inbox-3"); _graph.Gone.Add("Inbox-9");
        var req = await Request();
        var r = await new ExportEngine(_source).RunAsync(req, default);
        Assert.Equal(18, r.Saved); Assert.Equal(["Inbox 3", "Inbox 9"], r.Failures.Select(f => f.Subject));
        Assert.Contains("Inbox 3", File.ReadAllText(Path.Combine(r.OutputFolder, "Report.txt")));
        _graph.Broken.Clear(); _graph.Gone.Clear(); _graph.Downloads = 0;
        var again = await new ExportEngine(_source).RunAsync(req, default);
        Assert.Equal((20, r.OutputFolder), (again.Saved, again.OutputFolder)); Assert.Equal(2, _graph.Downloads);
        Assert.Equal(20, Directory.GetFiles(Path.Combine(again.OutputFolder, "PST"), "*.pst").Sum(PstChecker.CountMessages));
    }

    [Fact]
    public async Task Stopping_and_starting_again_resumes()
    {
        _graph.Add("Inbox", 200);
        var req = await Request();
        using var cts = new CancellationTokenSource();
        var stop = new Activity(p => { if (p.Stage == "download" && p.Done >= 60) cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExportEngine(_source, stop).RunAsync(req, cts.Token));
        _graph.Downloads = 0;
        var r = await new ExportEngine(_source).RunAsync(req, default);
        Assert.Equal(200, r.Saved); Assert.InRange(_graph.Downloads, 1, 140);
        Assert.Single(Directory.GetDirectories(_dir));
    }

    [Fact]
    public async Task Date_range_is_applied()
    {
        _graph.Add("Inbox", 40);
        var r = await new ExportEngine(_source).RunAsync(await Request([ExportFormat.Csv], new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)), default);
        Assert.Equal(10, r.Saved);
    }

    [Fact]
    public async Task Never_sends_the_sign_in_token_to_another_address()
    {
        _graph.EvilNextLink = "https://graph.microsoft.com.evil.example/steal";
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await new ExportEngine(_source).RunAsync(await Request(), default));
        Assert.DoesNotContain(_graph.Requests, q => q.Contains("evil"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Stopping_during_the_list_carries_on_from_there(bool tornFile)
    {
        _graph.Add("Inbox", 300);
        var req = await Request([ExportFormat.Eml]); using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExportEngine(_source, new(p => { if (p.Stage == "list" && p.Done >= 150) cts.Cancel(); })).RunAsync(req, cts.Token));
        var index = Directory.GetFiles(_dir, "index.jsonl", SearchOption.AllDirectories).Single();
        if (tornFile) File.AppendAllText(index, "{\"M\":{\"Id\":\"half");
        // mail deleted meanwhile must not make later mail slip through
        _graph.Messages.RemoveAll(m => m.Id is "Inbox-3" or "Inbox-4" or "Inbox-5"); _graph.Lists = 0;
        var before = File.ReadLines(index).Count(l => l.StartsWith("{\"M\":{") && l.EndsWith("}}"));
        var r = await new ExportEngine(_source).RunAsync(req, default);
        Assert.InRange(_graph.Lists, 1, 24);   // about half of the 34 pages a full list takes, plus the other folders
        Assert.InRange(before, 150, 299);
        var saved = Directory.GetFiles(Path.Combine(r.OutputFolder, "EML"), "*.eml", SearchOption.AllDirectories).Select(f => Convert.ToHexString(File.ReadAllBytes(f))).ToHashSet();
        Assert.All(_graph.Messages, m => Assert.Contains(Convert.ToHexString(m.Eml), saved));
        Assert.Equal(r.Saved, saved.Count);
    }

    [Fact]
    public async Task Downloads_start_before_the_list_is_finished()
    {
        _graph.Add("Inbox", 300); int listedAtFirstDownload = 0, listed = 0;
        var r = await new ExportEngine(_source, new(p => { if (p.Stage == "list") listed = p.Done; else if (p.Stage == "download" && listedAtFirstDownload == 0) listedAtFirstDownload = listed; })).RunAsync(await Request([ExportFormat.Csv]), default);
        Assert.Equal(300, r.Saved); Assert.InRange(listedAtFirstDownload, 1, 299); Assert.True(_graph.MaxActive <= 4); Assert.True(_graph.Gzipped > 0);
    }

    [Fact]
    public async Task A_cut_off_list_and_a_silent_connection_are_retried()
    {
        _graph.Add("Inbox", 40); _graph.CutList = 2; _graph.StallBody = 2;
        var source = new GraphMailSource(new HttpClient(_graph), _ => Task.FromResult("token"), (_, _) => Task.CompletedTask, TimeSpan.FromMilliseconds(200));
        var a = new Activity();
        var r = await new ExportEngine(source, a).RunAsync(await Request(), default);
        Assert.Equal((40, 0), (r.Saved, r.Failures.Count));
        Assert.Equal(4, a.LogAfter(0).Count(l => l.Kind == "warn"));
    }

    [Fact]
    public async Task A_job_from_the_previous_version_carries_on()
    {
        _graph.Add("Inbox", 20); _graph.Broken.Add("Inbox-3");
        var req = await Request([ExportFormat.Eml]); var r = await new ExportEngine(_source).RunAsync(req, default);
        var index = Path.Combine(r.OutputFolder, ".duplexmail", "index.jsonl");
        var old = File.ReadLines(index).Where(l => l.StartsWith("{\"M\"")).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.GetProperty("M").Deserialize<MessageInfo>());
        File.WriteAllText(Path.Combine(r.OutputFolder, ".duplexmail", "index.json"), System.Text.Json.JsonSerializer.Serialize(old)); File.Delete(index);
        _graph.Broken.Clear(); _graph.Downloads = 0;
        Assert.Equal(20, (await new ExportEngine(_source).RunAsync(req, default)).Saved); Assert.Equal(1, _graph.Downloads);
    }

    [Fact]
    public void Activity_reports_speed_time_left_and_silence()
    {
        var t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc); var a = new Activity(now: () => t);
        a.Begin(["list", "download", "pst"], [new("i", "Inbox", "Inbox", 1000, 0, false)]);
        a.Listed("Inbox", 250); for (int i = 0; i < 100; i++) a.Got("download", "Inbox", earlier: true);
        a.View();
        for (int s = 0; s < 20; s++) { t = t.AddSeconds(1); a.Got("download", "Inbox"); a.Got("download", "Inbox"); a.Received(5000); a.View(); }
        var v = a.View();
        Assert.Equal(("download", 140, 1000, 250), (v.Stage, v.Done, v.Total, v.Folders[0].Listed));
        Assert.Equal(2, v.PerSecond, 1); Assert.Equal(5000, v.BytesPerSecond, 1); Assert.Equal(430, v.SecondsLeft!.Value, 5.0);
        t = t.AddSeconds(45); Assert.Equal(45, a.View().QuietFor);
        a.Wait("microsoft", TimeSpan.FromSeconds(30)); Assert.Equal(30, a.View().WaitingFor);
        a.Listed("Inbox", 700); a.FolderListed("Inbox"); Assert.Equal((950, 0), (a.View().Total, a.View().WaitingFor));
        a.Finish("list"); a.Finish("download"); a.Finish("pst"); Assert.Equal(1, a.View().Overall, 3);
    }

    [Fact]
    public void Unfinished_jobs_are_kept_per_account_and_older_ones_still_open()
    {
        Directory.CreateDirectory(_dir); var file = Path.Combine(_dir, "unfinished.json"); var jobs = new JobStore(file);
        // exactly what version 0.3 wrote
        File.WriteAllText(file, "{\"account\":\"Alex@example.com\",\"choices\":{\"folders\":[\"a\",\"b\"],\"from\":null,\"to\":null,\"formats\":[\"pst\"],\"target\":\"C:\\\\Mail\"},\"copy\":null}");
        Assert.Equal(["a", "b"], jobs.For("alex@example.com")!.Choices.Folders);
        jobs.Save(new("sam@example.com", new(["c"], null, null, ["eml"], "D"), new("h", 993, "u", true)));
        Assert.Equal(("C:\\Mail", "u"), (jobs.For("alex@example.com")!.Choices.Target, jobs.For("SAM@example.com")!.Copy!.User));
        jobs.Remove("alex@example.com"); Assert.Null(jobs.For("alex@example.com")); Assert.Single(jobs.All());
        jobs.Remove("sam@example.com"); Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Subjects_are_in_the_live_feed_but_not_in_the_log_that_can_be_copied()
    {
        _graph.Add("Inbox", 5); _graph.Broken.Add("Inbox-3"); var a = new Activity();
        await new ExportEngine(_source, a).RunAsync(await Request(), default);
        Assert.Equal(["Inbox 0", "Inbox 1", "Inbox 2", "Inbox 4"], a.FeedAfter(0).Where(l => l.Kind == "get").Select(l => l.Text).Order());
        Assert.DoesNotContain(a.LogAfter(0), l => l.Text.Contains("Inbox 1")); Assert.Contains(a.LogAfter(0), l => l.Kind == "bad" && l.Text.Contains("Inbox 3"));
    }

    static byte[] AntivirusBlocks(string path, params string[] numbers) =>
        numbers.Any(path.Contains) ? throw new IOException("contains a virus", unchecked((int)0x800700E1)) : File.ReadAllBytes(path);

    [Theory]
    [InlineData(false, 3)] [InlineData(true, 1)]
    public async Task Messages_blocked_by_antivirus_can_be_skipped(bool skipAll, int questions)
    {
        _graph.Add("Inbox", 30); var asked = new List<string>(); var req = await Request();
        byte[] Read(string p) => AntivirusBlocks(p, "0000004", "0000009", "0000020");
        var r = await new ExportEngine(_source, new(), (m, _) => { asked.Add(m.Subject); return Task.FromResult(skipAll); }, Read).RunAsync(req, default);
        Assert.Equal(questions, asked.Count); Assert.Equal((27, 30), (r.Saved, r.Total));
        Assert.Equal(["Inbox 4", "Inbox 9", "Inbox 20"], r.Failures.Select(f => f.Subject)); Assert.All(r.Failures, f => Assert.StartsWith("Blocked by security software", f.Reason));
        Assert.Equal(27, Directory.GetFiles(Path.Combine(r.OutputFolder, "PST"), "*.pst").Sum(PstChecker.CountMessages));
        Assert.Equal(27, Directory.GetFiles(Path.Combine(r.OutputFolder, "EML"), "*.eml", SearchOption.AllDirectories).Length);
        Assert.Equal(28, File.ReadAllLines(Path.Combine(r.OutputFolder, "CSV", "Messages.csv")).Length);
        // carrying on doesn't ask or download again; trying again does
        asked.Clear(); _graph.Downloads = 0;
        Assert.Equal(27, (await new ExportEngine(_source, null, (m, _) => { asked.Add(m.Subject); return Task.FromResult(true); }, Read).RunAsync(req, default)).Saved);
        Assert.Empty(asked); Assert.Equal(0, _graph.Downloads);
        Assert.Equal(30, (await new ExportEngine(_source, null, null).RunAsync(req, default, retryBlocked: true)).Saved);
    }

    [Fact]
    public async Task Pausing_at_the_antivirus_question_keeps_everything_and_asks_again()
    {
        _graph.Add("Inbox", 30); var req = await Request([ExportFormat.Pst]); using var cts = new CancellationTokenSource();
        byte[] Read(string p) => AntivirusBlocks(p, "0000009");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ExportEngine(_source, null, async (_, ct) => { cts.Cancel(); await Task.Delay(-1, ct); return true; }, Read).RunAsync(req, cts.Token));
        _graph.Downloads = 0; int asked = 0;
        var r = await new ExportEngine(_source, null, (_, _) => { asked++; return Task.FromResult(false); }, Read).RunAsync(req, default);
        Assert.Equal((29, 1, 0), (r.Saved, asked, _graph.Downloads));
    }

    [Fact]
    public async Task A_copy_removed_by_antivirus_after_download_is_skipped_too()
    {
        _graph.Add("Inbox", 12);
        var r = await new ExportEngine(_source, null, null, p => { if (p.Contains("0000005")) File.Delete(p); return File.ReadAllBytes(p); }).RunAsync(await Request(), default);
        Assert.Equal((11, "Inbox 5"), (r.Saved, r.Failures.Single().Subject));
    }

    static MessageInfo Info(bool read = true) => new("1", "Inbox", "s", "a <a@example.com>", "b", DateTime.UtcNow, DateTime.UtcNow, read, false, "<x@y>", true);

    [Fact]
    public void Pst_message_keeps_what_the_library_loses()
    {
        var inner = new MimeMessage { Subject = "In: side/one" }; inner.From.Add(new MailboxAddress("I", "i@example.com")); inner.Body = new TextPart("plain") { Text = "inner" };
        var m = new MimeMessage { Subject = "Outer" }; m.From.Add(new MailboxAddress("A", "a@example.com")); m.Bcc.Add(new MailboxAddress("", "secret@example.com"));
        var b = new BodyBuilder { TextBody = "text", HtmlBody = "<img src=\"cid:pic\">é" };
        var pic = b.LinkedResources.Add("p.png", [1, 2, 3], new ContentType("image", "png")); pic.ContentId = "pic";
        b.Attachments.Add("notes.txt", "note"u8.ToArray()); b.Attachments.Add(new MessagePart { Message = inner });
        m.Body = b.ToMessageBody();
        var cal = new TextPart("calendar") { Text = "BEGIN:VCALENDAR" }; ((Multipart)m.Body).Add(cal);
        ((Multipart)m.Body).Add(new TextPart("plain") { Text = "second text" });
        var item = PstWriter.Convert(FakeGraph.Bytes(m), Info(read: false));
        Assert.Equal(["p.png", "notes.txt", "In- side-one.eml", "invite.ics", "part-7.txt"], item.Attachments.Select(a => a.FileName));
        Assert.Equal([true, false, false, false, false], item.Attachments.Select(a => a.IsInline));
        Assert.Equal(0, item.Flags & 1);
        Assert.Contains(item.Recipients, x => x.RecipientType == 3 && x.EmailAddress == "secret@example.com" && x.DisplayName == "secret@example.com");
        Assert.Equal(65001, BitConverter.ToInt32(item.Properties.Single(p => p.PropId == 0x3FDE).Data));
        Assert.Contains("Subject: Outer", Encoding.Unicode.GetString(item.Properties.Single(p => p.PropId == 0x007D).Data));
    }

    [Fact]
    public void Damaged_pst_is_noticed()
    {
        Directory.CreateDirectory(_dir); var f = Path.Combine(_dir, "bad.pst"); File.WriteAllBytes(f, new byte[4096]);
        Assert.Throws<InvalidDataException>(() => PstChecker.CountMessages(f));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")] [InlineData("a\r\nb", "\"a  b\"")] [InlineData("plain", "\"plain\"")]
    public void Csv_cells_cannot_run_as_formulas(string s, string want) => Assert.Equal(want, Csv.Cell(s));

    [Theory]
    [InlineData("a/b\\c:d", "a-b-c-d")] [InlineData("..", "x")] [InlineData("CON", "_CON")] [InlineData("nul.txt", "_nul.txt")] [InlineData("", "x")] [InlineData("../../evil", "..-..-evil")] [InlineData("ok. ", "ok")]
    public void Names_are_safe(string s, string want) => Assert.Equal(want, SafeNames.Clean(s, "x"));
}
