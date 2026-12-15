using System.Text.Json;

namespace Vireo.Services;

/// <summary>
/// A tab's Back and Forward lists, kept so they survive what the engine's own history does not: a restart, and a tab put to
/// sleep (its page engine closed). WebView2 cannot be given a history back, so Vireo keeps three parts:
/// <list type="bullet">
/// <item><b>Before</b>: pages from before the engine's history began (a restored tab's earlier pages), oldest first.</item>
/// <item><b>Engine</b>: the engine's own list, read from it after every change ("Page.getNavigationHistory"), so the steps
/// inside one page (a video picked on a video site) count exactly as the engine counts them.</item>
/// <item><b>Ahead</b>: pages after the engine's list (a restored tab's forward pages).</item>
/// </list>
/// Back and Forward use the engine while it can. Past its first page, Back moves the tab to the remembered page in place of
/// the current one (no step added, so the engine never disagrees about where Back goes); past its last, Forward opens the
/// next remembered page as a new step (just as the engine would have).
/// </summary>
public sealed class NavTrail
{
    public const int MaxSteps = 50;
    private readonly List<NavStep> _before = [];
    private List<NavStep> _engine = [];
    private int _engineAt = -1;
    private readonly List<NavStep> _ahead = [];
    private string? _expectPush;

    /// <summary>Back can go somewhere the engine does not know of.</summary>
    public bool CanBackBeyond => _engineAt <= 0 && _before.Count > 0;
    /// <summary>Forward can go somewhere the engine does not know of.</summary>
    public bool CanForwardBeyond => _ahead.Count > 0 && _engineAt >= _engine.Count - 1;

    public NavStep? Current => _engineAt >= 0 && _engineAt < _engine.Count ? _engine[_engineAt] : null;

    /// <summary>The engine's list changed (read from it): <paramref name="entries"/> all of it, <paramref name="index"/> where the tab is.</summary>
    public void FromEngine(IReadOnlyList<NavStep> entries, int index)
    {
        // Only real pages (not the start page or a blank one); the position is that of the nearest real page at or before it.
        var list = new List<NavStep>();
        var at = -1;
        for (var i = 0; i < entries.Count; i++)
        {
            if (!Real(entries[i].Url)) continue;
            list.Add(entries[i] with { Title = entries[i].Title ?? "" });
            if (i <= index) at = list.Count - 1;
        }
        // A new page opened at the end of the list: the remembered forward pages are gone (as the engine's own would be),
        // unless it is the one Forward was opening.
        var grew = list.Count > _engine.Count && at == list.Count - 1;
        if (grew && _ahead.Count > 0 && !(_expectPush is not null && at >= 0 && Same(list[at].Url, _expectPush))) _ahead.Clear();
        if (grew) _expectPush = null;
        if (list.Count == 0 && _engine.Count > 0) return; // a blank moment while a page starts: nothing learned
        _engine = list;
        _engineAt = at;
    }

    /// <summary>Reads the answer to "Page.getNavigationHistory" into <see cref="FromEngine"/>. False when it was not understood.</summary>
    public bool FromEngineJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var current = root.GetProperty("currentIndex").GetInt32();
            var entries = new List<NavStep>();
            foreach (var e in root.GetProperty("entries").EnumerateArray())
            {
                var url = e.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                var title = e.TryGetProperty("title", out var t) ? (t.GetString() ?? "").Trim() : "";
                entries.Add(new NavStep(url, title));
            }
            FromEngine(entries, current);
            return true;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    /// <summary>Back past the engine's first page: the page to move to (in place of the current one), or null.</summary>
    public NavStep? StepBack()
    {
        if (!CanBackBeyond) return null;
        var target = _before[^1];
        _before.RemoveAt(_before.Count - 1);
        // The page left becomes the first forward one (when the engine held only it; otherwise it sits between engine pages
        // and cannot be kept: rare, and only a step of Forward).
        if (_engine.Count <= 1 && Current is { } left) _ahead.Insert(0, left);
        if (_engine.Count == 0) _engine = [target];
        else _engine[Math.Max(0, _engineAt)] = target;
        _engineAt = Math.Max(0, _engineAt);
        Cap();
        return target;
    }

    /// <summary>Forward past the engine's last page: the page to open (as a new step), or null.</summary>
    public NavStep? StepForward()
    {
        if (!CanForwardBeyond) return null;
        var target = _ahead[0];
        _ahead.RemoveAt(0);
        _expectPush = target.Url;
        return target;
    }

    /// <summary>The page's title arrived (or changed).</summary>
    public void Titled(string url, string title)
    {
        if (Current is { } c && Same(c.Url, url) && title.Length > 0) _engine[_engineAt] = c with { Title = title };
    }

    /// <summary>The tab's page engine is closing (asleep, or the engine went): its list is kept as this tab's own.</summary>
    public void Detach()
    {
        if (_engineAt < 0) return;
        _before.AddRange(_engine.Take(_engineAt));
        _ahead.InsertRange(0, _engine.Skip(_engineAt + 1));
        _engine = [_engine[_engineAt]];
        _engineAt = 0;
        _expectPush = null;
        Cap();
    }

    /// <summary>The pages before the current one, nearest first (what is saved).</summary>
    public List<NavStep>? Back(int max = SessionStore.MaxSteps)
    {
        var list = new List<NavStep>();
        for (var i = _engineAt - 1; i >= 0 && list.Count < max; i--) list.Add(_engine[i]);
        for (var i = _before.Count - 1; i >= 0 && list.Count < max; i--) list.Add(_before[i]);
        return list.Count > 0 ? list : null;
    }

    /// <summary>The pages after the current one, nearest first.</summary>
    public List<NavStep>? Forward(int max = SessionStore.MaxSteps)
    {
        var list = new List<NavStep>();
        for (var i = Math.Max(0, _engineAt + 1); i < _engine.Count && list.Count < max; i++) list.Add(_engine[i]);
        foreach (var s in _ahead) { if (list.Count >= max) break; list.Add(s); }
        return list.Count > 0 ? list : null;
    }

    /// <summary>A tab of an earlier session: its page, with the pages that were before and after it (nearest first).</summary>
    public void Restore(string url, string title, List<NavStep>? back, List<NavStep>? forward)
    {
        _before.Clear();
        _ahead.Clear();
        _engine = [];
        _engineAt = -1;
        _expectPush = null;
        if (!Real(url)) return;
        foreach (var s in (back ?? []).Where(s => s is not null && Real(s.Url)).Take(MaxSteps).Reverse()) _before.Add(s);
        _engine = [new NavStep(url, title ?? "")];
        _engineAt = 0;
        foreach (var s in (forward ?? []).Where(s => s is not null && Real(s.Url)).Take(MaxSteps)) _ahead.Add(s);
    }

    private void Cap()
    {
        if (_before.Count > MaxSteps) _before.RemoveRange(0, _before.Count - MaxSteps);
        if (_ahead.Count > MaxSteps) _ahead.RemoveRange(MaxSteps, _ahead.Count - MaxSteps);
    }

    /// <summary>A page worth a step: a real web page or file, not one of Vireo's own (the start page, Settings, the reader).</summary>
    private static bool Real(string? url) =>
        SessionStore.Restorable(url) && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Equals("vireo.test", StringComparison.OrdinalIgnoreCase));

    /// <summary>The same page whatever follows # (a step inside it).</summary>
    private static bool Same(string a, string b) => string.Equals(Strip(a), Strip(b), StringComparison.Ordinal);
    private static string Strip(string url) { var i = url.IndexOf('#'); return i < 0 ? url : url[..i]; }
}
