using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Echo.Core.Abstractions;
using Echo.Core.Models;

namespace Echo.Core.Storage;

/// <summary>
/// Loads/saves %APPDATA%\Echo\settings.json. Defaults are the base; the file
/// overrides key-by-key; missing keys back-filled; unknown keys preserved.
/// A read error NEVER silently reverts to defaults: the in-memory values are kept
/// (see Load). Writes are atomic and verified by re-reading the file.
/// </summary>
public sealed class SettingsStore : ISettingsStore
{
    private readonly StoragePaths _paths;
    private readonly object _lock = new();
    private AppSettings _current = new();

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep non-ASCII
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public SettingsStore(StoragePaths paths, Action<string>? log = null)
    {
        _paths = paths;
        // The sink is wired BEFORE the first load, so an unreadable file at startup
        // leaves a line in the log.
        Log = log;
        _current = Load();
    }

    /// <summary>File copy used for the forensic copies of an unreadable file. Seam for tests.</summary>
    internal Action<string, string> CopyFile { get; set; } = (src, dst) => File.Copy(src, dst, overwrite: false);

    // True while the file on disk is unreadable and no copy of it could be made: a write would
    // then destroy the only trace of the user's settings, so Save refuses it.
    private bool _copyPending;

    /// <summary>Diagnostics sink (wired to echo.log by the host). Every write and every
    /// failed read is traced: "the setting did not stick" must be answerable from the log
    /// alone.</summary>
    public Action<string>? Log { get; set; }

    public AppSettings Current
    {
        get { lock (_lock) return _current; }
    }

    /// <summary>
    /// Re-read settings.json. A read that FAILS (unreadable, torn, locked by an indexer or
    /// antivirus for a moment) keeps the values already in memory. Falling back to a fresh
    /// <see cref="AppSettings"/> would reset the in-memory state to defaults, and the next
    /// <see cref="Set"/> would then persist those defaults over the user's file (a chosen
    /// provider silently turning back into "mistral"). Only a genuinely ABSENT file yields
    /// defaults.
    /// </summary>
    public AppSettings Load()
    {
        lock (_lock)
        {
            var loaded = LoadTolerant();
            if (loaded is null)
            {
                // Keep the in-memory values; never downgrade to defaults on a read error.
                Log?.Invoke("[settings] lecture impossible : les valeurs en mémoire sont conservées.");
                return _current;
            }
            _current = MigrateUpdateUrl(MigrateToFreeTier(HealBuiltinTemplateNames(loaded)));
            return _current;
        }
    }

    /// <summary>
    /// Updates come from the latest release of the public repository, the only accepted
    /// source (Updater.RefusedSource). Any other value is replaced by the default URL: an
    /// empty one, a local "…\MAJ\version.json" from a synced SharePoint folder, a repository
    /// URL under a former account name, or a custom https source.
    /// </summary>
    private static AppSettings MigrateUpdateUrl(AppSettings s)
    {
        var url = s.UpdateUrl?.Trim() ?? "";
        if (!url.StartsWith(EchoConstants.TrustedUpdatePrefix, StringComparison.OrdinalIgnoreCase))
            s.UpdateUrl = EchoConstants.DefaultUpdateUrl;
        return s;
    }

    /// <summary>
    /// One-shot model migrations, tracked by models_migration. Applied on every load, in
    /// memory; persisted by the next Save. A gemini provider is left as chosen.
    /// </summary>
    private static AppSettings MigrateToFreeTier(AppSettings s)
    {
        // Migration 2: mistral-large-latest answers 403 on a free key, and a free key gets no
        // quota on mistral-small/medium, so paid models move to the free default
        // ministral-8b-latest. One-shot, so a paid user can pick mistral-small or
        // mistral-large again afterwards.
        if (s.ModelsMigration < 2)
        {
            foreach (var paid in new[] { "mistral-large-latest", "mistral-medium-latest", "mistral-small-latest" })
            {
                if (string.Equals(s.MistralCrModel?.Trim(), paid, StringComparison.OrdinalIgnoreCase)) s.MistralCrModel = EchoConstants.DefaultPostprocessModel;
                if (string.Equals(s.PostprocessModel?.Trim(), paid, StringComparison.OrdinalIgnoreCase)) s.PostprocessModel = EchoConstants.DefaultPostprocessModel;
            }
            s.ModelsMigration = 2;
        }
        // Migration 3: the automatic switch to another provider is off by default. Older
        // settings files hold the previous default (true), a value nobody chose, so it is
        // turned off ONCE; a user who then turns it on in Settings keeps it.
        if (s.ModelsMigration < 3)
        {
            s.AutoFallbackProvider = false;
            s.ModelsMigration = 3;
        }
        return s;
    }

    /// <summary>
    /// Built-in CR templates carry app-provided names ("Détaillé"/"Synthèse"). Older
    /// settings files may hold them with a mangled encoding (double UTF-8/CP1252 round-trip,
    /// e.g. "Détaillé" stored as "DÃƒÂ©taillÃƒÂ©"). Re-assert the canonical name by Id on
    /// every load so existing installs self-heal; user templates are left untouched.
    /// </summary>
    private static AppSettings HealBuiltinTemplateNames(AppSettings s)
    {
        try
        {
            if (s.CrTemplates is { Count: > 0 })
            {
                var canon = CrTemplate.Defaults().ToDictionary(t => t.Id, t => t.Name);
                foreach (var t in s.CrTemplates)
                    if (t.Builtin && !string.IsNullOrEmpty(t.Id) && canon.TryGetValue(t.Id, out var name))
                        t.Name = name;
            }
        }
        catch { /* names are cosmetic; never block load */ }
        return s;
    }

    /// <summary>
    /// Tolerant load (file values over defaults). A single bad or
    /// hand-edited value must NOT reset every preference: on a whole-file deserialize
    /// failure we fall back to a per-key merge over defaults, skipping only the
    /// offending key(s).
    /// </summary>
    /// <returns>The loaded settings, defaults when the file does not exist yet, or
    /// <c>null</c> when the file exists but could not be read/parsed: the caller then
    /// keeps whatever is already in memory rather than reverting the user's choices.</returns>
    private AppSettings? LoadTolerant()
    {
        if (!File.Exists(_paths.SettingsFile)) return new AppSettings();

        JsonObject? fileObj = null;
        try
        {
            fileObj = JsonNode.Parse(ReadShared(_paths.SettingsFile)) as JsonObject;
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[settings] échec de lecture de settings.json : {ex.GetType().Name}");
            BackupUnreadable();
            return null;
        }
        if (fileObj is null)
        {
            Log?.Invoke("[settings] fichier présent mais illisible (JSON non conforme).");
            BackupUnreadable();
            return null;
        }

        // Fast path: the whole file deserialises (missing keys back-filled by defaults).
        try
        {
            var loaded = fileObj.Deserialize<AppSettings>(Opts);
            if (loaded is not null) return loaded;
        }
        catch { /* fall through to the per-key merge */ }

        var merged = JsonSerializer.SerializeToNode(new AppSettings(), Opts)!.AsObject();
        foreach (var kv in fileObj.ToList())
        {
            var backup = merged.ContainsKey(kv.Key) ? merged[kv.Key]?.DeepClone() : null;
            bool had = merged.ContainsKey(kv.Key);
            merged[kv.Key] = kv.Value?.DeepClone();
            try { _ = merged.Deserialize<AppSettings>(Opts); }
            catch
            {
                if (had) merged[kv.Key] = backup; else merged.Remove(kv.Key);
            }
        }
        try { return merged.Deserialize<AppSettings>(Opts) ?? new AppSettings(); }
        catch { return new AppSettings(); }
    }

    /// <summary>Open the file with the widest possible sharing: an indexer or antivirus
    /// holding a transient read/write handle must not turn into "settings lost".</summary>
    private static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                                      FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    /// <summary>Keep a copy of a file we could not parse (settings.bad.json, then
    /// settings.bad-yyyyMMdd-HHmmss.json), so a later "my settings reset themselves" can be
    /// investigated and undone on the actual bytes. Each distinct corruption gets its own copy;
    /// the same bytes read again are not copied twice.
    /// Never throws; when no copy can be made, Save refuses to overwrite the file.</summary>
    private void BackupUnreadable()
    {
        try
        {
            var bytes = File.ReadAllBytes(_paths.SettingsFile);
            foreach (var existing in Directory.EnumerateFiles(_paths.SettingsDir, "settings.bad*.json"))
            {
                try { if (File.ReadAllBytes(existing).AsSpan().SequenceEqual(bytes)) { _copyPending = false; return; } }
                catch { /* unreadable copy: ignore */ }
            }
            // The first copy is settings.bad.json; later distinct ones are timestamped.
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var bad = Path.Combine(_paths.SettingsDir, "settings.bad.json");
            if (File.Exists(bad)) bad = Path.Combine(_paths.SettingsDir, $"settings.bad-{stamp}.json");
            for (int n = 2; File.Exists(bad); n++)
                bad = Path.Combine(_paths.SettingsDir, $"settings.bad-{stamp}-{n}.json");
            CopyFile(_paths.SettingsFile, bad);
            _copyPending = false;
            Log?.Invoke($"[settings] copie du fichier illisible conservée : {Path.GetFileName(bad)}");
        }
        catch (Exception ex)
        {
            _copyPending = File.Exists(_paths.SettingsFile);
            Log?.Invoke($"[settings] copie du fichier illisible impossible ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// Persist the whole model. The write is ATOMIC (temp file + <see cref="File.Move(string,string,bool)"/>),
    /// so the processing thread never loads a half-written file: a reader always sees either
    /// the old or the new file.
    /// </summary>
    public void Save(AppSettings settings)
    {
        lock (_lock)
        {
            if (_copyPending)
            {
                // The file on disk could not be read nor copied: retry the copy, and refuse to
                // overwrite the only trace of the user's settings while it fails.
                BackupUnreadable();
                if (_copyPending)
                {
                    Log?.Invoke("[settings] écriture refusée : settings.json illisible et non sauvegardé.");
                    throw new IOException("settings.json is unreadable and could not be backed up; not overwritten.");
                }
            }
            _current = settings;
            Directory.CreateDirectory(_paths.SettingsDir);
            var json = JsonSerializer.Serialize(_current, Opts);
            var tmp = _paths.SettingsFile + ".tmp";
            try
            {
                File.WriteAllText(tmp, json);
                File.Move(tmp, _paths.SettingsFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Log?.Invoke($"[settings] ÉCHEC d'écriture de settings.json : {ex.GetType().Name}");
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    /// <summary>Set one key by JSON name and persist (Api.set_setting). The value is read
    /// back from disk right after the write and traced: a preference that does not stick is
    /// then visible in echo.log at the moment of the click.</summary>
    public void Set(string jsonKey, object? value)
    {
        lock (_lock)
        {
            var node = JsonSerializer.SerializeToNode(_current, Opts)!.AsObject();
            node[jsonKey] = value is null ? null : JsonSerializer.SerializeToNode(value, Opts);
            _current = node.Deserialize<AppSettings>(Opts) ?? _current;
            Save(_current);
            VerifyOnDisk(jsonKey);
        }
    }

    /// <summary>Mutate a clone of the current settings under the lock, then persist it
    /// atomically. Readers holding the previous <see cref="Current"/> instance never see a
    /// half-applied change, and two concurrent bridge calls cannot lose an update.</summary>
    public void Update(Action<AppSettings> mutate)
    {
        lock (_lock)
        {
            var clone = JsonSerializer.SerializeToNode(_current, Opts)!.Deserialize<AppSettings>(Opts) ?? new AppSettings();
            mutate(clone);
            Save(clone);
        }
    }

    /// <summary>Re-read the file and confirm the key holds what we just wrote.</summary>
    private void VerifyOnDisk(string jsonKey)
    {
        if (Log is null) return;
        try
        {
            var wanted = JsonSerializer.SerializeToNode(_current, Opts)!.AsObject()[jsonKey]?.ToJsonString() ?? "null";
            var onDisk = (JsonNode.Parse(ReadShared(_paths.SettingsFile)) as JsonObject)?[jsonKey]?.ToJsonString() ?? "null";
            Log(wanted == onDisk
                ? $"[settings] {jsonKey} = {(PersonalKeys.Contains(jsonKey) ? "(masqué)" : Short(onDisk))} (vérifié sur disque)"
                : $"[settings] ANOMALIE {jsonKey} : la valeur relue diffère de celle écrite");
        }
        catch (Exception ex) { Log($"[settings] {jsonKey} : relecture de contrôle impossible ({ex.GetType().Name})"); }
    }

    /// <summary>Settings that hold personal or client data: logged by name only (logs end up in bug reports).</summary>
    private static readonly HashSet<string> PersonalKeys = new(StringComparer.Ordinal)
    {
        "user_name", "user_email", "flags", "cr_templates", "recordings_dir", "cloudflare_account_id",
    };

    private static string Short(string v) => v.Length <= 120 ? v : v[..120] + "…";
}
