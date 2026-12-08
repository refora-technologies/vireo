using System.IO;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.Core;
using Vireo.Services;

namespace Vireo;

// Smooth scrolling as Zen has it (Assets/smoothscroll.js): every page, in every tab and app window, and the Apps popup's list,
// glides with the mouse wheel.
// The style ("zen", "quick", "off") is written into the script each page starts with, and told to pages already open.
public partial class MainWindow
{
    private static string? s_smoothScript;
    private static readonly ConditionalWeakTable<CoreWebView2, string> s_smoothScriptIds = new();

    private static string SmoothStyle(Settings s) => s.SmoothScroll is "zen" or "quick" ? s.SmoothScroll : "off";

    private static string SmoothScriptFor(string style)
    {
        s_smoothScript ??= ReadSmoothScript();
        return s_smoothScript.Length == 0 ? "" : s_smoothScript.Replace("__VIREO_SMOOTH__", style);
    }

    private static string ReadSmoothScript()
    {
        try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "smoothscroll.js")); } catch { return ""; }
    }

    /// <summary>
    /// The script, in place before the tab's first page loads (EnsureViewAsync waits, at its end, until every script added
    /// so far is in). And should a page still come without it, it is given the script once its document is there (the
    /// script runs only once a page).
    /// </summary>
    private void AttachSmoothScroll(CoreWebView2 core)
    {
        _ = InjectSmoothScrollAsync(core, SmoothStyle(_settings));
        core.DOMContentLoaded += async (_, _) =>
        {
            var style = SmoothStyle(_settings);
            if (style == "off") return;
            try
            {
                // Quietly: ExecuteScriptAsync would count as a click on every page (letting it open windows and redirect).
                if (await EvaluateQuietlyAsync(core, "!!window.__vireoSmooth") != "true")
                    await EvaluateQuietlyAsync(core, SmoothScriptFor(style));
            }
            catch { /* the page went meanwhile */ }
        };
    }

    /// <summary>A page outside the browser windows (the Apps popup): the style chosen in Settings, in place before it loads.</summary>
    internal static Task SmoothScrollInAsync(CoreWebView2 core) => InjectSmoothScrollAsync(core, SettingsNow is { } s ? SmoothStyle(s) : "off");

    private static async Task InjectSmoothScrollAsync(CoreWebView2 core, string style)
    {
        var script = SmoothScriptFor(style);
        if (script.Length == 0) return;
        try
        {
            if (s_smoothScriptIds.TryGetValue(core, out var old)) { core.RemoveScriptToExecuteOnDocumentCreated(old); s_smoothScriptIds.Remove(core); }
            var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            s_smoothScriptIds.AddOrUpdate(core, id);
        }
        catch { /* a page that closed meanwhile */ }
    }

    /// <summary>The setting changed: new pages start with the new style, and every open page switches now.</summary>
    internal static void ApplySmoothScrollEverywhere()
    {
        foreach (var w in EveryWindow)
        {
            var style = SmoothStyle(w._settings);
            foreach (var t in w._tabs)
                if (t.View?.CoreWebView2 is { } core)
                {
                    _ = InjectSmoothScrollAsync(core, style);
                    RunQuietly(core, $"window.__vireoSmooth && window.__vireoSmooth.set('{style}')");
                }
        }
        if (Controls.PrismWidget.Page is { } apps && SettingsNow is { } settings)
        {
            var style = SmoothStyle(settings);
            _ = InjectSmoothScrollAsync(apps, style);
            RunQuietly(apps, $"window.__vireoSmooth && window.__vireoSmooth.set('{style}')");
        }
    }
}
