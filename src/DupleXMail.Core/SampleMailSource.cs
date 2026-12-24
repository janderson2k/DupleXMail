using System.Runtime.CompilerServices;
using MimeKit;

namespace DupleXMail.Core;

/// <summary>A made-up mailbox, so the app can be tried without signing in.</summary>
public sealed class SampleMailSource(int delayMs = 4) : IMailSource
{
    public int DelayMs { get; set; } = delayMs;
    static readonly MailFolder[] Folders =
    [
        new("inbox", "Inbox", "Inbox", 240, 9_000_000, false, FolderKind.Inbox), new("sent", "Sent Items", "Sent Items", 120, 3_000_000, false, FolderKind.Sent),
        new("archive", "Archive", "Archive", 400, 15_000_000, false, FolderKind.Archive), new("cafe", "Café 2026", "Archive/Café 2026", 30, 1_000_000, false),
        new("deleted", "Deleted Items", "Deleted Items", 20, 500_000, true, FolderKind.Deleted), new("junk", "Junk Email", "Junk Email", 8, 100_000, true, FolderKind.Junk),
    ];
    public Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<MailFolder>>(Folders);

    public Activity? Activity { get; set; }

    public async IAsyncEnumerable<MailPage> ListAsync(MailFolder f, DateTime? from, DateTime? to, [EnumeratorCancellation] CancellationToken ct)
    {
        var all = Enumerable.Range(0, f.Count).Reverse().Select(i => (I: i, When: new DateTime(2026, 12, 20, 15, 0, 0, DateTimeKind.Utc).AddHours(-i * 31))).Where(x => !(x.When < from || x.When >= to));
        foreach (var page in all.Chunk(50))
        {
            await Task.Delay(DelayMs * 20, ct);
            yield return new([.. page.Select(x => new MessageInfo($"{f.Id}-{x.I}", f.Path, x.I % 9 == 0 ? $"Grüße from the café, part {x.I}" : $"Sample message {x.I}", "Sam Sender <sam@example.com>", "alex@example.com",
                x.When, x.When.AddMinutes(-1), x.I % 4 != 0, false, $"<{f.Id}-{x.I}@sample.example.com>", x.I % 5 == 0))], page[^1].When);
        }
    }

    public async Task DownloadAsync(string id, Stream dest, CancellationToken ct)
    {
        await Task.Delay(DelayMs, ct);
        if (id == "archive-13") throw new MessageUnavailableException("Microsoft returned an error (500)");
        int i = int.Parse(id[(id.LastIndexOf('-') + 1)..]);
        var m = new MimeMessage { Subject = i % 9 == 0 ? $"Grüße from the café, part {i}" : $"Sample message {i}", MessageId = id + "@sample.example.com", Date = new DateTimeOffset(2026, 12, 20, 14, 59, 0, TimeSpan.Zero).AddHours(-i * 31) };
        m.From.Add(new MailboxAddress("Sam Sender", "sam@example.com")); m.To.Add(new MailboxAddress("Alex", "alex@example.com"));
        var b = new BodyBuilder { TextBody = $"Sample {id}. Café 日本語.", HtmlBody = $"<p>Sample <b>{id}</b>. Café 日本語.</p>" };
        if (i % 5 == 0) b.Attachments.Add("notes.txt", System.Text.Encoding.UTF8.GetBytes("Sample attachment"));
        m.Body = b.ToMessageBody();
        await m.WriteToAsync(dest, ct);
        Activity?.Received(dest.Length);
    }
}
