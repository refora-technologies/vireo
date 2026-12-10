namespace Vireo.Services;

/// <summary>Which corner of its screen a small window (Apps) belongs to.</summary>
public enum ScreenCorner { TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>
/// Where Apps sits as it grows and shrinks (its options, a longer list, another icon size). It belongs to the corner of
/// its screen it was put nearest, and keeps that corner's point fixed: put at the bottom right, it grows upward and to the
/// left, and when it shrinks it is back exactly where it was (it used to stay pushed up). All in screen pixels. Pure, so it
/// is tested on its own.
/// </summary>
public static class WidgetPlacement
{
    /// <summary>The corner of the work area the window's centre is nearest.</summary>
    public static ScreenCorner CornerOf(PixelRect window, PixelRect work)
    {
        var right = window.X + window.Width / 2 > work.X + work.Width / 2;
        var bottom = window.Y + window.Height / 2 > work.Y + work.Height / 2;
        return (right, bottom) switch
        {
            (false, false) => ScreenCorner.TopLeft,
            (true, false) => ScreenCorner.TopRight,
            (false, true) => ScreenCorner.BottomLeft,
            _ => ScreenCorner.BottomRight,
        };
    }

    /// <summary>The window's own point on that corner's side (its bottom right for BottomRight, and so on).</summary>
    public static (int X, int Y) AnchorOf(PixelRect window, ScreenCorner corner) => corner switch
    {
        ScreenCorner.TopLeft => (window.X, window.Y),
        ScreenCorner.TopRight => (window.X + window.Width, window.Y),
        ScreenCorner.BottomLeft => (window.X, window.Y + window.Height),
        _ => (window.X + window.Width, window.Y + window.Height),
    };

    /// <summary>The window at a new size with its anchor where it was, kept inside the work area.</summary>
    public static PixelRect Place((int X, int Y) anchor, ScreenCorner corner, int width, int height, PixelRect work)
    {
        width = Math.Min(width, work.Width);
        height = Math.Min(height, work.Height);
        var right = corner is ScreenCorner.TopRight or ScreenCorner.BottomRight;
        var bottom = corner is ScreenCorner.BottomLeft or ScreenCorner.BottomRight;
        var x = right ? anchor.X - width : anchor.X;
        var y = bottom ? anchor.Y - height : anchor.Y;
        x = Math.Clamp(x, work.X, work.X + work.Width - width);
        y = Math.Clamp(y, work.Y, work.Y + work.Height - height);
        return new PixelRect(x, y, width, height);
    }
}
