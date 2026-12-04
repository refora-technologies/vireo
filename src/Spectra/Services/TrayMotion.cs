namespace Spectra.Services;

/// <summary>
/// Going to the tray the Windows way: a browser window first minimizes (Windows plays its own shrink-to-the-taskbar
/// animation), then, a moment later, hides, leaving only the tray icon. Coming back it is shown still minimized and then
/// restored, so Windows plays its grow-from-the-taskbar animation. Pure decisions, so they are easy to test.
/// </summary>
public static class TrayMotion
{
    /// <summary>How long the minimize animation is given before the window hides (Windows 11's own takes about 200-250 ms).</summary>
    public const int HideAfterMs = 260;

    /// <summary>
    /// The window minimizes first (and hides once that is done) only when it is on screen as a window, Windows shows
    /// animations, and Spectra is not starting quietly with Windows. Otherwise it hides at once, as before.
    /// </summary>
    public static bool Animate(bool visible, bool minimized, bool reducedMotion, bool quiet) => visible && !minimized && !reducedMotion && !quiet;

    /// <summary>
    /// The moment after the minimize: the window hides only if this is still the same hide (nothing cancelled it or started
    /// another), it is still minimized (the person did not click its taskbar button back), and Spectra still wants it put away.
    /// </summary>
    public static bool HideNow(int request, int current, bool stillMinimized, bool stillPutAway) =>
        request == current && stillMinimized && stillPutAway;

    /// <summary>During the gap, the window was restored (its taskbar button, Alt+Tab) or activated as a window: the hide is cancelled.</summary>
    public static bool Cancels(bool hidePending, bool minimizedNow) => hidePending && !minimizedNow;
}
