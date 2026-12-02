namespace Spectra.Services;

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
        x = Math.Clamp(x, work.X, work.Right - w);
        y = Math.Clamp(y, work.Y, work.Bottom - h);
        return (new PixelRect(x, y, w, h), screen);
    }

    /// <summary>The screen that holds most of <paramref name="r"/> (null when it is on none).</summary>
    public static ScreenInfo? ScreenFor(PixelRect r, IReadOnlyList<ScreenInfo> screens) =>
        screens.Where(s => s.Bounds.Overlap(r) > 0).OrderByDescending(s => s.Bounds.Overlap(r)).FirstOrDefault();
}
