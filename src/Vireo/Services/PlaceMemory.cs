using System.IO;
using System.Text.Json;

namespace Vireo.Services;

/// <summary>Where you were in one page: how far down (articles), and how far into its video.</summary>
public sealed record Place(string Url, string Title, double Scroll, double Video, double Duration, bool Article, DateTime At);

/// <summary>
/// Per-page memory across visits (beyond the open tabs): the last reading spot in an article and the last time reached in a
/// video, so reopening the same article or video later carries on (as YouTube's own resume does). Kept in places.json in the
/// profile folder, the most recent few hundred only, never for private windows. Also what the start page's "Continue where
/// you left off" row reads: the video that was playing and the article being read, from real visits only.
/// </summary>
public sealed class PlaceMemory
{
    public const int MaxPlaces = 400;
    private readonly Dictionary<string, Place> _places = new(StringComparer.Ordinal);
    private readonly string? _path;
    private readonly Vault? _vault;
    private bool _dirty;
    private readonly object _lock = new();

    /// <param name="vault">The profile's lock: places are written locked (they say what you watch and read).</param>
    public PlaceMemory(string? path, Vault? vault = null)
    {
        _path = path;
        _vault = vault;
        if (path is null) return;
        var list = SafeFile.Read(path, t => JsonSerializer.Deserialize<List<Place>>(t), () => [], vault);
        foreach (var p in list.Where(p => p is not null && SessionStore.Restorable(p.Url)).OrderBy(p => p.At).TakeLast(MaxPlaces))
            _places[Key(p.Url)] = p with { Title = p.Title ?? "" };
        // An older plain file is written locked from now on.
        if (vault is not null && _places.Count > 0 && !Vault.IsLockedFile(path)) _dirty = true;
    }

    /// <summary>One video is one place whatever else is in its address (YouTube: its id); other pages by address without the part after #.</summary>
    public static string Key(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        if (Media.YouTube.VideoId(url) is { } id) return "yt:" + id;
        return u.GetLeftPart(UriPartial.Query);
    }

    /// <summary>What a page reported. A video near its end, or an article back at the top, is forgotten (nothing to come back to).</summary>
    public void Note(string url, string title, double scroll, double video, double duration, bool article)
    {
        if (!SessionStore.Restorable(url) || !double.IsFinite(scroll) || !double.IsFinite(video) || !double.IsFinite(duration)) return;
        var key = Key(url);
        var watching = video > 10 && duration > 60 && video < duration - 20;
        var reading = article && scroll > 300;
        lock (_lock)
        {
            if (!watching && !reading)
            {
                if (_places.Remove(key)) _dirty = true;
                return;
            }
            // Without a site's unread count ("(77) Video - YouTube"): kept for later, the count would only be out of date.
            title = System.Text.RegularExpressions.Regex.Replace(title ?? "", @"^\(\d+\+?\)\s+", "");
            _places[key] = new Place(url, title,reading ? Math.Round(scroll) : 0, watching ? Math.Round(video, 1) : 0, Math.Round(duration), reading, DateTime.UtcNow);
            if (_places.Count > MaxPlaces)
                foreach (var old in _places.OrderBy(kv => kv.Value.At).Take(_places.Count - MaxPlaces).Select(kv => kv.Key).ToList()) _places.Remove(old);
            _dirty = true;
        }
    }

    public Place? Find(string url)
    {
        lock (_lock) return _places.GetValueOrDefault(Key(url));
    }

    /// <summary>The newest places first (videos part-watched, articles part-read).</summary>
    public List<Place> Recent(int count)
    {
        lock (_lock) return _places.Values.OrderByDescending(p => p.At).Take(count).ToList();
    }

    public void Forget(string url)
    {
        lock (_lock) if (_places.Remove(Key(url))) _dirty = true;
    }

    public void Clear()
    {
        lock (_lock) { _places.Clear(); _dirty = true; }
    }

    /// <summary>Written when something changed (the session timer calls this).</summary>
    public void SaveIfChanged()
    {
        if (_path is null) return;
        string json;
        lock (_lock)
        {
            if (!_dirty) return;
            _dirty = false;
            json = JsonSerializer.Serialize(_places.Values.OrderBy(p => p.At).ToList());
        }
        try { SafeFile.Write(_path, json, _vault); }
        catch { lock (_lock) _dirty = true; }
    }
}
