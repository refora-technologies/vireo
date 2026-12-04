namespace Spectra.Services;

/// <summary>What closing a browser window does.</summary>
public enum CloseOutcome { Close, HideToTray }

/// <summary>What clicking the tray icon brings back: what was on screen before Spectra went to the tray.</summary>
public enum TrayRestore { Browser, Widget, BrowserAndWidget }

/// <summary>The facts about a browser window being closed.</summary>
/// <param name="CloseAction">Settings.CloseAction: "tray" (keep running in the tray) or "quit".</param>
/// <param name="LastNormalWindow">It is the only normal browser window left.</param>
/// <param name="VisitEnded">Its last tab was closed (the visit ended: there is nothing left to keep running).</param>
/// <param name="Quitting">Quit Spectra was chosen (tray menu, ⋯ menu, the widget).</param>
public readonly record struct CloseFacts(string? CloseAction, bool IsPrivate, bool IsApp, bool EndingSession, bool Quitting,
    bool LastNormalWindow, bool VisitEnded, bool SelfTesting);

/// <summary>
/// Closing Spectra (the X, Alt+F4, the taskbar's "Close window") never swaps between the browser and the widget: with "Keep
/// running in the tray" (the default) the last browser window hides and Spectra stays in the notification area, with every
/// tab, video and download carrying on. App windows and private windows close as they always did; Windows signing out or
/// shutting down, and Quit Spectra, really end it.
/// </summary>
public static class CloseRules
{
    public const string Tray = "tray", Quit = "quit";

    /// <summary>"Keep running in the tray" is chosen (anything but "quit", so an unknown value keeps the default).</summary>
    public static bool ToTray(string? closeAction) => closeAction != Quit;

    public static CloseOutcome ForBrowserWindow(CloseFacts f) =>
        ToTray(f.CloseAction) && !f.IsPrivate && !f.IsApp && !f.EndingSession && !f.Quitting && f.LastNormalWindow && !f.VisitEnded && !f.SelfTesting
            ? CloseOutcome.HideToTray : CloseOutcome.Close;

    /// <summary>
    /// What the tray icon brings back: the widget when Spectra went to the tray from mini mode; otherwise the browser, with the
    /// widget too when it was pinned beside the browser and showing.
    /// </summary>
    public static TrayRestore Restore(bool fromMini, bool widgetPinnedAndShowing) =>
        fromMini ? TrayRestore.Widget : widgetPinnedAndShowing ? TrayRestore.BrowserAndWidget : TrayRestore.Browser;

    /// <summary>The tray icon's tooltip: "Spectra", and what is playing (Windows keeps up to 127 characters).</summary>
    public static string Tip(string? playing, bool muted = false) => Clean(playing) is { Length: > 0 } title ? (muted ? "Spectra\nmuted: " : "Spectra\nplaying: ") + title : "Spectra";

    /// <summary>The tray menu's line that turns a muted playing tab's sound back on.</summary>
    public const string Unmute = "Unmute";

    /// <summary>A page title without the unread count sites put in front ("(77) Song - YouTube" → "Song - YouTube").</summary>
    public static string Clean(string? title) =>
        System.Text.RegularExpressions.Regex.Replace(title ?? "", @"^\s*\(\d+\+?\)\s*", "").Trim();

    /// <summary>The tray menu, in order (null is a separator). Pause/Play appears only with a tab playing (or paused from Spectra).</summary>
    public static IReadOnlyList<string?> Menu(string? nowPlayingTitle, bool playing, bool muted = false)
    {
        var items = new List<string?> { "Open browser", "Mini mode" };
        if (Clean(nowPlayingTitle) is { Length: > 0 } title)
        {
            if (title.Length > 40) title = title[..39] + "…";
            items.Add(null);
            items.Add($"{(playing ? "Pause" : "Play")} \"{title}\"");
            if (muted) items.Add(Unmute); // a muted tab still "plays": its sound is one click away
        }
        items.Add(null);
        items.Add("Quit Spectra");
        return items;
    }
}
