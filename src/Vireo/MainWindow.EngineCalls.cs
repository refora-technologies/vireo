using Vireo.Host;
using Vireo.Services;

namespace Vireo;

// A page is drawn into Vireo's window by the engine through Windows' compositor: there is no window of the engine's inside
// Vireo's. Showing a page, hiding it or giving it the keyboard is a call to the engine's browser process (which does not
// wait on the page's own process), so a busy page cannot hold Vireo's window any more. With the old page control it could:
// its window belonged to the engine, and Windows waited on the engine for every show, hide and focus.
public partial class MainWindow
{
    /// <summary>Whether the page is still there to be told things (kept for the callers written for the old control).</summary>
    internal static async Task<bool> EngineAnswersAsync(PageView view, int maxMs = 30000)
    {
        int pid;
        try { pid = view.CoreWebView2 is { } core ? (int)core.BrowserProcessId : 0; }
        catch { return false; }
        if (pid == 0) return !view.IsDisposed;
        var answered = await Task.Run(() =>
        {
            var until = Environment.TickCount64 + maxMs;
            while (Environment.TickCount64 < until)
            {
                if (Native.EngineProcessAnswers(pid, 250)) return true;
                Thread.Sleep(20); // a hung engine refuses at once: not a busy loop
            }
            return false;
        });
        if (!answered) App.Log($"The page engine did not answer for {maxMs / 1000} s", null);
        return !view.IsDisposed;
    }

    /// <summary>Whether the engine was told the tab's page is shown (for the self-test).</summary>
    internal static bool? EngineSeesShownForTest(Models.BrowserTab tab)
    {
        try { return tab.View?.Controller?.IsVisible; } catch { return null; }
    }

    /// <summary>The engine itself changing a page's zoom, as it does on its own (for the self-test).</summary>
    internal static void SetEngineZoomForTest(Models.BrowserTab tab, double zoom)
    {
        if (tab.View is { } v) v.ZoomFactor = zoom;
    }

    /// <summary>
    /// What is wrong with the page on screen, if anything (null: the active tab's page is shown, awake, in front and
    /// drawing). For the self-test, which checks it after every switch.
    /// </summary>
    internal async Task<string?> ShownProblemAsync()
    {
        if (Active is not { } tab) return "no active tab";
        if (tab.View is not { } v) return "no page";
        var problems = new List<string>();
        if (_onScreen != tab) problems.Add("another tab counts as on screen");
        if (!v.IsVisible) problems.Add("page hidden");
        if (!v.Visual.IsVisible) problems.Add("visual hidden");
        if (v.Visual.Opacity < 0.99f) problems.Add($"opacity {v.Visual.Opacity:0.00}");
        if (tab.Life != TabLife.Active) problems.Add("counted as " + tab.Life);
        foreach (var t in _tabs) if (t != tab && t.View is { IsVisible: true }) problems.Add($"also shown: {t.Title}");
        try
        {
            if (v.Controller is { } c && !c.IsVisible) problems.Add("the engine was told it is hidden");
            if (v.CoreWebView2 is not { } core) problems.Add("no engine");
            else
            {
                if (core.IsSuspended) problems.Add("asleep");
                if (!await FrameDrawnAsync(core, 3000)) problems.Add("draws no frame");
                if (await core.ExecuteScriptAsync("document.visibilityState") is var vis && vis != "\"visible\"") problems.Add("the page says " + vis);
            }
        }
        catch (Exception e) { problems.Add(e.GetType().Name); }
        return problems.Count == 0 ? null : string.Join(", ", problems);
    }

    /// <summary>The page gets the keyboard (if it is shown).</summary>
    internal void FocusPage(PageView? view)
    {
        if (view is null || view.IsDisposed || !view.IsVisible) return;
        using var _crumb = Breadcrumbs.Scope("giving a page the keyboard");
        view.Focus();
    }

    /// <summary>The address bar gets the keyboard.</summary>
    internal void FocusAddressBar() => Address.Focus();
}
