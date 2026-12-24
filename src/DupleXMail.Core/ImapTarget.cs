using System.Net.Security;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace DupleXMail.Core;

public record ImapSettings(string Host, int Port, string User, string Password)
{
    public bool IsGmail => Host.Equals("imap.gmail.com", StringComparison.OrdinalIgnoreCase);
    public bool IsYahoo => Host.Equals("imap.mail.yahoo.com", StringComparison.OrdinalIgnoreCase);
    public bool IsICloud => Host.Equals("imap.mail.me.com", StringComparison.OrdinalIgnoreCase);
    /// <summary>Google and Yahoo show app passwords with spaces that aren't part of them.</summary>
    public string SignInPassword => IsGmail || IsYahoo ? Password.Replace(" ", "") : Password;
    /// <summary>Apple usually wants only the part before the @, but not always.</summary>
    public string[] SignInNames => IsICloud && User.Contains('@') ? [User[..User.IndexOf('@')], User] : [User];
}

public record TargetInfo(long? FreeBytes);

/// <summary>A problem the person has to fix, already worded for them.</summary>
public class TargetException(string message) : Exception(message);
/// <summary>The provider has asked us to slow down; waiting will fix it.</summary>
public class TargetBusyException(string message) : Exception(message);
/// <summary>The provider refused this one message.</summary>
public class MessageRefusedException(string message) : Exception(message);

/// <summary>The account mail is copied to. The connection is always encrypted and the certificate always checked.</summary>
public sealed class ImapTarget(ImapSettings settings, RemoteCertificateValidationCallback? testCertificate = null) : IAsyncDisposable
{
    ImapClient? _client;
    readonly Dictionary<string, IMailFolder> _folders = [];

    public uint? MaxMessageBytes => _client?.AppendLimit;

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (_client is { IsConnected: true, IsAuthenticated: true }) return;
        _client?.Dispose(); _folders.Clear();
        _client = new ImapClient { Timeout = 180_000 };
        if (testCertificate != null) { _client.ServerCertificateValidationCallback = testCertificate; _client.CheckCertificateRevocation = false; }
        try
        {
            // StartTls (not "when available") so a password can never go out unencrypted.
            await _client.ConnectAsync(settings.Host, settings.Port, settings.Port == 143 ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect, ct);
            for (int i = 0; ; i++)
                try { await _client.AuthenticateAsync(settings.SignInNames[i], settings.SignInPassword, ct); break; }
                catch (AuthenticationException) when (i + 1 < settings.SignInNames.Length && _client.IsConnected) { }
        }
        catch (AuthenticationException)
        {
            throw new TargetException(settings.IsGmail ? "Gmail did not accept that address and app password. Use a 16-character app password, not your normal password."
                : settings.IsYahoo ? "Yahoo did not accept that address and app password. Use an app password, not your normal password."
                : settings.IsICloud ? "iCloud did not accept that address and app-specific password. Use an app-specific password, not your Apple Account password."
                : settings.Host.Contains("outlook", StringComparison.OrdinalIgnoreCase) || settings.Host.Contains("office365", StringComparison.OrdinalIgnoreCase)
                    ? "Microsoft accounts don't accept a password here, so mail can't be copied to them yet." : "That server did not accept the address and password. Some providers need an app password.");
        }
        catch (SslHandshakeException) { throw new TargetException("Could not make a secure connection to that server. Check the server name and port."); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or NotSupportedException or ArgumentException) { throw new TargetException("Could not reach that server. Check the server name and port."); }
    }

    public async Task<TargetInfo> TestAsync(CancellationToken ct)
    {
        await ConnectAsync(ct);
        if (!_client!.Capabilities.HasFlag(ImapCapabilities.Quota)) return new(null);
        try
        {
            var q = await _client.Inbox!.GetQuotaAsync(ct);
            return new(q is { StorageLimit: { } max, CurrentStorageSize: { } used } ? Math.Max(0, (long)max - used) * 1024 : null);
        }
        catch (Exception e) when (e is ImapCommandException or NotSupportedException) { return new(null); }
    }

    static SpecialFolder? Special(FolderKind k) => k switch { FolderKind.Sent => SpecialFolder.Sent, FolderKind.Drafts => SpecialFolder.Drafts, FolderKind.Archive => SpecialFolder.Archive, FolderKind.Deleted => SpecialFolder.Trash, FolderKind.Junk => SpecialFolder.Junk, _ => null };

    /// <summary>Finds or creates the matching folder and returns its name on the server.</summary>
    public async Task<string> OpenFolderAsync(MailFolder source, bool separate, CancellationToken ct)
    {
        await ConnectAsync(ct);
        var key = source.Id;
        if (_folders.TryGetValue(key, out var known)) return known.FullName;
        IMailFolder? f = null;
        if (!separate && source.Kind == FolderKind.Inbox) f = _client!.Inbox;
        else if (!separate && Special(source.Kind) is { } sp && (_client!.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0) f = _client.GetFolder(sp);
        if (f == null)
        {
            // Subfolders of Inbox and other built-in folders go under "Outlook", since many servers don't allow folders there.
            var parts = source.Path.Split('/');
            bool nestedInBuiltIn = parts.Length > 1 && BuiltIn.Contains(parts[0]);
            try { f = await CreateAsync(separate || nestedInBuiltIn ? ["Outlook", .. parts] : parts, ct); }
            // e.g. Gmail reserves some names for itself
            catch (ImapCommandException) when (!separate && !nestedInBuiltIn) { f = await CreateAsync(["Outlook", .. parts], ct); }
        }
        _folders[key] = f;
        return f.FullName;
    }
    static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase) { "Inbox", "Sent Items", "Drafts", "Archive", "Deleted Items", "Junk Email" };

    async Task<IMailFolder> CreateAsync(string[] parts, CancellationToken ct)
    {
        var at = _client!.GetFolder(_client.PersonalNamespaces[0]);
        foreach (var raw in parts)
        {
            var name = at.DirectorySeparator == '\0' ? raw : raw.Replace(at.DirectorySeparator, '-');
            var kids = await at.GetSubfoldersAsync(false, ct);
            var next = kids.FirstOrDefault(k => k.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (next == null)
            {
                next = await at.CreateAsync(name, true, ct) ?? throw new TargetException($"The new account did not create the folder \"{name}\".");
                try { await next.SubscribeAsync(ct); } catch (ImapCommandException) { }
            }
            at = next;
        }
        return at;
    }

    public async Task AppendAsync(MailFolder folder, byte[] eml, MessageInfo info, CancellationToken ct)
    {
        await ConnectAsync(ct);
        if (_client!.AppendLimit is { } max && eml.Length > max) throw new MessageRefusedException($"Larger than the new account accepts ({max / 1_000_000} MB)");
        MimeMessage mime;
        try { mime = MimeMessage.Load(new MemoryStream(eml)); }
        catch (FormatException) { throw new MessageRefusedException("The message is damaged and could not be read"); }
        var flags = (info.IsRead ? MessageFlags.Seen : 0) | (info.IsDraft ? MessageFlags.Draft : 0);
        try { await _folders[folder.Id].AppendAsync(new AppendRequest(mime, flags, new DateTimeOffset(info.ReceivedUtc, TimeSpan.Zero)), ct); }
        catch (ImapCommandException e)
        {
            var t = e.ResponseText ?? e.Message;
            if (Has(t, "bandwidth", "rate limit", "too many", "throttl", "try again later", "limit exceeded")) throw new TargetBusyException(t);
            if (Has(t, "overquota", "over quota", "quota exceeded", "mailbox full", "mailbox is full", "out of storage", "storage quota")) throw new TargetException("The new account is out of storage. Free some space there, then resume.");
            throw new MessageRefusedException("The new account refused it: " + (t.Length > 150 ? t[..150] : t));
        }
        // Gmail announces its daily limit by saying so and hanging up.
        catch (ImapProtocolException e) when (Has(e.Message, "bandwidth", "limit", "too many")) { throw new TargetBusyException(e.Message); }
    }
    static bool Has(string text, params string[] words) => words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The Message-IDs now in a folder, with how many times each appears.</summary>
    public async Task<Dictionary<string, int>> MessageIdsAsync(MailFolder folder, CancellationToken ct)
    {
        await ConnectAsync(ct);
        var f = _folders[folder.Id];
        await f.OpenAsync(FolderAccess.ReadOnly, ct);
        var ids = new Dictionary<string, int>();
        if (f.Count > 0)
            foreach (var s in await f.FetchAsync(0, -1, new FetchRequest(MessageSummaryItems.UniqueId, [HeaderId.MessageId]), ct))
                if (Normal(s.Headers?[HeaderId.MessageId]) is { } id) ids[id] = ids.GetValueOrDefault(id) + 1;
        await f.CloseAsync(false, ct);
        return ids;
    }
    public static string? Normal(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim().Trim('<', '>').Trim();

    public void Drop() { _client?.Dispose(); _client = null; _folders.Clear(); }
    public async ValueTask DisposeAsync()
    {
        try { if (_client is { IsConnected: true }) await _client.DisconnectAsync(true, new CancellationTokenSource(3000).Token); } catch (Exception) { }
        _client?.Dispose();
    }
}
