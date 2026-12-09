using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The Page Grabber: the phone's page (<c>Assets/grabber.html</c>, its desktop layout) in a card over the page, with
/// previews of what it will download. The collection is shared with the phone (<see cref="PageGrab"/>).
/// </summary>
public partial class MainWindow
{
    private Popup? _grabPopup;
    private WebView2? _grabView;
    private BrowserTab? _grabTab;
    private List<PageGrab.Row> _grabRows = [];

    /// <summary>What the grabber found (for tests); empty while it is closed.</summary>
    internal IReadOnlyList<PageGrab.Row> GrabberRows => _grabPopup is null ? [] : _grabRows;
    internal bool GrabberShowing => _grabPopup is not null;
    internal WebView2? GrabberView => _grabView;

    internal async Task ShowBatchGrabberAsync()
    {
        var tab = Active;
        if (tab?.View?.CoreWebView2 is not { } core || _env is null) return;
        if (_grabPopup is not null) { CloseGrabber(); return; } // the same key again closes it

        string json = "{}";
        try { json = await core.ExecuteScriptAsync(PageGrab.Script); } catch { /* a page that is going away */ }
        _grabTab = tab;
        _grabRows = PageGrab.Collect(tab.Media, json, tab.DisplayTitle, tab.Url);

        HideMenu();
        CloseDrawer();

        // One window over the page: the dim (a click on it closes) and the card in its middle. The page draws the card,
        // corners and all, on a clear background; the dim and the shadow are here.
        var body = BodyScreenRect();
        var width = Math.Min(980, body.Width - 48);
        var height = Math.Min(700, body.Height - 48);
        var view = new WebView2 { Width = width, Height = height, DefaultBackgroundColor = System.Drawing.Color.Transparent };
        var card = new Border
        {
            Width = width, Height = height, CornerRadius = new CornerRadius(16), Child = view,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.5, Color = Colors.Black },
        };
        var dim = new Grid { Width = body.Width, Height = body.Height, Background = new SolidColorBrush(Color.FromArgb(App.LightLook && !_private ? (byte)0x66 : (byte)0x99, 0, 0, 0)) };
        dim.Children.Add(card);
        dim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == dim) CloseGrabber(); };
        dim.KeyDown += (_, e) => { if (e.Key == Key.Escape) CloseGrabber(); };
        var popup = new Popup { AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.Fade, Placement = PlacementMode.Absolute, HorizontalOffset = body.X, VerticalOffset = body.Y, Child = dim };
        _grabPopup = popup;
        _grabView = view;
        Native.KeepWithWindow(popup, Handle);
        popup.IsOpen = true;
        // It sits over the page: moving or resizing the window, or leaving it minimized, closes it.
        LocationChanged += GrabberGone;
        SizeChanged += GrabberGone;
        StateChanged += GrabberGone;

        try
        {
            await view.EnsureCoreWebView2Async(_env);
            TellVisibilityWhenAnswering(view);
            if (_grabView != view) return; // closed while it started
            var c = view.CoreWebView2;
            c.Settings.AreDefaultContextMenusEnabled = false;
            c.Settings.AreDevToolsEnabled = false;
            c.Settings.IsZoomControlEnabled = false;
            c.Settings.IsStatusBarEnabled = false;
            c.SetVirtualHostNameToFolderMapping(StartHost, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
            c.NewWindowRequested += (_, e) => e.Handled = true;
            c.WebMessageReceived += (_, e) => OnGrabberMessage(view, e.WebMessageAsJson);
            // The Grey colours (Windows' accent and greys), as on the start page and the reader.
            if (!_private && WindowsAccentScript is { } accentScript) await c.AddScriptToExecuteOnDocumentCreatedAsync(accentScript);
            if (_grabView != view) return;
            var look = "desk" + (_private ? ",private" : App.LightLook ? ",light" : App.BlackLook ? ",black" : "");
            c.Navigate($"https://{StartHost}/grabber.html#{look}");
            view.Focus();
        }
        catch { CloseGrabber(); }
    }

    private void OnGrabberMessage(WebView2 view, string json)
    {
        if (_grabView != view) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            switch (root.GetProperty("t").GetString())
            {
                case "grab-hello":
                    var page = _grabTab is { } t ? t.DisplayTitle : "";
                    view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(PageGrab.Data(_grabRows, page)));
                    break;
                case "grab-go":
                    var picked = root.GetProperty("picked").EnumerateArray().Select(x => x.GetInt32()).Where(i => i >= 0 && i < _grabRows.Count).Select(i => _grabRows[i].Item).ToList();
                    if (_grabTab is { } tab) _ = DownloadGrabbedAsync(tab, picked);
                    break;
                case "grab-close":
                    CloseGrabber();
                    break;
            }
        }
        catch { /* a message this side does not know */ }
    }

    internal void CloseGrabber()
    {
        if (_grabPopup is not { } popup) return;
        _grabPopup = null;
        LocationChanged -= GrabberGone;
        SizeChanged -= GrabberGone;
        StateChanged -= GrabberGone;
        var view = _grabView;
        _grabView = null;
        popup.IsOpen = false;
        popup.Child = null;
        view?.Dispose();
        FocusPage(Active?.View);
    }

    private void GrabberGone(object? sender, EventArgs e) => CloseGrabber();

    /// <summary>Downloads every row (for tests: the page's own choice is checked by its look, the saving here).</summary>
    internal Task GrabAllForTestAsync() => _grabTab is { } tab ? DownloadGrabbedAsync(tab, [.. _grabRows.Select(r => r.Item)]) : Task.CompletedTask;

    private async Task DownloadGrabbedAsync(BrowserTab tab, List<GrabbedItem> picked)
    {
        if (picked.Count == 0) return;
        var core = tab.View?.CoreWebView2;
        var referer = core?.Source ?? tab.Url;
        var agent = core?.Settings.UserAgent;
        foreach (var item in picked)
        {
            // What Vireo found playing is saved as a video (its best quality), the rest as files with the page's cookies.
            if (item.StreamMedia is { } media && (media.Choices.FirstOrDefault(c => !c.AudioOnly) ?? media.Choices.FirstOrDefault()) is { } best)
            {
                _ = StartChoiceAsync(tab, media, best);
                continue;
            }
            string? cookie = null;
            if (core is not null)
            {
                try
                {
                    var cookies = await core.CookieManager.GetCookiesAsync(item.Url);
                    if (cookies.Count > 0) cookie = string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));
                }
                catch { /* without cookies, then */ }
            }
            Downloads.Add(new DownloadRequest(item.Url, item.FileName, referer, agent, cookie));
        }
        ShowToast("Downloading", picked.Count == 1 ? picked[0].FileName : $"{picked.Count} files", ShowDownloads);
    }
}
