using System.Windows.Media;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The hidden top bar of an app window pushes the page down as it comes and gives the room back as it goes: the page is
    /// never under it, it moves in many small steps, and it goes down and comes back whole: it is never resized.
    /// </summary>
    private async Task RunTopBarPushStepsAsync()
    {
        using var site = new PageSite().Html("/pushapp/", "<!doctype html><title>Push app</title><body style='margin:0;font:20px Segoe UI'><div style='height:40px;background:#c33'>top of the page</div><div style='height:4000px'></div></body>");
        var app = new WebApp("pushapp", "Push App", site.Base + "/pushapp/");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        var tab = win.Active!;
        await WaitFor(() => !tab.IsLoading && tab.Title == "Push app");
        var before = win.Settings.HideTopBarInApps;
        win.Settings.HideTopBarInApps = true;
        MainWindow.ApplyBarModeEverywhere();
        win.RevealBarForTest(false);
        await Task.Delay(1500);
        var view = tab.View!;
        // The page's height as laid out (it is resized only once per move), and the top of its red band on the screen as
        // Windows' compositor shows the window, frame by frame (the live page layer is what moves).
        int Height() => view.Bounds.Height;
        var probeX = Math.Max(4, view.Bounds.Left + 12);
        int? RedTop(System.Drawing.Bitmap bmp)
        {
            var x = Math.Min(probeX, bmp.Width - 1);
            for (var y = 0; y < bmp.Height; y++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.R > 60 && c.R > 2 * c.G && c.R > 2 * c.B) return y; // red, even under the bar's shadow
            }
            return null;
        }

        // Every frame while the bar moves: where the page's top is (screen pixels), and every height the page had meanwhile.
        async Task<(List<int> Tops, List<int> Heights)> Watch(bool down)
        {
            var heights = new List<int> { Height() };
            var (_, originTop) = Native.VisibleOrigin(win.Handle);
            var watching = Host.WindowCapture.WatchAsync(win.Handle, 750, RedTop);
            await Task.Delay(30);
            win.RevealBarForTest(down);
            var until = Environment.TickCount64 + 720;
            while (Environment.TickCount64 < until)
            {
                var h = Height();
                if (h != heights[^1]) heights.Add(h);
                await Task.Delay(4);
            }
            var frames = await watching;
            var tops = frames.Where(f => f.Seen is not null).Select(f => originTop + f.Seen!.Value).ToList();
            return (tops, heights);
        }

        var (top, _) = win.BarEdgesForTest();
        var folded = await Host.WindowCapture.WatchAsync(win.Handle, 150, RedTop);
        var (_, originAtRest) = Native.VisibleOrigin(win.Handle);
        var foldedTop = folded.LastOrDefault(f => f.Seen is not null).Seen is int ft ? originAtRest + ft : -1;
        var foldedHeight = Height();
        Check("with the bar folded away the page has the window from its top", Math.Abs(foldedTop - top) <= 1, $"page at {foldedTop}, window inside at {top:0}; {win.PushForTest}");
        var square = PageCorner(win);
        Check("folded away, the page's corners are square (it reaches the window's top)", !square.Curved, square.Said);

        var (downs, downHeights) = await Watch(true);
        var (_, barBottom) = win.BarEdgesForTest();
        var end = downs.Count > 0 ? downs[^1] : -1;
        var places = downs.Distinct().Count();
        Check("the bar pushes the page down: nothing of the page is under it", Math.Abs(end - barBottom) <= 1, $"page at {end}, bar ends at {barBottom:0}");
        Check("the page moves down in many small steps", places >= 5, $"{places} places: {string.Join(" ", downs.Distinct())}; {win.PushForTest}");
        Check("the page only ever moves down on the way", downs.Zip(downs.Skip(1)).All(p => p.Second >= p.First - 1), string.Join(" ", downs));
        Check("and is never resized, going down", downHeights.Count == 1 && Height() == foldedHeight, $"{string.Join(" ", downHeights)} -> {Height()} ({foldedHeight} with the bar away)");
        Check("down, the page keeps its size, its bottom past the window's", Height() == foldedHeight && view.Bounds.Top == (int)Math.Round(barBottom - top),
            $"{Height()} px tall from {view.Bounds.Top}, {foldedHeight} with the bar away");
        var curved = PageCorner(win);
        Check("with the bar down, the page's top corners curve under it, as in the browser", curved.Curved, curved.Said);

        var (ups, upHeights) = await Watch(false);
        var back = ups.Count > 0 ? ups[^1] : -1;
        var upPlaces = ups.Distinct().Count();
        Check("folding away gives the room back", Math.Abs(back - foldedTop) <= 1 && Height() == foldedHeight, $"{back}/{Height()}");
        Check("the page moves up in many small steps, never resized", upPlaces >= 5 && upHeights.Count == 1, $"{string.Join(" ", ups.Distinct())} | {string.Join(" ", upHeights)}");
        Check("the page only ever moves up on the way", ups.Zip(ups.Skip(1)).All(p => p.Second <= p.First + 1), string.Join(" ", ups));

        win.Settings.HideTopBarInApps = before;
        MainWindow.ApplyBarModeEverywhere();
        win.Close();
    }
}
