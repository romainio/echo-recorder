using System.Text.Encodings.Web;
using System.Text.Json;
using Echo.Core.Abstractions;

namespace Echo.Core.Storage;

/// <summary>
/// Cross-meeting learned address book (Teams display name → e-mail), stored at
/// %LOCALAPPDATA%\Echo\contacts.json. Teams UI Automation only exposes display
/// names, so each e-mail entered once is remembered and re-applied everywhere.
/// </summary>
public sealed class ContactsStore : IContactsStore
{
    private readonly StoragePaths _paths;
    private readonly object _lock = new();
    private Dictionary<string, string> _map;

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public ContactsStore(StoragePaths paths)
    {
        _paths = paths;
        _map = LoadMap();
    }

    public IReadOnlyDictionary<string, string> All()
    {
        lock (_lock) return new Dictionary<string, string>(_map);
    }

    public string? Get(string displayName)
    {
        lock (_lock) return _map.TryGetValue(displayName, out var e) ? e : null;
    }

    public void Set(string displayName, string? email)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return;
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(email)) _map.Remove(displayName);
            else _map[displayName] = email.Trim();
            SaveMap();
        }
    }

    // True while contacts.json is unreadable and no copy of it could be made: the file is then
    // never overwritten, the address book only lives in memory.
    private bool _copyPending;

    private Dictionary<string, string> LoadMap()
    {
        try
        {
            if (File.Exists(_paths.ContactsFile))
            {
                var json = File.ReadAllText(_paths.ContactsFile);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                       ?? new Dictionary<string, string>();
            }
        }
        catch
        {
            // Keep the unreadable file's bytes aside (contacts.bad-<stamp>.json) so the next
            // save does not replace it with the new entry alone, then start from empty.
            BackupUnreadable();
        }
        return new Dictionary<string, string>();
    }

    private void BackupUnreadable()
    {
        try
        {
            var bytes = File.ReadAllBytes(_paths.ContactsFile);
            foreach (var existing in Directory.EnumerateFiles(_paths.DataDir, "contacts.bad*.json"))
            {
                try { if (File.ReadAllBytes(existing).AsSpan().SequenceEqual(bytes)) return; }
                catch { /* unreadable copy: ignore */ }
            }
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            var bad = Path.Combine(_paths.DataDir, $"contacts.bad-{stamp}.json");
            for (int n = 2; File.Exists(bad); n++) bad = Path.Combine(_paths.DataDir, $"contacts.bad-{stamp}-{n}.json");
            File.Copy(_paths.ContactsFile, bad, overwrite: false);
        }
        catch { _copyPending = true; }
    }

    /// <summary>Atomic write (temp file then move): a crash mid-write never leaves a torn
    /// contacts.json that the next start would discard.</summary>
    private void SaveMap()
    {
        if (_copyPending) return;
        Directory.CreateDirectory(_paths.DataDir);
        var tmp = _paths.ContactsFile + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(_map, Opts));
            File.Move(tmp, _paths.ContactsFile, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }
}
