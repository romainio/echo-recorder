using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Echo.Ai;

/// <summary>
/// Prompt-injection hygiene for the chat prompts (CR, summary, postprocess): every piece of
/// meeting DATA (transcript, partial notes, meeting name, segments, attendee names) travels
/// between explicit tags, and the system prompt states that tagged content is data, never an
/// instruction. A literal opening or closing tag inside the data is neutralised so a
/// participant (or a crafted meeting title or display name) cannot "close" the block and
/// speak to the model.
/// </summary>
public static class PromptData
{
    /// <summary>Longest display name kept in a prompt or a transcription bias. Real names are
    /// far shorter; a longer one is a pasted paragraph, not a name.</summary>
    public const int MaxNameLength = 80;

    /// <summary>"&lt;tag&gt;\n…\n&lt;/tag&gt;" with any &lt;tag&gt; / &lt;/tag&gt; inside the content defused.</summary>
    public static string Wrap(string tag, string? content)
        => $"<{tag}>\n{Defuse(tag, content)}\n</{tag}>";

    /// <summary>Single-line variant for short values (meeting name).</summary>
    public static string Inline(string tag, string? content)
        => $"<{tag}>{Defuse(tag, (content ?? "").Replace('\r', ' ').Replace('\n', ' '))}</{tag}>";

    /// <summary>
    /// A display name (Teams roster, speaker label) made safe to quote in a prompt: control
    /// characters, invisible format characters (bidi overrides, zero-width) and line or
    /// paragraph separators become spaces, angle brackets are dropped (no tag can be forged),
    /// runs of whitespace collapse, and the result is capped at <see cref="MaxNameLength"/>.
    /// </summary>
    public static string CleanName(string? name)
    {
        var sb = new StringBuilder((name ?? "").Length);
        foreach (var c in name ?? "")
        {
            if (c is '<' or '>') continue;
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            bool unsafeChar = char.IsControl(c) || cat is UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
            sb.Append(unsafeChar ? ' ' : c);
        }
        var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        if (s.Length > MaxNameLength)
        {
            int cut = char.IsHighSurrogate(s[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength;
            s = s[..cut].TrimEnd();
        }
        return s;
    }

    /// <summary>Cleaned, non-empty, de-duplicated names, in their original order.</summary>
    public static List<string> CleanNames(IEnumerable<string>? names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var outp = new List<string>();
        foreach (var n in names ?? Array.Empty<string>())
        {
            var c = CleanName(n);
            if (c.Length > 0 && seen.Add(c)) outp.Add(c);
        }
        return outp;
    }

    /// <summary>The attendee list as one data tag ("&lt;attendees&gt;A, B&lt;/attendees&gt;"),
    /// or <paramref name="whenEmpty"/> when no usable name remains.</summary>
    public static string Attendees(IEnumerable<string>? names, string whenEmpty)
    {
        var clean = CleanNames(names);
        return clean.Count == 0 ? whenEmpty : Inline("attendees", string.Join(", ", clean));
    }

    /// <summary>Neutralise every &lt;tag …&gt; / &lt;/tag …&gt; of <paramref name="tag"/> inside the
    /// data. The match never crosses a line break, so it cannot swallow whole lines of transcript;
    /// a tag whose "&gt;" sits on a later line still loses its opening "&lt;", so it cannot be read
    /// as a tag.</summary>
    private static string Defuse(string tag, string? content)
    {
        var t = Regex.Escape(tag);
        var s = Regex.Replace(content ?? "", $@"<[ \t]*(/?)[ \t]*{t}\b[^>\r\n]*>", "[$1" + tag + "]", RegexOptions.IgnoreCase);
        return Regex.Replace(s, $@"<[ \t]*(/?)[ \t]*{t}\b", "[$1" + tag, RegexOptions.IgnoreCase);
    }
}
