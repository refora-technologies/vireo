using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The everyday things every browser has: Ctrl/middle click opens links behind, back and forward keep a list (right-click or
/// hold), hard reload, view source, save page, picture in picture, the bookmarks bar shortcut, and a small zoom note.
/// </summary>
public partial class MainWindow
{
    private readonly BackgroundClicks _backgroundClicks = new();

    /// <summary>
    /// Tells Vireo when a Ctrl or middle click on a link begins (in the capture phase, before the page can rewrite the link),
    /// and Ctrl+Enter on a focused link.
    /// </summary>
    private const string BackgroundClickScript = """
        (()=>{if(window.__vireoBg)return;window.__vireoBg=1;const w=window.chrome&&chrome.webview;if(!w)return;
        const link=e=>{const p=e.composedPath?e.composedPath():[];for(const n of p){if(n&&n.tagName==='A'&&n.href)return n}return null};
        const say=s=>{try{w.postMessage({t:'bg-link',s:!!s})}catch(_){}};
        addEventListener('mousedown',e=>{if((e.button===1||(e.button===0&&(e.ctrlKey||e.metaKey))))if(link(e))say(e.shiftKey)},true);
        addEventListener('keydown',e=>{if(e.key==='Enter'&&(e.ctrlKey||e.metaKey)){const a=document.activeElement;if(a&&a.tagName==='A'&&a.href)say(e.shiftKey)}},true);})()
        """;

    private void AttachFeatures(CoreWebView2 core)
    {
        try { _ = core.AddScriptToExecuteOnDocumentCreatedAsync(BackgroundClickScript); } catch { /* the page went away */ }
    }

    private void OnBackgroundClickMessage(JsonElement root) =>
        _backgroundClicks.Note(Environment.TickCount64, root.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.True);

    /// <summary>Whether a new window the page asked for right now opens behind (it came from a Ctrl or middle click).</summary>
    private bool OpensInBackground(bool userInitiated) => _backgroundClicks.TakeBackground(Environment.TickCount64, userInitiated);

    // ---- Back and forward lists ----

    /// <summary>Right-click, or press and hold, on back or forward shows the pages that way (as every browser does).</summary>
    private void WireHistoryMenus() { /* the interface's back and forward buttons say so (Shell/toolbar.js) */ }

    internal async Task<List<HistoryStep>> HistoryStepsAsync(bool back)
    {
        if (Active?.View?.CoreWebView2 is not { } core) return [];
        try { return NavigationHistory.Steps(await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}"), back); }
        catch { return []; }
    }

    /// <summary>The last history list shown (for the self-test): its lines.</summary>
    internal List<MenuEntry>? HistoryMenu { get; private set; }
    internal Task ShowHistoryMenuForTest() => ShowHistoryListAsync(back: true, 0, 48);

    private void ShowHistoryList(bool back, double x, double y) => _ = ShowHistoryListAsync(back, x, y);

    /// <summary>The pages back (or forward) from this one, newest first, under the button; and "Show full history".</summary>
    private async Task ShowHistoryListAsync(bool back, double x, double y)
    {
        var tab = Active;
        var steps = await HistoryStepsAsync(back);
        if (steps.Count == 0 || Active != tab || tab?.View?.CoreWebView2 is not { } core) return;
        var items = new List<MenuEntry>();
        var i = 0;
        foreach (var step in steps)
        {
            var title = step.Title.Length > 60 ? step.Title[..60] + "…" : step.Title;
            items.Add(new MenuEntry($"step:{i++}", title.Length > 0 ? title : UrlInput.Display(step.Url), Hint: UrlInput.Display(step.Url), Kind: "tip-only", Img: IconUrl(SiteIcons.For(step.Url))));
        }
        items.Add(MenuEntry.Line);
        items.Add(new MenuEntry("all", "Show full history", Key: Shortcuts.Label("history")));
        HistoryMenu = items;
        ShowShellMenu("history", x, y + 4, items, async item =>
        {
            if (item == "all") { ToggleDrawer("History", ShowHistory); return; }
            if (!item.StartsWith("step:", StringComparison.Ordinal) || !int.TryParse(item[5..], out var n) || n >= steps.Count) return;
            try { await core.CallDevToolsProtocolMethodAsync("Page.navigateToHistoryEntry", JsonSerializer.Serialize(new { entryId = steps[n].Id })); } catch { /* the page went away */ }
        });
    }

    /// <summary>The page one step back (-1) or forward (+1), for opening it in a new tab (a middle click on the button).</summary>
    private async Task<string?> HistoryNeighbourAsync(CoreWebView2 core, int step)
    {
        try
        {
            var steps = NavigationHistory.Steps(await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}"), step < 0);
            return steps.FirstOrDefault()?.Url;
        }
        catch { return null; }
    }

    // ---- Page commands ----

    /// <summary>Ctrl+F5 / Ctrl+Shift+R: load the page again without anything kept from before (the cache is skipped).</summary>
    internal void HardReload()
    {
        if (Active?.View?.CoreWebView2 is not { } core) return;
        try { _ = core.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}"); }
        catch { try { core.Reload(); } catch { /* gone */ } }
    }

    /// <summary>Ctrl+U: the page's source in a new tab, next to it.</summary>
    internal void ViewSource()
    {
        if (Active is not { } tab || tab.IsStartPage || IsSettingsUrl(tab.Url)) return;
        if (!tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !tab.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return;
        _ = OpenTabAsync("view-source:" + tab.Url);
    }

    /// <summary>Ctrl+S: the engine's own "Save as" (the whole page, only the page, or as one file).</summary>
    internal async Task SavePageAsync()
    {
        if (Active is not { } tab || tab.IsStartPage || tab.View?.CoreWebView2 is not { } core) return;
        try { await core.ShowSaveAsUIAsync(); }
        catch { ShowToast("Could not save the page", "Try Save as PDF from the menu.", isError: true); }
    }

    /// <summary>Alt+Home: the start page, in this tab.</summary>
    internal void GoHome()
    {
        if (Active is { } tab && !tab.IsStartPage) Navigate(tab, null);
    }

    /// <summary>
    /// Picture in picture: the video playing (else the biggest one) floats in a small window of its own; again, it comes back.
    /// Asked through DevTools as a user action, which the page's own rule for picture in picture needs.
    /// </summary>
    /// <summary>Until then, a window a page asks to open is not counted as asked for by the person (see TogglePictureInPictureAsync).</summary>
    private DateTime _pipClickUntil;

    internal async Task<bool> TogglePictureInPictureAsync()
    {
        if (Active?.View?.CoreWebView2 is not { } core) return false;
        const string js = """
            (async()=>{if(document.pictureInPictureElement){await document.exitPictureInPicture();return 'off'}
            const vs=[...document.querySelectorAll('video')].filter(v=>v.readyState>0&&!v.disablePictureInPicture);
            if(!vs.length)return 'none';
            const area=v=>{const r=v.getBoundingClientRect();return r.width*r.height};
            const v=vs.find(v=>!v.paused)||vs.sort((a,b)=>area(b)-area(a))[0];
            await v.requestPictureInPicture();return 'on'})()
            """;
        try
        {
            // The engine needs a click for picture in picture, so the call is made as one. For a moment after, the page may not
            // use that click to open windows (OnNewWindowRequested treats them as not asked for).
            _pipClickUntil = DateTime.UtcNow.AddSeconds(2);
            var answer = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = js, userGesture = true, awaitPromise = true, returnByValue = true }));
            using var doc = JsonDocument.Parse(answer);
            var value = doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) ? v.GetString() : null;
            if (value == "none") ShowToast("No video on this page", "Picture in picture works with a video that is playing.");
            else if (value is null) ShowToast("Picture in picture is not available", "This page does not allow it.");
            return value is "on" or "off";
        }
        catch { return false; }
    }

    /// <summary>Ctrl+Shift+B: the bookmarks bar shown all the time, or hidden.</summary>
    internal void ToggleBookmarksBar()
    {
        if (IsApp) return;
        _settings.BookmarksBar = BookmarksBarMode.ToggledBookmarksBar(_settings.BookmarksBar);
        _settings.Commit();
        foreach (var w in s_windows) w.UpdateBookmarksBar();
        if (_settings.BookmarksBar != "always") return;
        if (_settings.TabSide != TabSide.Top) ShowToast("Bookmarks bar on", "It shows when the tabs are along the top.");
        else if (_library.BookmarksIn("").Count == 0 && _library.FoldersIn("").Count == 0) ShowToast("Bookmarks bar on", Shortcuts.Label("bookmark") is { Length: > 0 } k ? $"It shows once a page is bookmarked ({k})." : "It shows once a page is bookmarked.");
    }

    /// <summary>Ctrl+Shift+Delete: Settings, at "Clear browsing data".</summary>
    internal async Task ShowClearDataAsync()
    {
        await ShowSettingsAsync();
        if (_settingsSearch is { } search) search.Text = "Clear browsing data";
    }

    // ---- The zoom note ----

    private bool _zoomNoteShown;
    private string _zoomNoteText = "";
    internal bool ZoomNoteShowing => _zoomNoteShown;
    internal string ZoomNoteText => _zoomNoteText;

    /// <summary>After a zoom (keys, menu or Ctrl + wheel) a small note at the page's top right says the size, with Reset; it goes by itself.</summary>
    private void ShowZoomNote()
    {
        if (Active?.View is not { } view || !IsVisible) return;
        var percent = $"{Math.Round(ZoomOf(view) * 100):0}%";
        // The menu already shows the figure (it ticks there): no second note beside it.
        if (MenuOpen) return;
        _zoomNoteText = percent;
        _zoomNoteShown = true;
        Shell.Post("zoom-note", new { text = percent });
    }

    /// <summary>For the self-test: the note starts fading away now (as when its time is up).</summary>
    internal void FadeZoomNoteForTest() { _zoomNoteShown = false; Shell.Post("zoom-note", new { hide = true }); }

    /// <summary>The note went (its time was up), or Reset was pressed on it.</summary>
    private void OnShellZoomNote(string action)
    {
        if (action == "reset") ResetZoomActive();
        else _zoomNoteShown = false;
    }
}
