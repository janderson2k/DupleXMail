using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Identity.Client;

namespace DupleXMail;

/// <summary>Signs in on Microsoft's own page in the browser. The app never sees a password.</summary>
sealed class Auth
{
    // Read-only by design: there is no permission here that could change a mailbox.
    static readonly string[] Scopes = ["User.Read", "Mail.Read"];
    static readonly string CacheFile = Path.Combine(AppPaths.Data, "signin.bin"), NotesFile = Path.Combine(AppPaths.Data, "accounts.json");
    /// <summary>What the opening page shows about a remembered account.</summary>
    public record Known(string Id, string Name, DateTime? LastUsed);
    record Note(string Name, DateTime LastUsed);

    // Two separate sign-in stores: one is saved, encrypted, on this PC. The other lives in memory and is gone when the app closes.
    readonly IPublicClientApplication? _saved, _thisTime;
    IPublicClientApplication? _app;
    IAccount? _account;
    public bool Ready => _saved != null;

    public Auth()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "duplexmail.json");
        string? id = null;
        try { if (File.Exists(file)) id = JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("clientId").GetString(); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
        if (!Guid.TryParse(id, out _)) return;
        IPublicClientApplication Make() => PublicClientApplicationBuilder.Create(id).WithAuthority("https://login.microsoftonline.com/common").WithRedirectUri("http://localhost").Build();
        _thisTime = Make(); _saved = Make();
        // The saved sign-in is encrypted for this Windows user only.
        _saved.UserTokenCache.SetBeforeAccess(a =>
        {
            try { if (File.Exists(CacheFile)) a.TokenCache.DeserializeMsalV3(ProtectedData.Unprotect(File.ReadAllBytes(CacheFile), null, DataProtectionScope.CurrentUser)); }
            catch (CryptographicException) { File.Delete(CacheFile); }
        });
        _saved.UserTokenCache.SetAfterAccess(a =>
        {
            if (a.HasStateChanged) File.WriteAllBytes(CacheFile, ProtectedData.Protect(a.TokenCache.SerializeMsalV3(), null, DataProtectionScope.CurrentUser));
        });
    }

    static Dictionary<string, Note> Notes()
    {
        try { return File.Exists(NotesFile) ? JsonSerializer.Deserialize<Dictionary<string, Note>>(File.ReadAllText(NotesFile)) ?? [] : []; }
        catch (JsonException) { return []; }
    }
    static void Save(Dictionary<string, Note> notes) => File.WriteAllText(NotesFile, JsonSerializer.Serialize(notes));

    public async Task<List<Known>> KnownAsync()
    {
        if (_saved == null) return [];
        var notes = Notes();
        return [.. (await _saved.GetAccountsAsync()).Select(a => notes.TryGetValue(a.HomeAccountId.Identifier, out var n) ? new Known(a.HomeAccountId.Identifier, n.Name, n.LastUsed) : new Known(a.HomeAccountId.Identifier, a.Username, null))
            .OrderByDescending(k => k.LastUsed ?? DateTime.MinValue)];
    }

    /// <summary>Signs in on Microsoft's page. Nothing is kept on this PC unless "remember" is chosen.</summary>
    public async Task SignInAsync(bool remember, IAccount? who, CancellationToken ct, string? expected = null)
    {
        var app = remember ? _saved! : _thisTime!;
        var ask = app.AcquireTokenInteractive(Scopes).WithUseEmbeddedWebView(false);
        ask = who != null ? ask.WithAccount(who) : expected != null ? ask.WithLoginHint(expected) : ask.WithPrompt(Prompt.SelectAccount);
        var r = await ask.WithSystemWebViewOptions(new SystemWebViewOptions
            {
                HtmlMessageSuccess = "<title>Signed in</title><body style='font:18px system-ui;background:#0E1116;color:#E6EDF3;padding:48px'><h1>You're signed in</h1><p>Close this tab and go back to DupleXMail.</p>",
                HtmlMessageError = "<title>Not signed in</title><body style='font:18px system-ui;background:#0E1116;color:#E6EDF3;padding:48px'><h1>Sign-in did not finish</h1><p>Close this tab, go back to DupleXMail and try again.</p>"
            }).ExecuteAsync(ct);
        (_app, _account) = (app, r.Account);
    }

    /// <summary>Opens a remembered account. If Microsoft wants the person to sign in again, "asking" is called and their page opens.</summary>
    public async Task OpenAsync(string id, Action asking, CancellationToken ct)
    {
        var who = (await _saved!.GetAccountsAsync()).FirstOrDefault(a => a.HomeAccountId.Identifier == id) ?? throw new InvalidOperationException("That account is no longer remembered. Add it again.");
        try { await _saved.AcquireTokenSilent(Scopes, who).ExecuteAsync(ct); (_app, _account) = (_saved, who); }
        catch (MsalUiRequiredException) { asking(); await SignInAsync(true, who, ct); }
    }

    /// <summary>Notes the address and time for the opening page, for remembered accounts only.</summary>
    public void Opened(string name)
    {
        if (_app == null || _app != _saved || _account == null) return;
        var notes = Notes(); notes[_account.HomeAccountId.Identifier] = new(name, DateTime.UtcNow); Save(notes);
    }

    public async Task ForgetAsync(string id)
    {
        if (_saved == null) return;
        foreach (var a in await _saved.GetAccountsAsync()) if (a.HomeAccountId.Identifier == id) await _saved.RemoveAsync(a);
        var notes = Notes(); if (notes.Remove(id)) Save(notes);
        if (!(await _saved.GetAccountsAsync()).Any()) { File.Delete(CacheFile); File.Delete(NotesFile); }
    }

    /// <summary>Goes back to the opening page without forgetting a remembered account.</summary>
    public void Leave() => (_app, _account) = (null, null);

    /// <summary>Forgets the account that is open now.</summary>
    public async Task SignOutAsync()
    {
        if (_app != null && _account != null) { if (_app == _saved) await ForgetAsync(_account.HomeAccountId.Identifier); else await _app.RemoveAsync(_account); }
        Leave();
    }

    public async Task<string> TokenAsync(CancellationToken ct)
    {
        try { return (await _app!.AcquireTokenSilent(Scopes, _account).ExecuteAsync(ct)).AccessToken; }
        catch (MsalUiRequiredException) { throw new Core.GraphException(System.Net.HttpStatusCode.Unauthorized); }
    }
}

/// <summary>The new account's password, encrypted for this Windows user and kept only until its copy finishes.</summary>
static class SavedPassword
{
    // One for each mailbox being copied, so two unfinished copies don't mix up their passwords.
    static string FileFor(string account) => Path.Combine(AppPaths.Data, "target-" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account.ToLowerInvariant())))[..16] + ".bin");
    public static void Save(string account, string p) => File.WriteAllBytes(FileFor(account), ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(p), null, DataProtectionScope.CurrentUser));
    public static string? Load(string account)
    {
        var f = FileFor(account);
        try { return File.Exists(f) ? System.Text.Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(f), null, DataProtectionScope.CurrentUser)) : null; }
        catch (CryptographicException) { return null; }
    }
    public static void Delete(string account) => File.Delete(FileFor(account));
}

static class AppPaths
{
    // The screenshot walkthrough gets its own folder, so testing never touches a real sign-in or unfinished job.
    static readonly string[] Args = Environment.GetCommandLineArgs();
    public static readonly string Data = Directory.CreateDirectory(Args is [_, "--shots", var dir, ..] ? Path.Combine(dir, "app-data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DupleXMail")).FullName;
}
