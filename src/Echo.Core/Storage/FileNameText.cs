using System.Globalization;
using System.Text;

namespace Echo.Core.Storage;

/// <summary>
/// One rule for turning a meeting title into a piece of a Windows file or folder name:
/// characters Windows forbids, control characters (C0 and C1) and format
/// characters (Unicode Cf: direction overrides and isolates, zero-width characters) are
/// removed; the cut is made between text elements, never inside an emoji or a combined
/// letter; a name starting with a reserved device name (CON, NUL, COM1...) gets a "_" prefix.
/// </summary>
public static class FileNameText
{
    private const string Forbidden = "<>:\"/|?*\\";

    private static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Clean <paramref name="raw"/>, keep at most <paramref name="max"/> UTF-16 units.</summary>
    public static string Clean(string? raw, int max, bool collapseWhitespace)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            if (Forbidden.IndexOf(c) >= 0 || char.IsControl(c)) continue;
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format) continue;
            sb.Append(c);
        }
        var s = sb.ToString();
        if (collapseWhitespace) s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ");
        s = s.Trim();
        s = CutByTextElement(s, max);
        s = s.TrimEnd(' ', ',', ';', '-', '.');
        return NeutraliseDevice(s);
    }

    /// <summary>The longest prefix of whole text elements that fits in <paramref name="max"/> units.</summary>
    public static string CutByTextElement(string s, int max)
    {
        if (s.Length <= max) return s;
        var e = StringInfo.GetTextElementEnumerator(s);
        int end = 0;
        while (e.MoveNext())
        {
            var next = e.ElementIndex + ((string)e.Current).Length;
            if (next > max) break;
            end = next;
        }
        return s[..end];
    }

    /// <summary>"NUL.rapport" becomes "_NUL.rapport": Windows maps a name whose part before the
    /// first dot (trailing spaces ignored) is a device name to that device.</summary>
    public static string NeutraliseDevice(string s)
    {
        if (s.Length == 0) return s;
        var dot = s.IndexOf('.');
        var head = (dot < 0 ? s : s[..dot]).TrimEnd(' ');
        return Devices.Contains(head) ? "_" + s : s;
    }
}
