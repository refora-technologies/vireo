using Android.Views;
using Android.Views.Animations;
using Android.Webkit;
using Android.Widget;
using AndroidX.WebKit;
using Color = Android.Graphics.Color;
using AWebView = Android.Webkit.WebView;

namespace Vireo.Mobile;

/// <summary>
/// Your things, inside the browser: Downloads, Bookmarks, History and Settings as one screen that slides up over the page
/// (not tabs), switched at the bottom where the thumb is. Back, or the cross, returns to the page as it was. Its pages are
/// Vireo's own (assets/web), shown in a page view of its own that is kept, so opening it again is instant.
/// </summary>
public sealed class Hub : IOverlay
{
    public enum Section { Downloads, Bookmarks, History, Settings }

    private readonly BrowserActivity _owner;
    private readonly FrameLayout _layer;
    private readonly AWebView _view;
    private readonly Tab _tab;
    private readonly LinearLayout _nav;
    private readonly List<(Section Section, LinearLayout Cell, ImageView Icon, TextView Label)> _cells = [];
    private Section _section;
    private bool _open;

    public bool IsOpen => _open;
    public Section Current => _section;
    public AWebView View => _view;

    public Hub(BrowserActivity owner)
    {
        _owner = owner;
        var c = owner;
        _layer = new FrameLayout(c) { Clickable = true, Visibility = ViewStates.Gone };
        _layer.SetBackgroundColor(Ui.Page);

        _tab = new Tab { Url = PageAssets.DownloadsPage };
        _tab.Media = new MediaHub(owner, _tab);
        _view = new AWebView(c);
        _view.SetBackgroundColor(Ui.Page);
        var s = _view.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.AllowFileAccess = false;
        _view.SetWebViewClient(new HubClient());
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
            WebViewCompat.AddWebMessageListener(_view, "vireoHost", new HashSet<string> { "https://" + PageAssets.Host }, new PageMessages(owner, _tab));
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
            WebViewCompat.AddDocumentStartJavaScript(_view, owner.ReadScript("bridge.js") + "\ndocument.documentElement.classList.add('in-hub');", new HashSet<string> { "https://" + PageAssets.Host });
        var lp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = Ui.Dp(c, 84) };
        _layer.AddView(_view, lp);

        // The cross, top right (back closes it too).
        var close = new ImageView(c) { Clickable = true, ContentDescription = "Close", Elevation = Ui.Dp(c, 4) };
        close.SetScaleType(ImageView.ScaleType.Center);
        close.SetImageDrawable(Ui.Glyph(c, Icons.Close, Ui.Icon, 16, stroke: 2.4f));
        close.SetBackgroundDrawable(Ui.Pressable(c, Ui.Round(c, Ui.Card2, 19), round: true));
        close.Click += (_, _) => Close();
        _layer.AddView(close, new FrameLayout.LayoutParams(Ui.Dp(c, 38), Ui.Dp(c, 38), GravityFlags.Top | GravityFlags.End) { TopMargin = Ui.Dp(c, 14), RightMargin = Ui.Dp(c, 14) });

        // The sections, at the bottom.
        _nav = new LinearLayout(c) { Orientation = Orientation.Horizontal, Elevation = Ui.Dp(c, 6) };
        _nav.SetGravity(GravityFlags.CenterVertical);
        _nav.SetPadding(Ui.Dp(c, 6), 0, Ui.Dp(c, 6), 0);
        _nav.SetBackgroundDrawable(Ui.Round(c, Color.ParseColor("#1A2624"), 22, Ui.Line));
        AddCell(Section.Downloads, "Downloads", Icons.Download);
        AddCell(Section.Bookmarks, "Bookmarks", Icons.Bookmark);
        AddCell(Section.History, "History", Icons.History);
        AddCell(Section.Settings, "Settings", Icons.Settings);
        var np = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(c, 64), GravityFlags.Bottom);
        np.SetMargins(Ui.Dp(c, 10), 0, Ui.Dp(c, 10), Ui.Dp(c, 12));
        _layer.AddView(_nav, np);

        owner.Root.AddView(_layer, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void AddCell(Section section, string label, string glyph)
    {
        var c = _owner;
        var cell = new LinearLayout(c) { Orientation = Orientation.Vertical, Clickable = true };
        cell.SetGravity(GravityFlags.Center);
        cell.SetPadding(0, Ui.Dp(c, 6), 0, Ui.Dp(c, 6));
        var icon = new ImageView(c);
        icon.SetScaleType(ImageView.ScaleType.Center);
        cell.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(c, 24), Ui.Dp(c, 24)) { BottomMargin = Ui.Dp(c, 3) });
        var text = Ui.Label(c, label, 11, Ui.Muted, Ui.SemiBold(c));
        cell.AddView(text);
        cell.Click += (_, _) => Go(section);
        _nav.AddView(cell, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1) { TopMargin = Ui.Dp(c, 6), BottomMargin = Ui.Dp(c, 6) });
        _cells.Add((section, cell, icon, text));
    }

    public static string AddressOf(Section s) => s switch
    {
        Section.Bookmarks => PageAssets.BookmarksPage,
        Section.History => PageAssets.HistoryPage,
        Section.Settings => PageAssets.SettingsPage,
        _ => PageAssets.DownloadsPage,
    };

    /// <summary>Which section a Vireo page address is (null for one that is not a section, such as the start page).</summary>
    public static Section? SectionOf(string url) =>
        url.StartsWith(PageAssets.DownloadsPage) ? Section.Downloads
        : url.StartsWith(PageAssets.SettingsPage) ? Section.Settings
        : url.Contains("library.html#bookmarks") ? Section.Bookmarks
        : url.Contains("library.html") ? Section.History
        : null;

    public void Show(Section section)
    {
        Go(section);
        if (_open) return;
        _open = true;
        _owner.HideKeyboard();
        _owner.RegisterOverlay(this);
        _layer.Visibility = ViewStates.Visible;
        _layer.BringToFront();
        _layer.Alpha = 0;
        _layer.TranslationY = Ui.Dp(_owner, 40);
        _layer.Animate()!.Alpha(1).TranslationY(0).SetDuration(230).SetInterpolator(new DecelerateInterpolator(2f)).Start();
    }

    public void Go(Section section)
    {
        var url = AddressOf(section);
        var same = _section == section && _tab.Url == url && _open;
        _section = section;
        foreach (var (s, cell, icon, label) in _cells)
        {
            var on = s == section;
            icon.SetImageDrawable(Ui.Glyph(_owner, s switch { Section.Downloads => Icons.Download, Section.Bookmarks => Icons.Bookmark, Section.History => Icons.History, _ => Icons.Settings }, on ? Ui.Accent : Ui.Muted, 21));
            label.SetTextColor(on ? Ui.Accent : Ui.Muted);
            cell.SetBackgroundDrawable(on ? Ui.Round(_owner, Ui.AccentSoft, 16) : null);
        }
        if (same) return;
        // Bookmarks and History are one page: switching between them only changes its view (no reload).
        var wasLibrary = _tab.Url.Contains("library.html");
        _tab.Url = url;
        if (wasLibrary && url.Contains("library.html")) _view.EvaluateJavascript($"location.hash = '{url[(url.IndexOf('#') + 1)..]}'", null);
        else _view.LoadUrl(url);
    }

    public void Close()
    {
        if (!_open) return;
        _open = false;
        _owner.UnregisterOverlay(this);
        _layer.Animate()!.Alpha(0).TranslationY(Ui.Dp(_owner, 30)).SetDuration(180).SetInterpolator(new AccelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(() => _layer.Visibility = ViewStates.Gone)).Start();
    }

    /// <summary>The hub's pages are Vireo's own; any other address goes to the page behind it.</summary>
    private sealed class HubClient : WebViewClient
    {
        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host == PageAssets.Host && u.Scheme == "https" ? PageAssets.Serve(u) : null;

        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host != PageAssets.Host;
    }
}
