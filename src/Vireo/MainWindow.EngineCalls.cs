using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using Vireo.Services;

namespace Vireo;

// A page's window belongs to the page engine (msedgewebview2). Showing it, hiding it, or giving it the keyboard is a message
// Windows sends to the engine and waits on: while the engine is busy (a heavy site, a slow computer), the window would stop
// answering until it was done, for seconds ("Not responding", found in real use and in the self-test: VIREO_STEPS=enginehang).
// So these are done only once the engine answers, which a thread of its own asks it (with a message that does nothing): the
// window goes on answering meanwhile, and the page catches up when the engine does.
public partial class MainWindow
{
    private sealed class Shown { public int Version; }
    private static readonly ConditionalWeakTable<WebView2, Shown> s_shown = new();

    /// <summary>
    /// The WPF control tells the engine at once (and waits) when the page is shown or hidden; its handler is taken off and this
    /// one put on, which tells the engine once it answers. The page's host window, Vireo's own, shows and hides at once as before.
    /// </summary>
    internal static void TellVisibilityWhenAnswering(WebView2 view)
    {
        try
        {
            // The handler is on the control's inner helper (WebView2Base, not public), held in one of the control's fields.
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            object? target = null;
            System.Reflection.MethodInfo? method = null;
            for (var type = view.GetType(); type is not null && method is null; type = type.BaseType)
            {
                method = type.GetMethod("UIElement_IsVisibleChanged", Any | System.Reflection.BindingFlags.DeclaredOnly);
                if (method is not null) { target = view; break; }
                foreach (var field in type.GetFields(Any | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType.IsValueType || field.GetValue(view) is not { } inner) continue;
                    for (var t = inner.GetType(); t is not null && method is null; t = t.BaseType)
                        method = t.GetMethod("UIElement_IsVisibleChanged", Any | System.Reflection.BindingFlags.DeclaredOnly);
                    if (method is not null) { target = inner; break; }
                }
            }
            if (method is null || target is null) { App.Log("The page view's visibility handler was not found", null); return; }
            var theirs = (DependencyPropertyChangedEventHandler)Delegate.CreateDelegate(typeof(DependencyPropertyChangedEventHandler), target, method);
            view.IsVisibleChanged -= theirs;
            view.IsVisibleChanged += (_, _) => _ = TellVisibilityAsync(view);
        }
        catch (Exception e) { App.Log("Taking the page view's visibility handler off", e); }
    }

    private static async Task TellVisibilityAsync(WebView2 view)
    {
        var shown = s_shown.GetOrCreateValue(view);
        var version = ++shown.Version;
        if (!await EngineAnswersAsync(view)) return;
        if (version != shown.Version) return; // shown or hidden again meanwhile: that one tells it
        // A page whose window is closing, or Vireo shutting down, is told nothing: its engine may already be gone, and a call
        // into a page view whose engine has gone ends the whole program, uncatchably (seen twice, as Vireo closed its windows;
        // that was the control's own handler, which this one replaces).
        if (s_leaving || view.Dispatcher.HasShutdownStarted || PresentationSource.FromVisual(view) is null) return;
        try { if (ControllerOf(view) is { } controller && controller.IsVisible != view.IsVisible) controller.IsVisible = view.IsVisible; }
        catch { /* the page went away */ }
    }

    /// <summary>
    /// Waits (without holding the window) until the engine behind the page answers, or <paramref name="maxMs"/> have passed.
    /// Almost always at once. False: the page went away meanwhile.
    /// </summary>
    internal static async Task<bool> EngineAnswersAsync(WebView2 view, int maxMs = 30000)
    {
        var host = view.Handle;
        if (host == IntPtr.Zero) return true;
        var answered = await Task.Run(() =>
        {
            var until = Environment.TickCount64 + maxMs;
            while (Environment.TickCount64 < until)
            {
                if (Native.InnerWindowAnswers(host, 250)) return true;
                Thread.Sleep(20); // a hung engine refuses at once: not a busy loop
            }
            return false;
        });
        if (!answered) App.Log($"The page engine did not answer for {maxMs / 1000} s", null);
        return view.Handle != IntPtr.Zero;
    }

    /// <summary>Whether the engine was told the tab's page is shown (for the self-test).</summary>
    internal static bool? EngineSeesShownForTest(Models.BrowserTab tab) => tab.View is { } v && ControllerOf(v) is { } c ? c.IsVisible : null;

    /// <summary>The engine itself changing a page's zoom, as it does on its own (for the self-test).</summary>
    internal static void SetEngineZoomForTest(Models.BrowserTab tab, double zoom)
    {
        if (tab.View is { } v && ControllerOf(v) is { } c) c.ZoomFactor = zoom;
    }

    /// <summary>The page gets the keyboard, once the engine answers (giving it is a message the engine is waited on for).</summary>
    internal void FocusPage(WebView2? view)
    {
        if (view is null) return;
        _ = FocusPageAsync(view);
    }

    /// <summary>
    /// The address bar gets the keyboard. Taken from a page, Windows tells the page's window first and waits for it: so when a
    /// page has it, the engine is asked first (without holding the window).
    /// </summary>
    internal void FocusAddressBar()
    {
        if (PageWithKeyboard() is not { } page) { Address.Focus(); return; }
        _ = FocusAddressBarAsync(page);
    }

    private async Task FocusAddressBarAsync(WebView2 page)
    {
        await EngineAnswersAsync(page);
        if (PageWithKeyboard() == page) Address.Focus(); // unless the keyboard went elsewhere meanwhile
    }

    /// <summary>The page whose window has the keyboard (as Windows sees it: WPF does not always know), if any.</summary>
    private WebView2? PageWithKeyboard()
    {
        var focus = Native.FocusInOtherProcess();
        if (focus == IntPtr.Zero) return null;
        foreach (var t in _tabs) if (t.View is { } v && Native.IsInside(v.Handle, focus)) return v;
        return null;
    }

    private async Task FocusPageAsync(WebView2 view)
    {
        using var _crumb = Breadcrumbs.Scope("giving a page the keyboard");
        if (!await EngineAnswersAsync(view)) return;
        if (view.IsVisible) view.Focus();
    }
}
