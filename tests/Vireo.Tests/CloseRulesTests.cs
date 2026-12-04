using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class CloseRulesTests
{
    private static CloseFacts Last(string? action = "free") => new(action, IsPrivate: false, IsApp: false, EndingSession: false, Quitting: false,
        LastNormalWindow: true, VisitEnded: false, SelfTesting: false);

    [Fact]
    public void Closing_the_last_browser_window_frees_its_memory_and_stays_in_the_tray_by_default()
    {
        // "free" (the default, also for a value never chosen or unknown): the window really closes, Vireo stays by the clock.
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last()));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last(null)));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last("odd")));
        Assert.Equal(CloseRules.Free, new Settings().CloseAction);
        Assert.True(CloseRules.ToTray(new Settings().CloseAction));
    }

    [Fact]
    public void Keep_running_hides_the_last_window_and_frees_nothing()
    {
        Assert.Equal(CloseOutcome.HideToTray, CloseRules.ForBrowserWindow(Last("tray")));
        Assert.True(CloseRules.Hides("tray"));
        Assert.False(CloseRules.Hides("free"));
    }

    [Fact]
    public void Something_kept_playing_hides_the_window_with_free_memory_but_never_with_quit()
    {
        Assert.Equal(CloseOutcome.HideToTray, CloseRules.ForBrowserWindow(Last("free") with { KeepPlaying = true }));
        Assert.Equal(CloseOutcome.Close, CloseRules.ForBrowserWindow(Last("quit") with { KeepPlaying = true }));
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
        Assert.Equal("Vireo", CloseRules.Tip(null));
        Assert.Equal("Vireo", CloseRules.Tip("  "));
        Assert.Equal("Vireo\nplaying: Song - YouTube", CloseRules.Tip("Song - YouTube"));
        Assert.Equal("Vireo\nplaying: Song - YouTube", CloseRules.Tip("(77) Song - YouTube")); // the unread count goes
    }

    [Fact]
    public void Menu_has_pause_or_play_only_with_something_playing()
    {
        Assert.Equal(["Open browser", "Mini mode", null, "Quit Vireo"], CloseRules.Menu(null, false));
        Assert.Equal(["Open browser", "Mini mode", null, "Pause \"Song\"", null, "Quit Vireo"], CloseRules.Menu("Song", true));
        Assert.Equal("Play \"Song\"", CloseRules.Menu("Song", false)[3]);
        Assert.Equal("Pause \"Song\"", CloseRules.Menu("(9+) Song", true)[3]);
        Assert.True(CloseRules.Menu(new string('a', 100), true)[3]!.Length < 60); // a long title is shortened
    }

    [Fact]
    public void Being_in_the_tray_is_remembered_by_the_session()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-tray-" + Guid.NewGuid().ToString("N") + ".json");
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
