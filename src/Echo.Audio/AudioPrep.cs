namespace Echo.Audio;

/// <summary>
/// ffmpeg resolution for the app's audio clips (Echo.App Bridge.AudioClip). The
/// transcription-side preparation (resample, silence trim, mixdown) lives in
/// Echo.Ai.AudioPrep.
/// </summary>
public static class AudioPrep
{
    private static volatile string? _ffmpegCache;

    /// <summary>
    /// ffmpeg.exe, resolved in the same order as Echo.Ai.AudioPrep.ResolveFfmpeg: the
    /// bundled &lt;appdir&gt;\bin\ffmpeg.exe first, then the PATH. Null if neither exists.
    /// Only a FOUND path is cached (and re-checked): a miss is never memorised, so an
    /// ffmpeg installed while the app runs is picked up on the next call.
    /// </summary>
    public static string? ResolveFfmpeg()
    {
        var cached = _ffmpegCache;
        if (cached is not null && File.Exists(cached)) return cached;
        _ffmpegCache = null;

        try
        {
            string local = Path.Combine(AppContext.BaseDirectory, "bin", "ffmpeg.exe");
            if (File.Exists(local)) return _ffmpegCache = local;
        }
        catch { /* fall back to PATH */ }

        var found = FindOnPath(Environment.GetEnvironmentVariable("PATH") ?? "");
        return found is null ? null : _ffmpegCache = found;
    }

    /// <summary>ffmpeg.exe in the first ABSOLUTE entry of <paramref name="pathEnv"/> that holds
    /// one. A relative entry (".", "tools") resolves against the current folder, which can be a
    /// documents folder: it is skipped.</summary>
    internal static string? FindOnPath(string pathEnv)
    {
        foreach (var raw in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var dir = raw.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(dir)) continue;
                string candidate = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* malformed PATH entry */ }
        }
        return null;
    }
}
