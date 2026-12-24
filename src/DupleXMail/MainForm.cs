using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using DupleXMail.Core;
using Activity = DupleXMail.Core.Activity;
using Microsoft.Identity.Client;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DupleXMail;

/// <summary>The window. Screens live in web/; this passes messages between them and the export engine.</summary>
sealed class MainForm : Form
{
    // The only pages the app will open in a browser.
    static readonly HashSet<string> Links = ["https://fullduplextech.com", "https://fullduplextech.com/support/?project=duplexmail", "https://github.com/ml6719/PST-Builder", "https://github.com/jstedfast/MimeKit", "https://github.com/jstedfast/MailKit", "https://mail.google.com", "https://support.google.com/accounts/answer/185833", "https://help.yahoo.com/kb/SLN15241.html", "https://support.apple.com/en-us/102654", "https://github.com/bslater/bodu",
        "https://github.com/AzureAD/microsoft-authentication-library-for-dotnet", "https://developer.microsoft.com/microsoft-edge/webview2/"];
    readonly JobStore _jobs = new(Path.Combine(AppPaths.Data, "unfinished.json"));
    readonly JobLog _log = new(Path.Combine(AppPaths.Data, "jobs.json"));
    static JsonSerializerOptions Js => WebHost.Js;

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(14, 17, 22), ZoomFactor = 0.85 };
    readonly Auth _auth = new();
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };
    readonly string? _shots;
    IMailSource? _source;
    internal IMailSource? Source => _source;
    string _account = "";   // the mailbox, or the path of the files being imported
    string _jobId = "";
    Job? _job;
    IReadOnlyList<MailFolder> _folders = [];
    Choices? _choices;
    CopyTo? _copy;   // null while the job is an export to files
    CancellationTokenSource? _signIn, _run;
    ExportResult? _result;
    CopyResult? _copied;
    Activity? _activity;
    int _fed;
    TaskCompletionSource<bool>? _blockedAnswer;
    Size _grew; Point _shifted;   // what opening the details drawer added to the window
    readonly System.Windows.Forms.Timer _tick = new() { Interval = 500 };

    public MainForm(string? shots)
    {
        _shots = shots;
        Text = "DupleXMail"; ClientSize = new Size(1280, 800); MinimumSize = new Size(720, 560);
        StartPosition = FormStartPosition.CenterScreen; BackColor = Color.FromArgb(14, 17, 22);
        Controls.Add(_web);
        Load += async (_, _) => await StartAsync();
        _tick.Tick += (_, _) => PushActivity();
        FormClosing += (_, _) => { NoteProgress(); _tick.Stop(); _run?.Cancel(); _signIn?.Cancel(); };
    }

    async Task StartAsync()
    {
        try { await WebHost.OpenAsync(_web, "index.html", HandleAsync); }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("DupleXMail needs the Microsoft Edge WebView2 Runtime, which is missing on this PC. You can get it free from Microsoft: search for \"WebView2 Runtime\".", "DupleXMail");
            Close(); return;
        }
        if (_shots != null) await ScreenshotTour.RunAsync(this, _web, _shots);
    }

    void Send(object o) { if (!IsDisposed) WebHost.Send(_web, o); }
    void PushActivity()
    {
        if (_activity == null) return;
        var feed = _activity.FeedAfter(_fed); if (feed.Count > 0) _fed = feed[^1].N;
        Send(new { type = "activity", view = _activity.View(), feed });
    }

    /// <summary>Makes room for the details drawer below or beside the page, and gives it back afterwards. Returns where the drawer can go.</summary>
    string MakeRoom(string to)
    {
        int Page(int size) => (int)Math.Round(LogicalToDeviceUnits(size) * _web.ZoomFactor);   // the page's own units, as shown
        int below = Page(320), beside = Page(440), needed = Page(1000);
        bool free = WindowState == FormWindowState.Normal;
        var area = Screen.FromControl(this).WorkingArea;
        var b = Bounds;
        if (free) { b.Size -= _grew; b.Offset(-_shifted.X, -_shifted.Y); }
        if (to == "right" && (free ? Math.Min(b.Width + beside, area.Width) : ClientSize.Width) < needed) return "refused";
        if (!free) return to;
        var before = b;
        if (to == "below") { b.Height = Math.Max(b.Height, Math.Min(b.Height + below, area.Height)); if (b.Bottom > area.Bottom) b.Y = Math.Max(area.Top, area.Bottom - b.Height); }
        if (to == "right") { b.Width = Math.Max(b.Width, Math.Min(b.Width + beside, area.Width)); if (b.Right > area.Right) b.X = Math.Max(area.Left, area.Right - b.Width); }
        _grew = b.Size - before.Size; _shifted = new(b.X - before.X, b.Y - before.Y);
        Bounds = b;
        return to;
    }

    /// <summary>Back to the start. "to" is the page to show: the home page, or the accounts.</summary>
    async Task LandAsync(string to = "home")
    {
        (_source as IDisposable)?.Dispose();
        _source = null; _account = ""; _choices = null; _copy = null; _auth.Leave();
        var known = await _auth.KnownAsync(); var jobs = _jobs.All();
        // Jobs left unfinished by version 0.4 and earlier aren't in the list yet.
        foreach (var u in jobs.Where(u => u.Id == null).ToList())
        {
            var named = u with { Id = Guid.NewGuid().ToString("N") }; _jobs.Save(named);
            _log.Save(new(named.Id!, u.Copy != null ? "copy" : "export", u.Account, u.Copy?.User ?? string.Join(", ", u.Choices.Formats.Select(f => f.ToUpperInvariant())), DateTime.UtcNow));
        }
        jobs = _jobs.All();
        Send(new
        {
            type = "landing", to,
            accounts = known.Select(k =>
            {
                var u = jobs.FirstOrDefault(j => j.Account.Equals(k.Name, StringComparison.OrdinalIgnoreCase));
                return new { k.Id, k.Name, k.LastUsed, unfinished = u == null ? null : u.Copy != null ? "Unfinished copy to " + u.Copy.User : "Unfinished export" };
            }),
            // A paused job can only be continued while its choices are still saved.
            jobs = _log.All().Where(j => j.Finished != null || jobs.Any(u => u.Id == j.Id)).OrderBy(j => j.Finished != null)
                .Select(j => new { j.Id, j.Kind, j.From, j.To, when = j.Finished ?? j.Started, paused = j.Finished == null, j.Progress, j.Saved, j.Total, j.Failed, j.Bytes, folder = Directory.Exists(j.Folder) ? j.Folder : null, report = File.Exists(j.Report), canImport = j.Kind == "export" && j.Finished != null && j.Saved > 0 && ImportSource.CanImport(j.Folder), gone = j.Kind == "export" && j.Finished != null && !Directory.Exists(j.Folder) })
        });
    }
    void NoteProgress() { if (_run != null && _job != null && _activity != null) _log.Save(_job with { Progress = _activity.View().Overall }); }

    async Task OpenAccountAsync(string id, bool resume)
    {
        _signIn = new();
        try
        {
            bool asked = false;
            await _auth.OpenAsync(id, () => { asked = true; Send(new { type = "busy", message = "Microsoft needs you to sign in again. Finish on the page that opened in your browser.", cancel = true }); }, _signIn.Token);
            if (asked) Activate();
            await OpenMailboxAsync();
        }
        finally { _signIn = null; }
        if (resume) await ResumeAsync();
    }
    Task ResumeAsync() => _choices == null ? Task.CompletedTask : _copy != null ? CopyAsync() : ExportAsync();

    internal async Task OpenImportAsync(string paths)
    {
        Send(new { type = "busy", message = paths.Contains('|') ? "Reading your files" : $"Reading {Path.GetFileName(paths)}. Large files can take a minute." });
        var files = await Task.Run(() => ImportSource.Open(paths));
        (_source as IDisposable)?.Dispose();
        _source = files; _account = paths;
        await ShowFoldersAsync();
    }

    async Task ContinueJobAsync(string id)
    {
        if (_run != null || _jobs.All().FirstOrDefault(u => u.Id == id) is not { } u) return;
        if (u.Import) { await OpenImportAsync(u.Account); await ResumeAsync(); return; }
        if (u.Account == "sample@example.com") { _source = new SampleMailSource(_shots != null ? 35 : 25); _account = u.Account; await ShowFoldersAsync(); await ResumeAsync(); return; }
        var known = (await _auth.KnownAsync()).FirstOrDefault(k => k.Name.Equals(u.Account, StringComparison.OrdinalIgnoreCase));
        if (known != null) { Send(new { type = "busy", message = "Opening " + u.Account }); await OpenAccountAsync(known.Id, true); }
        else Send(new { type = "signInFor", name = u.Account });
    }

    void RemoveJob(string id)
    {
        if (_log.Get(id) is not { } j) return;
        if (_jobs.All().FirstOrDefault(u => u.Id == id) is { } u) { _jobs.Remove(u.Account); if (u.Copy != null) SavedPassword.Delete(u.Account); }
        // Only this app's own notes about the copy. Exported files belong to the person and are never touched.
        var own = Path.Combine(AppPaths.Data, "copy") + Path.DirectorySeparatorChar;
        if (j.Work != null && Path.GetFullPath(j.Work).StartsWith(own, StringComparison.OrdinalIgnoreCase) && Directory.Exists(j.Work)) Directory.Delete(j.Work, true);
        if (j.Kind != "export" && j.Report != null && Path.GetFullPath(j.Report).StartsWith(Path.Combine(AppPaths.Data, "reports"), StringComparison.OrdinalIgnoreCase)) File.Delete(j.Report);
        _log.Remove(x => x.Id == id);
    }
    static string Version => Application.ProductVersion.Split('+')[0];
    static string Built => typeof(MainForm).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false).Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value ?? "";
    static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v.GetString() ?? "" : "";

    async Task HandleAsync(JsonElement m)
    {
        var cmd = Str(m, "cmd");
        try
        {
            switch (cmd)
            {
                case "init":
                    Send(new { type = "init", ready = _auth.Ready, target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mail backup"), version = Version, built = Built });
                    if (_shots == null && !_log.Started) foreach (var old in JobLog.FindOld(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Mail backup"))) _log.Save(old);
                    await LandAsync(); break;
                case "home": if (_run == null) await LandAsync(); break;
                case "pickMail":
                    if (_run != null) break;
                    using (var d = new OpenFileDialog { Title = "Choose mail to import", Filter = "Mail files (*.pst, *.mbox, *.mbx, *.eml)|*.pst;*.mbox;*.mbx;*.eml|All files|*.*", CheckFileExists = true, Multiselect = true })
                        if (d.ShowDialog(this) == DialogResult.OK) await OpenImportAsync(string.Join('|', d.FileNames));
                    break;
                case "pickMailFolder":
                    if (_run != null) break;
                    using (var d = new FolderBrowserDialog { Description = "Choose a folder of MBOX or EML files", UseDescriptionForTitle = true })
                        if (d.ShowDialog(this) == DialogResult.OK) await OpenImportAsync(d.SelectedPath);
                    break;
                case "continueJob": await ContinueJobAsync(Str(m, "id")); break;
                case "importJob":
                    if (_run != null || _log.Get(Str(m, "id")) is not { Folder: { } made } job || !ImportSource.CanImport(made)) break;
                    _auth.Leave(); await OpenImportAsync(made);
                    // A split mailbox with a part missing would otherwise look complete.
                    if (_folders.Sum(f => f.Count) is var there && there < job.Saved) Send(new { type = "error", message = $"This export saved {job.Saved:N0} messages, but only {there:N0} are in its files now. Some files may have been moved or deleted." });
                    break;
                case "removeJob": if (_run == null) { RemoveJob(Str(m, "id")); await LandAsync(); } break;
                case "clearJobs": if (_run == null) { foreach (var j in _log.All().Where(j => j.Finished != null)) RemoveJob(j.Id); await LandAsync(); } break;
                case "jobFolder": if (_log.Get(Str(m, "id"))?.Folder is { } jf && Directory.Exists(jf)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{jf}\"")); break;
                case "jobReport": if (_log.Get(Str(m, "id"))?.Report is { } jr && File.Exists(jr)) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{jr}\"")); break;
                case "signIn":
                    _signIn = new();
                    try { await _auth.SignInAsync(m.GetProperty("remember").GetBoolean(), null, _signIn.Token, Str(m, "who") is { Length: > 0 } who ? who : null); Activate(); await OpenMailboxAsync(); }
                    finally { _signIn = null; }
                    if (Str(m, "who") is { Length: > 0 } wanted && wanted.Equals(_account, StringComparison.OrdinalIgnoreCase)) await ResumeAsync();
                    break;
                case "openAccount": await OpenAccountAsync(Str(m, "id"), m.GetProperty("resume").GetBoolean()); break;
                case "forget":
                    foreach (var k in await _auth.KnownAsync()) if (k.Id == Str(m, "id")) SavedPassword.Delete(k.Name);
                    await _auth.ForgetAsync(Str(m, "id")); await LandAsync("accounts"); break;
                case "switchAccount": if (_run == null) await LandAsync("accounts"); break;
                case "dock": Send(new { type = "docked", to = MakeRoom(Str(m, "to")) }); break;
                case "copyLog":
                    if (_activity == null) break;
                    Clipboard.SetText(string.Join(Environment.NewLine, _activity.LogAfter(0).Select(l => $"{l.At.ToLocalTime():yyyy-MM-dd HH:mm:ss}  {l.Text}  {l.End}".TrimEnd()).DefaultIfEmpty("Nothing logged yet.")));
                    Send(new { type = "logCopied" }); break;
                case "cancelSignIn": _signIn?.Cancel(); break;
                case "demo":
                    _source = new SampleMailSource(_shots != null ? 35 : 25); _account = "sample@example.com"; await ShowFoldersAsync(); break;
                case "signOut":
                    if (_run != null) break;
                    if (_account.Length > 0) SavedPassword.Delete(_account);
                    await _auth.SignOutAsync(); await LandAsync(); break;
                case "pickFolder":
                    using (var d = new FolderBrowserDialog { Description = "Save mail in", UseDescriptionForTitle = true, InitialDirectory = Str(m, "current") })
                        if (d.ShowDialog(this) == DialogResult.OK) Send(new { type = "target", path = d.SelectedPath });
                    break;
                case "space": SendSpace(m.GetProperty("choices").Deserialize<Choices>(Js)!); break;
                case "start": if (_run != null) break; _choices = m.GetProperty("choices").Deserialize<Choices>(Js)!; _copy = null; _jobId = Guid.NewGuid().ToString("N"); await ExportAsync(); break;
                case "testTarget":
                    await using (var t = Connect(ToSettings(m.GetProperty("copy").Deserialize<CopyTo>(Js)!, Str(m, "password")))) Send(new { type = "targetOk", free = (await t.TestAsync(default)).FreeBytes });
                    break;
                case "startCopy":
                    if (_run != null) break;
                    _choices = m.GetProperty("choices").Deserialize<Choices>(Js)!; _copy = m.GetProperty("copy").Deserialize<CopyTo>(Js)!;
                    // After "Enter the password again", this is still the same job.
                    if (_jobs.For(_account) is not { Copy: { } was } || was != _copy) _jobId = Guid.NewGuid().ToString("N");
                    SavedPassword.Save(_account, Str(m, "password")); await CopyAsync(); break;
                case "resume": case "retry": if (_choices != null) await (_copy != null ? CopyAsync() : ExportAsync(cmd == "retry")); break;
                case "blocked": _blockedAnswer?.TrySetResult(m.GetProperty("all").GetBoolean()); break;
                case "pause": _run?.Cancel(); break;
                case "openFolder":
                    if (_result != null && Directory.Exists(_result.OutputFolder)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_result.OutputFolder}\"")); break;
                case "openReport": if (_copied != null) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_copied.ReportFile}\"")); break;
                case "copyVersion":
                    Clipboard.SetText($"DupleXMail {Version} ({Built}){Environment.NewLine}{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}{Environment.NewLine}{RuntimeInformation.FrameworkDescription}, WebView2 {CoreWebView2Environment.GetAvailableBrowserVersionString()}");
                    Send(new { type = "versionCopied" }); break;
                case "dropWork" when _copy != null:
                    if (_run == null) { Engine(null).Forget(ToCopyRequest("")); SavedPassword.Delete(_account); _jobs.Remove(_account); Send(new { type = "workDropped" }); } break;
                case "dropWork": if (_result != null) { ExportEngine.DeleteWork(_result.OutputFolder); _jobs.Remove(_account); Send(new { type = "workDropped" }); } break;
                case "link": if (Links.Contains(Str(m, "url"))) Process.Start(new ProcessStartInfo(Str(m, "url")) { UseShellExecute = true }); break;
            }
        }
        catch (OperationCanceledException) { if (cmd is "signIn" or "openAccount") Send(new { type = "error", message = "Sign-in was cancelled." }); }
        catch (MsalException e)
        {
            Send(new { type = "error", message = e.ErrorCode == "access_denied" || e.Message.Contains("AADSTS65001") || e.Message.Contains("AADSTS90094")
                ? "Microsoft did not allow the sign-in. A work or school account may need approval from its administrator." : "Sign-in did not finish. Try again. (" + e.ErrorCode + ")" });
        }
        catch (Exception e) when (e is GraphException or HttpRequestException or IOException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or TargetException or TargetBusyException)
        {
            Send(new { type = cmd == "testTarget" ? "targetBad" : "error", message = e is TargetBusyException ? "That account is busy right now. Try again in a few minutes." : e is HttpRequestException ? "Can't reach Microsoft. Check your internet connection and try again." : e.Message });
        }
    }

    async Task OpenMailboxAsync()
    {
        Send(new { type = "busy", message = "Reading your folder list" });
        var g = new GraphMailSource(_http, _auth.TokenAsync);
        _account = await g.GetAccountAsync(default); _source = g;
        _auth.Opened(_account);
        await ShowFoldersAsync();
    }

    async Task ShowFoldersAsync()
    {
        _folders = await _source!.GetFoldersAsync(default);
        var u = _jobs.For(_account);
        (_choices, _copy) = (null, null);
        if (u != null) (_choices, _copy, _jobId) = (u.Choices, u.Copy, u.Id ?? Guid.NewGuid().ToString("N"));
        var files = _source as IImportSource;
        Send(new { type = "folders", account = files?.Label ?? _account, import = files != null, fileBytes = files?.Size, folders = _folders.Select(f => new { f.Id, f.Name, f.Path, f.Count, f.SizeBytes, on = !f.OffByDefault && f.Count > 0 }), unfinished = u == null ? null : u.Copy != null ? "to " + u.Copy.User : "in " + u.Choices.Target, sample = _source is SampleMailSource });
    }

    (ExportRequest Req, long Bytes) ToRequest(Choices c)
    {
        var chosen = _folders.Where(f => c.Folders.Contains(f.Id)).ToList();
        // dates are the person's own calendar days, and the last day is included
        DateTime? Day(string? s, int add) => DateTime.TryParseExact(s, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.AssumeLocal, out var d) ? d.AddDays(add).ToUniversalTime() : null;
        var formats = c.Formats.Select(f => Enum.Parse<ExportFormat>(f, true)).ToHashSet();
        return (new(_account, chosen, Day(c.From, 0), Day(c.To, 1), formats, c.Target), chosen.Sum(f => f.SizeBytes ?? 0));
    }

    void SendSpace(Choices c)
    {
        var (req, bytes) = ToRequest(c);
        long? free = null;
        try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(c.Target))!).AvailableFreeSpace; } catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }
        Send(new { type = "space", needed = ExportEngine.SpaceNeeded(bytes, req.Formats), free });
    }

    /// <summary>Asks what to do about a message the PC's security software won't let us keep. Called from the export's own thread.</summary>
    async Task<bool> AskBlockedAsync(MessageInfo m, CancellationToken ct)
    {
        var answer = _blockedAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = ct.Register(() => answer.TrySetCanceled(ct));
        BeginInvoke(() => Send(new { type = "blocked", m.Subject, m.From, folder = m.FolderPath, m.ReceivedUtc }));
        return await answer.Task;
    }

    Task ExportAsync(bool retry = false)
    {
        if (_run != null || _source == null) return Task.CompletedTask;
        _result = null;
        var (req, _) = ToRequest(_choices!);
        return RunJobAsync(new { type = "started", formats = req.Formats.Order().Select(f => f.ToString().ToUpperInvariant()) }, async (activity, token) =>
        {
            _job = _job! with { Folder = null };
            _result = await new ExportEngine(_source, activity, AskBlockedAsync).RunAsync(req, token, retry);
            _job = _job with { Saved = _result.Saved, Total = _result.Total, Failed = _result.Failures.Count, Bytes = _result.Bytes, Folder = _result.OutputFolder, Report = Path.Combine(_result.OutputFolder, "Report.txt") };
            return (_result.Failures.Count == 0, new { type = "done", id = _jobId, canImport = _result.Saved > 0 && ImportSource.CanImport(_result.OutputFolder), _result.Saved, _result.Total, _result.Failures, folder = _result.OutputFolder, _result.Bytes, files = _result.Files.Select(Path.GetFileName) });
        });
    }

    async Task RunJobAsync(object started, Func<Activity, CancellationToken, Task<(bool Clean, object Finished)>> job)
    {
        var run = _run = new(); var activity = _activity = new Activity();
        SetThreadExecutionState(0x80000001);   // don't let the PC sleep half-way
        object end;
        try
        {
            var files = _source as IImportSource; bool import = files != null;
            _jobs.Save(new(_account, _choices!, _copy, _jobId, import)); _fed = 0;
            var before = _log.Get(_jobId);
            _job = new(_jobId, import ? "import" : _copy != null ? "copy" : "export", files?.Label ?? _account, _copy?.User ?? string.Join(", ", _choices!.Formats.Select(f => f.ToUpperInvariant())),
                before?.Started ?? DateTime.UtcNow, Progress: before?.Progress ?? 0, Work: _copy != null ? Engine(null).WorkFolder(ToCopyRequest("")) : null);
            _log.Save(_job);
            Send(started); _tick.Start();
            var (clean, finished) = await Task.Run(() => job(activity, run.Token), run.Token);
            if (clean) { _jobs.Remove(_account); if (_copy != null) SavedPassword.Delete(_account); }
            _log.Save(_job with { Finished = DateTime.UtcNow, Progress = 1 });
            end = finished;
        }
        catch (OperationCanceledException) { activity.Say("Paused."); NoteProgress(); end = new { type = "paused" }; }
        catch (Exception e)
        {
            var why = ExportEngine.IsVirusBlock(e) ? "Security software on this PC blocked one of the finished files, so it could not be checked. Its history shows what it found." : e is TargetException or GraphException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException ? e.Message
                : e is TargetBusyException ? "The new account is busy right now. Resume in a few minutes." : e is HttpRequestException ? "The connection to Microsoft was lost." : "Something went wrong: " + e.Message;
            if (ExportEngine.IsVirusBlock(e) && _source is IImportSource) why = "Security software on this PC won't let DupleXMail read one of those files. Its history shows what it found.";
            activity.Say("Stopped: " + why, "bad"); NoteProgress(); end = new { type = "paused", message = why };
        }
        finally { _run = null; _tick.Stop(); SetThreadExecutionState(0x80000000); }
        PushActivity();
        Send(end);
    }

    static ImapSettings ToSettings(CopyTo c, string password) => new(c.Host.Trim(), c.Port, c.User.Trim(), password);
    CopyRequest ToCopyRequest(string password) { var (r, _) = ToRequest(_choices!); return new((_source as IImportSource)?.Key ?? _account, r.Folders, r.FromUtc, r.ToUtc, ToSettings(_copy!, password), _copy!.Separate, (_source as IImportSource)?.Label); }
    CopyEngine Engine(Activity? p) => new(_source!, AppPaths.Data, p, Connect);
    static ImapTarget Connect(ImapSettings s)
    {
#if DEBUG
        // Lets the automated walkthrough use its own local test server. Not present in released builds.
        if (Environment.GetEnvironmentVariable("DXM_TEST_IMAP") == s.Port.ToString() && s.Host == "127.0.0.1") return new(s, (_, _, _, _) => true);
#endif
        return new(s);
    }

    Task CopyAsync()
    {
        if (_run != null || _source == null) return Task.CompletedTask;
        if (SavedPassword.Load(_account) is not { Length: > 0 } password) { Send(new { type = "needPassword", copy = _copy, choices = _choices }); return Task.CompletedTask; }
        _copied = null; var copy = _copy!; var req = ToCopyRequest(password);
        return RunJobAsync(new { type = "started", copy = copy.User, formats = Array.Empty<string>() }, async (activity, token) =>
        {
            _copied = await Engine(activity).RunAsync(req, token);
            _job = _job! with { Saved = _copied.Saved, Total = _copied.Total, Failed = _copied.Failures.Count, Report = _copied.ReportFile };
            return (_copied.Failures.Count == 0, new { type = "copied", _copied.Saved, _copied.Total, _copied.AlreadyThere, _copied.Failures, _copied.Notes, user = copy.User, gmail = req.Target.IsGmail, copy.Separate });
        });
    }

    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
}
