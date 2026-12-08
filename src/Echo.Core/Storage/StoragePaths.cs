using System.Text;

namespace Echo.Core.Storage;

/// <summary>
/// Resolves every on-disk location.
/// Settings/secret live under %APPDATA%\Echo; recordings/logs/webview under
/// %LOCALAPPDATA%\Echo. The recordings root can be overridden by settings.
/// </summary>
public sealed class StoragePaths
{
    private readonly Func<string?> _recordingsOverride;

    /// <param name="appDataRoot">Stand-in for %APPDATA%, TESTS ONLY. Without this seam a test
    /// cannot redirect the store: <see cref="Environment.GetFolderPath"/> asks Windows and
    /// ignores the APPDATA variable, so a test that only sets APPDATA would read and write
    /// the developer's own settings.json.</param>
    /// <param name="localAppDataRoot">Same, for %LOCALAPPDATA% (recordings, logs).</param>
    public StoragePaths(Func<string?>? recordingsOverride = null,
                        string? appDataRoot = null, string? localAppDataRoot = null)
    {
        var appData = appDataRoot;
        if (string.IsNullOrEmpty(appData))
            appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(appData))
            appData = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = localAppDataRoot;
        if (string.IsNullOrEmpty(local))
            local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local)) local = appData;

        SettingsDir = Path.Combine(appData, EchoConstants.AppName);
        DataDir = Path.Combine(local, EchoConstants.AppName);
        _recordingsOverride = recordingsOverride ?? (() => null);
    }

    public string SettingsDir { get; }
    public string DataDir { get; }

    public string SettingsFile => Path.Combine(SettingsDir, "settings.json");
    public string SecretBin => Path.Combine(SettingsDir, "secret.bin");
    public string SecretTxt => Path.Combine(SettingsDir, "secret.txt");
    /// <summary>DPAPI-encrypted Google AI Studio (Gemini) key, kept in a separate file
    /// so the existing Mistral secret.bin is never touched.</summary>
    public string SecretGoogleBin => Path.Combine(SettingsDir, "secret_google.bin");
    /// <summary>DPAPI-encrypted Cloudflare Workers AI token (separate file, same scheme).</summary>
    public string SecretCloudflareBin => Path.Combine(SettingsDir, "secret_cloudflare.bin");
    /// <summary>DPAPI-encrypted OpenRouter API key (separate file, same scheme).</summary>
    public string SecretOpenRouterBin => Path.Combine(SettingsDir, "secret_openrouter.bin");

    public string ContactsFile => Path.Combine(DataDir, "contacts.json");
    public string WebViewDir => Path.Combine(DataDir, "webview");
    public string LogFile => Path.Combine(DataDir, "echo.log");

    /// <summary>Diagnostics sink (echo.log); set by the composition root.</summary>
    public Action<string>? Log { get; set; }

    private string? _lastRefused;

    /// <summary>
    /// The recordings root. The stored value (settings.json) is validated HERE, where every
    /// consumer reads it, and not only in the folder picker: a hand-edited, restored or old
    /// settings file pointing at Documents, the Desktop, a drive root, a relative path or a
    /// network drive would otherwise anchor the migration, the purge of the tracks and the
    /// recovery to that folder at every start. Such a value is ignored (default folder) and
    /// logged once, without the path.
    /// </summary>
    public string RecordingsDir
    {
        get
        {
            var def = Path.Combine(DataDir, "recordings");
            var o = _recordingsOverride();
            if (string.IsNullOrWhiteSpace(o)) return def;
            var why = RefusalReason(o!);
            if (why is null) return o!;
            if (!string.Equals(_lastRefused, o, StringComparison.Ordinal))
            {
                _lastRefused = o;
                Log?.Invoke($"[storage] recordings_dir ignored ({why}): the default folder is used.");
            }
            return def;
        }
    }

    /// <summary>True when a recordings folder is stored in the settings and refused: the default
    /// folder is in use although the user chose another one. The host tells the user at startup,
    /// since the meetings kept in the refused folder are no longer listed.</summary>
    public bool RecordingsDirRefused
    {
        get
        {
            var o = _recordingsOverride();
            return !string.IsNullOrWhiteSpace(o) && RefusalReason(o!) is not null;
        }
    }

    private static string? RefusalReason(string dir)
    {
        bool qualified;
        try { qualified = Path.IsPathFullyQualified(dir); } catch { qualified = false; }
        if (!qualified) return "not an absolute path";
        if (IsUnsafeRecordingsRoot(dir)) return "drive root, network or system/user folder";
        return null;
    }

    /// <summary>Drive type of a root ("Z:\"); a seam for the tests.</summary>
    public static Func<string, DriveType> DriveTypeOf { get; set; } = DefaultDriveTypeOf;

    public static DriveType DefaultDriveTypeOf(string root)
    {
        try { return new DriveInfo(root).DriveType; } catch { return DriveType.Unknown; }
    }

    public void EnsureBaseDirs()
    {
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(RecordingsDir);
    }

    /// <summary>
    /// Session folder name: "{yyyyMMdd - HHhmm} - {safeName}".
    /// Physical meetings default to "Reunion physique".
    /// </summary>
    public string SessionFolderName(DateTime local, string? meetingName, bool physical)
        => FolderName(local, meetingName, physical);

    /// <summary>Same rule as <see cref="SessionFolderName"/>, for callers without a StoragePaths
    /// (the startup recovery renames a recovered folder with it).</summary>
    public static string FolderName(DateTime local, string? meetingName, bool physical)
    {
        var stamp = $"{local:yyyyMMdd} - {local:HH}h{local:mm}";
        var name = SafeName(meetingName);
        if (string.IsNullOrEmpty(name)) name = physical ? "Reunion physique" : "Reunion";
        return $"{stamp} - {name}";
    }

    /// <summary>True when <paramref name="dir"/> must not become the recordings root: a drive root,
    /// a network path, the user profile or one of its main folders, Windows or Program Files.
    /// Every path guard and clean-up is anchored to that root, so it has to be a folder of its own.</summary>
    public static bool IsUnsafeRecordingsRoot(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return true;
        string full;
        try { full = Path.GetFullPath(dir).TrimEnd('\\', '/'); }
        catch { return true; }
        if (full.StartsWith(@"\\", StringComparison.Ordinal) || full.Length <= 2) return true;   // UNC, "C:"
        // A mapped network drive (Z:\Echo) is a network path too.
        try
        {
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && DriveTypeOf(root) == DriveType.Network) return true;
        }
        catch { return true; }
        var sf = new[]
        {
            Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.System,
        };
        var banned = sf.Select(Environment.GetFolderPath)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"))
            .Append(Environment.GetEnvironmentVariable("OneDrive") ?? "")
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.TrimEnd('\\', '/'));
        return banned.Any(b => string.Equals(b, full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Sanitise a meeting name for use in a folder name.</summary>
    public static string SafeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        // Cut between text elements, format and C1 characters removed, device names
        // neutralised (FileNameText).
        return FileNameText.Clean(raw, 50, collapseWhitespace: false);
    }
}
