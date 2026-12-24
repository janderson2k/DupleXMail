using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DupleXMail.Core;

/// <summary>Reads mail through Microsoft Graph. Only ever sends GET requests.</summary>
public sealed class GraphMailSource(HttpClient http, Func<CancellationToken, Task<string>> getToken, Func<TimeSpan, CancellationToken, Task>? delay = null, TimeSpan? stall = null) : IMailSource
{
    const string Root = "https://graph.microsoft.com/v1.0";
    const int MaxTries = 6;
    readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    readonly TimeSpan _stall = stall ?? TimeSpan.FromSeconds(90);
    public Activity? Activity { get; set; }

    public async Task<string> GetAccountAsync(CancellationToken ct)
    {
        using var d = await GetJsonAsync($"{Root}/me?$select=mail,userPrincipalName", ct);
        return Str(d.RootElement, "mail") ?? Str(d.RootElement, "userPrincipalName") ?? "your account";
    }

    public async Task<IReadOnlyList<MailFolder>> GetFoldersAsync(CancellationToken ct)
    {
        var kinds = new Dictionary<string, FolderKind>();
        foreach (var (known, kind) in new[] { ("inbox", FolderKind.Inbox), ("sentitems", FolderKind.Sent), ("drafts", FolderKind.Drafts), ("archive", FolderKind.Archive), ("deleteditems", FolderKind.Deleted), ("junkemail", FolderKind.Junk) })
            try { using var d = await GetJsonAsync($"{Root}/me/mailFolders/{known}?$select=id", ct); kinds[Str(d.RootElement, "id")!] = kind; }
            catch (GraphException e) when (e.Status == HttpStatusCode.NotFound) { }
        var list = new List<MailFolder>();
        await Walk($"{Root}/me/mailFolders", "", false);
        return list;

        async Task Walk(string url, string parent, bool parentOff)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = url + "?$top=100&$select=id,displayName,totalItemCount,childFolderCount&$expand=singleValueExtendedProperties($filter=id%20eq%20'Long%200x0E08')";
            var level = new List<(MailFolder F, int Children)>();
            await foreach (var f in PagesAsync(next, ct))
            {
                var name = Str(f, "displayName") ?? "Folder";
                var id = Str(f, "id")!;
                var kind = kinds.GetValueOrDefault(id);
                var path = parent + SafeNames.Unique(SafeNames.Clean(name, "Folder"), used);
                level.Add((new MailFolder(id, name, path, f.GetProperty("totalItemCount").GetInt32(), Size(f), parentOff || kind is FolderKind.Deleted or FolderKind.Junk, kind), Int(f, "childFolderCount")));
            }
            foreach (var (f, children) in level)
            {
                list.Add(f);
                if (children > 0) await Walk($"{Root}/me/mailFolders/{Uri.EscapeDataString(f.Id)}/childFolders", f.Path + "/", f.OffByDefault);
            }
        }
    }

    public async IAsyncEnumerable<MailPage> ListAsync(MailFolder folder, DateTime? fromUtc, DateTime? toUtc, [EnumeratorCancellation] CancellationToken ct)
    {
        var filters = new List<string>();
        if (fromUtc is { } a) filters.Add($"receivedDateTime ge {a:yyyy-MM-ddTHH:mm:ssZ}");
        if (toUtc is { } b) filters.Add($"receivedDateTime lt {b:yyyy-MM-ddTHH:mm:ssZ}");
        var url = $"{Root}/me/mailFolders/{Uri.EscapeDataString(folder.Id)}/messages?$top=250&$orderby=receivedDateTime"
            + "&$select=id,subject,from,toRecipients,receivedDateTime,sentDateTime,isRead,isDraft,internetMessageId,hasAttachments"
            + (filters.Count > 0 ? "&$filter=" + Uri.EscapeDataString(string.Join(" and ", filters)) : "");
        for (string? next = url; next != null;)
        {
            using var d = await GetJsonAsync(next, ct);
            var page = new List<MessageInfo>(); DateTime? last = null;
            foreach (var m in d.RootElement.GetProperty("value").EnumerateArray())
            {
                last = Date(m, "receivedDateTime");
                var received = last ?? Date(m, "sentDateTime") ?? DateTime.UnixEpoch;
                var to = m.TryGetProperty("toRecipients", out var r) && r.ValueKind == JsonValueKind.Array ? string.Join("; ", r.EnumerateArray().Select(Address)) : "";
                page.Add(new(Str(m, "id")!, folder.Path, Str(m, "subject") ?? "", m.TryGetProperty("from", out var f) ? Address(f) : "", to,
                    received, Date(m, "sentDateTime") ?? received, Bool(m, "isRead"), Bool(m, "isDraft"), Str(m, "internetMessageId"), Bool(m, "hasAttachments")));
            }
            next = Str(d.RootElement, "@odata.nextLink");
            yield return new(page, last);
        }
    }

    public async Task DownloadAsync(string messageId, Stream destination, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            destination.SetLength(0);
            try
            {
                using var resp = await SendAsync($"{Root}/me/messages/{Uri.EscapeDataString(messageId)}/$value", ct);
                await using var s = new Watched(await resp.Content.ReadAsStreamAsync(ct), _stall, n => Activity?.Received(n));
                await s.CopyToAsync(destination, ct);
                if (resp.Content.Headers.ContentLength is { } n && n != destination.Length) throw new IOException("Incomplete download");
                if (destination.Length == 0) throw new MessageUnavailableException("Microsoft returned an empty message");
                return;
            }
            catch (GraphException e) when (e.Status == HttpStatusCode.NotFound) { throw new MessageUnavailableException("The message was moved or deleted during the export"); }
            catch (GraphException e) when (e.Status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)) { throw new MessageUnavailableException($"Microsoft returned an error ({(int)e.Status})"); }
            // the connection dropped part-way through the body
            catch (IOException) when (attempt < 4) { Activity?.Say("The connection dropped during a message. Fetching it again.", "warn"); await _delay(TimeSpan.FromSeconds(attempt * 2), ct); }
        }
    }

    async IAsyncEnumerable<JsonElement> PagesAsync(string url, [EnumeratorCancellation] CancellationToken ct)
    {
        for (string? next = url; next != null;)
        {
            using var d = await GetJsonAsync(next, ct);
            foreach (var e in d.RootElement.GetProperty("value").EnumerateArray()) yield return e.Clone();
            next = Str(d.RootElement, "@odata.nextLink");
        }
    }

    async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var r = await SendAsync(url, ct, compressed: true);
                await using var raw = new Watched(await r.Content.ReadAsStreamAsync(ct), _stall, n => Activity?.Received(n));
                await using Stream s = r.Content.Headers.ContentEncoding.Contains("gzip") ? new GZipStream(raw, CompressionMode.Decompress) : raw;
                return await JsonDocument.ParseAsync(s, cancellationToken: ct);
            }
            // a list that was cut off part-way
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException && attempt < 5)
            {
                Activity?.Say("The connection dropped while listing. Asking for that page again.", "warn");
                await _delay(TimeSpan.FromSeconds(attempt * 2), ct);
            }
        }
    }

    /// <summary>Counts what arrives, and gives up on a connection that has gone silent so it can be retried.</summary>
    sealed class Watched(Stream inner, TimeSpan stall, Action<int> got) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(stall);
            int n;
            try { n = await inner.ReadAsync(buffer, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("Microsoft stopped sending part-way through."); }
            if (n > 0) got(n);
            return n;
        }
        public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    async Task<HttpResponseMessage> SendAsync(string url, CancellationToken ct, bool compressed = false)
    {
        // The sign-in token must never leave Microsoft Graph, whatever a next-page link says.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "graph.microsoft.com") throw new InvalidOperationException("Unexpected address in a Microsoft response");
        int attempt = 1, throttled = 0;   // throttling is normal on a big mailbox, so it is counted apart from errors
        while (true)
        {
            TimeSpan wait = TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempt)));
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await getToken(ct));
                req.Headers.Add("Prefer", "IdType=\"ImmutableId\"");
                // Lists shrink a lot when compressed. Messages are left as they are, so their exact length can be checked.
                if (compressed) req.Headers.AcceptEncoding.ParseAdd("gzip");
                var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.IsSuccessStatusCode) return resp;
                var status = resp.StatusCode;
                if (resp.Headers.RetryAfter?.Delta is { } ra) wait = ra > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : ra;
                resp.Dispose();
                bool retry = status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout || (int)status >= 500;
                if (status == HttpStatusCode.TooManyRequests) { if (++throttled >= 30) throw new GraphException(status); }
                else if (!retry || attempt++ >= MaxTries) throw new GraphException(status);
                if (status == HttpStatusCode.TooManyRequests) { Activity?.Wait("microsoft", wait); Activity?.Say($"Microsoft asked us to slow down. Waiting {wait.TotalSeconds:0} seconds.", "warn"); }
                else Activity?.Say($"Microsoft had a problem ({(int)status}). Trying again in {wait.TotalSeconds:0} seconds.", "warn");
            }
            catch (HttpRequestException) when (attempt < MaxTries) { attempt++; Activity?.Say($"Can't reach Microsoft. Trying again in {wait.TotalSeconds:0} seconds.", "warn"); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && attempt < MaxTries) { attempt++; Activity?.Say("Microsoft took too long to answer. Trying again.", "warn"); }
            await _delay(wait, ct);
        }
    }

    static string? Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static int Int(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    static DateTime? Date(JsonElement e, string n) => DateTime.TryParse(Str(e, n), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) && d.Year > 1601 ? d : null;
    static long? Size(JsonElement f) => f.TryGetProperty("singleValueExtendedProperties", out var p) && p.ValueKind == JsonValueKind.Array
        && p.EnumerateArray().Select(x => Str(x, "value")).FirstOrDefault() is { } s && long.TryParse(s, out var n) ? n : null;
    static string Address(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("emailAddress", out var a)) return "";
        var (name, addr) = (Str(a, "name"), Str(a, "address"));
        return string.IsNullOrEmpty(name) || name == addr ? addr ?? "" : $"{name} <{addr}>";
    }
}

public class GraphException(HttpStatusCode status) : Exception(status switch
{
    HttpStatusCode.Unauthorized => "Your sign-in has expired. Sign in again to continue.",
    HttpStatusCode.Forbidden => "Microsoft did not allow access to this mailbox. A work or school account may need approval from its administrator.",
    _ => $"Microsoft returned an error ({(int)status})."
})
{ public HttpStatusCode Status => status; }
