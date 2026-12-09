using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>Windows from the notification area open beside the taskbar, inside the work area, at the screen's own scaling.</summary>
public class TrayPlacementTests
{
    private static ScreenInfo Screen(int x, int y, int w, int h, int dpi, string taskbar = "bottom", int bar = 48, bool primary = true)
    {
        var b = new PixelRect(x, y, w, h);
        var t = bar * dpi / 96;
        var work = taskbar switch
        {
            "top" => new PixelRect(x, y + t, w, h - t),
            "left" => new PixelRect(x + t, y, w - t, h),
            "right" => new PixelRect(x, y, w - t, h),
            "hidden" => b,
            _ => new PixelRect(x, y, w, h - t),
        };
        return new ScreenInfo("s", b, work, dpi, primary);
    }

    private static bool Inside(PixelRect r, PixelRect area) => r.X >= area.X && r.Y >= area.Y && r.Right <= area.Right && r.Bottom <= area.Bottom;

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    public void Opens_above_a_bottom_taskbar_by_the_icon_at_the_screens_scaling(int dpi)
    {
        var s = Screen(0, 0, 2560, 1600, dpi);
        var icon = new PixelRect(2300, 1600 - 40 * dpi / 96, 24 * dpi / 96, 24 * dpi / 96);
        var r = TrayPlacement.Place(s, icon, 400, 560);
        Assert.InRange(r.Width, 400 * dpi / 96 - 1, 400 * dpi / 96 + 1);
        Assert.True(Inside(r, s.Work), $"{r} not inside {s.Work}");
        Assert.Equal(s.Work.Bottom - (int)Math.Round(12 * dpi / 96.0), r.Bottom);
        Assert.True(r.Right > 2000, "it opens on the icon's side, not across the screen");
    }

    [Fact]
    public void A_laptop_at_150_percent_beside_a_main_screen_at_100_gets_its_own_scaling_and_place()
    {
        // The case seen on a tester's laptop: the window opened lower left, over the taskbar.
        var main = Screen(0, 0, 1920, 1080, 96);
        var laptop = Screen(1920, 200, 2880, 1800, 144, primary: false);
        var icon = new PixelRect(1920 + 2600, 200 + 1800 - 50, 36, 36);
        var on = TrayPlacement.ScreenOf(icon, (0, 0), [main, laptop])!;
        Assert.Same(laptop, on);
        var r = TrayPlacement.Place(on, icon, 400, 560);
        Assert.Equal(600, r.Width);
        Assert.Equal(840, r.Height);
        Assert.True(Inside(r, laptop.Work), $"{r} not inside {laptop.Work}");
        Assert.True(r.X > 1920 + 1500);
    }

    [Theory]
    [InlineData("top")]
    [InlineData("left")]
    [InlineData("right")]
    [InlineData("hidden")]
    public void Follows_the_taskbar_to_any_edge(string edge)
    {
        var s = Screen(0, 0, 1920, 1080, 96, edge);
        var icon = edge switch
        {
            "top" => new PixelRect(1800, 10, 24, 24),
            "left" => new PixelRect(10, 1000, 24, 24),
            "right" => new PixelRect(1890, 1000, 24, 24),
            _ => new PixelRect(1800, 1050, 24, 24),
        };
        var r = TrayPlacement.Place(s, icon, 400, 560);
        Assert.True(Inside(r, s.Work), $"{r} not inside {s.Work}");
        switch (edge)
        {
            case "top": Assert.Equal(s.Work.Y + 12, r.Y); break;
            case "left": Assert.Equal(s.Work.X + 12, r.X); break;
            case "right": Assert.Equal(s.Work.Right - 12, r.Right); break;
            default: Assert.Equal(s.Work.Bottom - 12, r.Bottom); break;
        }
    }

    [Fact]
    public void A_screen_left_of_and_above_the_main_one_works_in_negative_coordinates()
    {
        var left = Screen(-2560, -400, 2560, 1440, 120, primary: false);
        var r = TrayPlacement.Place(left, new PixelRect(-200, -400 + 1440 - 45, 30, 30), 400, 560);
        Assert.True(Inside(r, left.Work), $"{r} not inside {left.Work}");
    }

    [Fact]
    public void Too_tall_for_a_small_screen_it_is_made_shorter_not_pushed_off()
    {
        var s = Screen(0, 0, 1366, 768, 144);
        var r = TrayPlacement.Place(s, null, 400, 560);
        Assert.True(Inside(r, s.Work), $"{r} not inside {s.Work}");
        Assert.True(r.Height < 560 * 1.5);
    }

    [Fact]
    public void Without_the_icon_it_opens_at_the_pointers_screen_by_the_clock_end()
    {
        var main = Screen(0, 0, 1920, 1080, 96);
        var second = Screen(1920, 0, 2560, 1440, 120, primary: false);
        var on = TrayPlacement.ScreenOf(null, (2500, 700), [main, second])!;
        Assert.Same(second, on);
        var r = TrayPlacement.Place(on, null, 400, 560);
        Assert.Equal(second.Work.Right - 15, r.Right);
    }
}
