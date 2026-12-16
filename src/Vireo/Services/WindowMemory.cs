namespace Vireo.Services;

/// <summary>A rectangle in screen pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public long Overlap(PixelRect o)
    {
        long w = Math.Min(Right, o.Right) - Math.Max(X, o.X), h = Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }
    public int[] ToArray() => [X, Y, Width, Height];
    public static PixelRect? From(int[]? a) => a is { Length: 4 } ? new PixelRect(a[0], a[1], a[2], a[3]) : null;
}

/// <summary>A screen as Windows describes it: its name ("\\.\DISPLAY1"), its whole area, the part not covered by the taskbar, its scaling.</summary>
public sealed record ScreenInfo(string Name, PixelRect Bounds, PixelRect Work, int Dpi, bool Primary);

/// <summary>
/// Where a remembered window goes back to (Prism's window memory, made smarter). Pure, so it is tested without screens.
/// The same screen when it is still there (found by its name and place, or by the screen most of the window was on), the
/// same size (rescaled when that screen's scaling changed, so the window looks the same size), always fully visible.
/// When its screen is gone, the window goes to the main screen, keeps its size if it fits, and is centred there.
/// </summary>
public static class WindowMemory
{
    /// <summary>The rectangle (screen pixels) to give the window, and the screen it is on.</summary>
    public static (PixelRect Rect, ScreenInfo Screen) Fit(WindowPlace place, IReadOnlyList<ScreenInfo> screens)
    {
        if (screens.Count == 0) throw new ArgumentException("No screens", nameof(screens));
        var saved = new PixelRect(place.X, place.Y, place.Width, place.Height);
        var savedScreen = PixelRect.From(place.MonitorRect);
        var primary = screens.FirstOrDefault(s => s.Primary) ?? screens[0];

        // 1. The same screen: same name and same place (screens can swap names, so both must agree), else the same place.
        var screen = screens.FirstOrDefault(s => s.Name == place.Monitor && savedScreen is { } r1 && s.Bounds == r1)
            ?? (savedScreen is { } r2 ? screens.FirstOrDefault(s => s.Bounds == r2) : null)
            // 2. A screen that holds most of the window (its screen moved or changed resolution).
            ?? screens.Where(s => s.Bounds.Overlap(saved) > 0).OrderByDescending(s => s.Bounds.Overlap(saved)).FirstOrDefault();
        var gone = screen is null;
        screen ??= primary;

        // The window keeps the size it looked: when the screen's scaling is not what it was, the pixels follow.
        double scale = place.Dpi > 0 && screen.Dpi > 0 ? (double)screen.Dpi / place.Dpi : 1;
        var w = (int)Math.Round(saved.Width * scale);
        var h = (int)Math.Round(saved.Height * scale);
        var work = screen.Work;
        w = Math.Min(w, work.Width);
        h = Math.Min(h, work.Height);

        int x, y;
        if (gone)
        {
            x = work.X + (work.Width - w) / 2;
            y = work.Y + (work.Height - h) / 2;
        }
        else
        {
            // Where it was on that screen (relative to the screen, in case the screen moved), then kept fully visible.
            var origin = savedScreen ?? screen.Bounds;
            x = screen.Bounds.X + (int)Math.Round((saved.X - origin.X) * scale);
            y = screen.Bounds.Y + (int)Math.Round((saved.Y - origin.Y) * scale);
        }
        // Snapped to a side, a window's invisible border lies just past the screen's edge: that is its place, not a window
        // gone astray (pulled in, it came back with a gap beside it and a little smaller).
        var edge = (int)Math.Ceiling(8 * Math.Max(1, scale) * Math.Max(place.Dpi, 96) / 96.0);
        int Over(int by) => !gone && by > 0 && by <= edge ? by : 0;
        var full = (W: (int)Math.Round(saved.Width * scale), H: (int)Math.Round(saved.Height * scale));
        int left = Over(work.X - x), right = Over(x + full.W - work.Right), bottom = Over(y + full.H - work.Bottom);
        w = Math.Min(full.W, work.Width + left + right);
        h = Math.Min(full.H, work.Height + bottom);
        x = Math.Clamp(x, work.X - left, work.Right + right - w);
        y = Math.Clamp(y, work.Y, work.Bottom + bottom - h);
        return (new PixelRect(x, y, w, h), screen);
    }

    /// <summary>
    /// A window's normal rectangle, on the screen it is really on. A maximized window sent to another screen (Win+Shift+arrow)
    /// keeps the normal rectangle of the screen it left: the same spot on the new screen is what it belongs to now.
    /// </summary>
    public static PixelRect OnScreen(PixelRect r, ScreenInfo now, IReadOnlyList<ScreenInfo> screens)
    {
        if (ScreenFor(r, screens) is not { } was || was.Bounds == now.Bounds) return r;
        var s = was.Dpi > 0 && now.Dpi > 0 ? (double)now.Dpi / was.Dpi : 1;
        int w = Math.Min((int)Math.Round(r.Width * s), now.Work.Width), h = Math.Min((int)Math.Round(r.Height * s), now.Work.Height);
        return new PixelRect(Math.Clamp(now.Bounds.X + (int)Math.Round((r.X - was.Bounds.X) * s), now.Work.X, now.Work.Right - w),
            Math.Clamp(now.Bounds.Y + (int)Math.Round((r.Y - was.Bounds.Y) * s), now.Work.Y, now.Work.Bottom - h), w, h);
    }

    /// <summary>
    /// What to remember: where the window is now, unless its screen is away (asleep, unplugged) and Windows, not the person, put
    /// it on another one: then the place it had is kept for when the screen is back.
    /// </summary>
    public static WindowPlace? ToRemember(WindowPlace? now, WindowPlace? kept, IReadOnlyList<ScreenInfo> screens, bool movedByHand)
    {
        if (now is null) return kept;
        if (movedByHand || PixelRect.From(kept?.MonitorRect) is not { } home || screens.Any(s => s.Bounds == home)) return now;
        return kept;
    }

    /// <summary>The screen that holds most of <paramref name="r"/> (null when it is on none).</summary>
    public static ScreenInfo? ScreenFor(PixelRect r, IReadOnlyList<ScreenInfo> screens) =>
        screens.Where(s => s.Bounds.Overlap(r) > 0).OrderByDescending(s => s.Bounds.Overlap(r)).FirstOrDefault();
}
