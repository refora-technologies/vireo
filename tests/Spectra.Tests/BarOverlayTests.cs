using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

// The hidden top bar comes down over the page (as Zen's does): the bar moves and the page is cut along its top, the page
// itself never moves or changes size.
public class BarOverlayTests
{
    private const double Full = 88; // tabs (40) + toolbar (48)

    [Fact]
    public void Folded_the_bar_is_moved_wholly_out_of_the_window_and_covers_nothing()
    {
        Assert.Equal(-Full, BarOverlay.Shift(0, Full));
        Assert.Equal(0, BarOverlay.CoveredHeight(0, Full));
        Assert.Equal(0, BarOverlay.CaptionHeight(0, 40, Full));
    }

    [Fact]
    public void Shown_the_bar_sits_in_place_covering_its_full_height_and_its_top_row_drags_the_window()
    {
        Assert.Equal(0, BarOverlay.Shift(1, Full));
        Assert.Equal(Full, BarOverlay.CoveredHeight(1, Full));
        Assert.Equal(40, BarOverlay.CaptionHeight(1, 40, Full));
    }

    [Fact]
    public void Halfway_the_bar_covers_half_its_height_and_only_the_part_of_the_top_row_come_down_drags()
    {
        Assert.Equal(-44, BarOverlay.Shift(0.5, Full), 6);
        Assert.Equal(44, BarOverlay.CoveredHeight(0.5, Full), 6);
        Assert.Equal(0, BarOverlay.CaptionHeight(0.25, 40, Full)); // 22 px down: none of the 40 px tab row yet
        Assert.Equal(18, BarOverlay.CaptionHeight(0.75, 40, Full), 6); // 22 px still above the window: 18 px of the tab row
    }

    [Fact]
    public void Out_of_range_reveals_and_heights_are_held_to_the_bar()
    {
        Assert.Equal(-Full, BarOverlay.Shift(-0.3, Full));
        Assert.Equal(0, BarOverlay.Shift(1.4, Full));
        Assert.Equal(0, BarOverlay.Shift(0.5, -10));
        Assert.Equal(0, BarOverlay.CoveredHeight(0.5, 0));
    }

    [Fact]
    public void The_slide_eases_out_from_zero_to_one()
    {
        Assert.Equal(0, BarOverlay.Ease(0));
        Assert.Equal(1, BarOverlay.Ease(1));
        Assert.Equal(0.875, BarOverlay.Ease(0.5), 6); // quick to start: most of the way by half time
        Assert.Equal(0, BarOverlay.Ease(-1));
        Assert.Equal(1, BarOverlay.Ease(2));
        var last = -1.0;
        for (var t = 0.0; t <= 1.0001; t += 0.05) { var e = BarOverlay.Ease(t); Assert.True(e >= last); last = e; }
    }

    [Fact]
    public void The_page_is_cut_from_its_top_to_the_bar_bottom_in_whole_pixels()
    {
        // 125%: the full bar (88) ends 110 px below the window's top, where the page starts.
        Assert.Equal(110, BarOverlay.CutPixels(barBottomPx: 129 + 110, pageTopPx: 129, pageHeightPx: 1025));
        Assert.Equal(55, BarOverlay.CutPixels(129 + 54.6, 129, 1025)); // rounded to the nearest pixel
        Assert.Equal(0, BarOverlay.CutPixels(129, 129, 1025));         // folded: nothing cut
    }

    [Fact]
    public void The_cut_never_goes_above_the_page_nor_past_its_bottom()
    {
        Assert.Equal(0, BarOverlay.CutPixels(100, 200, 800));   // the bar ends above the page (a page lower in the window)
        Assert.Equal(800, BarOverlay.CutPixels(2000, 200, 800));
        Assert.Equal(0, BarOverlay.CutPixels(300, 200, 0));
        Assert.Equal(0, BarOverlay.CutPixels(double.NaN, 200, 800));
    }
}
