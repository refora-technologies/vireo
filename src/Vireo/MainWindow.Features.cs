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

    private DispatcherTimer? _holdTimer;
    private bool _heldOpen;

    /// <summary>Right-click, or press and hold, on back or forward shows the pages that way (as every browser does).</summary>
    private void WireHistoryMenus()
    {
        foreach (var (button, back) in new[] { (BackButton, true), (ForwardButton, false), (MenuBackButton, true), (MenuForwardButton, false) })
        {
            var b = button;
            var isBack = back;
            b.MouseRightButtonUp += (_, e) => { e.Handled = true; _ = ShowHistoryMenuAsync(b, isBack); };
            b.PreviewMouseLeftButtonDown += (_, _) =>
            {
                _heldOpen = false;
                _holdTimer?.Stop();
                _holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _holdTimer.Tick += (_, _) => { _holdTimer?.Stop(); _heldOpen = true; _ = ShowHistoryMenuAsync(b, isBack); };
                _holdTimer.Start();
            };
            b.PreviewMouseLeftButtonUp += (_, e) => { _holdTimer?.Stop(); if (_heldOpen) { _heldOpen = false; e.Handled = true; } };
            b.MouseLeave += (_, _) => _holdTimer?.Stop();
        }
    }

    internal async Task<List<HistoryStep>> HistoryStepsAsync(bool back)
    {
        if (Active?.View?.CoreWebView2 is not { } core) return [];
        try { return NavigationHistory.Steps(await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}"), back); }
        catch { return []; }
    }

    internal ContextMenu? HistoryMenu { get; private set; }
    internal Task ShowHistoryMenuForTest() => ShowHistoryMenuAsync(BackButton, back: true);

    private async Task ShowHistoryMenuAsync(FrameworkElement anchor, bool back)
    {
        var tab = Active;
        var steps = await HistoryStepsAsync(back);
        if (steps.Count == 0 || Active != tab || tab?.View?.CoreWebView2 is not { } core) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = anchor == BackButton || anchor == ForwardButton ? PlacementMode.Bottom : PlacementMode.Left };
        foreach (var step in steps)
        {
            var title = step.Title.Length > 60 ? step.Title[..60] + "…" : step.Title;
            var item = new MenuItem { Header = title, ToolTip = UrlInput.Display(step.Url) };
            var id = step.Id;
            item.Click += async (_, _) =>
            {
                MenuPopup.IsOpen = false;
                try { await core.CallDevToolsProtocolMethodAsync("Page.navigateToHistoryEntry", JsonSerializer.Serialize(new { entryId = id })); } catch { /* the page went away */ }
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var all = new MenuItem { Header = "Show full history", InputGestureText = Shortcuts.Label("history") };
        all.Click += (_, _) => { MenuPopup.IsOpen = false; ToggleDrawer("History", ShowHistory); };
        menu.Items.Add(all);
        HistoryMenu = menu;
        menu.IsOpen = true;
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

    private Popup? _zoomNote;
    private DispatcherTimer? _zoomNoteTimer;
    private TextBlock? _zoomNoteText;
    internal bool ZoomNoteShowing => _zoomNote?.IsOpen == true;
    internal string ZoomNoteText => _zoomNoteText?.Text ?? "";

    /// <summary>After a zoom (keys, menu or Ctrl + wheel) a small note at the page's top right says the size, with Reset; it goes by itself.</summary>
    private void ShowZoomNote()
    {
        if (Active?.View is not { } view || !IsVisible) return;
        var percent = $"{Math.Round(view.ZoomFactor * 100):0}%";
        // The ⋯ menu already shows the figure (it ticks there): no second note beside it.
        if (MenuPopup.IsOpen) return;
        if (_zoomNote is { IsOpen: true } && _zoomNoteText is not null)
        {
            _zoomNoteText.Text = percent;
            // Zoomed again while it was fading away: it stays, fully shown (the fade no longer closes it).
            if (UiKit.CardOf<Border>(_zoomNote) is { } shown && (shown.HasAnimatedProperties || shown.Opacity < 1))
            {
                shown.BeginAnimation(OpacityProperty, null);
                shown.Opacity = 1;
            }
        }
        else
        {
            _zoomNoteText = new TextBlock { Text = percent, FontSize = 13, FontFamily = UiKit.Mono, VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, Margin = new Thickness(4, 0, 10, 0) };
            var reset = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "Reset", Height = 28, FontSize = 12, Padding = new Thickness(12, 0, 12, 0) };
            reset.Click += (_, _) => ResetZoomActive();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(UiKit.Icon(0xE71E, 14, "Text2"));
            row.Children.Add(_zoomNoteText);
            row.Children.Add(reset);
            var card = new Border
            {
                Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 6, 6, 6), Child = row, Margin = new Thickness(16, 8, 16, 24), Opacity = 0,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 6, Direction = 270, Opacity = 0.3, Color = Colors.Black },
            };
            System.Windows.Documents.TextElement.SetForeground(card, UiKit.Brush("Text"));
            System.Windows.Documents.TextElement.SetFontFamily(card, (FontFamily)FindResource("UiFont"));
            System.Windows.Automation.AutomationProperties.SetName(card, "Zoom");
            card.MouseEnter += (_, _) => _zoomNoteTimer?.Stop();
            card.MouseLeave += (_, _) => _zoomNoteTimer?.Start();
            _zoomNote?.SetCurrentValue(Popup.IsOpenProperty, false);
            var frame = UiKit.Room(card);
            frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _zoomNote = new Popup
            {
                PlacementTarget = Pages, Placement = PlacementMode.Relative, HorizontalOffset = Math.Max(0, Pages.ActualWidth - frame.DesiredSize.Width), VerticalOffset = 0,
                StaysOpen = true, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = frame,
            };
            _zoomNote.IsOpen = true;
            Native.KeepJustAbove(_zoomNote, this);
            // Surface tension out of its top-right corner, like the find bar beside it (instant when reduced).
            Motion.SettleCard(card, new Point(1, 0), 240);
        }
        _zoomNoteTimer?.Stop();
        _zoomNoteTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1800) };
        _zoomNoteTimer.Tick -= HideZoomNote;
        _zoomNoteTimer.Tick += HideZoomNote;
        _zoomNoteTimer.Start();
    }

    /// <summary>For the self-test: the note starts fading away now (as when its time is up).</summary>
    internal void FadeZoomNoteForTest() => HideZoomNote(null, EventArgs.Empty);

    private void HideZoomNote(object? sender, EventArgs e)
    {
        _zoomNoteTimer?.Stop();
        if (_zoomNote is { } note && UiKit.CardOf<Border>(note) is { } card)
        {
            void Close() { note.IsOpen = false; if (_zoomNote == note) _zoomNote = null; }
            if (Motion.Reduced) { Close(); return; }
            // It goes quicker than it came (ease in); a zoom meanwhile keeps it (ShowZoomNote stops this fade).
            var fade = new DoubleAnimation(0, Motion.Ms(150)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fade.Completed += (_, _) => { if (card.Opacity < 0.05) Close(); };
            card.BeginAnimation(OpacityProperty, fade);
        }
    }
}
