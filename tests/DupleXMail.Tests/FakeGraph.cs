using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MimeKit;

namespace DupleXMail.Tests;

/// <summary>Stands in for Microsoft Graph, including its bad days.</summary>
public class FakeGraph : HttpMessageHandler
{
    public record Msg(string Id, string Folder, byte[] Eml, DateTime Received, bool Read, string Subject);
    public List<Msg> Messages = [];
    public HashSet<string> Broken = [], Gone = [];
    public int Throttle, Flaky, CutShort, Active, MaxActive, Downloads;
    public List<string> Requests = [];
    public string? EvilNextLink;
    public bool HideIds;
    public int CutList, StallBody, Gzipped, Lists;

    public void Add(string folder, int n)
    {
        for (int i = 0; i < n; i++)
        {
            var when = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc).AddDays(i);
            var m = new MimeMessage { Subject = $"{folder} {i}", MessageId = $"{folder}{i}@t.example", Date = when };
            m.From.Add(new MailboxAddress("Zoë", "zoe@example.com")); m.To.Add(new MailboxAddress("A", "a@example.com"));
            m.Body = new TextPart("plain") { Text = $"body {i}\r\nFrom the start\r\n>From quoted\r\n" };
            Messages.Add(new($"{folder}-{i}", folder, Bytes(m), when, i % 2 == 0, m.Subject));
        }
    }
    public static byte[] Bytes(MimeMessage m) { using var s = new MemoryStream(); m.WriteTo(s); return s.ToArray(); }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        Interlocked.Increment(ref Active); lock (Requests) { MaxActive = Math.Max(MaxActive, Active); Requests.Add(req.Method + " " + req.RequestUri); }
        try
        {
            await Task.Delay(1, ct);
            Assert.Equal("Bearer token", req.Headers.Authorization!.ToString());
            if (Interlocked.Decrement(ref Throttle) >= 0) { var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = new(TimeSpan.FromSeconds(7)); return r; }
            if (Interlocked.Decrement(ref Flaky) >= 0) return new(HttpStatusCode.ServiceUnavailable);
            var url = Uri.UnescapeDataString(req.RequestUri!.ToString());
            if (url.Contains("/me?")) return Json(new { mail = "alex@example.com" });
            if (url.Contains("/mailFolders/deleteditems")) return Json(new { id = "Trash" });
            if (url.Contains("/mailFolders/inbox")) return Json(new { id = "Inbox" });
            if (Regex.IsMatch(url, "/mailFolders/(junkemail|sentitems|drafts|archive)")) return new(HttpStatusCode.NotFound);
            if (Regex.Match(url, @"/messages/([^/]+)/\$value") is { Success: true } mm)
            {
                var id = mm.Groups[1].Value;
                Interlocked.Increment(ref Downloads);
                if (Interlocked.Decrement(ref StallBody) >= 0) return new(HttpStatusCode.OK) { Content = new StreamContent(new Silent()) };
                if (Broken.Contains(id)) return new(HttpStatusCode.InternalServerError);
                if (Gone.Contains(id)) return new(HttpStatusCode.NotFound);
                var eml = Messages.First(m => m.Id == id).Eml;
                if (Interlocked.Decrement(ref CutShort) >= 0) { var c = new StreamContent(new MemoryStream(eml[..^20])); c.Headers.ContentLength = eml.Length; return new(HttpStatusCode.OK) { Content = c }; }
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(eml) };
            }
            if (Regex.Match(url, @"/mailFolders/([^/]+)/messages") is { Success: true } lm)
            {
                Interlocked.Increment(ref Lists);
                if (EvilNextLink != null) return Json(new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.nextLink"] = EvilNextLink });
                int skip = Regex.Match(url, @"\$skip=(\d+)") is { Success: true } s ? int.Parse(s.Groups[1].Value) : 0;
                var all = Messages.Where(m => m.Folder == lm.Groups[1].Value);
                if (Regex.Match(url, @"receivedDateTime ge (\S+Z)") is { Success: true } g) all = all.Where(m => m.Received >= DateTime.Parse(g.Groups[1].Value).ToUniversalTime());
                if (Regex.Match(url, @"receivedDateTime lt (\S+Z)") is { Success: true } l) all = all.Where(m => m.Received < DateTime.Parse(l.Groups[1].Value).ToUniversalTime());
                var page = all.Skip(skip).Take(10).Select(m => new { id = m.Id, subject = m.Subject, receivedDateTime = m.Received, sentDateTime = m.Received, isRead = m.Read, isDraft = false, hasAttachments = false, internetMessageId = HideIds ? null : "<" + m.Subject.Replace(" ", "") + "@t.example>",
                    from = new { emailAddress = new { name = "Zoë", address = "zoe@example.com" } }, toRecipients = new[] { new { emailAddress = new { name = "A", address = "a@example.com" } } } });
                var o = new Dictionary<string, object> { ["value"] = page };
                // overlaps by one on purpose: a real mailbox can repeat items across pages
                if (all.Count() > skip + 10) o["@odata.nextLink"] = Regex.Replace(req.RequestUri.ToString(), @"&\$skip=\d+", "") + $"&$skip={skip + 9}";
                var body = JsonSerializer.SerializeToUtf8Bytes(o);
                if (Interlocked.Decrement(ref CutList) >= 0) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(body[..(body.Length / 2)]) };
                if (!req.Headers.AcceptEncoding.Any(e => e.Value == "gzip")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
                Interlocked.Increment(ref Gzipped);
                using var ms = new MemoryStream(); using (var z = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest)) z.Write(body);
                var packed = new ByteArrayContent(ms.ToArray()); packed.Headers.ContentEncoding.Add("gzip");
                return new(HttpStatusCode.OK) { Content = packed };
            }
            object F(string id, string name, int kids = 0) => new { id, displayName = name, totalItemCount = Messages.Count(m => m.Folder == id), childFolderCount = kids, singleValueExtendedProperties = new[] { new { id = "Long 0xe08", value = "5000" } } };
            if (url.Contains("/childFolders")) return Json(new { value = new[] { F("Kid", "A/B: test"), F("Kid2", "A-B- test") } });
            return Json(new { value = new[] { F("Inbox", "Inbox", 2), F("Trash", "Deleted Items") } });
        }
        finally { Interlocked.Decrement(ref Active); }
    }
    /// <summary>A connection that stays open and never sends anything.</summary>
    class Silent : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
    }
    static HttpResponseMessage Json(object o) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
}
