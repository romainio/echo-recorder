using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Echo.Core.Storage;

/// <summary>
/// The meeting subject stays in the folder name. A Teams
/// meeting folder is created under the time only ("yyyyMMdd - HHhMM - Reunion") so that the
/// audio starts without waiting for Teams; it takes the subject in its name once nothing
/// writes in it any more (after the stop, or when the startup recovery repairs a killed
/// capture). The date and the time never change.
/// Any failure (a file still open, a sync client or an antivirus holding a file, a path too
/// long, the target taken meanwhile) keeps the original name: one log line, no notification.
/// </summary>
public static class SessionFolderRename
{
    /// <summary>Tries of the rename: a sync client or an antivirus often holds a file for a moment.</summary>
    public const int Attempts = 3;

    /// <summary>Pause between two tries. Worst case added to a stop: (Attempts - 1) x Pause = 0.5 s.</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    // Only the time-only name of a Teams meeting is ever renamed. A physical meeting
    // ("Reunion physique"), an import or a folder that already carries a name never matches.
    private static readonly Regex Placeholder = new(
        @"^(\d{8}) - (\d{2})h(\d{2}) - Reunion(?: \(\d+\))?$",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    // Old full path -> new full path, for whoever still holds the old one (the page).
    private static readonly ConcurrentDictionary<string, string> Moves = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The current path of a folder this process renamed; <paramref name="path"/> otherwise.</summary>
    public static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        string cur;
        try { cur = Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch { return path; }
        bool moved = false;
        for (int i = 0; i < 4 && Moves.TryGetValue(cur, out var next); i++) { cur = next; moved = true; }
        return moved ? cur : path;
    }

    /// <summary>
    /// <see cref="Resolve"/> for a path that may also be a file or a subfolder INSIDE a renamed
    /// folder (a capture, a note file, the CR the page still shows under the old path): the
    /// renamed ancestor is replaced, the rest of the path is kept. Unknown paths are returned
    /// unchanged. The caller still checks that the result lies under the recordings folder.
    /// </summary>
    public static string ResolveInside(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Moves.IsEmpty) return path;
        string full;
        try { full = Path.GetFullPath(path).TrimEnd('\\', '/'); }
        catch { return path; }
        // A session folder holds files and one level of subfolders: three levels up is enough.
        var cur = full;
        for (int up = 0; up < 4 && !string.IsNullOrEmpty(cur); up++)
        {
            if (Moves.ContainsKey(cur))
            {
                var moved = Resolve(cur);
                return moved + full.Substring(cur.Length);
            }
            try { cur = Path.GetDirectoryName(cur) ?? ""; }
            catch { return path; }
        }
        return path;
    }

    /// <summary>Date and time of a time-only Teams meeting folder; false for any other name.</summary>
    public static bool TryParsePlaceholder(string folderName, out DateTime stamp)
    {
        stamp = default;
        Match m;
        try { m = Placeholder.Match(folderName ?? ""); }
        catch (RegexMatchTimeoutException) { return false; }
        if (!m.Success) return false;
        return DateTime.TryParseExact($"{m.Groups[1].Value} {m.Groups[2].Value}{m.Groups[3].Value}", "yyyyMMdd HHmm",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp);
    }

    /// <summary>The name the folder should take, or null when it keeps its name: not a time-only
    /// Teams folder, a physical meeting, or no usable name in meeting.json. The name is the one
    /// meeting.json holds: the Teams subject, or the user's rename made during the recording.</summary>
    public static string? TargetName(string dir)
    {
        var folder = Path.GetFileName(dir.TrimEnd('\\', '/'));
        if (!TryParsePlaceholder(folder, out var stamp)) return null;
        if (IsPhysical(dir)) return null;
        var name = MeetingFile.CurrentNameOf(dir);
        if (StoragePaths.SafeName(name).Length == 0) return null;
        var target = StoragePaths.FolderName(stamp, name, physical: false);
        // A name that is the placeholder itself ("Reunion") would only add " (2)".
        if (string.Equals(target, StoragePaths.FolderName(stamp, "", physical: false), StringComparison.OrdinalIgnoreCase))
            return null;
        return target;
    }

    /// <summary>
    /// Rename <paramref name="dir"/> after its meeting name. Returns the new path, or null when
    /// the folder keeps its name (nothing to do, or a failure, logged). The target is computed
    /// again on each try, so a folder created meanwhile under the same name gives " (2)".
    /// <paramref name="log"/> receives folder references only (<see cref="LogRef"/>), never the name.
    /// </summary>
    public static string? TryRename(string dir, Action<string> log, Action<string, string>? move = null)
    {
        string? targetName;
        string full, parent;
        try
        {
            targetName = TargetName(dir);
            if (targetName is null) return null;
            full = Path.GetFullPath(dir).TrimEnd('\\', '/');
            parent = Path.GetDirectoryName(full)!;
        }
        catch (Exception ex)
        {
            log($"[session] {LogRef.Session(dir)}: folder kept under its time-only name ({ex.GetType().Name})");
            return null;
        }

        move ??= Directory.Move;
        Exception? last = null;
        int tries = 0;
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            if (attempt > 1) Thread.Sleep(Pause);
            tries = attempt;
            try
            {
                if (!Directory.Exists(full)) { last = new DirectoryNotFoundException(); break; }
                // Same parent, so the same volume: a rename of the folder, never a copy.
                var target = SessionFiles.UniqueDir(Path.Combine(parent, targetName!));
                move(full, target);
                Moves[full] = target;
                try { RebaseSessionJson(target, full); } catch { }
                log($"[session] {LogRef.Session(full)}: folder renamed with the meeting name, now {LogRef.Session(target)}");
                return target;
            }
            catch (PathTooLongException ex) { last = ex; break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { last = ex; }
            catch (Exception ex) { last = ex; break; }
        }
        log($"[session] {LogRef.Session(full)}: folder kept under its time-only name ({last?.GetType().Name ?? "?"}, {tries} {(tries == 1 ? "try" : "tries")})");
        return null;
    }

    private static bool IsPhysical(string dir)
    {
        try
        {
            var p = SessionLayout.Find(dir, SessionLayout.Meeting);
            if (!File.Exists(p)) return false;
            return JsonNode.Parse(File.ReadAllText(p)) is JsonObject o
                   && o["physical"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        }
        catch { return false; }
    }

    /// <summary>session.json keeps absolute paths (out_dir, tracks.*.wav): point them at the new
    /// folder. Nothing reads them; this keeps the file accurate.</summary>
    private static void RebaseSessionJson(string newDir, string oldDir)
    {
        var p = SessionLayout.Find(newDir, SessionLayout.Session);
        if (!File.Exists(p)) return;
        if (JsonNode.Parse(File.ReadAllText(p)) is not JsonObject o) return;
        bool changed = false;
        string? Rebase(string? s)
        {
            if (s is null) return null;
            if (string.Equals(s.TrimEnd('\\', '/'), oldDir, StringComparison.OrdinalIgnoreCase)) return newDir;
            if (s.StartsWith(oldDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return newDir + s.Substring(oldDir.Length);
            return null;
        }
        if (o["out_dir"] is JsonValue od && od.TryGetValue<string>(out var outDir) && Rebase(outDir) is { } nd)
        {
            o["out_dir"] = nd; changed = true;
        }
        if (o["tracks"] is JsonObject tracks)
        {
            foreach (var kv in tracks.ToList())
            {
                if (kv.Value is JsonObject t && t["wav"] is JsonValue w && w.TryGetValue<string>(out var wav)
                    && Rebase(wav) is { } nw)
                {
                    t["wav"] = nw; changed = true;
                }
            }
        }
        if (!changed) return;
        var tmp = p + ".tmp";
        File.WriteAllText(tmp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, p, overwrite: true);
    }
}
