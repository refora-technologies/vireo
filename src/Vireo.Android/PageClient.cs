using Android.Content;
using Android.Graphics;
using Android.Net.Http;
using Android.OS;
using Android.Views;
using Android.Webkit;
using Vireo.Blocking;
using Vireo.Services;
using AWebView = Android.Webkit.WebView;

namespace Vireo.Mobile;

/// <summary>
/// What a tab's page asks of Vireo: its requests (Vireo's own pages, and the blocker), where links lead (other apps,
/// HTTPS-only, tracking tags), and when pages start and finish.
/// </summary>
public sealed class PageClient(BrowserActivity owner, Tab tab) : WebViewClient
{
    private static readonly WebResourceResponse? Pass = null;

    public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request)
    {
        var uri = request?.Url;
        if (uri is null) return Pass;
        if (uri.Host == PageAssets.Host && uri.Scheme == "https") return PageAssets.Serve(uri);
        if (uri.Host == PdfViewer.Host && uri.Scheme == "https") { if (request!.IsForMainFrame) tab.Top = uri.ToString()!; return PdfViewer.Serve(owner, tab, uri, request.IsForMainFrame); }
        if (uri.Host == LocalFiles.Host && uri.Scheme == "https") { if (request!.IsForMainFrame) tab.Top = uri.ToString()!; return LocalFiles.Serve(owner, uri); }
        var url = uri.ToString()!;
        if (request!.IsForMainFrame) { tab.Top = url; return Pass; }
        var refused = Refuse(url, tab.Top, TypeOf(url, request), tab, owner);
        if (refused is null) tab.Media.OnRequest(url, tab.Top, request); // what it asks for may be a video to offer
        return refused;
    }

    /// <summary>The blocker's answer for one request: null to let it through, or an empty answer that fails like a dead connection.</summary>
    public static WebResourceResponse? Refuse(string url, string top, ResourceType type, Tab? tab, BrowserActivity? owner)
    {
        var s = VireoApp.Instance.Settings;
        if (!s.BlockAds || !url.StartsWith("http", StringComparison.Ordinal)) return Pass;
        if (top.Length > 0 && Sites.AdsAllowed(top)) return Pass;
        Filters.WaitForLists();
        Verdict verdict;
        try { verdict = Filters.Engine.Check(url, top, type); }
        catch (Exception e) { Crash.Log("checking a request", e); return Pass; }
        if (!verdict.Block) return Pass;
        if (tab is not null && tab.CountBlocked(url, verdict.Category)) owner?.ShieldChanged(tab);
        // Measured on Android: an answer with no body makes fetch, XHR, images and scripts fail, as a refused connection does.
        return new WebResourceResponse("text/plain", "utf-8", null);
    }

    /// <summary>What kind of request it is, from what Android tells (the Accept header and the address).</summary>
    public static ResourceType TypeOf(string url, IWebResourceRequest request)
    {
        var accept = request.RequestHeaders?.TryGetValue("Accept", out var a) == true ? a : "";
        var path = url;
        var q = path.IndexOfAny(['?', '#']);
        if (q >= 0) path = path[..q];
        path = path.ToLowerInvariant();
        if (path.EndsWith(".js") || path.EndsWith(".mjs")) return ResourceType.Script;
        if (path.EndsWith(".css") || accept.StartsWith("text/css", StringComparison.Ordinal)) return ResourceType.Stylesheet;
        if (accept.StartsWith("image/", StringComparison.Ordinal) || path.EndsWith(".png") || path.EndsWith(".jpg") || path.EndsWith(".jpeg") || path.EndsWith(".gif") || path.EndsWith(".webp") || path.EndsWith(".svg") || path.EndsWith(".ico")) return ResourceType.Image;
        if (path.EndsWith(".woff2") || path.EndsWith(".woff") || path.EndsWith(".ttf") || path.EndsWith(".otf")) return ResourceType.Font;
        if (path.EndsWith(".mp4") || path.EndsWith(".webm") || path.EndsWith(".m3u8") || path.EndsWith(".mpd") || path.EndsWith(".mp3") || path.EndsWith(".m4a") || path.EndsWith(".ts")) return ResourceType.Media;
        if (accept.StartsWith("text/html", StringComparison.Ordinal)) return ResourceType.Subdocument;
        if (accept.Contains("application/json") || request.RequestHeaders?.ContainsKey("X-Requested-With") == true) return ResourceType.XmlHttpRequest;
        return ResourceType.Other;
    }

    public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request)
    {
        if (view is null || request?.Url is not { } uri) return false;
        var url = uri.ToString()!;
        var scheme = uri.Scheme?.ToLowerInvariant() ?? "";
        if (scheme is "http" or "https")
        {
            if (!request.IsForMainFrame) return false;
            var s = VireoApp.Instance.Settings;
            // HTTPS-only: a plain-http page is asked for over HTTPS (local addresses excepted).
            if (s.HttpsOnly && scheme == "http" && !Sites.IsLocal(uri.Host ?? "")) { view.LoadUrl("https" + url[4..]); return true; }
            if (s.StripTrackingParams)
            {
                var clean = UrlCleaner.Clean(url);
                if (clean != url) { view.LoadUrl(clean); return true; }
            }
            return false;
        }
        if (scheme is "about" or "data" or "blob" or "javascript") return false;
        // Links meant for other apps (a map, a phone number, a store page, an app's own link) open there, but only when tapped.
        if (request.HasGesture) owner.OpenElsewhere(url);
        return true;
    }

    public override void OnPageStarted(AWebView? view, string? url, Bitmap? favicon)
    {
        tab.Url = url ?? "";
        tab.Loading = true;
        if (view?.Settings is { } ws) { var zoom = BrowserActivity.TextZoomFor(tab.Url); if (ws.TextZoom != zoom) ws.TextZoom = zoom; }
        view?.SetBackgroundColor(tab.IsInternal ? BrowserActivity.PageBg(tab) : Android.Graphics.Color.White);
        tab.ResetBlocked();
        tab.Readable = false;
        owner.ApplyMute(tab); // a muted site stays quiet from its first sound
        tab.Media.Clear();
        tab.Media.CheckYouTube(tab.Url);
        owner.TabChanged(tab);
    }

    public override void OnPageFinished(AWebView? view, string? url)
    {
        tab.Loading = false;
        tab.Url = url ?? tab.Url;
        if (!tab.Private && !tab.IsInternal && url is not null && url.StartsWith("http", StringComparison.Ordinal))
            VireoApp.Instance.Library.Visit(url, view?.Title ?? url);
        if (url is not null && !tab.IsInternal) owner.PageLoadedForLearning(tab, url);
        owner.TabChanged(tab);
    }

    public override void DoUpdateVisitedHistory(AWebView? view, string? url, bool isReload)
    {
        tab.Url = url ?? tab.Url;
        tab.Media.CheckYouTube(tab.Url); // YouTube changes video without loading a new page
        owner.TabChanged(tab);
    }

    /// <summary>The page engine's process ended (out of memory, or a crash): every tab's page went with it. Start again.</summary>
    public override bool OnRenderProcessGone(AWebView? view, RenderProcessGoneDetail? detail)
    {
        owner.RecoverEngine();
        return true;
    }

    public override void OnReceivedError(AWebView? view, IWebResourceRequest? request, WebResourceError? error)
    {
        if (view is null || request is null || !request.IsForMainFrame) return;
        var url = request.Url?.ToString() ?? "";
        var (title, text) = (error?.ErrorCode ?? ClientError.Unknown) switch
        {
            ClientError.HostLookup => ("This site can't be found", "Check the address, or your connection. The name could not be looked up."),
            ClientError.Connect or ClientError.Timeout => ("This site isn't answering", "It may be down, or your connection may be slow or offline."),
            ClientError.FailedSslHandshake => ("This site isn't available securely", "Vireo could not set up a secure connection to it."),
            _ => ("This page couldn't be opened", error?.Description ?? "Something went wrong while loading it."),
        };
        view.LoadDataWithBaseURL(url, ErrorPage.Html(title, text, url), "text/html", "utf-8", url);
    }

    public override void OnReceivedSslError(AWebView? view, SslErrorHandler? handler, SslError? error)
    {
        handler?.Cancel(); // never continue over a bad certificate
        owner.Say("This site's security certificate is not valid, so Vireo did not open it.");
    }
}

/// <summary>New windows, message boxes, progress, titles, full-screen video and file pickers.</summary>
public sealed class PageChrome(BrowserActivity owner, Tab tab) : WebChromeClient
{
    private DateTime _dialogWindow = DateTime.MinValue;
    private int _dialogs;

    public override void OnProgressChanged(AWebView? view, int newProgress)
    {
        tab.Progress = newProgress;
        owner.ProgressChanged(tab);
    }

    public override void OnReceivedTitle(AWebView? view, string? title)
    {
        tab.Title = title ?? "";
        if (!tab.Private && !tab.IsInternal) VireoApp.Instance.Library.UpdateTitle(tab.Url, tab.Title);
        owner.TabChanged(tab);
    }

    public override void OnReceivedIcon(AWebView? view, Bitmap? icon)
    {
        tab.Favicon = icon;
        if (icon is not null && !tab.Private && !tab.IsInternal) SiteIcons.Save(tab.Host, icon);
        owner.TabChanged(tab);
    }

    /// <summary>A window opened by a tap becomes a tab in front, connected to its page ("sign in with..." works). Unasked ones are blocked.</summary>
    public override bool OnCreateWindow(AWebView? view, bool isDialog, bool isUserGesture, Message? resultMsg)
    {
        if (VireoApp.Instance.Settings.BlockPopups && !isUserGesture)
        {
            tab.CountPopup();
            owner.ShieldChanged(tab);
            return false;
        }
        var child = owner.OpenPopup(tab);
        if (child.View is null || resultMsg?.Obj is not AWebView.WebViewTransport transport) return false;
        transport.WebView = child.View;
        resultMsg.SendToTarget();
        return true;
    }

    public override void OnCloseWindow(AWebView? window) => owner.CloseTab(tab);

    // ---- Message boxes, drawn by Vireo; after two in a short time a page gets no more (nearly always a trap) ----

    private bool TooMany()
    {
        if (DateTime.Now - _dialogWindow > TimeSpan.FromSeconds(20)) { _dialogWindow = DateTime.Now; _dialogs = 0; }
        return ++_dialogs > 2;
    }

    public override bool OnJsAlert(AWebView? view, string? url, string? message, JsResult? result)
    {
        if (TooMany()) { result?.Confirm(); return true; }
        owner.Dialogs.Alert(Sites.Short(url), message ?? "", () => result?.Confirm());
        return true;
    }

    public override bool OnJsConfirm(AWebView? view, string? url, string? message, JsResult? result)
    {
        if (TooMany()) { result?.Cancel(); return true; }
        owner.Dialogs.Confirm(Sites.Short(url), message ?? "", ok => { if (ok) result?.Confirm(); else result?.Cancel(); });
        return true;
    }

    public override bool OnJsPrompt(AWebView? view, string? url, string? message, string? defaultValue, JsPromptResult? result)
    {
        if (TooMany()) { result?.Cancel(); return true; }
        owner.Dialogs.Prompt(Sites.Short(url), message ?? "", defaultValue ?? "", text => { if (text is null) result?.Cancel(); else result?.Confirm(text); });
        return true;
    }

    public override bool OnJsBeforeUnload(AWebView? view, string? url, string? message, JsResult? result)
    {
        if (TooMany()) { result?.Confirm(); return true; }
        owner.Dialogs.Confirm("Leave this page?", "Changes you made may not be saved.", ok => { if (ok) result?.Confirm(); else result?.Cancel(); });
        return true;
    }

    // ---- Full screen video ----

    public override void OnShowCustomView(View? view, ICustomViewCallback? callback) => owner.EnterFullscreen(view, callback);
    public override void OnHideCustomView() => owner.LeaveFullscreen();

    // ---- Files a page asks for (an upload button) ----

    public override bool OnShowFileChooser(AWebView? webView, IValueCallback? filePathCallback, FileChooserParams? fileChooserParams) =>
        owner.PickFiles(filePathCallback, fileChooserParams);

    // ---- Location, camera and microphone: asked, per site, each time; protected-video playback is allowed (never saving it) ----

    public override void OnGeolocationPermissionsShowPrompt(string? origin, GeolocationPermissions.ICallback? callback)
    {
        if (tab.Private) { callback?.Invoke(origin, false, false); return; }
        owner.AskSitePermission(tab, origin ?? "", [BrowserActivity.Ask.Location], "know your location", [Android.Manifest.Permission.AccessFineLocation, Android.Manifest.Permission.AccessCoarseLocation],
            ok => callback?.Invoke(origin, ok, false));
    }

    public override void OnPermissionRequest(PermissionRequest? request)
    {
        if (request?.GetResources() is not { } wanted) { request?.Deny(); return; }
        if (wanted.All(r => r == PermissionRequest.ResourceProtectedMediaId)) { request.Grant(wanted); return; }
        var camera = wanted.Contains(PermissionRequest.ResourceVideoCapture);
        var mic = wanted.Contains(PermissionRequest.ResourceAudioCapture);
        if (!camera && !mic) { request.Deny(); return; }
        var what = camera && mic ? "use your camera and microphone" : camera ? "use your camera" : "use your microphone";
        var android = new List<string>();
        if (camera) android.Add(Android.Manifest.Permission.Camera);
        if (mic) { android.Add(Android.Manifest.Permission.RecordAudio); android.Add(Android.Manifest.Permission.ModifyAudioSettings); }
        BrowserActivity.Ask[] kinds = camera && mic ? [BrowserActivity.Ask.Camera, BrowserActivity.Ask.Microphone] : camera ? [BrowserActivity.Ask.Camera] : [BrowserActivity.Ask.Microphone];
        owner.AskSitePermission(tab, request.Origin?.ToString() ?? tab.Url, kinds, what, [.. android], ok => { if (ok) request.Grant(wanted); else request.Deny(); });
    }

    public override bool OnConsoleMessage(ConsoleMessage? consoleMessage) => true;
}

/// <summary>Small helpers about sites.</summary>
public static class Sites
{
    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "";

    public static bool AdsAllowed(string url)
    {
        var list = VireoApp.Instance.Settings.AdAllowSites;
        if (list.Count == 0) return false;
        var host = HostOf(url);
        return list.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }

    public static bool IsLocal(string host) => host is "localhost" or "127.0.0.1" or "10.0.2.2" || host.EndsWith(".local", StringComparison.Ordinal) || host.StartsWith("192.168.", StringComparison.Ordinal);

    public static string Short(string? url) => url is null ? "This page" : (HostOf(url) is { Length: > 0 } h ? (h.StartsWith("www.") ? h[4..] : h) : "This page");
}
