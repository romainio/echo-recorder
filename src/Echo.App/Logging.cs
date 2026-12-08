using System.IO;

namespace Echo.App;

/// <summary>
/// Minimal file logger → %LOCALAPPDATA%\Echo\echo.log (rotates at 2 MB → echo.log.1).
/// A tray app has no console, so unhandled exceptions
/// are logged here for post-mortem of startup crashes.
/// Every line goes through <see cref="Echo.Core.Storage.LogRef.Scrub"/> (a session folder
/// name keeps its time stamp only), and a rotated file older than <see cref="BackupMaxAge"/>
/// is deleted: the log travels with bug reports and must not keep months of meetings.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;
    private const long RotateBytes = 2 * 1024 * 1024;
    /// <summary>Age past which a rotated log (echo.log.1) is deleted.</summary>
    internal static readonly TimeSpan BackupMaxAge = TimeSpan.FromDays(30);

    public static void Init(string logFile)
    {
        _file = logFile;
        try { Directory.CreateDirectory(Path.GetDirectoryName(logFile)!); } catch { }
        PurgeOldBackups(Path.GetDirectoryName(logFile)!, DateTime.UtcNow);
    }

    /// <summary>Delete the rotated logs (echo.log.1, echo.net.log.1) last written more than
    /// <see cref="BackupMaxAge"/> before <paramref name="nowUtc"/>. Returns how many went.</summary>
    internal static int PurgeOldBackups(string dir, DateTime nowUtc)
    {
        int n = 0;
        foreach (var name in new[] { "echo.log.1", "echo.net.log.1" })
        {
            try
            {
                var p = Path.Combine(dir, name);
                if (File.Exists(p) && nowUtc - File.GetLastWriteTimeUtc(p) > BackupMaxAge) { File.Delete(p); n++; }
            }
            catch { /* best effort */ }
        }
        return n;
    }

    /// <summary>Stop writing (tests point the log at a temp file, then detach it).</summary>
    internal static void Close() { lock (Gate) _file = null; }

    public static void Info(string message) => Write("INFO", message);
    public static void Error(string message) => Write("ERROR", message);
    public static void Error(string message, Exception ex) => Write("ERROR", $"{message}: {Describe(ex)}");

    private static readonly System.Text.RegularExpressions.Regex FfmpegCodeRx =
        new(@"(?:exit|code)\s+(-?\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase
                                        | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

    /// <summary>
    /// An exception as it may appear in the log: a provider error gives its type,
    /// HTTP status and attempt count, never the server body (it can quote the transcript or the
    /// prompt); an ffmpeg failure gives its exit code, never ffmpeg's output (paths, file
    /// names); anything else keeps its type and message. Inner exceptions follow the same rule,
    /// then the stack trace (code locations only).
    /// </summary>
    internal static string Describe(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        var e = ex;
        for (int depth = 0; e is not null && depth < 8; depth++, e = e.InnerException)
        {
            if (depth > 0) sb.Append(" ---> ");
            sb.Append(e.GetType().FullName);
            if (e is Echo.Ai.LlmApiException api)
                sb.Append($": HTTP {api.StatusCode}, {api.Attempts} attempt(s) (server message not logged)");
            else if ((e.Message ?? "").Contains("ffmpeg", StringComparison.OrdinalIgnoreCase))
            {
                string code;
                try { var m = FfmpegCodeRx.Match(e.Message!); code = m.Success ? m.Groups[1].Value : "?"; }
                catch { code = "?"; }
                sb.Append($": ffmpeg failure, code {code} (output not logged)");
            }
            else sb.Append(": ").Append(e.Message);
        }
        if (!string.IsNullOrEmpty(ex.StackTrace)) sb.Append(Environment.NewLine).Append(ex.StackTrace);
        return sb.ToString();
    }

    private static void Write(string level, string message)
    {
        if (_file is null) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {Echo.Core.Storage.LogRef.Scrub(message)}{Environment.NewLine}";
        lock (Gate)
        {
            if (TryAppend(_file, line)) return;
            // Primary locked (e.g. another process holds echo.log open) →
            // fall back to a sibling file so log lines are never lost.
            var fallback = Path.Combine(Path.GetDirectoryName(_file)!, "echo.net.log");
            if (!string.Equals(fallback, _file, StringComparison.OrdinalIgnoreCase) && TryAppend(fallback, line))
                _file = fallback;
        }
    }

    private static bool TryAppend(string path, string line)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > RotateBytes)
            {
                var bak = path + ".1";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var w = new StreamWriter(fs);
            w.Write(line);
            return true;
        }
        catch { return false; }
    }
}
