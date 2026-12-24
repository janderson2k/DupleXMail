using System.Text;

namespace DupleXMail.Core;

public static class SafeNames
{
    static readonly HashSet<char> Bad = [.. "<>:\"/\\|?*"];
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

    /// <summary>Makes text from an email or mailbox safe to use as one file or folder name.</summary>
    public static string Clean(string? text, string fallback, int max = 80)
    {
        var sb = new StringBuilder();
        foreach (var c in text ?? "") sb.Append(Bad.Contains(c) || char.IsControl(c) ? '-' : c);
        var s = sb.ToString().Trim();
        if (s.Length > max) s = s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];
        s = s.TrimEnd('.', ' ');
        if (s.Length == 0) s = fallback;
        return Reserved.Contains(s.Split('.')[0].TrimEnd()) ? "_" + s : s;
    }

    /// <summary>Returns name, or "name (2)" and so on if it is taken.</summary>
    public static string Unique(string name, ISet<string> used)
    {
        var n = name;
        for (int i = 2; !used.Add(n); i++) n = $"{name} ({i})";
        return n;
    }
}
