using Android.Content.PM;
using Android.OS;
using AProcess = Android.OS.Process;
using Android.Webkit;
using AndroidX.WebKit;
using Vireo.Blocking;
using AWebView = Android.Webkit.WebView;
using Activity = Android.App.Activity;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Vireo.Android;

/// <summary>
/// Phase 0 test app. Started by adb with extras:
///   url        page to open (default: the local test page https://vireo.test/spike.html)
///   blockmode  how a refused request is answered: "null" (no body), "empty" (200, empty), "403"
///   lists      true: download and use the community filter lists (EasyList...) as desktop does
/// Everything it learns goes to the log under the tag VireoSpike.
/// </summary>
[Activity(Name = "com.reforatech.vireo.spike.MainActivity", Label = "Vireo spike", MainLauncher = true, Exported = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden)]
public class MainActivity : Activity
{
    internal const string Tag = "VireoSpike";
    internal static void Say(string text) => global::Android.Util.Log.Info(Tag, text);

    internal static volatile FilterEngine Filters = new();
    internal static volatile string Top = "";
    internal static string BlockMode = "null";
    internal static long CheckTicks, Checks, Blocked;

    private AWebView _web = null!;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var sinceStart = SystemClock.ElapsedRealtime() - AProcess.StartElapsedRealtime;
        _web = new AWebView(this);
        SetContentView(_web);
        var s = _web.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.MediaPlaybackRequiresUserGesture = false;
        s.SetSupportMultipleWindows(true);
        _web.SetWebViewClient(new Client(this));
        _web.SetWebChromeClient(new Chrome());

        BlockMode = Intent?.GetStringExtra("blockmode") ?? "null";
        var url = Intent?.GetStringExtra("url") ?? "https://vireo.test/spike.html";
        var lists = Intent?.GetBooleanExtra("lists", false) ?? false;

        Features();
        DocumentStartScript();

        var builtIn = ReadAsset("vireo-core.txt");
        var sw = Stopwatch.StartNew();
        Filters = FilterLists.Build(builtIn, []);
        Say($"FILTERS built-in: {Filters.RuleCount} rules in {sw.ElapsedMilliseconds} ms");
        Say($"START OnCreate reached {sinceStart} ms after the process started");

        if (!lists) { _web.LoadUrl(url); return; }
        _ = Task.Run(async () =>
        {
            try
            {
                var store = new FilterLists(Path.Combine(FilesDir!.AbsolutePath, "filters"));
                var dl = Stopwatch.StartNew();
                if (store.NeedsUpdate(TimeSpan.FromDays(1))) await store.UpdateAsync();
                Say($"FILTERS lists ready in {dl.ElapsedMilliseconds} ms (download if needed)");
                var b = Stopwatch.StartNew();
                Filters = FilterLists.Build(builtIn, store.LoadCached());
                Say($"FILTERS full: {Filters.RuleCount} rules, {Filters.BlockedHostCount} hosts, {Filters.CosmeticCount} hiding rules, built in {b.ElapsedMilliseconds} ms; managed heap {GC.GetTotalMemory(false) / 1048576} MB");
            }
            catch (Exception e) { Say("FILTERS failed: " + e.Message); }
            RunOnUiThread(() => _web.LoadUrl(url));
        });
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) Say($"START first focus {SystemClock.ElapsedRealtime() - AProcess.StartElapsedRealtime} ms after the process started");
    }

    private void Features()
    {
        var pkg = WebViewCompat.GetCurrentWebViewPackage(this);
        Say($"ENGINE {pkg?.PackageName} {pkg?.VersionName}; Android {Build.VERSION.Release} (API {(int)Build.VERSION.SdkInt}); {Build.Manufacturer} {Build.Model}; low-RAM device: {((ActivityManager)GetSystemService(ActivityService)!).IsLowRamDevice}");
        foreach (var f in new[] { WebViewFeature.DocumentStartScript, WebViewFeature.MultiProfile, WebViewFeature.ServiceWorkerShouldInterceptRequest, WebViewFeature.WebMessageListener, WebViewFeature.SafeBrowsingEnable })
            Say($"FEATURE {f}: {WebViewFeature.IsFeatureSupported(f)}");
    }

    private void DocumentStartScript()
    {
        if (!WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript)) { Say("SCRIPT document-start not supported"); return; }
        const string probe = "window.__vireoStart = (window.__vireoStart || 0) + 1; window.__vireoFrame = (window.top === window ? 'top' : 'frame');";
        WebViewCompat.AddDocumentStartJavaScript(_web, probe, new HashSet<string> { "*" });
        Say("SCRIPT document-start added for every origin");
    }

    internal string ReadAsset(string name)
    {
        using var stream = Assets!.Open(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Requests: the local test pages, blocking, and timing of each check.</summary>
    private sealed class Client(MainActivity owner) : WebViewClient
    {
        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request)
        {
            var uri = request?.Url;
            if (uri is null) return null;
            var url = uri.ToString()!;
            if (uri.Host == "vireo.test")
            {
                var name = uri.LastPathSegment ?? "spike.html";
                var mime = name.EndsWith(".html") ? "text/html" : "text/plain";
                try { return new WebResourceResponse(mime, "utf-8", owner.Assets!.Open(name)); }
                catch { return new WebResourceResponse("text/plain", "utf-8", 404, "Not Found", new Dictionary<string, string>(), null); }
            }
            if (request!.IsForMainFrame) { Top = url; return null; }

            var accept = request.RequestHeaders?.TryGetValue("Accept", out var a) == true ? a : "";
            var start = Stopwatch.GetTimestamp();
            var verdict = Filters.Check(url, Top, TypeOf(url, accept));
            Interlocked.Add(ref CheckTicks, Stopwatch.GetTimestamp() - start);
            var n = Interlocked.Increment(ref Checks);
            if (n % 100 == 0) Say($"CHECKS {n}, blocked {Interlocked.Read(ref Blocked)}, average {Stopwatch.GetElapsedTime(0, Interlocked.Read(ref CheckTicks)).TotalMicroseconds / n:0.0} us each");
            if (!verdict.Block) return null;
            Interlocked.Increment(ref Blocked);
            return BlockMode switch
            {
                "empty" => new WebResourceResponse("text/plain", "utf-8", 200, "OK", new Dictionary<string, string>(), new MemoryStream()),
                "403" => new WebResourceResponse("text/plain", "utf-8", 403, "Forbidden", new Dictionary<string, string>(), new MemoryStream()),
                _ => new WebResourceResponse("text/plain", "utf-8", null),
            };
        }

        public override void OnPageFinished(AWebView? view, string? url)
        {
            Say($"PAGE finished {url}; checks {Interlocked.Read(ref Checks)}, blocked {Interlocked.Read(ref Blocked)}");
            view?.EvaluateJavascript("JSON.stringify({ start: window.__vireoStart || 0, where: window.__vireoFrame || '' })", new Result(r => Say($"SCRIPT on {url}: {r}")));
        }

        private static ResourceType TypeOf(string url, string accept)
        {
            var path = url.Split('?')[0].ToLowerInvariant();
            if (path.EndsWith(".js")) return ResourceType.Script;
            if (path.EndsWith(".css")) return ResourceType.Stylesheet;
            if (accept.StartsWith("image/") || path.EndsWith(".png") || path.EndsWith(".jpg") || path.EndsWith(".gif") || path.EndsWith(".webp") || path.EndsWith(".svg")) return ResourceType.Image;
            if (accept.StartsWith("text/html")) return ResourceType.Subdocument;
            if (path.EndsWith(".woff2") || path.EndsWith(".woff") || path.EndsWith(".ttf")) return ResourceType.Font;
            return ResourceType.Other;
        }
    }

    private sealed class Chrome : WebChromeClient
    {
        public override bool OnConsoleMessage(ConsoleMessage? m)
        {
            Say($"CONSOLE {m?.Message()}");
            return true;
        }
    }

    private sealed class Result(Action<string> done) : Java.Lang.Object, IValueCallback
    {
        public void OnReceiveValue(Java.Lang.Object? value) => done(value?.ToString() ?? "");
    }
}
