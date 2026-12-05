namespace Vireo.Services;

/// <summary>What closing a browser window does.</summary>
public enum CloseOutcome { Close, HideToTray }

/// <summary>What clicking the tray icon brings back: what was on screen before Vireo went to the tray.</summary>
public enum TrayRestore { Browser, Widget, BrowserAndWidget }

/// <summary>The facts about a browser window being closed.</summary>
/// <param name="CloseAction">Settings.CloseAction: "free" (close and give the memory back, stay in the tray), "tray" (hide,
/// keep running) or "quit".</param>
/// <param name="LastNormalWindow">It is the only normal browser window left.</param>
/// <param name="VisitEnded">Its last tab was closed (the visit ended: there is nothing left to keep running).</param>
/// <param name="Quitting">Quit Vireo was chosen (tray menu, ⋯ menu, the widget).</param>
public readonly record struct CloseFacts(string? CloseAction, bool IsPrivate, bool IsApp, bool EndingSession, bool Quitting,
    bool LastNormalWindow, bool VisitEnded, bool SelfTesting, bool KeepPlaying = false);

/// <summary>
/// Closing Vireo (the X, Alt+F4, the taskbar's "Close window") never swaps between the browser and the widget. With "free"
/// (the default) the windows close and give their memory back, and Vireo stays in the notification area (the Apps popup and
/// downloads carry on); with "tray" nothing closes (Vireo hides, music carries on); "quit" ends it. App windows and private windows close as they always did; Windows signing out or
/// shutting down, and Quit Vireo, really end it.
/// </summary>
public static class CloseRules
{
    public const string Free = "free", Tray = "tray", Quit = "quit";

    /// <summary>Vireo stays in the notification area after the browser closes ("free" or "tray"; anything but "quit").</summary>
    public static bool ToTray(string? closeAction) => closeAction != Quit;

    /// <summary>Closing hides the windows instead of closing them (nothing is freed): "tray" only.</summary>
    public static bool Hides(string? closeAction) => closeAction == Tray;

    /// <summary>
    /// "tray" hides the last browser window; with "free" it closes (its memory goes back) unless something is playing and the
    /// person chose to keep it playing (<see cref="CloseFacts.KeepPlaying"/>). "quit" always closes.
    /// </summary>
    public static CloseOutcome ForBrowserWindow(CloseFacts f) =>
        (Hides(f.CloseAction) || (f.KeepPlaying && ToTray(f.CloseAction))) && !f.IsPrivate && !f.IsApp && !f.EndingSession && !f.Quitting
        && f.LastNormalWindow && !f.VisitEnded && !f.SelfTesting
            ? CloseOutcome.HideToTray : CloseOutcome.Close;

    /// <summary>
    /// What the tray icon brings back: the widget when Vireo went to the tray from mini mode; otherwise the browser, with the
    /// widget too when it was pinned beside the browser and showing.
    /// </summary>
    public static TrayRestore Restore(bool fromMini, bool widgetPinnedAndShowing) =>
        fromMini ? TrayRestore.Widget : widgetPinnedAndShowing ? TrayRestore.BrowserAndWidget : TrayRestore.Browser;

    /// <summary>The tray icon's tooltip: "Vireo", and what is playing (Windows keeps up to 127 characters).</summary>
    public static string Tip(string? playing, bool muted = false) => Clean(playing) is { Length: > 0 } title ? (muted ? "Vireo\nmuted: " : "Vireo\nplaying: ") + title : "Vireo";

    /// <summary>The tray menu's line that turns a muted playing tab's sound back on.</summary>
    public const string Unmute = "Unmute";

    /// <summary>A page title without the unread count sites put in front ("(77) Song - YouTube" → "Song - YouTube").</summary>
    public static string Clean(string? title) =>
        System.Text.RegularExpressions.Regex.Replace(title ?? "", @"^\s*\(\d+\+?\)\s*", "").Trim();

    /// <summary>The tray menu, in order (null is a separator). Pause/Play appears only with a tab playing (or paused from Vireo).</summary>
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
        items.Add("Quit Vireo");
        return items;
    }
}
