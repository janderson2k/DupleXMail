using System.Text;

namespace DupleXMail.Core;

/// <summary>Older Outlook versions wrap an email's HTML inside RTF ([MS-OXRTFEX]). This takes it back out.</summary>
static class RtfBody
{
    static RtfBody() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    struct State { public bool Skip, Hide, Tag, Fonts; public int Font, Uc; }
    static readonly HashSet<string> Dropped = ["colortbl", "stylesheet", "info", "pict", "header", "footer", "listtable", "listoverridetable", "generator", "object", "mhtmltag"];

    /// <summary>Returns the HTML or the plain text inside, or neither if the message really was written as rich text.</summary>
    public static (string? Html, string? Text) Unwrap(string rtf)
    {
        var start = rtf[..Math.Min(rtf.Length, 600)];
        bool html = start.Contains("\\fromhtml1"), text = start.Contains("\\fromtext");
        if (!html && !text) return (null, null);
        var body = Read(rtf, html);
        return html ? (body, null) : (null, body);
    }

    static string Read(string r, bool html)
    {
        var sb = new StringBuilder(); var bytes = new List<byte>(); var stack = new Stack<State>(); var fonts = new Dictionary<int, int>();
        var s = new State { Uc = 1 }; int ansi = 1252, fontNow = 0, i = 0, swallow = 0; bool star = false;
        bool Shown() => !s.Skip && !s.Fonts && (s.Tag || !s.Hide);
        void Flush() { if (bytes.Count == 0) return; sb.Append(Page(fonts.GetValueOrDefault(s.Font, ansi)).GetString([.. bytes])); bytes.Clear(); }
        void Out(string t) { Flush(); if (Shown()) sb.Append(t); }
        while (i < r.Length)
        {
            char c = r[i++];
            if (c == '{') { Flush(); stack.Push(s); star = false; swallow = 0; }
            else if (c == '}') { Flush(); if (stack.Count > 0) s = stack.Pop(); star = false; swallow = 0; }
            else if (c is '\r' or '\n') { }
            else if (c != '\\') { if (swallow > 0) swallow--; else if (Shown()) { if (c < 256) bytes.Add((byte)c); else Out(c.ToString()); } }
            else if (i >= r.Length) break;
            else if (r[i] == '\'')
            {
                if (i + 2 < r.Length && byte.TryParse(r.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b)) { if (swallow > 0) swallow--; else if (Shown()) bytes.Add(b); }
                i += 3;
            }
            else if (!char.IsAsciiLetter(r[i]))
            {
                char k = r[i++];
                if (k == '*') star = true;
                else if (swallow > 0) swallow--;
                else if (k is '\\' or '{' or '}') Out(k.ToString());
                else if (k == '~') Out(html ? "&nbsp;" : "\u00A0");
                else if (k == '_') Out(html ? "&shy;" : "\u00AD");
            }
            else
            {
                int w = i; while (i < r.Length && char.IsAsciiLetter(r[i])) i++;
                var word = r[w..i]; int d = i; if (i < r.Length && r[i] == '-') i++; while (i < r.Length && char.IsAsciiDigit(r[i])) i++;
                int? num = int.TryParse(r.AsSpan(d, i - d), out var v) ? v : null;
                if (i < r.Length && r[i] == ' ') i++;
                switch (word)
                {
                    case "htmltag": Flush(); s.Tag = true; break;
                    case "htmlrtf": Flush(); s.Hide = num != 0; break;
                    case "fonttbl": s.Fonts = true; break;
                    case "ansicpg" when num is { } a: ansi = a; break;
                    case "f" when num is { } f: Flush(); if (s.Fonts) fontNow = f; else s.Font = f; break;
                    case "fcharset" when s.Fonts && Charset(num ?? 0) is { } cp: fonts[fontNow] = cp; break;
                    case "uc": s.Uc = num ?? 1; break;
                    case "u" when num is { } u: Out(((char)(ushort)u).ToString()); swallow = s.Uc; break;
                    case "bin": i += Math.Max(0, num ?? 0); break;
                    case "par": case "line": Out("\r\n"); break;
                    case "tab": Out("\t"); break;
                    case "lquote": Out(html ? "&lsquo;" : "\u2018"); break;
                    case "rquote": Out(html ? "&rsquo;" : "\u2019"); break;
                    case "ldblquote": Out(html ? "&ldquo;" : "\u201C"); break;
                    case "rdblquote": Out(html ? "&rdquo;" : "\u201D"); break;
                    case "bullet": Out(html ? "&bull;" : "\u2022"); break;
                    case "endash": Out(html ? "&ndash;" : "\u2013"); break;
                    case "emdash": Out(html ? "&mdash;" : "\u2014"); break;
                    default: if (star || Dropped.Contains(word)) { Flush(); s.Skip = true; } break;
                }
                star = false;
            }
        }
        Flush();
        return sb.ToString();
    }

    static Encoding Page(int cp) { try { return Encoding.GetEncoding(cp); } catch (Exception e) when (e is ArgumentException or NotSupportedException) { return Encoding.GetEncoding(1252); } }
    static int? Charset(int c) => c switch { 0 => 1252, 128 => 932, 129 => 949, 134 => 936, 136 => 950, 161 => 1253, 162 => 1254, 163 => 1258, 177 => 1255, 178 => 1256, 186 => 1257, 204 => 1251, 222 => 874, 238 => 1250, _ => null };
}
