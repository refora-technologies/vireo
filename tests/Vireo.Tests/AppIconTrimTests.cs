using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// Installed apps' taskbar icons are drawn edge to edge, as other browsers draw them: a picture's empty margin is cut off.
public class AppIconTrimTests
{
    private static BitmapSource Picture(int size, int x, int y, int w, int h)
    {
        var px = new byte[size * size * 4];
        for (var j = y; j < y + h; j++)
            for (var i = x; i < x + w; i++)
            {
                var o = (j * size + i) * 4;
                px[o] = 40; px[o + 1] = 40; px[o + 2] = 220; px[o + 3] = 255;
            }
        var b = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, px, size * 4);
        b.Freeze();
        return b;
    }

    [Fact]
    public void The_empty_margin_is_cut_off()
    {
        var t = WebApps.Trimmed(Picture(100, 30, 40, 40, 20));
        Assert.Equal(40, t.PixelWidth);
        Assert.Equal(20, t.PixelHeight);
    }

    [Fact]
    public void A_picture_without_margin_stays_as_it_is()
    {
        var p = Picture(64, 0, 0, 64, 64);
        Assert.Same(p, WebApps.Trimmed(p));
    }

    [Fact]
    public void A_picture_with_nothing_to_see_stays_as_it_is()
    {
        var p = Picture(64, 0, 0, 0, 0);
        Assert.Same(p, WebApps.Trimmed(p));
    }
}
