using Android.Views;
using Android.Webkit;
using Android.Widget;
using AndroidX.WebKit;
using Color = Android.Graphics.Color;
using AWebView = Android.Webkit.WebView;

namespace Spectra.Mobile;

/// <summary>
/// Your things, inside the browser: Downloads, Bookmarks, History and Settings as one screen over the page (not tabs),
/// switched at the bottom where the thumb is. Signal: it owns the status bar, a 28/36 title (on the page itself), a cross,
/// and a docked flat bottom bar whose shown section has a 2 dp line over it. Back, or the cross, returns to the page.
/// Its pages are Spectra's own (assets/web), shown in a page view of its own that is kept, so opening it again is instant.
/// </summary>
public sealed class Hub : IOverlay
{
    public enum Section { Downloads, Bookmarks, History, Settings }

    private readonly BrowserActivity _owner;
    private readonly FrameLayout _layer;
    private readonly View _dim;
    private readonly AWebView _view;
    private readonly Tab _tab;
    private readonly LinearLayout _nav;
    private readonly FrameLayout _close;
    private readonly List<(Section Section, string Icon, FrameLayout Cell, ImageView Glyph, TextView Label, View Line)> _cells = [];
    private Section _section;
    private bool _open;
    private string _theme = "";
    private IScriptHandler? _themeScript;

    public bool IsOpen => _open;
    public Section Current => _section;
    public AWebView View => _view;

    public Hub(BrowserActivity owner)
    {
        _owner = owner;
        var c = owner;
        _layer = new FrameLayout(c) { Clickable = true, Visibility = ViewStates.Gone };
        _dim = new View(c) { Visibility = ViewStates.Gone };
        _dim.SetBackgroundColor(Android.Graphics.Color.Argb(110, 0, 0, 0));
        owner.Root.AddView(_dim, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _tab = new Tab { Url = PageAssets.DownloadsPage };
        _tab.Media = new MediaHub(owner, _tab);
        _view = new AWebView(c) { VerticalScrollBarEnabled = false };
        var s = _view.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.AllowFileAccess = false;
        s.TextZoom = BrowserActivity.TextZoomFor(PageAssets.DownloadsPage);
        _view.SetWebViewClient(new HubClient());
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
            WebViewCompat.AddWebMessageListener(_view, "spectraHost", new HashSet<string> { "https://" + PageAssets.Host }, new PageMessages(owner, _tab));
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
            WebViewCompat.AddDocumentStartJavaScript(_view, owner.ReadScript("bridge.js") + "\ndocument.documentElement.classList.add('in-hub');", new HashSet<string> { "https://" + PageAssets.Host });
        _layer.AddView(_view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = Ui.Dp(c, 64) });

        // The cross, top right, beside the page's title (back closes it too).
        _close = new FrameLayout(c) { Clickable = true, ContentDescription = "Close" };
        _close.Click += (_, _) => Close();
        _layer.AddView(_close, new FrameLayout.LayoutParams(Ui.Dp(c, 48), Ui.Dp(c, 48), GravityFlags.Top | GravityFlags.End) { TopMargin = Ui.Dp(c, 8), RightMargin = Ui.Dp(c, 4) });

        // The sections, docked at the bottom.
        _nav = new LinearLayout(c) { Orientation = Orientation.Horizontal };
        AddCell(Section.Downloads, "Downloads", Icons.Download);
        AddCell(Section.Bookmarks, "Bookmarks", Icons.Bookmarks);
        AddCell(Section.History, "History", Icons.History);
        AddCell(Section.Settings, "Settings", Icons.Settings);
        _layer.AddView(_nav, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 64), GravityFlags.Bottom));

        owner.Root.AddView(_layer, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void AddCell(Section section, string label, string icon)
    {
        var c = _owner;
        var cell = new FrameLayout(c) { Clickable = true, ContentDescription = label };
        var inner = new LinearLayout(c) { Orientation = Orientation.Vertical };
        inner.SetGravity(GravityFlags.Center);
        var glyph = new ImageView(c);
        glyph.SetScaleType(ImageView.ScaleType.Center);
        inner.AddView(glyph, new LinearLayout.LayoutParams(Ui.Dp(c, 24), Ui.Dp(c, 24)) { BottomMargin = Ui.Dp(c, 2) });
        var text = Ui.Label(c, label, 12, Ui.Muted, Ui.Medium(c), 16);
        text.SetSingleLine(true);
        inner.AddView(text, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
        cell.AddView(inner, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        var line = new View(c);
        cell.AddView(line, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 2), GravityFlags.Top));
        cell.Click += (_, _) => Go(section);
        // The line sits over the middle half of its cell.
        cell.LayoutChange += (_, _) =>
        {
            if (line.LayoutParameters is FrameLayout.LayoutParams lp && cell.Width > 0)
            {
                var side = (int)(cell.Width * 0.24f);
                if (lp.LeftMargin != side) { lp.LeftMargin = lp.RightMargin = side; line.LayoutParameters = lp; }
            }
        };
        _nav.AddView(cell, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1));
        _cells.Add((section, icon, cell, glyph, text, line));
    }

    public static string AddressOf(Section s) => s switch
    {
        Section.Bookmarks => PageAssets.BookmarksPage,
        Section.History => PageAssets.HistoryPage,
        Section.Settings => PageAssets.SettingsPage,
        _ => PageAssets.DownloadsPage,
    };

    /// <summary>Which section a Spectra page address is (null for one that is not a section, such as the start page).</summary>
    public static Section? SectionOf(string url) =>
        url.StartsWith(PageAssets.DownloadsPage) ? Section.Downloads
        : url.StartsWith(PageAssets.SettingsPage) ? Section.Settings
        : url.Contains("library.html#bookmarks") ? Section.Bookmarks
        : url.Contains("library.html") ? Section.History
        : null;

    public void Repaint() { if (_open) { Paint(); Go(_section); } else _theme = ""; }

    /// <summary>The look of the moment, on the hub's own parts and on its page (switched in place: no reload).</summary>
    private void Paint()
    {
        var c = _owner;
        _layer.SetBackgroundColor(Ui.Bg);
        _view.SetBackgroundColor(Ui.Bg);
        _nav.SetBackgroundColor(Ui.Surface);
        _close.RemoveAllViews();
        _close.SetBackgroundDrawable(Ui.Pressable(c, null));
        _close.AddView(Ui.IconView(c, Icons.Close, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        foreach (var (_, _, cell, _, _, line) in _cells) { cell.SetBackgroundDrawable(Ui.Pressable(c, null, radiusDp: 0)); line.SetBackgroundColor(Ui.Text); }
        var theme = BrowserActivity.ThemeName();
        if (theme == _theme) return;
        _theme = theme;
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
        {
            _themeScript?.Remove();
            _themeScript = WebViewCompat.AddDocumentStartJavaScript(_view, BrowserActivity.ThemeScript(theme), new HashSet<string> { "https://" + PageAssets.Host });
        }
        _view.EvaluateJavascript($"document.documentElement.dataset.theme='{theme}'", null);
    }

    public void Show(Section section)
    {
        Paint();
        Go(section);
        if (_open) return;
        _open = true;
        _owner.HideKeyboard();
        _owner.RegisterOverlay(this);
        // As a new screen comes in on Android (and in Brave): it slides in from the right edge over the page, which steps a
        // quarter of the way to the left and dims under it.
        var w = Width();
        _dim.Visibility = ViewStates.Visible;
        _dim.BringToFront();
        _layer.Visibility = ViewStates.Visible;
        _layer.BringToFront();
        _layer.Alpha = 1;
        _layer.TranslationY = 0;
        _layer.TranslationX = w;
        _layer.Animate()!.TranslationX(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        _dim.Alpha = 0;
        _dim.Animate()!.Alpha(1).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        foreach (var v in _owner.UnderHub) v?.Animate()!.TranslationX(-w * .25f).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
    }

    private float Width() => _owner.Root.Width > 0 ? _owner.Root.Width : _owner.Resources!.DisplayMetrics!.WidthPixels;

    /// <summary>Stays over the page when the screen's layers are put back in order.</summary>
    public void KeepOnTop() { if (_open) { _dim.BringToFront(); _layer.BringToFront(); } }

    public void Go(Section section)
    {
        var url = AddressOf(section);
        var same = _section == section && _tab.Url == url && _open;
        _section = section;
        foreach (var (s, icon, _, glyph, label, line) in _cells)
        {
            var on = s == section;
            glyph.SetImageDrawable(Ui.Icon(_owner, icon, on ? Ui.Text : Ui.Muted));
            label.SetTextColor(on ? Ui.Text : Ui.Muted);
            line.Visibility = on ? ViewStates.Visible : ViewStates.Invisible;
        }
        if (same) return;
        // Bookmarks and History are one page: switching between them only changes its view (no reload).
        var wasLibrary = _tab.Url.Contains("library.html");
        if (wasLibrary && url.Contains("library.html") && _drawnUrl is not null)
        {
            _tab.Url = url;
            _drawnUrl = url;
            _view.EvaluateJavascript($"location.hash = '{url[(url.IndexOf('#') + 1)..]}'", null);
            return;
        }
        // The page shown last is still loaded: its data is asked for again, nothing reloads (no blank frame).
        if (_tab.Url == url && _drawnUrl == url)
        {
            _view.EvaluateJavascript($"window.chrome && chrome.webview && chrome.webview.postMessage({{ t: '{HelloOf(section)}' }})", null);
            return;
        }
        // A page that has to load stays out of sight, on the plain background, until it says it has drawn its content.
        _tab.Url = url;
        _drawnUrl = null;
        _view.Animate()?.Cancel();
        _view.Alpha = 0;
        var waiting = ++_loads;
        _view.LoadUrl(url);
        _view.PostDelayed(() => { if (waiting == _loads) Reveal(); }, 700);
    }

    private string? _drawnUrl;
    private int _loads;

    private static string HelloOf(Section s) => s switch { Section.Settings => "set-hello", Section.Downloads => "dls-hello", _ => "lib-hello" };

    /// <summary>The hub's page has drawn its content: it shows (a quick fade, so nothing pops).</summary>
    public void Drawn()
    {
        _drawnUrl = _tab.Url;
        Reveal();
    }

    private void Reveal()
    {
        _loads++;
        if (_view.Alpha >= 1) return;
        _view.Animate()!.Alpha(1).SetDuration(120).Start();
    }

    /// <summary>Loads the hub's first page while nothing else happens, so the first opening is as quick as the others.</summary>
    public void Warm()
    {
        if (_open || _tab.Url.Length == 0 || _drawnUrl is not null || _loads > 0) return;
        Paint();
        _view.Alpha = 0;
        _loads++;
        _view.LoadUrl(_tab.Url);
    }

    public bool Owns(Tab tab) => tab == _tab;

    public void Close()
    {
        if (!_open) return;
        _open = false;
        _owner.UnregisterOverlay(this);
        // Back the same way: the screen slides out to the right, the page comes back into place and brightens.
        _layer.Animate()!.TranslationX(Width()).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => { if (!_open) _layer.Visibility = ViewStates.Gone; })).Start();
        _dim.Animate()!.Alpha(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => { if (!_open) _dim.Visibility = ViewStates.Gone; })).Start();
        foreach (var v in _owner.UnderHub) v?.Animate()!.TranslationX(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
    }

    /// <summary>The hub's pages are Spectra's own; any other address goes to the page behind it.</summary>
    private sealed class HubClient : WebViewClient
    {
        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host == PageAssets.Host && u.Scheme == "https" ? PageAssets.Serve(u) : null;

        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host != PageAssets.Host;
    }
}
