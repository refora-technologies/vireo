using Android.Views;
using Android.Webkit;
using Android.Widget;
using AndroidX.WebKit;
using Color = Android.Graphics.Color;
using AWebView = Android.Webkit.WebView;

namespace Spectra.Mobile;

/// <summary>
/// The Page Grabber's screen: Spectra's own page (grabber.html) over the browser in a see-through page view, so the
/// previews are the page's real pictures. The page draws its dim and its sheet, and says when to close (after its own
/// animation); back asks the page to close the same way. Made fresh each time (it holds the page's pictures).
/// </summary>
public sealed class GrabberOverlay : IOverlay
{
    private readonly BrowserActivity _owner;
    private readonly FrameLayout _layer;
    private readonly AWebView _view;
    private bool _gone;

    public GrabberOverlay(BrowserActivity owner)
    {
        _owner = owner;
        _layer = new FrameLayout(owner) { Clickable = true };
        var tab = new Tab { Url = PageAssets.GrabberPage };
        tab.Media = new MediaHub(owner, tab);
        _view = new AWebView(owner) { VerticalScrollBarEnabled = false };
        _view.SetBackgroundColor(Color.Transparent);
        var s = _view.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.AllowFileAccess = false;
        s.TextZoom = BrowserActivity.TextZoomFor(PageAssets.GrabberPage);
        // The page's pictures come from their own sites (http ones too, so none is left blank).
        s.MixedContentMode = MixedContentHandling.AlwaysAllow;
        _view.SetWebViewClient(new Client());
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
            WebViewCompat.AddWebMessageListener(_view, "spectraHost", new HashSet<string> { "https://" + PageAssets.Host }, new PageMessages(owner, tab));
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
        {
            WebViewCompat.AddDocumentStartJavaScript(_view, owner.ReadScript("bridge.js"), new HashSet<string> { "https://" + PageAssets.Host });
            WebViewCompat.AddDocumentStartJavaScript(_view, BrowserActivity.ThemeScript(BrowserActivity.ThemeName()), new HashSet<string> { "https://" + PageAssets.Host });
        }
        _layer.AddView(_view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    public void Show()
    {
        _owner.HideKeyboard();
        _owner.AddOverlay(this, _layer);
        _view.LoadUrl(PageAssets.GrabberPage);
    }

    /// <summary>Back: the page closes itself (its sheet slides down), then tells the app.</summary>
    public void Close()
    {
        if (_gone) return;
        _view.EvaluateJavascript("window.dispatchEvent(new Event('spectra-back'))", null);
        BrowserActivity.Push(_view, new { t = "grab-back" });
        // If the page does not answer (it never loaded), go anyway.
        _layer.PostDelayed(Remove, 600);
    }

    /// <summary>The page has finished closing.</summary>
    public void Remove()
    {
        if (_gone) return;
        _gone = true;
        _owner.RemoveOverlay(this, _layer);
        try { _view.Destroy(); } catch { }
    }

    public AWebView View => _view;

    private sealed class Client : WebViewClient
    {
        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host == PageAssets.Host && u.Scheme == "https" ? PageAssets.Serve(u) : null;

        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request) =>
            request?.Url is { } u && u.Host != PageAssets.Host;
    }
}
