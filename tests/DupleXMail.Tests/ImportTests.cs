using System.Text;
using DupleXMail.Core;
using MimeKit;
using PstBuilder.Ltp;
using PstBuilder.Messaging;

namespace DupleXMail.Tests;

public class ImportTests : IDisposable
{
    readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dxmi-" + Guid.NewGuid().ToString("N"))).FullName;
    readonly FakeImap _imap = new();
    public void Dispose() { _imap.Dispose(); Directory.Delete(_dir, true); }
    CopyEngine Engine(IImportSource s) => new(s, _dir, s.Activity = new(), x => new ImapTarget(x, (_, _, _, _) => true), (_, _) => Task.CompletedTask);
    async Task<CopyResult> Import(string pst, CancellationToken ct = default, Activity? watch = null)
    {
        using var s = ImportSource.Open(pst);
        var e = watch == null ? Engine(s) : new CopyEngine(s, _dir, watch, x => new ImapTarget(x, (_, _, _, _) => true), (_, _) => Task.CompletedTask);
        return await e.RunAsync(new(s.Key, await s.GetFoldersAsync(default), null, null, new("127.0.0.1", _imap.Port, "a@example.com", _imap.Password), false, "test.pst"), ct);
    }
    string Pst(Action<FolderItem> fill) { var f = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pst"); PstBuilder.Pst.Write(f, fill); return f; }
    static MessageItem Msg(string subject, Action<MessageItem>? more = null) { var t = new DateTime(2020, 5, 1, 9, 0, 0, DateTimeKind.Utc); var m = new MessageItem { Subject = subject, Body = "Hello " + subject, SenderName = "Sam", SenderEmail = "sam@example.com", DisplayTo = "Alex", Flags = 1, DeliveryTimeUtc = t, SubmitTimeUtc = t }; more?.Invoke(m); return m; }
    async Task<MimeMessage> One(MessageItem m)
    {
        using var s = PstMailSource.Open(Pst(top => top.AddFolder("Inbox").AddMessage(m)));
        await foreach (var page in s.ListAsync((await s.GetFoldersAsync(default)).Single(f => f.Count > 0), null, null, default)) { var ms = new MemoryStream(); await s.DownloadAsync(page.Messages[0].Id, ms, default); ms.Position = 0; return MimeMessage.Load(ms); }
        throw new InvalidOperationException("nothing listed");
    }

    [Fact]
    public async Task Exported_mail_comes_back_the_same_through_a_pst()
    {
        var graph = new FakeGraph(); graph.Add("Inbox", 30); graph.Add("Kid", 5); graph.Add("Trash", 3);
        var source = new GraphMailSource(new HttpClient(graph), _ => Task.FromResult("token"), (_, _) => Task.CompletedTask);
        var made = await new ExportEngine(source).RunAsync(new("me", await source.GetFoldersAsync(default), null, null, new HashSet<ExportFormat> { ExportFormat.Pst }, _dir), default);
        var file = Directory.GetFiles(Path.Combine(made.OutputFolder, "PST")).Single(); var before = File.ReadAllBytes(file);
        var r = await Import(file);
        Assert.Equal((38, 38), (r.Saved, r.Total)); Assert.Empty(r.Failures); Assert.Empty(r.Notes);
        Assert.Equal((30, 5, 3), (_imap.Count("INBOX"), _imap.Count("Outlook/Inbox/A-B- test"), _imap.Count("[Gmail]/Trash")));
        foreach (var sent in graph.Messages.Where(m => m.Folder == "Inbox"))
        {
            var a = MimeMessage.Load(new MemoryStream(sent.Eml)); var item = _imap.Boxes["INBOX"].Single(i => MimeMessage.Load(new MemoryStream(i.Eml)).MessageId == a.MessageId); var b = MimeMessage.Load(new MemoryStream(item.Eml));
            Assert.Equal((a.Subject, a.From.ToString(), a.To.ToString(), a.Date, a.TextBody?.Trim(), a.HtmlBody?.Trim()), (b.Subject, b.From.ToString(), b.To.ToString(), b.Date, b.TextBody?.Trim(), b.HtmlBody?.Trim()));
            Assert.Equal(a.Attachments.Count(), b.Attachments.Count());
        }
        Assert.Contains(_imap.Boxes["INBOX"], i => i.Flags.Contains("Seen")); Assert.Contains(_imap.Boxes["INBOX"], i => !i.Flags.Contains("Seen"));
        Assert.Equal(before, File.ReadAllBytes(file));   // only ever read
    }

    [Fact]
    public async Task Mail_without_internet_headers_is_rebuilt()
    {
        var m = await One(Msg("Réunion", x =>
        {
            x.BodyHtml = "<p>Hi <img src=\"cid:pic1\"></p>"; x.SenderEmail = "/O=ORG/OU=X/CN=RECIPIENTS/CN=SAMS";
            x.Properties.RemoveAll(p => p.PropId is 0x0C1E or 0x5D01 or 0x0064 or 0x0065 or 0x0C1F or 0x5D02);
            foreach (ushort type in new ushort[] { 0x0C1E, 0x0064 }) x.Properties.Add(Property.Unicode(type, "EX"));
            x.Recipients.Add(new RecipientItem { DisplayName = "Alex", EmailAddress = "alex@example.com", AddressType = "SMTP", RecipientType = 1 });
            x.Recipients.Add(new RecipientItem { DisplayName = "Kim", EmailAddress = "kim@example.com", AddressType = "SMTP", RecipientType = 2 });
            x.Attachments.Add(new AttachmentItem { FileName = "pic.png", Content = [1, 2, 3], MimeType = "image/png", ContentId = "pic1", IsInline = true });
            x.Attachments.Add(new AttachmentItem { FileName = "plan é.pdf", Content = [4, 5], MimeType = "application/pdf" });
        }));
        Assert.Equal("Réunion", m.Subject); Assert.Equal(new DateTimeOffset(2020, 5, 1, 9, 0, 0, TimeSpan.Zero), m.Date);
        Assert.Equal("alex@example.com", m.To.Mailboxes.Single().Address); Assert.Equal("kim@example.com", m.Cc.Mailboxes.Single().Address);
        Assert.Equal("Sam", m.From.Mailboxes.Single().Name); Assert.Contains("@", m.From.Mailboxes.Single().Address);
        Assert.Contains("cid:pic1", m.HtmlBody); Assert.Contains("Hello", m.TextBody);
        Assert.Equal("plan é.pdf", ((MimePart)m.Attachments.Single()).FileName);
        Assert.Contains(m.BodyParts.OfType<MimePart>(), p => p.ContentId == "pic1");
    }

    [Fact]
    public async Task Html_wrapped_in_rtf_is_unwrapped()
    {
        const string rtf = @"{\rtf1\ansi\ansicpg1252\fromhtml1 \deff0{\fonttbl{\f0\fswiss Arial;}{\f1\fcharset204 Arial;}}{\colortbl;\red0\green0\blue0;}{\*\htmltag64 <p>}\htmlrtf {\b \htmlrtf0 Caf\'e9 \u8364? \f1\'cf\f0{\*\htmltag84 &nbsp;}\htmlrtf\'a0\htmlrtf0 a\{b\}\htmlrtf }\htmlrtf0{\*\htmltag72 </p>}}";
        Assert.Equal("<p>Café € П&nbsp;a{b}</p>", RtfBody.Unwrap(rtf).Html);
        Assert.Equal((null, null), RtfBody.Unwrap(@"{\rtf1\ansi Real rich text}"));
        var raw = Encoding.Latin1.GetBytes(rtf); var packed = new byte[16 + raw.Length];   // stored uncompressed, which the format allows
        BitConverter.TryWriteBytes(packed.AsSpan(0), raw.Length + 12); BitConverter.TryWriteBytes(packed.AsSpan(4), raw.Length); "MELA"u8.CopyTo(packed.AsSpan(8)); raw.CopyTo(packed, 16);
        var m = await One(Msg("old", x => x.Properties.Add(Property.Binary(0x1009, packed))));
        Assert.Equal("<p>Café € П&nbsp;a{b}</p>", m.HtmlBody);
    }

    [Fact]
    public async Task Contacts_and_calendar_entries_are_left_out()
    {
        var r = await Import(Pst(top => { var f = top.AddFolder("Inbox"); f.AddMessage(Msg("mail")); f.AddMessage(Msg("lunch", x => x.MessageClass = "IPM.Appointment")); f.AddMessage(Msg("kim", x => x.MessageClass = "IPM.Contact")); }));
        Assert.Equal((1, 1), (r.Saved, r.Total)); Assert.Equal(1, _imap.Count("INBOX"));
    }

    [Fact]
    public async Task Stopping_and_running_again_never_doubles_mail_even_without_ids()
    {
        var file = Pst(top => { var f = top.AddFolder("Inbox"); for (int i = 0; i < 60; i++) f.AddMessage(Msg("note " + i)); });
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Import(file, cts.Token, new Activity(p => { if (p.Stage == "copy" && p.Done >= 20) cts.Cancel(); })));
        Assert.InRange(_imap.Count("INBOX"), 15, 45);
        Assert.Equal(60, (await Import(file)).Saved); Assert.Equal(60, _imap.Count("INBOX"));
        var again = await Import(file); Assert.Equal((60, 60), (again.Saved, again.AlreadyThere)); Assert.Equal(60, _imap.Count("INBOX"));
    }

    [Fact]
    public void Files_that_cannot_be_read_are_explained()
    {
        string Why(string f) => Assert.Throws<InvalidDataException>(() => PstMailSource.Open(f)).Message;
        var junk = Path.Combine(_dir, "junk.pst"); File.WriteAllText(junk, new string('x', 5000));
        Assert.Contains("isn't a PST", Why(junk)); Assert.Contains("isn't there", Why(Path.Combine(_dir, "none.pst")));
        var good = Pst(top => top.AddFolder("Inbox").AddMessage(Msg("a")));
        using (File.Open(good, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Contains("open in another program", Why(good));
        var cut = Path.Combine(_dir, "cut.pst"); File.WriteAllBytes(cut, File.ReadAllBytes(good)[..3000]);
        Assert.Contains("damaged", Why(cut));
    }

    string Write(string name, string text) { var f = Path.Combine(_dir, "in", name); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text, new UTF8Encoding(false)); return f; }
    static string Eml(string subject, bool id = true) => $"From: Sam <sam@example.com>\r\nTo: alex@example.com\r\nSubject: {subject}\r\nDate: Fri, 01 May 2020 09:00:00 +0000\r\n{(id ? $"Message-Id: <{subject.Replace(' ', '-')}@example.com>\r\n" : "")}\r\nBody of {subject}\r\n";
    string Text(string box, int i) => Encoding.UTF8.GetString(_imap.Boxes[box][i].Eml);

    [Theory]
    [InlineData(ExportFormat.Mbox)] [InlineData(ExportFormat.Eml)]
    public async Task Exported_folders_come_back_the_same(ExportFormat format)
    {
        var graph = new FakeGraph(); graph.Add("Inbox", 30); graph.Add("Kid", 5); graph.Add("Trash", 3);
        var source = new GraphMailSource(new HttpClient(graph), _ => Task.FromResult("token"), (_, _) => Task.CompletedTask);
        var made = await new ExportEngine(source).RunAsync(new("me", await source.GetFoldersAsync(default), null, null, new HashSet<ExportFormat> { format, ExportFormat.Csv }, _dir), default);
        var r = await Import(made.OutputFolder);   // the export's own top folder
        Assert.Equal((38, 38), (r.Saved, r.Total)); Assert.Empty(r.Failures);
        Assert.Equal((30, 5, 3), (_imap.Count("INBOX"), _imap.Count("Outlook/Inbox/A-B- test"), _imap.Count("[Gmail]/Trash")));
        // byte for byte, including lines that start with "From "
        Assert.Equal(graph.Messages.Where(m => m.Folder == "Inbox").Select(m => Encoding.UTF8.GetString(m.Eml).TrimEnd()).Order(), _imap.Boxes["INBOX"].Select(i => Encoding.UTF8.GetString(i.Eml).TrimEnd()).Order());
        if (format == ExportFormat.Mbox) { Assert.Contains(_imap.Boxes["INBOX"], i => !i.Flags.Contains("Seen")); Assert.Contains(_imap.Boxes["INBOX"], i => i.Date.Contains("03-Jan-2026 12:00:00")); }
    }

    [Fact]
    public async Task An_export_with_both_formats_is_only_taken_once()
    {
        var graph = new FakeGraph(); graph.Add("Inbox", 6); var source = new GraphMailSource(new HttpClient(graph), _ => Task.FromResult("token"), (_, _) => Task.CompletedTask);
        var made = await new ExportEngine(source).RunAsync(new("me", await source.GetFoldersAsync(default), null, null, new HashSet<ExportFormat> { ExportFormat.Mbox, ExportFormat.Eml, ExportFormat.Pst }, _dir), default);
        Assert.Equal(6, (await Import(made.OutputFolder)).Total);
    }

    [Fact]
    public async Task Split_pst_parts_are_imported_as_one_mailbox()
    {
        var made = Path.Combine(_dir, "DupleXMail export x"); Directory.CreateDirectory(Path.Combine(made, "PST")); File.WriteAllText(Path.Combine(made, "Report.txt"), "x");
        void Part(string name, int from, int n, string extra) => File.Copy(Pst(top => { var f = top.AddFolder("Inbox"); for (int i = from; i < from + n; i++) f.AddMessage(Msg("m" + i)); top.AddFolder(extra).AddMessage(Msg(extra)); }), Path.Combine(made, "PST", name));
        Part("Mail.pst", 0, 40, "Alpha"); Part("Mail-2.pst", 40, 25, "Beta");
        using (var s = ImportSource.Open(made)) { Assert.Equal(["Alpha 1", "Beta 1", "Inbox 65"], (await s.GetFoldersAsync(default)).Where(f => f.Count > 0).Select(f => $"{f.Path} {f.Count}").Order()); Assert.Equal("DupleXMail export x", s.Label); }
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Import(made, cts.Token, new Activity(p => { if (p.Stage == "copy" && p.Done >= 45) cts.Cancel(); })));
        var r = await Import(made); Assert.Equal((67, 67), (r.Saved, r.Total)); Assert.Equal(65, _imap.Count("INBOX"));
        Assert.Equal(65, _imap.Boxes["INBOX"].Select(i => MimeMessage.Load(new MemoryStream(i.Eml)).Subject).Distinct().Count());
        // the PST folder on its own, a PST with a loose email, and an export with nothing to import
        using (var s = ImportSource.Open(Path.Combine(made, "PST"))) Assert.Equal(67, (await s.GetFoldersAsync(default)).Sum(f => f.Count));
        using (var s = ImportSource.Open(Path.Combine(made, "PST", "Mail.pst") + "|" + Write("z.eml", Eml("z")))) Assert.Equal(42, (await s.GetFoldersAsync(default)).Sum(f => f.Count));
        Assert.True(ImportSource.CanImport(made)); Assert.False(ImportSource.CanImport(_dir)); Assert.False(ImportSource.CanImport(null));
    }

    [Fact]
    public async Task Mbox_from_other_programs_is_understood()
    {
        var file = Write("Inbox.mbox",
            "From 123@xxx Fri May 01 09:30:00 +0000 2020\nX-Gmail-Labels: Inbox,Unread\n" + Eml("gmail").Replace("\r\n", "\n") + "\n" +
            "From - Fri May  1 10:00:00 2020\r\nX-Mozilla-Status: 0001\r\nX-Mozilla-Status2: 00000000\r\n" + Eml("bird") + "\r\nFrom here on it is only text\r\n>From quoted\r\n>>From twice\r\n\r\n" +
            "From - Fri May  1 11:00:00 2020\r\nX-Mozilla-Status: 0009\r\n" + Eml("deleted") + "\r\n" +
            "From sam@example.com Fri May  1 12:00:00 2020\n" + Eml("last", id: false).TrimEnd());
        var r = await Import(file);
        Assert.Equal((3, 3), (r.Saved, r.Total)); Assert.Equal(3, _imap.Count("INBOX"));
        int at = Enumerable.Range(0, 3).Single(i => Text("INBOX", i).Contains("Subject: bird")); var bird = Text("INBOX", at);
        Assert.Contains("\r\nFrom here on it is only text\r\nFrom quoted\r\n>From twice", bird); Assert.DoesNotContain("X-Mozilla", bird); Assert.Contains("Seen", _imap.Boxes["INBOX"][at].Flags);
        var gmail = _imap.Boxes["INBOX"].Single(i => Encoding.UTF8.GetString(i.Eml).Contains("Subject: gmail")); Assert.DoesNotContain("Seen", gmail.Flags); Assert.Contains("01-May-2020 09:30:00", gmail.Date);
        Assert.Equal(3, (await Import(file)).AlreadyThere); Assert.Equal(3, _imap.Count("INBOX"));   // even the one without an ID
    }

    [Fact]
    public async Task Thunderbird_and_Apple_folders_keep_their_shape()
    {
        string Box(string t) => "From - Fri May  1 10:00:00 2020\n" + Eml(t).Replace("\r\n", "\n") + "\n";
        Write("Inbox", Box("a")); Write("Inbox.msf", "index"); Write("Inbox.sbd/Work", Box("b")); Write("Trips.mbox/mbox", Box("c")); Write("Loose/one.eml", Eml("d")); Write("notes.txt", "From me"); Write(".hidden/x.eml", Eml("e"));
        using var s = ImportSource.Open(Path.Combine(_dir, "in"));
        Assert.Equal(["Inbox 1", "Inbox/Work 1", "Loose 1", "Trips 1"], (await s.GetFoldersAsync(default)).Select(f => $"{f.Path} {f.Count}"));
    }

    [Fact]
    public async Task Loose_eml_files_and_wrong_files_are_handled()
    {
        var a = Write("a.eml", Eml("a")); var b = Write("b.eml", Eml("b", id: false)); var empty = Write("c.eml", "");
        var r = await Import(string.Join('|', a, b, empty));
        Assert.Equal((2, 3), (r.Saved, r.Total)); Assert.Contains("no email", r.Failures.Single().Reason); Assert.Equal(2, _imap.Count("Imported mail"));
        string Why(params string[] f) => Assert.Throws<InvalidDataException>(() => ImportSource.Open(string.Join('|', f))).Message;
        Assert.Contains("only a list", Why(Write("m.csv", "x"))); Assert.Contains("can be imported", Why(Write("n.doc", "x"))); Assert.Contains("look like an MBOX", Why(Write("o.mbox", "hello")));
        Directory.CreateDirectory(Path.Combine(_dir, "none")); Assert.Contains("no PST, MBOX or EML", Why(Path.Combine(_dir, "none")));
    }

    [Fact]
    public async Task Messages_are_found_across_read_blocks_and_very_long_lines()
    {
        var sb = new StringBuilder(); var rnd = new Random(1);
        for (int i = 0; i < 400; i++) sb.Append("From - Fri May  1 10:00:00 2020\n").Append(Eml("m" + i).Replace("\r\n", "\n")).Append(new string('x', i == 200 ? 2_500_000 : rnd.Next(1, 9000))).Append("\n\n");
        using var s = ImportSource.Open(Write("Big.mbox", sb.ToString())); var f = (await s.GetFoldersAsync(default)).Single(); Assert.Equal(400, f.Count);
        var all = new List<MessageInfo>(); await foreach (var p in s.ListAsync(f, null, null, default)) all.AddRange(p.Messages);
        Assert.Equal(Enumerable.Range(0, 400).Select(i => "m" + i), all.Select(m => m.Subject));
        var ms = new MemoryStream(); await s.DownloadAsync(all[200].Id, ms, default); Assert.InRange(ms.Length, 2_500_000, 2_501_000);
    }

    [Fact]
    public void Job_list_keeps_the_newest_and_finds_old_exports()
    {
        var log = new JobLog(Path.Combine(_dir, "jobs.json")); Assert.False(log.Started);
        for (int i = 0; i < 105; i++) log.Save(new("j" + i, "export", "a@example.com", "PST", new DateTime(2026, 1, 1).AddHours(i)));
        Assert.Equal((100, "j104"), (log.All().Count, log.All()[0].Id));
        log.Save(log.Get("j50")! with { Finished = new DateTime(2026, 12, 1), Saved = 7 }); Assert.Equal(("j50", 7), (log.All()[0].Id, log.All()[0].Saved));
        log.Remove(j => j.Id == "j50"); Assert.Null(log.Get("j50"));
        var old = Directory.CreateDirectory(Path.Combine(_dir, "DupleXMail export 2026-12-24 1129")).FullName; Directory.CreateDirectory(Path.Combine(_dir, "DupleXMail export 2026-12-24 1106"));
        File.WriteAllText(Path.Combine(old, "Report.txt"), "DupleXMail export report\r\nAccount: a@example.com\r\nFinished: 2026-12-24 12:20\r\nFolders: Inbox\r\nFile types: PST\r\nMessages saved: 24,446 of 24,457\r\n", new UTF8Encoding(true));
        var found = Assert.Single(JobLog.FindOld(_dir)); Assert.Equal(("a@example.com", "PST", 24446, 11), (found.From, found.To, found.Saved, found.Failed));
        Assert.Equal(12, found.Finished!.Value.ToLocalTime().Hour);
    }
}
