namespace Vireo.Services;

/// <summary>
/// Where a window that opens from the notification area goes (the downloader by the clock, Apps over it), in screen pixels.
/// Pure, so it is tested without screens.
/// <para>
/// It is worked out on the screen the icon (or the pointer) is on, at that screen's own scaling, inside that screen's work
/// area (never over the taskbar), next to the taskbar whichever edge it is on. Placing it with Windows' units of the main
/// screen put it in the wrong place on a laptop scaled differently from its main screen (lower left, over the taskbar).
/// </para>
/// </summary>
public static class TrayPlacement
{
    public enum Edge { Bottom, Top, Left, Right }

    /// <summary>The taskbar's edge of a screen: the side its work area is cut from (an auto-hidden taskbar: the icon's side, else the bottom).</summary>
    public static Edge TaskbarEdge(ScreenInfo screen, PixelRect? icon = null)
    {
        PixelRect b = screen.Bounds, w = screen.Work;
        if (w.Bottom < b.Bottom) return Edge.Bottom;
        if (w.Y > b.Y) return Edge.Top;
        if (w.X > b.X) return Edge.Left;
        if (w.Right < b.Right) return Edge.Right;
        if (icon is not { } i) return Edge.Bottom;
        int cx = i.X + i.Width / 2, cy = i.Y + i.Height / 2;
        var near = new[] { (Edge.Bottom, b.Bottom - cy), (Edge.Top, cy - b.Y), (Edge.Left, cx - b.X), (Edge.Right, b.Right - cx) };
        return near.MinBy(n => n.Item2).Item1;
    }

    /// <summary>
    /// The window's place: <paramref name="widthDip"/> by <paramref name="heightDip"/> (Windows' units at 100%) at the screen's
    /// scaling, <paramref name="marginDip"/> from the work area's edges, beside the taskbar and as close to the icon as fits.
    /// Taller than the work area: it is made shorter to fit.
    /// </summary>
    public static PixelRect Place(ScreenInfo screen, PixelRect? icon, double widthDip, double heightDip, double marginDip = 12)
    {
        var scale = Math.Max(96, screen.Dpi) / 96.0;
        var work = screen.Work;
        var m = (int)Math.Round(marginDip * scale);
        var w = Math.Min((int)Math.Round(widthDip * scale), Math.Max(1, work.Width - 2 * m));
        var h = Math.Min((int)Math.Round(heightDip * scale), Math.Max(1, work.Height - 2 * m));
        int minX = work.X + m, maxX = work.Right - m - w, minY = work.Y + m, maxY = work.Bottom - m - h;
        int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));
        var edge = TaskbarEdge(screen, icon);
        // Along the taskbar: centred on the icon when it is known (pulled back inside the work area), else at the far end.
        int alongX = icon is { } ix ? Clamp(ix.X + ix.Width / 2 - w / 2, minX, maxX) : maxX;
        int alongY = icon is { } iy ? Clamp(iy.Y + iy.Height / 2 - h / 2, minY, maxY) : maxY;
        return edge switch
        {
            Edge.Top => new PixelRect(alongX, minY, w, h),
            Edge.Left => new PixelRect(minX, alongY, w, h),
            Edge.Right => new PixelRect(maxX, alongY, w, h),
            _ => new PixelRect(alongX, maxY, w, h),
        };
    }

    /// <summary>The screen a window from the tray opens on: the icon's, else the pointer's, else the main one.</summary>
    public static ScreenInfo? ScreenOf(PixelRect? icon, (int X, int Y) pointer, IReadOnlyList<ScreenInfo> screens) =>
        (icon is { } i ? WindowMemory.ScreenFor(i, screens) : null)
        ?? WindowMemory.ScreenFor(new PixelRect(pointer.X, pointer.Y, 1, 1), screens)
        ?? screens.FirstOrDefault(s => s.Primary) ?? screens.FirstOrDefault();
}
