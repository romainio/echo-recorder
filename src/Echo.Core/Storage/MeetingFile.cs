using System.Text.Json;
using System.Text.Json.Nodes;

namespace Echo.Core.Storage;

/// <summary>
/// Late fills of a session's meeting.json: the subject and the roster that Teams exposed after
/// the folder was created (the audio starts before the subject is read), or that the
/// watch loop left in meeting_title.txt before a crash. A value already present (a subject read
/// earlier, a user rename) is never replaced, and the file is replaced atomically: a crash
/// leaves the old or the new content, never a truncated file.
/// </summary>
public static class MeetingFile
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// Set the "name" of meeting.json when it is blank and <paramref name="name"/> is not, and
    /// the "roster" when it is missing or empty and <paramref name="roster"/> is not. A missing
    /// meeting.json is created; an unreadable one is left untouched (false). Returns true when
    /// the file was written.
    /// </summary>
    public static bool FillBlanks(string dir, string? name, IReadOnlyList<string>? roster = null)
    {
        name = (name ?? "").Trim();
        bool hasRoster = roster is { Count: > 0 };
        if (name.Length == 0 && !hasRoster) return false;

        var path = SessionLayout.Find(dir, SessionLayout.Meeting);
        JsonObject node;
        if (File.Exists(path))
        {
            try { node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("not an object"); }
            catch { return false; }       // never overwrite a file we cannot read
        }
        else node = new JsonObject();

        bool changed = false;
        if (name.Length > 0 && CurrentName(node).Length == 0)
        {
            node["name"] = name;
            changed = true;
        }
        if (hasRoster && node["roster"] is not JsonArray { Count: > 0 })
        {
            node["roster"] = new JsonArray(roster!.Select(r => (JsonNode?)JsonValue.Create(r)).ToArray());
            changed = true;
        }
        if (!changed) return false;
        WriteAtomic(SessionLayout.ForWrite(dir, SessionLayout.Meeting), node.ToJsonString(Indented));
        return true;
    }

    /// <summary>The subject the Teams watch loop wrote during the call (meeting_title.txt), or "".</summary>
    public static string DetectedTitle(string dir)
    {
        try
        {
            var p = SessionLayout.Find(dir, SessionLayout.MeetingTitle);
            return File.Exists(p) ? File.ReadAllText(p).Trim() : "";
        }
        catch { return ""; }
    }

    /// <summary>The "name" of meeting.json, trimmed; "" when absent or unreadable.</summary>
    public static string CurrentNameOf(string dir)
    {
        try
        {
            var p = SessionLayout.Find(dir, SessionLayout.Meeting);
            if (!File.Exists(p)) return "";
            return JsonNode.Parse(File.ReadAllText(p)) is JsonObject o && o["name"] is JsonValue v
                   && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        }
        catch { return ""; }
    }

    private static string CurrentName(JsonObject node)
    {
        try { return (node["name"]?.GetValue<string>() ?? "").Trim(); }
        catch { return "?"; }             // a non-string name is not blank: leave it alone
    }

    private static void WriteAtomic(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
