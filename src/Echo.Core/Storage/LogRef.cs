using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Echo.Core.Storage;

/// <summary>
/// Log-safe references. echo.log is kept for months and travels with bug reports: it must
/// never hold a meeting title, a raw Teams window title, a visible file name (they start with
/// the title) or the text of a notification. A session is referred to by the time stamp of its
/// folder name ("20261208-10h30", plus "#2" for a second folder in the same minute); anything
/// else by a short stable hash, so lines about the same item still correlate.
/// </summary>
public static class LogRef
{
    // "yyyyMMdd - HHhmm[ - title][ (n)]", the folder name built by StoragePaths.SessionFolderName.
    private static readonly Regex FolderRx = new(@"^(\d{8}) - (\d{2}h\d{2})(?: - .*?)?(?: \((\d+)\))?$",
        RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1));

    // A session folder name inside free text (exception messages carry full paths). Titles never
    // hold " \ / : (StoragePaths.SafeName), so the name and any path after it run to a double
    // quote, a line break, a closing single quote, a closing guillemet or the end of the text.
    private static readonly Regex InTextRx = new(
        @"(\d{8} - \d{2}h\d{2}) - (?:(?![""\r\n]|'(?=[\s.,;:)]|$)| »).)*",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly HashSet<string> KeptNames = new(StringComparer.OrdinalIgnoreCase)
    {
        SessionLayout.RawTranscript, SessionLayout.LegacySummary, SessionLayout.Notes,
        SessionLayout.MarkerFile, SessionLayout.CapturesDirName, SessionLayout.HiddenDirName,
    };

    /// <summary>Reference of a session folder: its time stamp, never its title.</summary>
    public static string Session(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return "-";
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        if (name.Length == 0) return "-";
        Match m;
        try { m = FolderRx.Match(name); } catch (RegexMatchTimeoutException) { return "dossier#" + Hash(name); }
        if (!m.Success) return "dossier#" + Hash(name);
        var r = $"{m.Groups[1].Value}-{m.Groups[2].Value}";
        return m.Groups[3].Success ? $"{r}#{m.Groups[3].Value}" : r;
    }

    /// <summary>Reference of a file: technical names (mic.wav, meeting.json...) are kept,
    /// anything else (a visible product starts with the meeting title) becomes a hash plus
    /// its extension.</summary>
    public static string File(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "-";
        var name = Path.GetFileName(path.TrimEnd('\\', '/'));
        if (name.Length == 0) return "-";
        if (SessionLayout.IsTechnical(name) || KeptNames.Contains(name)) return name;
        return "fichier#" + Hash(name) + Path.GetExtension(name).ToLowerInvariant();
    }

    /// <summary>Free text (a notification, a title): its length only.</summary>
    public static string Text(string? text) => $"({(text ?? "").Length} car.)";

    /// <summary>Safety net applied to every log line: a session folder name that reached the
    /// line anyway (exception message, third-party text) keeps its time stamp only.</summary>
    public static string Scrub(string? line)
    {
        if (string.IsNullOrEmpty(line)) return line ?? "";
        if (line.IndexOf('h') < 0) return line;
        try { return InTextRx.Replace(line, m => Session(m.Groups[1].Value) + " - …"); }
        catch (RegexMatchTimeoutException) { return "[ligne retirée du journal]"; }
    }

    private static string Hash(string s)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes(s));
        return Convert.ToHexString(h, 0, 4).ToLowerInvariant();
    }
}
