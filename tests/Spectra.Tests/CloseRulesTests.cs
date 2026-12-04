using System.IO;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class CloseRulesTests
{
    private static CloseFacts Last(string? action = "tray") => new(action, IsPrivate: false, IsApp: false, EndingSession: false, Quitting: false,
        LastNormalWindow: true, VisitEnded: false, SelfTesting: false);

    [Fact]
    public void Closing_the_last_browser_window_hides_it_in_the_tray_by_default()
    {
        Assert.Equal(CloseOutcome.HideToTray, CloseRules.ForBrowserWindow(Last()));
        Assert.Equal(CloseOutcome.HideToTray, CloseRules.ForBrowserWindow(Last(null)));   // never chosen: the default
        Assert.Equal(CloseOutcome.HideToTray, CloseRules.ForBrowserWindow(Last("odd")));  // unknown: the default
        Assert.True(CloseRules.ToTray(new Settings().CloseAction));
    }

    [Fact]
    public void Quit_chosen_closes()
    {
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last("quit")));
    }

    [Fact]
    public void Windows_ending_quitting_apps_private_and_other_windows_close_for_real()
    {
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { EndingSession = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { Quitting = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { IsApp = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { IsPrivate = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { LastNormalWindow = false }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { VisitEnded = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last() with { SelfTesting = true }));
    }

    [Fact]
    public void The_tray_icon_brings_back_what_was_on_screen()
    {
        Assert.Equal(TrayRestore.Widget, CloseRules.Restore(fromMini: true, widgetPinnedAndShowing: false));
        Assert.Equal(TrayRestore.Widget, CloseRules.Restore(fromMini: true, widgetPinnedAndShowing: true));
        Assert.Equal(TrayRestore.Browser, CloseRules.Restore(fromMini: false, widgetPinnedAndShowing: false));
        Assert.Equal(TrayRestore.BrowserAndWidget, CloseRules.Restore(fromMini: false, widgetPinnedAndShowing: true));
    }

    [Fact]
    public void Tooltip_says_what_is_playing()
    {
        Assert.Equal("Spectra", CloseRules.Tip(null));
        Assert.Equal("Spectra", CloseRules.Tip("  "));
        Assert.Equal("Spectra\nplaying: Song - YouTube", CloseRules.Tip("Song - YouTube"));
        Assert.Equal("Spectra\nplaying: Song - YouTube", CloseRules.Tip("(77) Song - YouTube")); // the unread count goes
    }

    [Fact]
    public void Menu_has_pause_or_play_only_with_something_playing()
    {
        Assert.Equal(["Open browser", "Mini mode", null, "Quit Spectra"], CloseRules.Menu(null, false));
        Assert.Equal(["Open browser", "Mini mode", null, "Pause \"Song\"", null, "Quit Spectra"], CloseRules.Menu("Song", true));
        Assert.Equal("Play \"Song\"", CloseRules.Menu("Song", false)[3]);
        Assert.Equal("Pause \"Song\"", CloseRules.Menu("(9+) Song", true)[3]);
        Assert.True(CloseRules.Menu(new string('a', 100), true)[3]!.Length < 60); // a long title is shortened
    }

    [Fact]
    public void Being_in_the_tray_is_remembered_by_the_session()
    {
        var path = Path.Combine(Path.GetTempPath(), "spectra-tray-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            SessionStore.Save(path, new SessionState([new SessionTab("https://a.test/", "A", false)], 0, Mini: true, Tray: true));
            var back = SessionStore.Load(path);
            Assert.True(back!.Tray);
            Assert.True(back.Mini);
            SessionStore.Save(path, new SessionState([new SessionTab("https://a.test/", "A", false)], 0));
            Assert.False(SessionStore.Load(path)!.Tray);
        }
        finally { File.Delete(path); }
    }
}
