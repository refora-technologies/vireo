using System.Windows.Media;
using Vireo.Services;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The hidden top bar of an app window pushes the page down as it comes and gives the room back as it goes: the page is
    /// never under it, it moves in many small steps, and it is not resized while it moves (only once, at the end).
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
        var page = tab.View!.Handle;

        // Where the page's window is, frame by frame, while the bar moves.
        async Task<List<(int Top, int Height)>> Watch(bool down)
        {
            var seen = new List<(int, int)>();
            void OnFrame(object? s, EventArgs e) => seen.Add(Native.TopAndHeightForTest(page));
            CompositionTarget.Rendering += OnFrame;
            win.RevealBarForTest(down);
            await Task.Delay(700);
            CompositionTarget.Rendering -= OnFrame;
            seen.Add(Native.TopAndHeightForTest(page));
            return seen;
        }

        var (top, _) = win.BarEdgesForTest();
        var folded = Native.TopAndHeightForTest(page);
        Check("with the bar folded away the page has the window from its top", Math.Abs(folded.Top - top) <= 1, $"page at {folded.Top}, window inside at {top:0}");

        var downs = await Watch(true);
        var (_, barBottom) = win.BarEdgesForTest();
        var end = downs[^1];
        var tops = downs.Select(d => d.Top).Distinct().Count();
        var sizesWhileMoving = downs.Take(downs.Count - 1).Where(d => d.Top != end.Top).Select(d => d.Height).Distinct().Count();
        Check("the bar pushes the page down: nothing of the page is under it", Math.Abs(end.Top - barBottom) <= 1, $"page at {end.Top}, bar ends at {barBottom:0}");
        Check("the page moves down in many small steps", tops >= 8, $"{tops} places");
        Check("and is not resized while it moves", sizesWhileMoving <= 1, string.Join(" ", downs.Select(d => $"{d.Top}/{d.Height}")));
        Check("down, the page fits below the bar", end.Height == folded.Height - (end.Top - folded.Top), $"{end.Height} px tall, {folded.Height} with the bar away");

        var ups = await Watch(false);
        var back = ups[^1];
        var upTops = ups.Select(d => d.Top).Distinct().Count();
        var upSizes = ups.Take(ups.Count - 1).Where(d => d.Top != back.Top && d.Top != end.Top).Select(d => d.Height).Distinct().Count();
        Check("folding away gives the room back", back.Top == folded.Top && back.Height == folded.Height, $"{back.Top}/{back.Height}");
        Check("the page moves up in many small steps, not resized on the way", upTops >= 8 && upSizes <= 1, string.Join(" ", ups.Select(d => $"{d.Top}/{d.Height}")));

        win.Settings.HideTopBarInApps = before;
        MainWindow.ApplyBarModeEverywhere();
        win.Close();
    }
}
