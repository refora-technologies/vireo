using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class TabSleepPolicyTests
{
    private static SleepTab Hidden(double minutes, int shown = 1, TabLife life = TabLife.Background) =>
        new(life, TimeSpan.FromMinutes(minutes), shown, Playing: false, Loading: false, HasAddress: true);

    private const long Gb = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(1, 1)]   // seldom used: a minute
    [InlineData(3, 5)]   // used now and then: 5 minutes
    [InlineData(12, 15)] // one you keep coming back to: 15 minutes
    public void A_tab_pauses_sooner_the_less_it_is_used(int shown, int minutes)
    {
        var tab = Hidden(0, shown);
        Assert.Equal(TimeSpan.FromMinutes(minutes), TabSleepPolicy.PauseAfter(tab, SleepMode.Automatic));
        Assert.False(TabSleepPolicy.ShouldPause(tab with { HiddenFor = TimeSpan.FromMinutes(minutes - 0.1) }, SleepMode.Automatic));
        Assert.True(TabSleepPolicy.ShouldPause(tab with { HiddenFor = TimeSpan.FromMinutes(minutes) }, SleepMode.Automatic));
    }

    [Fact]
    public void Save_more_and_battery_saver_pause_after_a_minute()
    {
        var used = Hidden(1, shown: 4);
        Assert.False(TabSleepPolicy.ShouldPause(used, SleepMode.Automatic));
        Assert.True(TabSleepPolicy.ShouldPause(used, SleepMode.SaveMore));
        Assert.True(TabSleepPolicy.ShouldPause(used, SleepMode.Automatic, batterySaver: true));
    }

    [Fact]
    public void Off_never_pauses()
    {
        Assert.Null(TabSleepPolicy.PauseAfter(Hidden(0), SleepMode.Off));
        Assert.False(TabSleepPolicy.ShouldPause(Hidden(600), SleepMode.Off));
    }

    [Fact]
    public void Protected_tabs_are_never_paused_or_freed()
    {
        var old = Hidden(600);
        foreach (var t in new[] { old with { Playing = true }, old with { Loading = true }, old with { Pinned = true },
                     old with { Calling = true }, old with { KeptAwake = true } })
        {
            Assert.False(TabSleepPolicy.ShouldPause(t, SleepMode.SaveMore));
            Assert.False(TabSleepPolicy.MayFree(t, MemoryState.Critical, SleepMode.Automatic));
        }
    }

    [Fact]
    public void Only_a_hidden_awake_tab_is_paused()
    {
        Assert.False(TabSleepPolicy.ShouldPause(Hidden(60, life: TabLife.Suspended), SleepMode.Automatic));
        Assert.False(TabSleepPolicy.ShouldPause(Hidden(60, life: TabLife.Discarded), SleepMode.Automatic));
        Assert.False(TabSleepPolicy.ShouldPause(Hidden(60, life: TabLife.Active), SleepMode.Automatic));
    }

    [Fact]
    public void With_plenty_of_memory_nothing_is_freed_however_long_it_was_hidden()
    {
        Assert.Null(TabSleepPolicy.NextToFree([Hidden(60 * 24 * 7, life: TabLife.Suspended)], MemoryState.Plenty, SleepMode.SaveMore));
    }

    [Fact]
    public void When_memory_is_low_the_least_used_tab_goes_first()
    {
        var tabs = new[]
        {
            Hidden(5, shown: 20, life: TabLife.Suspended),  // you keep coming back to it
            Hidden(240, shown: 1, life: TabLife.Suspended), // opened once, hours ago: the one to go
            Hidden(30, shown: 3),
        };
        Assert.Equal(1, TabSleepPolicy.NextToFree(tabs, MemoryState.Low, SleepMode.Automatic));
    }

    [Fact]
    public void Mail_and_chat_are_freed_only_when_windows_is_nearly_out()
    {
        var mail = Hidden(600, shown: 0, life: TabLife.Suspended) with { Notifier = true };
        Assert.Null(TabSleepPolicy.NextToFree([mail], MemoryState.Low, SleepMode.Automatic));
        Assert.Equal(0, TabSleepPolicy.NextToFree([mail], MemoryState.Critical, SleepMode.Automatic));
        Assert.True(TabSleepPolicy.IsNotifier("mail.google.com"));
        Assert.False(TabSleepPolicy.IsNotifier("www.google.com"));
    }

    [Fact]
    public void Off_frees_only_when_windows_is_nearly_out()
    {
        var tab = Hidden(600, life: TabLife.Suspended);
        Assert.Null(TabSleepPolicy.NextToFree([tab], MemoryState.Low, SleepMode.Off));
        Assert.Equal(0, TabSleepPolicy.NextToFree([tab], MemoryState.Critical, SleepMode.Off));
    }

    [Fact]
    public void Pages_that_cannot_load_again_are_never_freed()
    {
        Assert.Null(TabSleepPolicy.NextToFree([Hidden(600, life: TabLife.Suspended) with { HasAddress = false }], MemoryState.Critical, SleepMode.Automatic));
        Assert.Null(TabSleepPolicy.NextToFree([Hidden(600, life: TabLife.Discarded)], MemoryState.Critical, SleepMode.Automatic));
    }

    [Theory]
    [InlineData(8.0, 16, SleepMode.Automatic, MemoryState.Plenty)]
    [InlineData(2.0, 16, SleepMode.Automatic, MemoryState.Low)]      // 12%: low
    [InlineData(2.0, 8, SleepMode.Automatic, MemoryState.Plenty)]    // 25% of a small computer: still fine
    [InlineData(2.0, 8, SleepMode.SaveMore, MemoryState.Low)]        // saving more: low sooner
    [InlineData(0.5, 16, SleepMode.Automatic, MemoryState.Critical)]
    [InlineData(0.9, 16, SleepMode.Off, MemoryState.Critical)]       // under 6%
    public void Windows_free_memory_is_read_as_plenty_low_or_nearly_out(double freeGb, int totalGb, SleepMode mode, MemoryState expected)
    {
        Assert.Equal(expected, TabSleepPolicy.Memory((long)(freeGb * Gb), totalGb * Gb, mode));
    }

    [Fact]
    public void Unknown_memory_frees_nothing()
    {
        Assert.Equal(MemoryState.Plenty, TabSleepPolicy.Memory(0, 0, SleepMode.SaveMore));
    }

    [Theory]
    [InlineData(false, "off")]  // sleeping was switched off: it stays off
    [InlineData(true, "auto")]
    public void Older_settings_become_the_one_choice(bool slept, string expected)
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-test-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "settings.json"),
                $"{{ \"Version\": 6, \"SleepHiddenTabs\": {(slept ? "true" : "false")}, \"MemoryBudgetMB\": 2048 }}");
            var s = Settings.Load(folder);
            Assert.Equal(expected, s.TabSleep);
            Assert.Empty(s.KeepAwakeSites);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }

    [Theory]
    [InlineData(null, SleepMode.Automatic)]
    [InlineData("auto", SleepMode.Automatic)]
    [InlineData("more", SleepMode.SaveMore)]
    [InlineData("off", SleepMode.Off)]
    public void The_setting_reads_as_a_mode_and_back(string? setting, SleepMode mode)
    {
        Assert.Equal(mode, TabSleepPolicy.ModeOf(setting));
        Assert.Equal(mode, TabSleepPolicy.ModeOf(TabSleepPolicy.SettingOf(mode)));
    }
}
