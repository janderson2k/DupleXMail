using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace DupleXMail.Tests;

/// <summary>A tiny IMAP server over real TLS, with Gmail-like habits.</summary>
public sealed class FakeImap : IDisposable
{
    public record Item(byte[] Eml, string Flags, string Date);
    public readonly Dictionary<string, List<Item>> Boxes = new() { ["INBOX"] = [], ["[Gmail]"] = [], ["[Gmail]/Sent Mail"] = [], ["[Gmail]/Trash"] = [] };
    public string Password = "abcdabcdabcdabcd", AuthLimit = "";
    public int DropBeforeSave, DropAfterSave, BusyAt = -1, Appends, Logins, Vanish, SlowOutsideOutlook;
    public HashSet<string> RefuseSubjects = [], RefuseCreate = [];
    readonly TcpListener _l = new(IPAddress.Loopback, 0);
    readonly X509Certificate2 _cert;
    public int Port => ((IPEndPoint)_l.LocalEndpoint).Port;
    public int Count(string box) { lock (Boxes) return Boxes.TryGetValue(box, out var b) ? b.Count : -1; }

    public FakeImap()
    {
        using var key = RSA.Create(2048);
        using var c = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        _cert = X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx), null);
        _l.Start(); _ = Accept();
    }
    public void Dispose() { _l.Stop(); _cert.Dispose(); }
    async Task Accept() { try { while (true) { var c = await _l.AcceptTcpClientAsync(); _ = Task.Run(async () => { using (c) try { await Serve(c); } catch (Exception e) when (e is IOException or ObjectDisposedException or System.Security.Authentication.AuthenticationException) { } }); } } catch (Exception e) when (e is SocketException or ObjectDisposedException) { } }

    async Task Serve(TcpClient c)
    {
        c.NoDelay = true;
        using var s = new SslStream(new BufferedStream(c.GetStream(), 65536));
        await s.AuthenticateAsServerAsync(_cert);
        string box = "";
        async Task Say(string t) { await s.WriteAsync(Encoding.UTF8.GetBytes(t + "\r\n")); await s.FlushAsync(); }
        async Task<string?> Line() { var b = new List<byte>(); var one = new byte[1]; while (await s.ReadAsync(one) == 1) { if (one[0] == '\n') return Encoding.UTF8.GetString([.. b]).TrimEnd('\r'); b.Add(one[0]); } return null; }
        const string Caps = "CAPABILITY IMAP4rev1 SPECIAL-USE NAMESPACE QUOTA APPENDLIMIT=200000";
        await Say($"* OK [{Caps}] ready");
        while (await Line() is { } line)
        {
            var sp = line.Split(' ', 3); var (tag, cmd, arg) = (sp[0], sp[1].ToUpperInvariant(), sp.Length > 2 ? sp[2] : "");
            string Q(int n) => Regex.Matches(arg, "\"((?:[^\"\\\\]|\\\\.)*)\"|([^ ()]+)")[n] is var m && m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            switch (cmd)
            {
                case "CAPABILITY": await Say("* " + Caps); await Say(tag + " OK done"); break;
                case "LOGIN": Logins++; await Say(Q(1) == Password ? $"{tag} OK [{Caps}] in" : tag + " NO [AUTHENTICATIONFAILED] Invalid credentials"); break;
                case "NAMESPACE": await Say("* NAMESPACE ((\"\" \"/\")) NIL NIL"); await Say(tag + " OK done"); break;
                case "LIST":
                {
                    var pat = Q(arg.StartsWith('(') ? 2 : 1);
                    var rx = "^" + Regex.Escape(pat).Replace("%", "[^/]*").Replace("\\*", ".*") + "$";
                    string[] names; lock (Boxes) names = [.. Boxes.Keys.Where(k => arg.Contains("SPECIAL-USE") && !arg.Contains("RETURN") ? k.Contains("Mail]/") || k.StartsWith("[Gmail]/") : Regex.IsMatch(k, rx))];
                    foreach (var k in names) await Say($"* LIST ({(k == "[Gmail]" ? "\\Noselect " : "")}{(k.EndsWith("Sent Mail") ? "\\Sent" : k.EndsWith("Trash") ? "\\Trash" : "\\HasNoChildren")}) \"/\" \"{k}\"");
                    await Say(tag + " OK done"); break;
                }
                case "CREATE": { var n = Q(0).TrimEnd('/'); if (RefuseCreate.Contains(n)) await Say(tag + " NO [CANNOT] Invalid folder name"); else { lock (Boxes) Boxes.TryAdd(n, []); await Say(tag + " OK done"); } break; }
                case "GETQUOTAROOT": await Say("* QUOTAROOT \"INBOX\" \"\""); await Say("* QUOTA \"\" (STORAGE 1000 5000)"); await Say(tag + " OK done"); break;
                case "SELECT": case "EXAMINE": box = Q(0); await Say($"* {Count(box)} EXISTS"); await Say("* FLAGS (\\Seen)"); await Say("* OK [UIDVALIDITY 1] ok"); await Say("* OK [UIDNEXT 99999] ok"); await Say(tag + " OK [READ-ONLY] done"); break;
                case "FETCH":
                {
                    Item[] items; lock (Boxes) items = [.. Boxes[box]];
                    for (int i = 0; i < items.Length; i++)
                    {
                        var id = Regex.Match(Encoding.UTF8.GetString(items[i].Eml), "^Message-Id: (.*)\r$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
                        var h = id == "" ? "\r\n" : $"Message-Id: {id}\r\n\r\n";
                        await Say($"* {i + 1} FETCH (UID {i + 1} BODY[HEADER.FIELDS (MESSAGE-ID)] {{{h.Length}}}\r\n{h})");
                    }
                    await Say(tag + " OK done"); break;
                }
                case "APPEND":
                {
                    var into = Q(0); var len = int.Parse(Regex.Match(arg, @"\{(\d+)\+?\}$").Groups[1].Value);
                    if (!arg.EndsWith("+}")) await Say("+ go");
                    var eml = new byte[len]; await s.ReadExactlyAsync(eml); await Line();
                    if (BusyAt >= 0 && Appends >= BusyAt) { BusyAt = -1; await Say("* BYE Account exceeded command or bandwidth limits."); return; }
                    if (Interlocked.Decrement(ref DropBeforeSave) >= 0) return;
                    var subj = Regex.Match(Encoding.UTF8.GetString(eml), "^Subject: (.*)\r$", RegexOptions.Multiline).Groups[1].Value;
                    if (RefuseSubjects.Contains(subj)) { await Say(tag + " NO Message contains something odd"); break; }
                    bool lose = Interlocked.Decrement(ref Vanish) >= 0;
                    if (!lose) lock (Boxes) Boxes[into].Add(new(eml, Regex.Match(arg, @"\(([^)]*)\)").Groups[1].Value, Regex.Match(arg, "\"([^\"]*\\d{4} [^\"]*)\"").Groups[1].Value));
                    Appends++;
                    if (!into.StartsWith("Outlook/") && Interlocked.Decrement(ref SlowOutsideOutlook) >= 0) await Task.Delay(10);
                    if (Interlocked.Decrement(ref DropAfterSave) >= 0) return;
                    await Say(tag + " OK done"); break;
                }
                case "LOGOUT": await Say("* BYE"); await Say(tag + " OK done"); return;
                default: await Say(tag + " OK done"); break;
            }
        }
    }
}
