using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class WindowMotionTests
{
    // ---- Going to the tray: minimize first, then hide ----

    [Fact]
    public void A_window_on_screen_minimizes_first_when_animations_are_on()
    {
        Assert.True(TrayMotion.Animate(visible: true, minimized: false, reducedMotion: false, quiet: false));
    }

    [Fact]
    public void Reduced_motion_quiet_starts_and_windows_already_out_of_sight_hide_at_once()
    {
        Assert.False(TrayMotion.Animate(visible: true, minimized: false, reducedMotion: true, quiet: false));
        Assert.False(TrayMotion.Animate(visible: true, minimized: false, reducedMotion: false, quiet: true));
        Assert.False(TrayMotion.Animate(visible: true, minimized: true, reducedMotion: false, quiet: false));
        Assert.False(TrayMotion.Animate(visible: false, minimized: false, reducedMotion: false, quiet: false));
    }

    [Fact]
    public void The_hide_happens_only_for_the_same_request_still_minimized_and_still_wanted()
    {
        Assert.True(TrayMotion.HideNow(request: 3, current: 3, stillMinimized: true, stillPutAway: true));
        Assert.False(TrayMotion.HideNow(3, 4, true, true));   // cancelled, or a newer hide took over
        Assert.False(TrayMotion.HideNow(3, 3, false, true));  // its taskbar button brought it back
        Assert.False(TrayMotion.HideNow(3, 3, true, false));  // the browser came back meanwhile
    }

    [Fact]
    public void Restoring_during_the_minimize_cancels_the_hide()
    {
        Assert.True(TrayMotion.Cancels(hidePending: true, minimizedNow: false));
        Assert.False(TrayMotion.Cancels(hidePending: true, minimizedNow: true));  // the minimize itself
        Assert.False(TrayMotion.Cancels(hidePending: false, minimizedNow: false)); // nothing waiting
    }

    [Fact]
    public void The_gap_leaves_time_for_Windows_minimize_animation()
    {
        Assert.InRange(TrayMotion.HideAfterMs, 200, 400);
    }

    // ---- Save memory in mini mode: which tabs sleep ----

    private static readonly TabFacts Quiet = new(IsPlayingAudio: false, IsLoading: false, HasAddress: true, IsPinned: false);
    private static MiniTabFacts Background(TabFacts? tab = null) => new(IsActive: false, InAppWindow: false, TabLife.Background, tab ?? Quiet);

    [Fact]
    public void On_by_default_like_GoogleAP_and_off_changes_nothing()
    {
        Assert.True(new Settings().SaveRamInMini);
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(false, Background()));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(false, Background() with { IsActive = true, Life = TabLife.Active }));
    }

    [Fact]
    public void Background_tabs_with_a_page_are_freed()
    {
        Assert.Equal(MiniSleepAction.Discard, MiniSleep.Decide(true, Background()));
        Assert.Equal(MiniSleepAction.Discard, MiniSleep.Decide(true, Background() with { Life = TabLife.Suspended }));
    }

    [Fact]
    public void The_active_tab_never_sleeps_it_only_uses_less_memory()
    {
        Assert.Equal(MiniSleepAction.LowerMemory, MiniSleep.Decide(true, Background() with { IsActive = true, Life = TabLife.Active }));
    }

    [Fact]
    public void Music_calls_downloads_loading_and_pinned_tabs_are_left_alone()
    {
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background(Quiet with { IsPlayingAudio = true })));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background(Quiet with { IsLoading = true })));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background(Quiet with { IsPinned = true })));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background() with { InCall = true }));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background() with { Downloading = true }));
    }

    [Fact]
    public void App_windows_and_tabs_already_freed_are_left_alone()
    {
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background() with { InAppWindow = true }));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background() with { InAppWindow = true, IsActive = true }));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background() with { Life = TabLife.Discarded }));
    }

    [Fact]
    public void A_start_page_with_nothing_to_reload_is_frozen_instead()
    {
        var blank = Quiet with { HasAddress = false };
        Assert.Equal(MiniSleepAction.Suspend, MiniSleep.Decide(true, Background(blank)));
        Assert.Equal(MiniSleepAction.None, MiniSleep.Decide(true, Background(blank) with { Life = TabLife.Suspended }));
    }

    [Fact]
    public void The_setting_survives_saving_and_loading()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            var s = Settings.Load(folder);
            s.SaveRamInMini = false; // turned off by the person: stays off (the one-time switch-on is only for older settings)
            s.Commit();
            Settings.WaitForWrites();
            Assert.False(Settings.Load(folder).SaveRamInMini);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Smooth_scrolling_is_off_unless_chosen()
    {
        Assert.Equal("off", new Settings().SmoothScroll);
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            // Older settings saved "zen" only because it was the default: they move to off, once.
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "settings.json"), "{\"Version\":4,\"SmoothScroll\":\"zen\"}");
            Assert.Equal("off", Settings.Load(folder).SmoothScroll);
            // Chosen after that, it stays.
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "settings.json"), "{\"Version\":5,\"SmoothScroll\":\"zen\"}");
            Assert.Equal("zen", Settings.Load(folder).SmoothScroll);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void The_bubble_shred_became_the_splash()
    {
        Assert.Equal("splash", new Settings().ShredMotion);
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            // Who had the bubble (picked or by default) has the splash; other choices stay.
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "settings.json"), "{\"Version\":5,\"ShredMotion\":\"bubble\"}");
            Assert.Equal("splash", Settings.Load(folder).ShredMotion);
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "settings.json"), "{\"Version\":5,\"ShredMotion\":\"ribbons\"}");
            Assert.Equal("ribbons", Settings.Load(folder).ShredMotion);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }
}
