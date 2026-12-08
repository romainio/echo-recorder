using System.Reflection;
using System.Text.Json;

namespace Echo.App;

/// <summary>
/// i18n table embedded as Assets/strings.json. Backs <c>Api.strings</c> and the
/// tray/notification labels. Lookup falls back to French, then to the raw key.
/// </summary>
public sealed class I18n
{
    private readonly Dictionary<string, Dictionary<string, string>> _table;
    private readonly Func<string> _lang;

    public I18n(Func<string> currentLang)
    {
        _lang = currentLang;
        _table = Load();
    }

    /// <summary>The full {lang: {key: text}} table, for <c>Api.strings</c>.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, string>> Table => _table;

    public string Lang => _lang();

    /// <summary>Translate <paramref name="key"/> in the current UI language.</summary>
    public string T(string key)
    {
        var lang = _lang();
        if (_table.TryGetValue(lang, out var m) && m.TryGetValue(key, out var v)) return v;
        if (_table.TryGetValue("fr", out var fr) && fr.TryGetValue(key, out var vf)) return vf;
        return key;
    }

    /// <summary>
    /// Texts kept in code next to the embedded table. A key already present in Assets/strings.json wins over its entry here.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (string Fr, string En)> Extra =
        new Dictionary<string, (string Fr, string En)>
        {
            ["nf_track_stopped_mic"] = ("Piste micro arrêtée : {0}. L'audio déjà enregistré est conservé.",
                                        "Microphone track stopped: {0}. Audio recorded so far is kept."),
            ["nf_track_stopped_system"] = ("Piste des participants arrêtée : {0}. L'audio déjà enregistré est conservé.",
                                           "Participants track stopped: {0}. Audio recorded so far is kept."),
            ["cause_disk_full"] = ("disque plein", "disk full"),
            ["cause_wav_limit"] = ("taille maximale d'un fichier WAV atteinte (4 Go, environ 6 h)",
                                   "maximum WAV file size reached (4 GB, about 6 h)"),
            ["cause_write_error"] = ("erreur d'écriture du fichier", "file write error"),
            ["nf_failed_purge_notice"] = ("{n} réunion(s) sans transcription : leur audio sera supprimé dans {d} jours (réglage de conservation). Relancez la transcription d'ici là pour la garder.",
                                          "{n} meeting(s) without a transcript: their audio will be deleted in {d} days (retention setting). Retry the transcription before then to keep it."),
            ["nf_ffmpeg_missing"] = ("Import impossible : le composant audio d'Echo (ffmpeg) est introuvable. Réinstallez Echo.",
                                     "Import failed: Echo's audio component (ffmpeg) is missing. Reinstall Echo."),
            ["nf_recordings_dir_refused"] = ("Le dossier d'enregistrement choisi n'est plus accepté (racine de disque, lecteur réseau ou dossier système). Echo utilise son dossier par défaut ; vos réunions précédentes sont restées dans l'ancien dossier. Choisissez un autre dossier dans Paramètres.",
                                             "The chosen recordings folder is no longer accepted (drive root, network drive or system folder). Echo uses its default folder; your earlier meetings are still in the previous folder. Pick another folder in Settings."),
            ["nf_low_disk"] =("Espace disque faible ({0} Go libres) : l'enregistrement risque de s'arrêter.",
                               "Low disk space ({0} GB free): the recording may stop."),
            ["nf_update_sig_refused"] = ("Une mise à jour d'Echo a été refusée : elle n'est pas signée par l'auteur d'Echo. Echo reste dans sa version actuelle. Prévenez la personne qui vous a installé Echo.",
                                         "An Echo update was refused: it is not signed by Echo's author. Echo stays on its current version. Tell the person who set up Echo for you."),
        };

    /// <summary>
    /// User text for a "[Echo.Audio.Stop] &lt;track&gt; &lt;code&gt;" event (a track stopped on a
    /// write failure), or null when <paramref name="msg"/> is not one.
    /// </summary>
    public string? TrackStopMessage(string msg)
    {
        const string Prefix = "[Echo.Audio.Stop] ";
        if (!msg.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        var parts = msg[Prefix.Length..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var track = parts.Length > 0 && parts[0] == "system" ? "system" : "mic";
        var code = parts.Length > 1 ? parts[1].Trim() : "write_error";
        var causeKey = "cause_" + code;
        var cause = T(causeKey);
        if (cause == causeKey) cause = T("cause_write_error");
        return string.Format(T("nf_track_stopped_" + track), cause);
    }

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        var table = LoadEmbedded();
        foreach (var (key, (fr, en)) in Extra)
        {
            if (!table.TryGetValue("fr", out var f)) table["fr"] = f = new();
            if (!table.TryGetValue("en", out var e)) table["en"] = e = new();
            f.TryAdd(key, fr);
            e.TryAdd(key, en);
        }
        return table;
    }

    private static Dictionary<string, Dictionary<string, string>> LoadEmbedded()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            // Resource name = "<default-namespace>.Assets.strings.json" → find by suffix.
            var name = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("strings.json", StringComparison.OrdinalIgnoreCase));
            if (name is not null)
            {
                using var s = asm.GetManifestResourceStream(name)!;
                var doc = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(s);
                if (doc is not null) return doc;
            }
        }
        catch (Exception ex) { Log.Error("i18n load failed", ex); }
        return new() { ["fr"] = new(), ["en"] = new() };
    }
}
