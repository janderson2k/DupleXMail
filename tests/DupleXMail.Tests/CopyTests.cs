using System.Text;
using DupleXMail.Core;

namespace DupleXMail.Tests;

public class CopyTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "dxmc-" + Guid.NewGuid().ToString("N"));
    readonly FakeGraph _graph = new();
    readonly FakeImap _imap = new();
    readonly List<TimeSpan> _waits = [];
    readonly GraphMailSource _source;
    public CopyTests() => _source = new(new HttpClient(_graph), _ => Task.FromResult("token"), (_, _) => Task.CompletedTask);
    public void Dispose() { _imap.Dispose(); if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    ImapSettings Settings(string pw = "abcdabcdabcdabcd") => new("127.0.0.1", _imap.Port, "a@example.com", pw);
    CopyEngine Engine(Activity? p = null) => new(_source, _dir, p, x => new ImapTarget(x, (_, _, _, _) => true), (t, _) => { _waits.Add(t); return Task.CompletedTask; });
    async Task<CopyRequest> Request(bool separate = false) => new("me", await _source.GetFoldersAsync(default), null, null, Settings(), separate);

    [Fact]
    public async Task Copies_into_matching_folders_with_dates_and_read_status()
    {
        _graph.Add("Inbox", 30); _graph.Add("Kid", 5); _graph.Add("Trash", 3);
        var r = await Engine().RunAsync(await Request(), default);
        Assert.Equal((38, 38, 0), (r.Saved, r.Total, r.AlreadyThere)); Assert.Empty(r.Failures);
        Assert.Equal((30, 5, 3), (_imap.Count("INBOX"), _imap.Count("Outlook/Inbox/A-B- test"), _imap.Count("[Gmail]/Trash")));
        var by = _imap.Boxes["INBOX"].ToDictionary(i => Encoding.UTF8.GetString(i.Eml).Split("\r\n").First(l => l.StartsWith("Subject:")));
        Assert.Contains("\\Seen", by["Subject: Inbox 0"].Flags); Assert.DoesNotContain("\\Seen", by["Subject: Inbox 1"].Flags);
        Assert.StartsWith("03-Jan-2026 12:00:00", by["Subject: Inbox 2"].Date.Trim());
        var sent = _graph.Messages.Where(m => m.Folder == "Inbox").Select(m => Convert.ToHexString(m.Eml)).Order();
        Assert.Equal(sent, _imap.Boxes["INBOX"].Select(i => Convert.ToHexString(i.Eml)).Order());
        Assert.Empty(Directory.GetDirectories(Path.Combine(_dir, "copy")));
    }

    [Fact]
    public async Task Can_keep_everything_under_one_folder()
    {
        _graph.Add("Inbox", 4);
        await Engine().RunAsync(await Request(separate: true), default);
        Assert.Equal((0, 4), (_imap.Count("INBOX"), _imap.Count("Outlook/Inbox")));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Dropped_lines_cause_no_duplicates_and_no_losses(bool idsMissing)
    {
        _graph.HideIds = idsMissing; _graph.Add("Inbox", 40); _imap.DropBeforeSave = 1; _imap.DropAfterSave = 2;
        var r = await Engine().RunAsync(await Request(), default);
        Assert.Equal(40, r.Saved); Assert.Equal(40, _imap.Count("INBOX"));
    }

    [Fact]
    public async Task Waits_out_the_daily_limit_then_carries_on()
    {
        _graph.Add("Inbox", 30); _imap.BusyAt = 12; var stages = new List<string>();
        var r = await Engine(new Activity(p => { lock (stages) stages.Add(p.Stage); })).RunAsync(await Request(), default);
        Assert.Equal(30, _imap.Count("INBOX")); Assert.Equal(30, r.Saved);
        Assert.Contains(CopyEngine.BusyWait, _waits); Assert.Contains("waiting", stages);
    }

    [Fact]
    public async Task Stopping_and_starting_again_sends_each_message_once()
    {
        _graph.Add("Inbox", 60); using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await Engine(new Activity(p => { if (p.Stage == "copy" && p.Done >= 20) cts.Cancel(); })).RunAsync(await Request(), cts.Token));
        Assert.InRange(_imap.Count("INBOX"), 15, 45);
        var r = await Engine().RunAsync(await Request(), default);
        Assert.Equal((60, 60), (r.Saved, _imap.Count("INBOX")));
    }

    [Fact]
    public async Task Mail_already_in_the_new_account_is_not_doubled()
    {
        _graph.Add("Inbox", 10); foreach (var m in _graph.Messages.Take(4)) _imap.Boxes["INBOX"].Add(new(m.Eml, "", ""));
        var r = await Engine().RunAsync(await Request(), default);
        Assert.Equal((10, 4, 10), (r.Saved, r.AlreadyThere, _imap.Count("INBOX")));
    }

    [Fact]
    public async Task Refused_oversized_and_vanished_messages_are_reported_then_retried()
    {
        _graph.Add("Inbox", 10); _graph.Messages[5] = _graph.Messages[5] with { Eml = [.. _graph.Messages[5].Eml, .. Encoding.ASCII.GetBytes(new string('x', 210_000))] };
        _imap.RefuseSubjects.Add("Inbox 3"); _imap.Vanish = 1;
        var r = await Engine().RunAsync(await Request(), default);
        Assert.Equal(7, r.Saved); Assert.Equal(3, r.Failures.Count);
        Assert.Contains(r.Failures, f => f.Subject == "Inbox 3" && f.Reason.Contains("something odd"));
        Assert.Contains(r.Failures, f => f.Subject == "Inbox 5" && f.Reason.StartsWith("Larger"));
        Assert.Contains(r.Failures, f => f.Reason.Contains("not found in the new account"));
        _imap.RefuseSubjects.Clear();
        var again = await Engine().RunAsync(await Request(), default);
        Assert.Equal((9, 9), (again.Saved, _imap.Count("INBOX")));
    }

    [Fact]
    public async Task Names_the_provider_refuses_go_under_Outlook()
    {
        _graph.Add("Trash", 2); _imap.Boxes.Remove("[Gmail]/Trash"); _imap.RefuseCreate.Add("Deleted Items");
        await Engine().RunAsync(await Request(), default);
        Assert.Equal(2, _imap.Count("Outlook/Deleted Items"));
    }

    [Fact]
    public async Task Wrong_password_and_bad_certificate_are_explained()
    {
        await using (var t = new ImapTarget(Settings("nope"), (_, _, _, _) => true))
            Assert.Contains("did not accept", (await Assert.ThrowsAsync<TargetException>(() => t.TestAsync(default))).Message);
        await using var strict = new ImapTarget(Settings());
        Assert.Contains("secure connection", (await Assert.ThrowsAsync<TargetException>(() => strict.TestAsync(default))).Message);
        Assert.Equal(1, _imap.Logins);   // the password was never sent over the untrusted connection
        await using var ok = new ImapTarget(Settings(), (_, _, _, _) => true);
        Assert.Equal(4000 * 1024, (await ok.TestAsync(default)).FreeBytes);
    }
}
