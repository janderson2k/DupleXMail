using System.Text;

namespace DupleXMail.Core;

/// <summary>Writes the "mboxrd" flavour: body lines that look like a separator gain a ">" and nothing is lost.</summary>
public sealed class MboxWriter(Stream output)
{
    public void Add(byte[] eml, MessageInfo m)
    {
        var from = m.From.Contains('<') ? m.From[(m.From.LastIndexOf('<') + 1)..].TrimEnd('>') : m.From;
        from = new string([.. from.Where(c => c > ' ' && c < 127)]);
        Write($"From {(from.Length == 0 ? "MAILER-DAEMON" : from)} {m.ReceivedUtc.ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}\n");
        Write(m.IsRead ? "Status: RO\nX-Mozilla-Status: 0001\n" : "Status: O\nX-Mozilla-Status: 0000\n");
        int i = 0;
        while (i < eml.Length)
        {
            int e = Array.IndexOf(eml, (byte)'\n', i);
            int end = e < 0 ? eml.Length : e, len = end - i;
            if (len > 0 && eml[end - 1] == '\r') len--;
            var line = eml.AsSpan(i, len);
            if (IsSeparator(line)) output.WriteByte((byte)'>');
            output.Write(line); output.WriteByte((byte)'\n');
            i = end + 1;
        }
        output.WriteByte((byte)'\n');
    }

    static bool IsSeparator(ReadOnlySpan<byte> l) => l.TrimStart((byte)'>').StartsWith("From "u8);
    void Write(string s) => output.Write(Encoding.ASCII.GetBytes(s));

    /// <summary>Counts messages by reading the finished file back.</summary>
    public static int Count(string path)
    {
        using var r = new StreamReader(path, Encoding.Latin1);
        int n = 0; bool blank = true;
        while (r.ReadLine() is { } l) { if (blank && l.StartsWith("From ", StringComparison.Ordinal)) n++; blank = l.Length == 0; }
        return n;
    }
}

public static class Csv
{
    public const string Header = "Folder,Received (UTC),Sent (UTC),From,To,Subject,Read,Has attachments,Message ID";
    public static string Row(MessageInfo m) => string.Join(",", new[] { m.FolderPath, m.ReceivedUtc.ToString("yyyy-MM-dd HH:mm:ss"), m.SentUtc.ToString("yyyy-MM-dd HH:mm:ss"),
        m.From, m.To, m.Subject, m.IsRead ? "Yes" : "No", m.HasAttachments ? "Yes" : "No", m.MessageId ?? "" }.Select(Cell));

    // Text from strangers must not run as a formula when the list is opened in Excel.
    public static string Cell(string s)
    {
        s = s.Replace("\r", " ").Replace("\n", " ");
        if (s.Length > 0 && "=+-@\t".Contains(s[0])) s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
