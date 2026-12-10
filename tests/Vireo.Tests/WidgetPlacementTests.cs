using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class WidgetPlacementTests
{
    private static readonly PixelRect Work = new(0, 0, 1920, 1032); // a taskbar at the bottom

    [Fact]
    public void Put_at_the_bottom_right_it_grows_upward_and_comes_back_to_the_same_place()
    {
        var put = new PixelRect(1500, 600, 400, 420);
        var corner = WidgetPlacement.CornerOf(put, Work);
        Assert.Equal(ScreenCorner.BottomRight, corner);
        var anchor = WidgetPlacement.AnchorOf(put, corner);
        var tall = WidgetPlacement.Place(anchor, corner, 400, 900, Work); // options open
        Assert.Equal(put.Y + put.Height, tall.Y + tall.Height);
        Assert.Equal(put.X + put.Width, tall.X + tall.Width);
        var back = WidgetPlacement.Place(anchor, corner, 400, 420, Work); // options closed
        Assert.Equal(put, back);
    }

    [Theory]
    [InlineData(10, 10, ScreenCorner.TopLeft)]
    [InlineData(1500, 10, ScreenCorner.TopRight)]
    [InlineData(10, 600, ScreenCorner.BottomLeft)]
    [InlineData(1500, 600, ScreenCorner.BottomRight)]
    public void Each_corner_keeps_its_own_point(int x, int y, ScreenCorner expected)
    {
        var put = new PixelRect(x, y, 400, 420);
        var corner = WidgetPlacement.CornerOf(put, Work);
        Assert.Equal(expected, corner);
        var anchor = WidgetPlacement.AnchorOf(put, corner);
        var grown = WidgetPlacement.Place(anchor, corner, 460, 600, Work);
        Assert.Equal(anchor, WidgetPlacement.AnchorOf(grown, corner));
        Assert.Equal(put, WidgetPlacement.Place(anchor, corner, 400, 420, Work));
    }

    [Fact]
    public void It_never_leaves_the_work_area()
    {
        var anchor = (1910, 1030);
        var r = WidgetPlacement.Place(anchor, ScreenCorner.BottomRight, 400, 2000, Work);
        Assert.True(r.Y >= Work.Y && r.Y + r.Height <= Work.Y + Work.Height && r.X >= 0 && r.X + r.Width <= 1920);
    }

    [Fact]
    public void A_second_screen_to_the_left_with_a_taskbar_on_top()
    {
        var work = new PixelRect(-2560, 48, 2560, 1392); // 150 %: its own pixels
        var put = new PixelRect(-700, 700, 600, 630);
        var corner = WidgetPlacement.CornerOf(put, work);
        Assert.Equal(ScreenCorner.BottomRight, corner);
        var anchor = WidgetPlacement.AnchorOf(put, corner);
        var tall = WidgetPlacement.Place(anchor, corner, 600, 1300, work);
        Assert.True(tall.Y >= 48);
        Assert.Equal(put, WidgetPlacement.Place(anchor, corner, 600, 630, work));
    }
}
