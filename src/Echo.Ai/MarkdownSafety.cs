using System.Text.RegularExpressions;

namespace Echo.Ai;

/// <summary>
/// Model text written to a .md file (minutes, summary) is opened by other Markdown viewers too,
/// some of which load remote images and render raw HTML. The text is neutralised so that no
/// viewer turns it into an image, a link or an HTML tag, while Echo's own reader (which renders
/// only headings, bullets and bold / italic, and escapes everything else) shows it unchanged
/// apart from a space:
///  - "](" becomes "] (": neither an inline link nor an inline image any more;
///  - "![" becomes "! [": no reference-style image;
///  - "&lt;" directly followed by a letter, "/", "!" or "?" gets a space after it: no HTML tag,
///    comment or autolink ("&lt;img", "&lt;/p", "&lt;!--", "&lt;https:"), while "a &lt; 5" is kept.
/// </summary>
public static class MarkdownSafety
{
    private static readonly Regex TagStart = new(@"<(?=[\p{L}/!?])", RegexOptions.CultureInvariant);

    public static string Neutralize(string? text)
    {
        var s = text ?? "";
        s = s.Replace("](", "] (").Replace("![", "! [");
        return TagStart.Replace(s, "< ");
    }
}
