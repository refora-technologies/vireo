using System.Runtime.CompilerServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Vireo.Services;

namespace Vireo;

// Pages still shown by the WPF page control (the Apps popup, a page's own picture in picture, an extension's popup, Page
// Grabber's list) keep the old care: the control's window belongs to the engine, and showing or hiding it is a message
// Windows waits on the engine for, so it is told only once the engine answers. (A browser window's pages no longer need
// this: they are drawn through Windows' compositor, see MainWindow.EngineCalls.cs.)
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
        try { if (WpfControllerOf(view) is { } controller && controller.IsVisible != view.IsVisible) controller.IsVisible = view.IsVisible; }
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

    /// <summary>The WPF control keeps its controller internal: found once, by reflection (see the old notes in git).</summary>
    private static CoreWebView2Controller? WpfControllerOf(WebView2 view)
    {
        try
        {
            const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            for (var t = view.GetType(); t is not null; t = t.BaseType)
            {
                if (t.GetProperty("CoreWebView2Controller", Any | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(view) is CoreWebView2Controller c) return c;
                foreach (var f in t.GetFields(Any | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    var v = f.GetValue(view);
                    if (v is CoreWebView2Controller direct) return direct;
                    if (v is null || f.FieldType.IsValueType || f.FieldType == typeof(object)) continue;
                    for (var it = v.GetType(); it is not null; it = it.BaseType)
                        if (it.GetProperty("CoreWebView2Controller", Any | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(v) is CoreWebView2Controller inner) return inner;
                }
            }
        }
        catch { /* not found */ }
        return null;
    }
}
