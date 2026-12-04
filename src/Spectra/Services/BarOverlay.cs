namespace Spectra.Services;

/// <summary>
/// The hidden top bar comes down over the page, as Zen's does: the page (a window of its own) keeps its place and size the
/// whole time, and the bar slides down over its top. The numbers for that, kept apart from WPF so they can be tested.
/// </summary>
/// <remarks>
/// <paramref name="reveal"/> is 0 when the bar is folded away and 1 when it is fully down. Heights are in WPF units (DIPs)
/// unless they say pixels.
/// </remarks>
public static class BarOverlay
{
    /// <summary>The slide's easing: cubic ease-out, quick to start and settling softly.</summary>
    public static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return 1 - Math.Pow(1 - t, 3);
    }

    /// <summary>How far the bar is moved up out of the window: all of its height when folded, none when shown.</summary>
    public static double Shift(double reveal, double full) => -(1 - Math.Clamp(reveal, 0, 1)) * Math.Max(0, full);

    /// <summary>The bar's bottom edge, measured from the window's top: the part of the page it covers.</summary>
    public static double CoveredHeight(double reveal, double full) => Math.Max(0, full) + Shift(reveal, full);

    /// <summary>
    /// The height that drags the window (Windows' caption area): the part of the top row that has come down into the window.
    /// </summary>
    public static double CaptionHeight(double reveal, double topRow, double full) => Math.Max(0, topRow + Shift(reveal, full));

    /// <summary>
    /// Rows of the page's own pixels to cut away so the bar shows over them: from the page's top down to the bar's bottom edge
    /// (both in screen pixels), never less than none and never more than the whole page.
    /// </summary>
    public static int CutPixels(double barBottomPx, double pageTopPx, int pageHeightPx)
    {
        if (pageHeightPx <= 0 || double.IsNaN(barBottomPx) || double.IsNaN(pageTopPx)) return 0;
        var cut = (int)Math.Round(barBottomPx - pageTopPx, MidpointRounding.AwayFromZero);
        return Math.Clamp(cut, 0, pageHeightPx);
    }
}
