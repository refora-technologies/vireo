using System.IO;
using System.Text.Json;

namespace Spectra.Services;

/// <summary>How many times something was used, and when last.</summary>
public sealed record Use(int Count, DateTime Last);

/// <summary>What Spectra learned from use, as a file: launches per app, and the sites already offered as apps.</summary>
public sealed record LearnedFile(Dictionary<string, Use>? Uses, List<string>? Offered);

/// <summary>
/// What Spectra learns from real use, beyond history: how often (and how lately) each app was opened, for "Order by use",
/// and which sites were already offered as apps, so each is offered once. Kept in learned.json in the profile folder, on
/// this computer only; private windows never write to it. "Clear what Spectra learned" in Settings empties it.
/// </summary>
public sealed class UseMemory
{
    private const int MaxUses = 500;
    private readonly string? _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Use> _uses = new(StringComparer.Ordinal);
    private readonly HashSet<string> _offered = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    /// <summary>With no path nothing is kept on disk.</summary>
    public UseMemory(string? path)
    {
        _path = path;
        try
        {
            if (path is not null && File.Exists(path) && JsonSerializer.Deserialize<LearnedFile>(File.ReadAllText(path)) is { } f)
            {
                foreach (var (k, v) in f.Uses ?? []) if (k is not null && v is { Count: > 0 }) _uses[k] = v;
                foreach (var h in f.Offered ?? []) if (!string.IsNullOrWhiteSpace(h)) _offered.Add(h);
            }
        }
        catch { /* a damaged file starts empty */ }
    }

    /// <summary>One more use of something ("app:youtube").</summary>
    public void Note(string key, DateTime? at = null)
    {
        lock (_lock)
        {
            var now = at ?? DateTime.UtcNow;
            _uses[key] = _uses.TryGetValue(key, out var u) ? new Use(u.Count + 1, now) : new Use(1, now);
            if (_uses.Count > MaxUses)
                foreach (var old in _uses.OrderBy(kv => kv.Value.Last).Take(_uses.Count - MaxUses).Select(kv => kv.Key).ToList()) _uses.Remove(old);
        }
        Save();
    }

    public Use? Find(string key) { lock (_lock) return _uses.GetValueOrDefault(key); }

    /// <summary>How much something is used, as a frecency (0 when never).</summary>
    public double Score(string key, DateTime nowUtc)
    {
        lock (_lock) return _uses.TryGetValue(key, out var u) ? Frecency.Score(u.Count, u.Last, nowUtc) : 0;
    }

    public bool WasOffered(string site) { lock (_lock) return _offered.Contains(Frecency.Site(site)); }

    public void MarkOffered(string site)
    {
        lock (_lock) if (!_offered.Add(Frecency.Site(site))) return;
        Save();
    }

    public bool IsEmpty { get { lock (_lock) return _uses.Count == 0 && _offered.Count == 0; } }

    /// <summary>Forgets everything learned.</summary>
    public void Clear()
    {
        lock (_lock) { _uses.Clear(); _offered.Clear(); }
        Save();
    }

    private void Save()
    {
        Changed?.Invoke();
        if (_path is null) return;
        string json;
        lock (_lock) json = JsonSerializer.Serialize(new LearnedFile(new(_uses), [.. _offered]));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".tmp", json);
            File.Move(_path + ".tmp", _path, overwrite: true);
        }
        catch { /* the next change tries again */ }
    }
}
