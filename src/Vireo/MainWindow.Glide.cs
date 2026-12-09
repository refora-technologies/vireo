using System.Numerics;
using Microsoft.Web.WebView2.Core;
using Vireo.Host;
using Vireo.Models;
using Vireo.Services;
using Windows.UI.Composition;

namespace Vireo;

// Switching tabs: the new page glides in over the old one rather than snapping ("Zen Glide"). Both pages are live layers in
// Windows' compositor, so the glide moves the real pages (no pictures of them), on the compositor's own clock: the window's
// thread being busy does not make it stutter.
//
// No flash: the next page is shown first with nothing of it to be seen (fully clear, on top of the old one), draws there,
// and only then fades in; the old page stays under it until the glide is over.
public partial class MainWindow
{
    private int _glideRun;

    /// <summary>Pages shown but not yet seen while they draw (kept for the self-test: none, once switching has settled).</summary>
    internal static int PagesHeldOut => EveryWindow.Sum(w => w._tabs.Count(t => t.View is { IsVisible: true } v && v.Visual.Opacity < 1 && t != w._onScreen));

    /// <summary>A page got ready for a switch that did not happen goes back out of sight.</summary>
    private void PutAway(BrowserTab tab)
    {
        if (tab.View is not { } view || tab == _onScreen) return;
        view.IsVisible = false;
        view.Visual.Opacity = 1;
        if (view.CoreWebView2 is { } core) TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
    }

    /// <summary>
    /// Gets the page ready to show: on top of the one on screen, shown to the engine but fully clear, until it has drawn a
    /// frame. False: it did not draw in time (it is then shown as it is), or has no engine yet.
    /// </summary>
    private async Task<bool> PrepareAsync(BrowserTab tab)
    {
        if (tab.View is not { } view || view.CoreWebView2 is not { } core || OverviewShowing) return false;
        view.Visual.Opacity = 0;
        _frame.BringToFront(view);
        try { if (core.IsSuspended) { view.IsVisible = true; core.Resume(); } }
        catch { /* resumed as it shows */ }
        TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Normal);
        view.IsVisible = true;
        return await FrameDrawnAsync(core);
    }

    /// <summary>Whether the page drew a frame (two of its animation frames passed) within the time given.</summary>
    private static async Task<bool> FrameDrawnAsync(CoreWebView2 core, int ms = 250)
    {
        try
        {
            var frame = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                "{\"expression\":\"new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(()=>r(1))))\",\"awaitPromise\":true,\"silent\":true}");
            if (await Task.WhenAny(frame, Task.Delay(ms)) != frame)
            {
                _ = frame.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return false;
            }
            await frame;
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// The glide: the new page comes in over the old one from the side of its tab (from the right for a tab further right,
    /// from below for one further down), settling from a touch larger as it fades in. It is a touch larger by just enough
    /// that its edges never come short of the page's place. <paramref name="done"/> runs once it is over (or cut short).
    /// </summary>
    private void Glide(PageView view, int direction, bool vertical, Action done)
    {
        var c = Compositor;
        var v = view.Visual;
        var size = vertical ? v.Size.Y : v.Size.X;
        if (size < 10) { v.Opacity = 1; done(); return; }
        var shift = (float)Math.Min(14 * Scale, size * 0.02);
        var grown = 1 + 2 * (shift + 1) / size;
        var ms = Motion.Ms(240).TimeSpan;
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f)); // ease out (cubic)
        var soft = c.CreateCubicBezierEasingFunction(new Vector2(0.5f, 1f), new Vector2(0.89f, 1f));  // ease out (quadratic)
        v.CenterPoint = new Vector3(v.Size.X / 2, v.Size.Y / 2, 0);
        v.Properties.InsertVector3("Translation", Vector3.Zero);

        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, soft);
        fade.Duration = ms * 0.7;
        var scale = c.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(0, new Vector3(grown, grown, 1));
        scale.InsertKeyFrame(1, Vector3.One, ease);
        scale.Duration = ms;
        var slide = c.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, vertical ? new Vector3(0, direction * shift, 0) : new Vector3(direction * shift, 0, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, ease);
        slide.Duration = ms;
        v.StartAnimation("Opacity", fade);
        v.StartAnimation("Scale", scale);
        v.StartAnimation("Translation", slide);
        batch.End();
        batch.Completed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            // The tab may have been closed (its page let go) while it glided in: then there is nothing left to settle.
            try
            {
                v.Opacity = 1;
                v.Scale = Vector3.One;
                v.Properties.InsertVector3("Translation", Vector3.Zero);
            }
            catch (ObjectDisposedException) { }
            done();
        });
    }

    /// <summary>Stops a glide still running on the page and shows it whole, where it is.</summary>
    private static void SettleGlide(PageView view)
    {
        var v = view.Visual;
        v.StopAnimation("Opacity");
        v.StopAnimation("Scale");
        // "Translation" exists only once it is put in (a page that never glided has none: stopping it would throw).
        if (v.Properties.TryGetVector3("Translation", out _) == Windows.UI.Composition.CompositionGetValueStatus.Succeeded) v.StopAnimation("Translation");
        v.Opacity = 1;
        v.Scale = Vector3.One;
        v.Properties.InsertVector3("Translation", Vector3.Zero);
    }
}
