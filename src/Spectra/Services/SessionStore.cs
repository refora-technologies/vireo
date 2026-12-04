using System.IO;
using System.Text.Json;

namespace Spectra.Services;

/// <summary>
/// A tab as it is remembered: its page, and where you were in it. <paramref name="Scroll"/> is how far down the page was
/// scrolled (CSS pixels); <paramref name="Video"/> the time the page's main video had reached (seconds) and
/// <paramref name="Playing"/> whether it was playing. They come back only on the same address (see Assets/memory.js).
/// <paramref name="Seen"/> is when the tab was last looked at (UTC), so a tab left alone for days is still known as one after a restart.
/// </summary>
public sealed record SessionTab(string Url, string Title, bool Pinned, double Scroll = 0, double Video = 0, bool Playing = false, DateTime? Seen = null);

/// <summary>
/// Where a window was: its rectangle in screen pixels (for a maximized or full-screen window, the size it goes back to),
/// how it was shown ("normal", "maximized" or "fullscreen"), and the screen it was on (its name, its rectangle and its
/// scaling, so a window comes back on the same screen, and a screen that is gone or rescaled is handled; see WindowMemory).
/// </summary>
public sealed record WindowPlace(int X, int Y, int Width, int Height, string State = "normal", string? Monitor = null, int[]? MonitorRect = null, int Dpi = 96);

/// <summary>What else was on screen in a window: the side panel that was open.</summary>
public sealed record WindowLook(string? Panel = null);

/// <summary>A tab closed during the visit (for "Recently closed" and Ctrl+Shift+T after a restart).</summary>
public sealed record ClosedEntry(string Url, string Title);

/// <summary>The tabs that were open, so the next start can carry on where this one stopped.</summary>
/// <param name="Mini">Spectra was in mini mode (the browser put away behind the widget).</param>
/// <param name="Closed">Recently closed tabs, newest first.</param>
/// <param name="Tray">Spectra was hidden in the tray (nothing on screen); with <paramref name="Mini"/> it went there from mini mode.</param>
public sealed record SessionState(List<SessionTab> Tabs, int Active, List<SessionWindow>? More = null, WindowPlace? Place = null, WindowLook? Look = null,
    bool Mini = false, List<ClosedEntry>? Closed = null, bool Tray = false);

/// <summary>Another window of the same session (the first window's tabs are the session's own).</summary>
public sealed record SessionWindow(List<SessionTab> Tabs, int Active, WindowPlace? Place = null, WindowLook? Look = null);

public static class SessionStore
{
    public const int MaxTabs = 100;
    public const int MaxClosed = 25;

    /// <summary>Only real pages are brought back; the start page, blank tabs and browser-internal addresses are not.</summary>
    public static bool Restorable(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "file";

    /// <summary>What to save for these tabs. <paramref name="active"/> is the position of the tab being looked at (or -1).</summary>
    public static SessionState Snapshot(IEnumerable<(string Url, string Title, bool Pinned)> tabs, int active) =>
        Snapshot(tabs.Select(t => new SessionTab(t.Url, t.Title, t.Pinned)), active);

    /// <summary>The same, with where each page was (scroll and video).</summary>
    public static SessionState Snapshot(IEnumerable<SessionTab> tabs, int active)
    {
        var kept = new List<SessionTab>();
        var keptActive = 0;
        var i = 0;
        foreach (var tab in tabs)
        {
            if (Restorable(tab.Url) && kept.Count < MaxTabs)
            {
                if (i == active) keptActive = kept.Count;
                kept.Add(Clean(tab));
            }
            i++;
        }
        return new SessionState(kept, keptActive);
    }

    /// <summary>Numbers a page reported are only kept when they make sense (a page can send anything).</summary>
    private static SessionTab Clean(SessionTab t) => t with
    {
        Title = t.Title ?? "",
        Scroll = double.IsFinite(t.Scroll) ? Math.Clamp(Math.Round(t.Scroll), 0, 5_000_000) : 0,
        Video = double.IsFinite(t.Video) ? Math.Clamp(Math.Round(t.Video, 1), 0, 7 * 24 * 3600) : 0,
    };

    public static string ToJson(SessionState state) => JsonSerializer.Serialize(state);

    public static void Save(string path, SessionState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, ToJson(state));
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* the session is a convenience; never stop the browser over it */ }
    }

    /// <summary>The saved session, or null when there is none or it is damaged.</summary>
    public static SessionState? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(path));
            if (state?.Tabs is null) return null;
            var tabs = Keep(state.Tabs);
            var more = state.More?.Where(w => w is not null).Select(w => (w, t: Keep(w.Tabs)))
                .Where(x => x.t.Count > 0).Select(x => new SessionWindow(x.t, Math.Clamp(x.w.Active, 0, x.t.Count - 1), Valid(x.w.Place), x.w.Look)).Take(10).ToList();
            var closed = state.Closed?.Where(c => c is not null && Restorable(c.Url)).Select(c => c with { Title = c.Title ?? "" }).Take(MaxClosed).ToList();
            return new SessionState(tabs, Math.Clamp(state.Active, 0, Math.Max(0, tabs.Count - 1)), more is { Count: > 0 } ? more : null,
                Valid(state.Place), state.Look, state.Mini, closed is { Count: > 0 } ? closed : null, state.Tray);
        }
        catch { return null; }

        static List<SessionTab> Keep(List<SessionTab>? tabs) => (tabs ?? []).Where(t => t is not null && Restorable(t.Url)).Take(MaxTabs).Select(Clean).ToList();
    }

    /// <summary>A place that cannot be a window (no size, absurd numbers) is forgotten rather than used.</summary>
    public static WindowPlace? Valid(WindowPlace? p) =>
        p is null || p.Width < 200 || p.Height < 150 || p.Width > 40000 || p.Height > 40000 || Math.Abs((long)p.X) > 100000 || Math.Abs((long)p.Y) > 100000 ? null
        : p with { State = p.State is "maximized" or "fullscreen" ? p.State : "normal", Dpi = p.Dpi is >= 48 and <= 960 ? p.Dpi : 96, MonitorRect = p.MonitorRect is { Length: 4 } ? p.MonitorRect : null };

    public static void Delete(string path)
    {
        try { File.Delete(path); } catch { /* not there */ }
    }
}
