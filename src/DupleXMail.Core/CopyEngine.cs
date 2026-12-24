using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MailKit;
using MimeKit;

namespace DupleXMail.Core;

public record CopyRequest(string Account, IReadOnlyList<MailFolder> Folders, DateTime? FromUtc, DateTime? ToUtc, ImapSettings Target, bool Separate, string? Label = null);
public record CopyResult(int Saved, int Total, int AlreadyThere, IReadOnlyList<ExportFailure> Failures, string ReportFile, IReadOnlyList<ExportFailure> Notes);

/// <summary>
/// Copies mail into an IMAP account. Every message that arrives is written to a journal, so a stopped copy
/// carries on where it was, and the new account is checked before and after so nothing is doubled or missed.
/// </summary>
public sealed class CopyEngine(IMailSource source, string dataFolder, Activity? activity = null,
    Func<ImapSettings, ImapTarget>? connect = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly TimeSpan BusyWait = TimeSpan.FromHours(1);
    readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public string WorkFolder(CopyRequest r) => Path.Combine(dataFolder, "copy", System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
        new { r.Account, F = r.Folders.Select(f => f.Id), r.FromUtc, r.ToUtc, H = r.Target.Host.ToLowerInvariant(), U = r.Target.User.ToLowerInvariant(), r.Separate }))))[..24]);

    public void Forget(CopyRequest r) { var w = WorkFolder(r); if (Directory.Exists(w)) Directory.Delete(w, true); }

    public async Task<CopyResult> RunAsync(CopyRequest req, CancellationToken ct)
    {
        // Notes are kept with the job, so a job finished in two sittings still reports both.
        var file = Path.Combine(WorkFolder(req), "notes.json");
        var earlier = File.Exists(file) ? JsonSerializer.Deserialize<List<ExportFailure>>(File.ReadAllText(file))! : [];
        List<ExportFailure> Notes() => [.. earlier.Concat(source.Notes.Where(n => req.Folders.Any(f => f.Path == n.FolderPath))).Distinct()];
        try { return await CopyAsync(req, Notes, ct); }
        finally { if (Directory.Exists(WorkFolder(req)) && Notes() is { Count: > 0 } some) File.WriteAllText(file, JsonSerializer.Serialize(some)); }
    }

    async Task<CopyResult> CopyAsync(CopyRequest req, Func<List<ExportFailure>> notes, CancellationToken ct)
    {
        if (req.Folders.Count == 0) throw new InvalidOperationException("Choose at least one folder.");
        var work = Directory.CreateDirectory(WorkFolder(req)).FullName;
        source.Activity = activity;
        activity?.Begin(["list", "copy", "verify"], req.Folders);
        await using var target = connect?.Invoke(req.Target) ?? new ImapTarget(req.Target);
        await target.ConnectAsync(ct);

        var messages = await MailIndex.BuildAsync(source, activity, req.Folders, req.FromUtc, req.ToUtc, work, null, ct);
        var journalFile = Path.Combine(work, "copied.txt");
        var copied = File.Exists(journalFile) ? File.ReadLines(journalFile).Where(l => int.TryParse(l, out _)).Select(int.Parse).ToHashSet() : [];
        var failures = new ConcurrentDictionary<int, ExportFailure>();
        int already = 0;
        foreach (var i in copied.Where(i => i < messages.Count)) activity?.Got("copy", messages[i].FolderPath, earlier: true);
        using (var journal = new StreamWriter(new FileStream(journalFile, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true })
        {
            void Mark(int i) { copied.Add(i); journal.WriteLine(i); }
            foreach (var folder in req.Folders)
            {
                var mine = Enumerable.Range(0, messages.Count).Where(i => messages[i].FolderPath == folder.Path).ToList();
                var todo = mine.Where(i => !copied.Contains(i)).ToList();
                if (todo.Count == 0) continue;
                activity?.Set("copy", copied.Count + failures.Count, messages.Count, folder.Path);
                activity?.Say($"Copying {folder.Path}: {todo.Count:N0} messages to go.");

                // If the last run stopped between sending a message and noting it, or the mail was already there, don't send it twice.
                var there = await Steady(target, folder, req, t => t.MessageIdsAsync(folder, ct), ct);
                foreach (var i in mine.Where(copied.Contains)) Take(there, messages[i]);
                foreach (var i in todo.ToList()) if (Take(there, messages[i])) { Mark(i); todo.Remove(i); already++; activity?.Got("copy", folder.Path, earlier: true); }

                await CopyFolderAsync(folder, todo);
            }

            async Task CopyFolderAsync(MailFolder folder, List<int> todo)
            {
                // Download a few ahead while sending, so little disk space is needed.
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var ready = Channel.CreateBounded<(int I, byte[] Eml)>(4);
                var reader = Task.Run(async () =>
                {
                    Exception? error = null;
                    try
                    {
                        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = stop.Token }, async (i, c) =>
                        {
                            try { using var ms = new MemoryStream(); await source.DownloadAsync(messages[i].Id, ms, c); await ready.Writer.WriteAsync((i, ms.ToArray()), c); }
                            catch (MessageUnavailableException e) { Fail(i, folder, e.Message); }
                        });
                    }
                    catch (Exception e) { error = e; }
                    ready.Writer.Complete(error);
                });
                int refusedInARow = 0;
                try
                {
                    await foreach (var (i, eml) in ready.Reader.ReadAllAsync(ct))
                    {
                        // Duplicate checks rely on this ID, so take it from the message if Microsoft didn't list it.
                        if (ImapTarget.Normal(messages[i].MessageId) == null) messages[i] = messages[i] with { MessageId = IdFrom(eml) };
                        try
                        {
                            await Steady(target, folder, req, async t => { await t.AppendAsync(folder, eml, messages[i], ct); return 0; }, ct, messages[i]);
                            Mark(i); refusedInARow = 0; activity?.Feed(messages[i].Subject.Length == 0 ? "(no subject)" : messages[i].Subject, "copy", Activity.Size(eml.Length)); activity?.Got("copy", folder.Path);
                        }
                        catch (MessageRefusedException e)
                        {
                            Fail(i, folder, e.Message);
                            if (++refusedInARow >= 25) throw new TargetException("The new account has refused 25 messages in a row, so copying has stopped. Its last answer: " + e.Message);
                        }
                    }
                }
                finally { stop.Cancel(); await reader; }
            }

            activity?.Finish("copy");
            int looked = 0;
            // Look again in the new account: a message only counts as copied if it can be seen there.
            foreach (var folder in req.Folders)
            {
                var mine = Enumerable.Range(0, messages.Count).Where(i => messages[i].FolderPath == folder.Path && copied.Contains(i)).ToList();
                if (mine.Count == 0) continue;
                activity?.Set("verify", looked++, req.Folders.Count, folder.Path);
                var there = await Steady(target, folder, req, t => t.MessageIdsAsync(folder, ct), ct);
                // Gmail keeps one copy of identical messages, so presence is what matters here, not the number of copies.
                foreach (var i in mine)
                    if (ImapTarget.Normal(messages[i].MessageId) is { } id && !there.ContainsKey(id))
                    {
                        copied.Remove(i);
                        failures[i] = new(messages[i].Subject, folder.Path, "Sent, but not found in the new account afterwards");
                        activity?.Say($"\"{messages[i].Subject}\" was sent but isn't in {folder.Path}. Try again will resend it.", "bad");
                    }
            }
        }
        activity?.Finish("verify");
        activity?.Say($"Checked the new account: {copied.Count:N0} messages are there.", "good");
        // A missing message must be sent again on retry, so the journal keeps only what was seen.
        File.WriteAllLines(journalFile + ".new", copied.Order().Select(i => i.ToString()));
        File.Move(journalFile + ".new", journalFile, true);

        var list = failures.OrderBy(f => f.Key).Select(f => f.Value).ToList();
        var report = Path.Combine(Directory.CreateDirectory(Path.Combine(dataFolder, "reports")).FullName, $"Copy report {DateTime.Now:yyyy-MM-dd HHmmss}.txt");
        var also = notes();
        File.WriteAllText(report, Text(req, copied.Count, messages.Count, already, list, also), new UTF8Encoding(true));
        if (list.Count == 0) Forget(req);
        return new(copied.Count, messages.Count, already, list, report, also);

        void Fail(int i, MailFolder folder, string why)
        {
            failures[i] = new(messages[i].Subject, folder.Path, why);
            activity?.Got("copy", folder.Path, ok: false);
            activity?.Say($"Could not copy \"{messages[i].Subject}\" in {folder.Path}: {why}", "bad");
        }
    }

    static string? IdFrom(byte[] eml)
    {
        try { return HeaderList.Load(new MemoryStream(eml))[HeaderId.MessageId]; } catch (FormatException) { return null; }
    }

    static bool Take(Dictionary<string, int> there, MessageInfo m)
    {
        if (ImapTarget.Normal(m.MessageId) is not { } id || there.GetValueOrDefault(id) == 0) return false;
        there[id]--; return true;
    }

    /// <summary>Runs one step, reconnecting after a dropped line and waiting out the provider's limits.</summary>
    async Task<T> Steady<T>(ImapTarget target, MailFolder folder, CopyRequest req, Func<ImapTarget, Task<T>> step, CancellationToken ct, MessageInfo? sending = null)
    {
        int drops = 0; bool unsure = false;
        while (true)
        {
            try
            {
                await target.OpenFolderAsync(folder, req.Separate, ct);
                // The line dropped while a message was on its way: it may have arrived, so look before sending again.
                if (unsure && ImapTarget.Normal(sending!.MessageId) is { } id && (await target.MessageIdsAsync(folder, ct)).ContainsKey(id)) return default!;
                return await step(target);
            }
            catch (TargetBusyException)
            {
                target.Drop();
                activity?.Wait("account", BusyWait);
                activity?.Say("The new account has reached its upload limit for now. Trying again in an hour.", "warn");
                await _delay(BusyWait, ct);
            }
            catch (Exception e) when (e is IOException or SocketException or ProtocolException or ServiceNotConnectedException or ServiceNotAuthenticatedException && e is not CommandException && !ct.IsCancellationRequested)
            {
                target.Drop(); unsure = sending != null;
                activity?.Say("The connection to the new account dropped. Reconnecting.", "warn");
                if (++drops >= 6) throw new IOException("The connection to the new account keeps dropping. Check your internet connection, then resume.", e);
                await _delay(TimeSpan.FromSeconds(Math.Pow(2, drops)), ct);
            }
        }
    }

    static string Text(CopyRequest r, int saved, int total, int already, List<ExportFailure> fails, List<ExportFailure> notes)
    {
        var sb = new StringBuilder().AppendLine("DupleXMail copy report").AppendLine($"From: {r.Label ?? r.Account}").AppendLine($"To: {r.Target.User}").AppendLine($"Finished: {DateTime.Now:yyyy-MM-dd HH:mm}")
            .AppendLine($"Folders: {string.Join(", ", r.Folders.Select(f => f.Path))}").AppendLine($"Messages in the new account: {saved:N0} of {total:N0}" + (already > 0 ? $" ({already:N0} were already there)" : "")).AppendLine();
        if (fails.Count == 0) sb.AppendLine("Every message was copied.");
        else { sb.AppendLine("These messages were not copied:"); foreach (var f in fails) sb.AppendLine($"- [{f.FolderPath}] {(f.Subject.Length == 0 ? "(no subject)" : f.Subject)}: {f.Reason}"); }
        if (notes.Count > 0) { sb.AppendLine().AppendLine("Also worth knowing:"); foreach (var f in notes) sb.AppendLine($"- [{f.FolderPath}] {(f.Subject.Length == 0 ? "(no subject)" : f.Subject)}: {f.Reason}"); }
        return sb.AppendLine().AppendLine("Made with DupleXMail, https://fullduplextech.com").ToString();
    }
}
