using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using Android.Views;
using Android.Webkit;
using AndroidX.WebKit;
using Vireo.Services;
using AWebView = Android.Webkit.WebView;
using FrameLayout = Android.Widget.FrameLayout;

namespace Vireo.Mobile;

/// <summary>
/// The browser: tabs, each with its page, the bar at the bottom (shield, address, tabs, menu), and everything a page asks
/// for. Links from other apps open here; "Share to Vireo" downloads a shared link.
/// </summary>
[Activity(Name = "com.reforatech.vireo.BrowserActivity", Label = "@string/app_name", MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask,
    Theme = "@style/VireoTheme", WindowSoftInputMode = SoftInput.AdjustResize,
    SupportsPictureInPicture = true, ResizeableActivity = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.Density)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable], DataSchemes = ["http", "https"])]
// Files from other apps ("Open with"): pages, text, pictures, video and sound, read only through Android (see LocalFiles).
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault], DataSchemes = ["content"], DataMimeTypes = ["text/html", "application/xhtml+xml", "text/plain", "image/*", "video/*", "audio/*", "application/pdf"])]
[IntentFilter([Intent.ActionWebSearch], Categories = [Intent.CategoryDefault])]
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain")]
public sealed partial class BrowserActivity : Activity
{
    public const string ShowDownloadsAction = "com.reforatech.vireo.SHOW_DOWNLOADS";
    public const string PrivateTabAction = "com.reforatech.vireo.NEW_PRIVATE_TAB";
    private readonly List<Tab> _tabs = [];
    private Tab? _active;
    private Timer? _tick;
    private readonly List<double> _speeds = [];
    public Dialogs Dialogs { get; private set; } = null!;
    public Snack Notice { get; private set; } = null!;
    public FrameLayout Root => _root;

    // ---- Things laid over the browser (sheets, message boxes): the back gesture closes the top one first ----

    private readonly List<(IOverlay Overlay, View View)> _overlays = [];

    public void AddOverlay(IOverlay overlay, View view)
    {
        _root.AddView(view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _overlays.Add((overlay, view));
    }

    /// <summary>An overlay that keeps its own view (the hub): only its place for the back gesture is kept here.</summary>
    public void RegisterOverlay(IOverlay overlay) { _overlays.RemoveAll(o => o.Overlay == overlay); _overlays.Add((overlay, null!)); }
    public void UnregisterOverlay(IOverlay overlay) => _overlays.RemoveAll(o => o.Overlay == overlay);

    private Hub? _hub;
    /// <summary>Downloads, Bookmarks, History and Settings: one screen over the page (made the first time it is needed).</summary>
    public Hub Hub => _hub ??= new Hub(this);

    /// <summary>What the hub slides over: the page and the bar (they step a little to the left as it comes in).</summary>
    public View[] UnderHub => [_pageFrame, _barBox, _found];

    /// <summary>A Vireo page said its content is on screen (only the hub's pages wait for it).</summary>
    public void HubPageDrawn(Tab tab) { if (_hub is { } h && h.Owns(tab)) h.Drawn(); }
    public string ReadScript(string name) => Script(name);

    public void RemoveOverlay(IOverlay overlay, View view)
    {
        _overlays.RemoveAll(o => o.Overlay == overlay);
        _root.RemoveView(view);
    }

    public void HideKeyboard()
    {
        var im = (Android.Views.InputMethods.InputMethodManager)GetSystemService(InputMethodService)!;
        if (CurrentFocus is { } f) im.HideSoftInputFromWindow(f.WindowToken, 0);
    }

    /// <summary>What back does, in order: full screen video, an open sheet or box, the tab screen, typing, find, the page's own back, then the tab a link opened.</summary>
    public bool HandleBack()
    {
        if (_fullscreen.Visibility == ViewStates.Visible) { LeaveFullscreen(); return true; }
        if (_dock.IsOpen) { _dock.Close(); return true; }
        if (_overlays.Count > 0) { _overlays[^1].Overlay.Close(); return true; }
        if (_tabsOpen) { HideTabGrid(); return true; }
        if (_editing) { StopEditing(); return true; }
        if (_findBar.Visibility == ViewStates.Visible) { CloseFind(); return true; }
        if (_active?.View is { } v && v.CanGoBack()) { v.GoBack(); return true; }
        if (_active is { Opener: not null } t) { CloseTab(t); return true; }
        return false;
    }

    private sealed class BackCallback(BrowserActivity owner) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked() { if (!owner.HandleBack()) owner.MoveTaskToBack(true); }
    }

    public Tab? Active => _active;
    public IReadOnlyList<Tab> Tabs => _tabs;
    private static VireoApp App => VireoApp.Instance;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Dialogs = new Dialogs(this);
        Notice = new Snack(this);
        App.Activity = this;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) && Build.Type == "userdebug") AWebView.SetWebContentsDebuggingEnabled(true);
        Startup.Mark("activity");
        BuildScreen();
        Startup.Mark("screen");
        // Android 13 and later: back is asked of the app this way (with apps built for the newest Android the old
        // back-button call never comes). Earlier versions still call OnBackPressed.
        if (OperatingSystem.IsAndroidVersionAtLeast(33)) OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(Android.Window.IOnBackInvokedDispatcher.PriorityDefault, new BackCallback(this));
        Filters.Changed += () => RunOnUiThread(() => { if (_active is not null) UpdateShield(); });
        var fromLink = HandleIntent(Intent, starting: true);
        if (!fromLink) RestoreSession();
        // The welcome, once: in front on a normal first start; behind the link when Vireo was opened from one.
        if (App.Settings.WelcomeSeen == 0) { App.Settings.WelcomeSeen = 1; App.Settings.Commit(); NewTab(PageAssets.Welcome, front: !fromLink); }
        if (_tabs.Count == 0) NewTab(null);
        // "Open with a new tab": your tabs are still there (asleep), with a new one in front.
        else if (!fromLink && App.Settings.OpenWith == "new" && _active is not { IsStartPage: true } && !_tabs.Any(t => t.Url == PageAssets.Welcome)) NewTab(null);
        Startup.Mark("tabs");
        StartUpdateWatch();
        MaybeShowWhatsNew();
        Startup.Mark("created");
        _root.ViewTreeObserver?.AddOnPreDrawListener(new FirstFrame(this));
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleIntent(intent, starting: false);
    }

    private bool _onScreen;

    protected override void OnResume()
    {
        base.OnResume();
        Startup.Mark("resume");
        _onScreen = true;
        UpdateMediaKeeper();
        _active?.View?.OnResume();
        Filters.EnsureFresh(this);
        BackgroundDownloads.Kick(this);
        _ = CheckRulesAsync();
        _ = Updater.CheckAsync(this);
        Startup.Mark("resumed");
    }

    protected override void OnPause()
    {
        _onScreen = false;
        // Background play off: leaving Vireo pauses everything. On: a notification keeps it going.
        if (!App.Settings.BackgroundPlay) PauseAll(except: null);
        UpdateMediaKeeper();
        // The tabs are read here (main thread); the writing, with the library and the counts, happens off it, so leaving
        // Vireo is never held up by a long history being saved.
        var session = SessionSnapshot();
        _ = Task.Run(() => { WriteSession(session); App.Library.Flush(); BlockStats.Save(); s_places?.SaveIfChanged(); });
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        StopUpdateWatch();
        _tick?.Dispose();
        if (App.Settings.ClearDataOnExit && IsFinishing) ClearEverything();
        else if (App.Settings.ShredOnExit && IsFinishing) ShredOnExit();
        foreach (var t in _tabs) { try { t.View?.Destroy(); } catch { } }
        if (_tabs.Any(t => t.Private)) PrivateProfile.Forget();
        base.OnDestroy();
    }

    public override void OnTrimMemory([GeneratedEnum] TrimMemory level)
    {
        base.OnTrimMemory(level);
        // The phone is short of memory: hidden tabs give theirs back first.
        if (level >= TrimMemory.RunningLow) foreach (var t in _tabs.Where(t => t != _active && !t.Pinned && !t.Playing)) t.Sleep();
    }

    /// <summary>A link from another app, a search, a shared link (downloaded), or a notification's "show downloads".</summary>
    private bool HandleIntent(Intent? intent, bool starting)
    {
        if (intent is null) return false;
        switch (intent.Action)
        {
            case Intent.ActionView when intent.Data is { Scheme: "content" } file:
                if (starting) RestoreSession();
                NewTab(LocalFiles.Add(this, file, intent.Type));
                return true;
            case Intent.ActionView when intent.DataString is { } url:
                if (starting) RestoreSession();
                if (Hub.SectionOf(url) is not null) { if (_tabs.Count == 0) NewTab(null); Open(url); } // Vireo's own pages open over the page
                // The same page already open (a home-screen shortcut tapped again): that tab, not a second copy.
                else if (_tabs.FirstOrDefault(t => !t.Private && t.Url == url) is { } open) Show(open);
                else NewTab(url);
                return true;
            case Intent.ActionWebSearch when intent.GetStringExtra(SearchManager.Query) is { } q:
                if (starting) RestoreSession();
                NewTab(UrlInput.Resolve(q, App.Settings.SearchTemplate));
                return true;
            case Intent.ActionSend when intent.GetStringExtra(Intent.ExtraText) is { } text:
                if (starting) RestoreSession();
                var link = FirstLink(text);
                if (link is null) { NewTab(UrlInput.Resolve(text, App.Settings.SearchTemplate)); return true; }
                _ = QuickDownloadAsync(link).ContinueWith(r => RunOnUiThread(() => Say(r.IsCompletedSuccessfully ? r.Result.Text : "That link could not be read.")));
                if (_tabs.Count == 0) NewTab(null);
                Open(PageAssets.DownloadsPage);
                return true;
            case PrivateTabAction:
                if (starting) RestoreSession();
                NewTab(null, isPrivate: true);
                return true;
            case ShowDownloadsAction:
                if (starting) RestoreSession();
                if (_tabs.Count == 0) NewTab(null);
                Open(PageAssets.DownloadsPage);
                return true;
        }
        return false;
    }

    private static string? FirstLink(string text) =>
        text.Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.StartsWith("http://") || w.StartsWith("https://"));

    // ---- Tabs ----

    public Tab NewTab(string? url, bool isPrivate = false, Tab? opener = null, bool front = true)
    {
        var tab = Made(new Tab { Private = isPrivate, Opener = opener, Url = url ?? PageAssets.Start });
        var at = opener is not null ? _tabs.IndexOf(opener) + 1 : _tabs.Count;
        _tabs.Insert(Math.Clamp(at, 0, _tabs.Count), tab);
        Wake(tab, load: url ?? PageAssets.Start);
        if (front) Show(tab);
        UpdateTabCount();
        return tab;
    }

    /// <summary>A window a page opened by a tap: a tab in front, its WebView handed to the page that asked.</summary>
    public Tab OpenPopup(Tab opener)
    {
        var tab = Made(new Tab { Private = opener.Private, Opener = opener, Url = "" });
        _tabs.Insert(_tabs.IndexOf(opener) + 1, tab);
        Wake(tab, load: null);
        Show(tab);
        UpdateTabCount();
        return tab;
    }

    private Tab Made(Tab tab)
    {
        tab.Media = new MediaHub(this, tab);
        tab.Media.Changed += () => MediaChanged(tab);
        return tab;
    }

    /// <summary>
    /// While Vireo opens, pages wait until its first frame is on screen: the bar and the frame show at once, and the page
    /// engine (the slow part of opening) starts right after, instead of holding the first frame back.
    /// </summary>
    private bool _pagesWait = true;
    private readonly List<(Tab Tab, string? Load)> _waiting = [];

    private void PagesMayStart()
    {
        if (!_pagesWait) return;
        _pagesWait = false;
        foreach (var (tab, load) in _waiting) if (_tabs.Contains(tab)) Wake(tab, load);
        _waiting.Clear();
        if (_active is { } a) Attach(a);
        Startup.Mark("page attached");
        AfterFirstFrame();
    }

    /// <summary>What opening does once Vireo is on screen: downloads (their notices, carrying on), the clock, the network.</summary>
    private void AfterFirstFrame()
    {
        // Download notices left from a run that ended (the app was updated or stopped) go: the service posts fresh ones.
        if (!App.AllDownloads().Any(i => i.State is Vireo.Downloads.DownloadState.Downloading or Vireo.Downloads.DownloadState.Queued))
            ((NotificationManager)GetSystemService(NotificationService)!).Cancel(Notices.ProgressId);
        _tick = new Timer(_ => RunOnUiThread(Tick), null, 1000, 1000);
        StartNetworkWatch();
        // Downloads that were running when Vireo was stopped (by Android, or the phone restarting) carry on by themselves.
        var resumed = BackgroundDownloads.ResumeInterrupted();
        if (resumed > 0) { ApplyWifiOnly(); BackgroundDownloads.Kick(this); Say(resumed == 1 ? "Carrying on with a download" : $"Carrying on with {resumed} downloads", "View", () => Open(PageAssets.DownloadsPage)); }
        App.Downloads.ItemAdded += _ => RunOnUiThread(ApplyWifiOnly);
        AddShortcuts();
        // Downloads, Bookmarks, History and Settings: their panel is made and its first page loaded while nothing else
        // happens, so opening it the first time does not stutter.
        _root.PostDelayed(() => { if (!IsFinishing) Hub.Warm(); }, 2500);
        Startup.Mark("after first frame");
    }

    private sealed class FirstFrame(BrowserActivity owner) : Java.Lang.Object, ViewTreeObserver.IOnPreDrawListener
    {
        public bool OnPreDraw()
        {
            owner._root.ViewTreeObserver?.RemoveOnPreDrawListener(this);
            owner._root.Post(owner.PagesMayStart); // runs once this first frame has been drawn
            return true;
        }
    }

    /// <summary>Gives a tab its WebView: a new page, or the one it had before it slept.</summary>
    private void Wake(Tab tab, string? load)
    {
        if (tab.View is not null) return;
        if (_pagesWait) { _waiting.RemoveAll(w => w.Tab == tab); _waiting.Add((tab, load)); return; }
        var view = new PageView(this) { KeepAwake = () => App.Settings.BackgroundPlay && tab.Playing };
        if (tab.Private) PrivateProfile.Use(view); // before anything else touches it
        Configure(view, tab);
        tab.View = view;
        ApplyMute(tab);
        if (tab.Saved is { } saved && view.RestoreState(saved) is not null) { tab.Saved = null; return; }
        tab.Saved = null;
        if (load is not null) view.LoadUrl(load);
        else if (tab.Url.Length > 0) view.LoadUrl(tab.Url);
    }

    private void Configure(AWebView view, Tab tab)
    {
        var s = view.Settings;
        s.JavaScriptEnabled = true;
        s.DomStorageEnabled = true;
        s.DatabaseEnabled = true;
        s.SetSupportMultipleWindows(true);
        s.JavaScriptCanOpenWindowsAutomatically = true; // windows a page opens are judged in OnCreateWindow (tap or not)
        s.BuiltInZoomControls = true;
        s.DisplayZoomControls = false;
        s.UseWideViewPort = true;
        s.LoadWithOverviewMode = true;
        s.MediaPlaybackRequiresUserGesture = true;
        s.MixedContentMode = MixedContentHandling.NeverAllow;
        s.TextZoom = TextZoomFor(tab.Url);
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.AlgorithmicDarkening)) WebSettingsCompat.SetAlgorithmicDarkeningAllowed(s, App.Settings.DarkPages);
        s.AllowFileAccess = false;
        s.AllowContentAccess = false;
        s.SaveFormData = !tab.Private;
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.SafeBrowsingEnable)) WebSettingsCompat.SetSafeBrowsingEnabled(s, true);
        if (tab.DesktopSite) s.UserAgentString = DesktopAgent(s.UserAgentString);
        CookieManager.Instance!.SetAcceptThirdPartyCookies(view, false);
        tab.Media.UserAgent = s.UserAgentString ?? "";
        view.SetBackgroundColor(tab.IsInternal || tab.Url.Length == 0 ? PageBg(tab) : Android.Graphics.Color.White);
        view.VerticalScrollBarEnabled = false; // no visible scroll bars anywhere (Signal)
        view.SetWebViewClient(new PageClient(this, tab));
        view.SetWebChromeClient(new PageChrome(this, tab));
        view.SetDownloadListener(new DownloadHandler(this, tab));
        view.ScrollChange += (_, e) => OnPageScrolled(e.ScrollY - e.OldScrollY, e.ScrollY);
        view.LongClick += (_, e) => e.Handled = OnLongPress(view);

        // Vireo's page scripts, the same files as desktop, in place before any page script runs.
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.WebMessageListener))
            WebViewCompat.AddWebMessageListener(view, "vireoHost", new HashSet<string> { "*" }, new PageMessages(this, tab));
        if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
        {
            var all = new HashSet<string> { "*" };
            // Vireo's own pages take the look of the tab they are in (light, dark, or private).
            tab.ThemeScript = WebViewCompat.AddDocumentStartJavaScript(view, ThemeScript(TabTheme(tab)), new HashSet<string> { "https://" + PageAssets.Host });
            WebViewCompat.AddDocumentStartJavaScript(view, Script("bridge.js"), all);
            WebViewCompat.AddDocumentStartJavaScript(view, Script("cosmetic.js"), all);
            if (System.Environment.GetEnvironmentVariable("VIREO_NOGUARD") != "1") WebViewCompat.AddDocumentStartJavaScript(view, Script("guard.js"), all);
            // Saving video and audio: the Download button on players (desktop's overlay.js), and the page's own network calls.
            WebViewCompat.AddDocumentStartJavaScript(view, Script("overlay.js"), all);
            WebViewCompat.AddDocumentStartJavaScript(view, Script("netwatch.js"), all);
            // YouTube keeps playing with the screen off or Vireo in the background (desktop's playon.js).
            WebViewCompat.AddDocumentStartJavaScript(view, Script("playon.js").Replace("/*TEST*/false", "false"), new HashSet<string> { "https://*.youtube.com", "https://*.youtube-nocookie.com" });
            if (App.Settings.BlockAds && !Sites.AdsAllowed("https://www.youtube.com/") && YouTubeScript() is { Length: > 0 } yt)
                WebViewCompat.AddDocumentStartJavaScript(view, yt, new HashSet<string> { "https://*.youtube.com", "https://*.youtube-nocookie.com" });
            AddLearningScripts(view, tab); // where you were in a page, and whether it is an article (never in private tabs)
        }
    }

    /// <summary>The text size for a page: the one chosen for web pages, but Vireo's own pages follow only the phone's font size.</summary>
    public static int TextZoomFor(string url) =>
        url.StartsWith("https://" + PageAssets.Host + "/", StringComparison.Ordinal) || url.Length == 0
            ? (int)Math.Round(100 * (VireoApp.Instance.Resources?.Configuration?.FontScale ?? 1f)) : App.Settings.TextZoom;

    private static string TabTheme(Tab tab) => tab.Private ? "private" : Ui.Base.Light ? "light" : Ui.Base.Black ? "black" : "dark";

    /// <summary>
    /// The look changed (in Settings, or the phone switched while Vireo follows it): everything on screen takes it at once,
    /// with no restart. Vireo's own pages switch in place; web pages keep their own colours.
    /// </summary>
    public void ApplyLook()
    {
        var was = Ui.Base;
        Ui.Init(this);
        if (Ui.Base == was) return;
        Ui.Use(_active?.Private ?? false);
        _lookPrivate = Ui.P.Private;
        Repaint();
        PaintGrid();
        if (_tabsOpen) RefreshTabGrid();
        foreach (var t in _tabs)
        {
            if (t.View is not { } v || t.Private) continue;
            var theme = TabTheme(t);
            if (WebViewFeature.IsFeatureSupported(WebViewFeature.DocumentStartScript))
            {
                t.ThemeScript?.Remove();
                t.ThemeScript = WebViewCompat.AddDocumentStartJavaScript(v, ThemeScript(theme), new HashSet<string> { "https://" + PageAssets.Host });
            }
            if (t.IsInternal || t.Url.Length == 0) { v.SetBackgroundColor(PageBg(t)); v.EvaluateJavascript($"document.documentElement.dataset.theme='{theme}'", null); }
        }
        _hub?.Repaint();
    }

    public override void OnConfigurationChanged(Android.Content.Res.Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        if (App.Settings.Look == "system") ApplyLook();
    }

    public static string ThemeName() => Ui.P.Private ? "private" : Ui.P.Light ? "light" : Ui.P.Black ? "black" : "dark";
    public static string ThemeScript(string theme) => $"document.documentElement.dataset.theme='{theme}';";
    /// <summary>The colour behind one of Vireo's pages before it draws, in its tab's look.</summary>
    public static Android.Graphics.Color PageBg(Tab tab) => tab.Private ? Palette.PrivateLook.Bg : Ui.Base.Bg;

    private static readonly Dictionary<string, string> s_scripts = [];
    private static string Script(string name)
    {
        lock (s_scripts)
        {
            if (!s_scripts.TryGetValue(name, out var text)) s_scripts[name] = text = App.ReadAsset("web/" + name);
            return text;
        }
    }

    private static string YouTubeScript()
    {
        var template = Script("youtube.js");
        return template.Length == 0 ? "" : template.Replace("/*TEST*/false", "false").Replace("/*RULES*/null", App.Rules.Current.ToScriptJson());
    }

    private static readonly HttpClient s_rulesHttp = new();
    private DateTime _rulesChecked = DateTime.MinValue;
    private async Task CheckRulesAsync()
    {
        if (DateTime.Now - _rulesChecked < YouTubeRulesStore.CheckEvery) return;
        _rulesChecked = DateTime.Now;
        await Task.Delay(TimeSpan.FromSeconds(30));
        try { await App.Rules.CheckAsync(s_rulesHttp); } catch { /* next time */ }
    }

    private static string DesktopAgent(string mobile) =>
        System.Text.RegularExpressions.Regex.Replace(mobile.Replace("; wv", ""), @"\(Linux; Android [^)]*\)", "(X11; Linux x86_64)").Replace(" Mobile", "");

    public void Show(Tab tab)
    {
        if (_active == tab && tab.View?.Parent == _webHost) return;
        if (_active is { } old && old != tab)
        {
            old.TakePicture();
            if (old.Playing && App.Settings.BackgroundPlay && old.View is { } pv)
            {
                // Still playing: it waits behind the page on screen, attached and awake, so the sound goes on.
                (pv.Parent as ViewGroup)?.RemoveView(pv);
                _backstage.AddView(pv, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            }
            else
            {
                if (old.Playing && old.View is { } pause) Push(pause, new { t = "media-pause" });
                old.View?.OnPause();
                if (old.View?.Parent is ViewGroup g) g.RemoveView(old.View);
            }
        }
        _active = tab;
        tab.LastShown = DateTime.Now;
        Wake(tab, load: null);
        Attach(tab);
        ApplyPrivateLook(tab.Private);
        TabChanged(tab);
        UpdateShield();
        ShowBar();
        UpdateMediaKeeper();
    }

    /// <summary>The tab's page into the frame on screen.</summary>
    private void Attach(Tab tab)
    {
        if (tab.View is not { } v || v.Parent == _webHost) return;
        (v.Parent as ViewGroup)?.RemoveView(v);
        _webHost.AddView(v, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        v.OnResume();
    }

    /// <summary>A tab closed by going back from it, or by its page: no "Undo" (it is in Recently closed).</summary>
    public void CloseTab(Tab tab) => CloseTab(tab, quiet: true);

    /// <summary>Closes a tab. It is kept in Recently closed (not a private one); unless quiet, "Undo" is offered.</summary>
    public void CloseTab(Tab tab, bool quiet) => Close(tab, quiet);

    private ClosedTab? Close(Tab tab, bool quiet, bool keep = true)
    {
        var at = _tabs.IndexOf(tab);
        if (at < 0) return null;
        var closed = keep ? Remember(tab, at) : null;
        _tabs.RemoveAt(at);
        if (!quiet && closed is not null) Say("Tab closed", "Undo", () => Reopen(closed));
        if (tab.View is { } v) { (v.Parent as ViewGroup)?.RemoveView(v); try { v.Destroy(); } catch { } }
        tab.View = null;
        if (tab.Private && !_tabs.Any(t => t.Private)) PrivateProfile.Forget(); // the last private tab: nothing of them is kept
        if (_active == tab)
        {
            _active = null;
            var next = tab.Opener is { } o && _tabs.Contains(o) ? o : _tabs.Count > 0 ? _tabs[Math.Clamp(at - 1, 0, _tabs.Count - 1)] : null;
            if (next is null) { var empty = NewTab(null); if (closed is not null) closed.Replacement = empty; }
            else Show(next);
        }
        UpdateTabCount();
        if (_tabsOpen) RefreshTabGrid();
        return closed;
    }

    /// <summary>Opens Vireo's own page or a site: in the tab on screen when it is a start page, otherwise in a new tab.</summary>
    public void Open(string url)
    {
        if (Hub.SectionOf(url) is { } section) { Hub.Show(section); return; }
        if (_active is { } t && (t.IsStartPage || t.Url == url)) { t.View?.LoadUrl(url); t.Url = url; TabChanged(t); }
        else NewTab(url, isPrivate: _active?.Private ?? false);
    }

    /// <summary>What was typed or picked: an address, or a search with the engine chosen in Settings.</summary>
    public void Navigate(string typed)
    {
        var url = SearchEngines.Resolve(typed, App.Settings);
        if (url is null) return;
        if (_hub?.IsOpen == true) _hub.Close(); // a page picked in History or Bookmarks opens behind it, in the tab on screen
        if (_active is not { } tab) { NewTab(url); return; }
        Wake(tab, load: null);
        tab.View?.LoadUrl(url);
        tab.Url = url;
        TabChanged(tab);
    }

    /// <summary>The page engine's process ended: every page went with it. The tab on screen comes back; the rest sleep.</summary>
    public void RecoverEngine()
    {
        foreach (var t in _tabs)
        {
            if (t.View is { } v) { (v.Parent as ViewGroup)?.RemoveView(v); try { v.Destroy(); } catch { } }
            t.View = null;
            t.Saved = null;
        }
        if (_active is { } a) { _active = null; Show(a); }
        Say("The page engine restarted");
    }

    /// <summary>Links meant for other apps: an app's own link, a map, a phone number, a store page.</summary>
    public void OpenElsewhere(string url)
    {
        try
        {
            Intent intent;
            if (url.StartsWith("intent:", StringComparison.OrdinalIgnoreCase))
            {
                intent = Intent.ParseUri(url, IntentUriType.Scheme)!;
                intent.AddCategory(Intent.CategoryBrowsable);
                intent.SetComponent(null);
                intent.Selector = null;
                if (intent.ResolveActivity(PackageManager!) is null)
                {
                    var fallback = intent.GetStringExtra("browser_fallback_url");
                    if (fallback is not null && fallback.StartsWith("http")) _active?.View?.LoadUrl(fallback);
                    return;
                }
            }
            else intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url)).AddCategory(Intent.CategoryBrowsable);
            StartActivity(intent);
        }
        catch (ActivityNotFoundException) { Say("No app here opens that link"); }
        catch (Exception e) { Crash.Log("opening a link elsewhere", e); }
    }

    // ---- Keeping memory low ----

    private DateTime _lastSleepCheck = DateTime.Now;
    private void SleepIdleTabs()
    {
        if (!App.Settings.SleepHiddenTabs || DateTime.Now - _lastSleepCheck < TimeSpan.FromSeconds(30)) return;
        _lastSleepCheck = DateTime.Now;
        var low = ((ActivityManager)GetSystemService(ActivityService)!).IsLowRamDevice;
        var after = TimeSpan.FromMinutes(low ? 2 : 10);
        foreach (var t in _tabs.Where(t => t != _active && t.View is not null && !t.Pinned && !t.Playing && DateTime.Now - t.LastShown > after)) t.Sleep();
    }

    /// <summary>Text size and dark pages, on every open page (a sleeping tab gets them when it wakes).</summary>
    public void ApplyPageLook()
    {
        foreach (var t in _tabs)
        {
            if (t.View?.Settings is not { } s) continue;
            s.TextZoom = TextZoomFor(t.Url);
            if (WebViewFeature.IsFeatureSupported(WebViewFeature.AlgorithmicDarkening)) WebSettingsCompat.SetAlgorithmicDarkeningAllowed(s, App.Settings.DarkPages);
        }
    }

    public void FreeMemory()
    {
        foreach (var t in _tabs.Where(t => t != _active && !t.Playing)) t.Sleep();
        Say("Hidden tabs are asleep: they use no memory until you open them");
    }

    // ---- Sound that keeps playing with Vireo in the background ----

    private void StartBackgroundPlay(Tab tab)
    {
        MediaKeeper.Control = play => RunOnUiThread(() => { if (tab.View is { } v) Push(v, new { t = play ? "media-play" : "media-pause" }); });
        MediaKeeper.Start(this, tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url));
    }

    public void PlayingChanged(Tab tab)
    {
        // A tab that played out of sight and has stopped: it leaves the place behind the page and rests as usual.
        if (!tab.Playing && tab != _active && tab.View is { } v && v.Parent == _backstage) { _backstage.RemoveView(v); v.OnPause(); }
        // Background play off: sound that starts where you are not looking is paused at once.
        if (tab.Playing && !App.Settings.BackgroundPlay && (!_onScreen || tab != _active || _tabsOpen) && tab.View is { } p) { Push(p, new { t = "media-pause" }); return; }
        UpdateMediaKeeper();
    }

    /// <summary>
    /// The "playing" notification (Pause, Play, Stop) is up while sound plays somewhere you cannot see it: from a tab
    /// you left, or with Vireo in the background. It goes when that sound stops, unless it was paused from the
    /// notification while Vireo was away (so it can be played again from there).
    /// </summary>
    private void UpdateMediaKeeper()
    {
        var hidden = App.Settings.BackgroundPlay ? _tabs.FirstOrDefault(t => t.Playing && (!_onScreen || t != _active)) : null;
        if (hidden is not null) StartBackgroundPlay(hidden);
        else if (_onScreen || !MediaKeeper.Paused) MediaKeeper.Stop(this);
    }

    private void PauseAll(Tab? except)
    {
        foreach (var t in _tabs)
            if (t != except && t.Playing && t.View is { } v) Push(v, new { t = "media-pause" });
    }

    /// <summary>The setting changed: off pauses what plays out of sight and lets those tabs rest.</summary>
    public void BackgroundPlayChanged()
    {
        if (!App.Settings.BackgroundPlay)
        {
            PauseAll(except: _active);
            foreach (var t in _tabs.Where(t => t != _active && t.View?.Parent == _backstage).ToList()) { _backstage.RemoveView(t.View); t.View!.OnPause(); }
        }
        UpdateMediaKeeper();
    }

    // ---- Tabs kept for the next start ----

    private string SessionPath => Path.Combine(App.Profile, "session-android.json");
    private bool _restored;

    /// <summary>The tabs to keep (null: keep none), read on the main thread.</summary>
    private List<SavedTab>? SessionSnapshot() => !App.Settings.RestoreTabs ? null
        : _tabs.Where(t => !t.Private && !string.IsNullOrEmpty(t.Url) && Hub.SectionOf(t.Url) is null).Select(t =>
        {
            var here = App.Settings.RememberPlaces && SameAddress(t.MemUrl, t.Url);
            return new SavedTab(t.Url, t.Title, t == _active, t.Pinned, t.LastShown, here ? t.ScrollY : 0, here ? t.VideoTime : 0);
        }).ToList();

    private static readonly object s_sessionWrite = new();

    /// <summary>Writes the kept tabs (any thread; one at a time).</summary>
    private void WriteSession(List<SavedTab>? list)
    {
        lock (s_sessionWrite)
            try
            {
                if (list is null) { File.Delete(SessionPath); return; }
                File.WriteAllText(SessionPath, JsonSerializer.Serialize(list));
            }
            catch (Exception e) { Crash.Log("saving the tabs", e); }
    }

    private void RestoreSession()
    {
        if (_restored) return;
        _restored = true;
        if (!App.Settings.RestoreTabs) return;
        try
        {
            if (!File.Exists(SessionPath)) return;
            var list = JsonSerializer.Deserialize<List<SavedTab>>(File.ReadAllText(SessionPath)) ?? [];
            Tab? front = null;
            // Downloads, Bookmarks, History and Settings open over the page now, not as tabs (older versions made tabs of them).
            foreach (var s in list.Where(s => Hub.SectionOf(s.Url) is null))
            {
                // Only the tab you were on loads; the others wait, using no memory, under their old title.
                var tab = Made(new Tab { Url = s.Url, Title = s.Title, Pinned = s.Pinned, LastShown = s.Seen is { } seen && seen <= DateTime.Now ? seen : DateTime.Now,
                    MemUrl = s.Url, ScrollY = s.Scroll, VideoTime = s.Video, RestorePending = s.Scroll > 0 || s.Video > 0 });
                _tabs.Add(tab);
                if (s.Active) front = tab;
            }
            if (_tabs.Count > 0) Show(front ?? _tabs[^1]);
            UpdateTabCount();
        }
        catch (Exception e) { Crash.Log("bringing the tabs back", e); }
    }

    private sealed record SavedTab(string Url, string Title, bool Active, bool Pinned, DateTime? Seen = null, double Scroll = 0, double Video = 0);

    // ---- Once a second ----

    private int _ticks;
    private void Tick()
    {
        var items = App.AllDownloads().Where(i => i.Parent is null).ToList();
        _speeds.Add(items.Where(i => i.State == Vireo.Downloads.DownloadState.Downloading).Sum(i => i.Speed));
        if (_speeds.Count > 30) _speeds.RemoveAt(0);
        UpdateDownloads(items);
        if (++_ticks % 30 == 0) _ = Task.Run(BlockStats.Save); // written off the main thread
        if (_hub is { IsOpen: true, Current: Hub.Section.Downloads } hub) Push(hub.View, DownloadsData());
        else if (_active is { IsInternal: true } t && t.View is { } v)
        {
            if (t.IsStartPage) Push(v, HomeData());
            else if (t.Url.StartsWith(PageAssets.DownloadsPage, StringComparison.Ordinal)) Push(v, DownloadsData());
        }
        SleepIdleTabs();
    }

    /// <summary>Sends a message to the page in a tab, the way the page's own requests are answered.</summary>
    public static void Push(AWebView view, object message)
    {
        var json = JsonSerializer.Serialize(JsonSerializer.Serialize(message, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        view.EvaluateJavascript($"(function(){{var h=window.vireoHost;if(h&&h.onmessage)h.onmessage({{data:{json}}});}})()", null);
    }

    public void Say(string text) => RunOnUiThread(() => Notice.Show(text));
    public void Say(string text, string action, Action act) => RunOnUiThread(() => Notice.Show(text, action, act));

    public void ClearCache()
    {
        foreach (var t in _tabs) t.View?.ClearCache(true);
        new AWebView(this).ClearCache(true);
    }

    private void ClearEverything()
    {
        try
        {
            CookieManager.Instance?.RemoveAllCookies(null);
            WebStorage.Instance?.DeleteAllData();
            App.Library.ClearHistory();
            ForgetLearned();
            SiteIcons.Clear();
            ClearCache();
            File.Delete(SessionPath);
        }
        catch (Exception e) { Crash.Log("clearing data on exit", e); }
    }

    public void AskDefaultBrowser()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
            {
                var roles = (Android.App.Roles.RoleManager)GetSystemService(RoleService)!;
                if (roles.IsRoleAvailable(Android.App.Roles.RoleManager.RoleBrowser) && !roles.IsRoleHeld(Android.App.Roles.RoleManager.RoleBrowser))
                {
                    StartActivityForResult(roles.CreateRequestRoleIntent(Android.App.Roles.RoleManager.RoleBrowser), 41);
                    return;
                }
                if (roles.IsRoleHeld(Android.App.Roles.RoleManager.RoleBrowser)) { Say("Vireo is already your default browser"); return; }
            }
            StartActivity(new Intent(Android.Provider.Settings.ActionManageDefaultAppsSettings));
        }
        catch (Exception e) { Crash.Log("default browser", e); }
    }

    /// <summary>Long-press Vireo's icon: "Vireo Downloads" and "Private tab".</summary>
    private void AddShortcuts()
    {
        try
        {
            var sm = (Android.Content.PM.ShortcutManager?)GetSystemService(Java.Lang.Class.FromType(typeof(Android.Content.PM.ShortcutManager)));
            if (sm is null) return;
            Android.Content.PM.ShortcutInfo Make(string id, string label, string action) =>
                new Android.Content.PM.ShortcutInfo.Builder(this, id).SetShortLabel(label)
                    .SetIcon(Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Mipmap.appicon))
                    .SetIntent(new Intent(action).SetClass(this, typeof(BrowserActivity))).Build();
            sm.SetDynamicShortcuts([Make("downloads", "Vireo Downloads", ShowDownloadsAction), Make("private", "Private tab", PrivateTabAction)]);
        }
        catch (Exception e) { Crash.Log("shortcuts", e); }
    }

    public void ShareLog()
    {
        if (!File.Exists(Crash.LogPath)) { Say("No problems have been logged"); return; }
        var share = new Intent(Intent.ActionSend).SetType("text/plain").PutExtra(Intent.ExtraText, File.ReadAllText(Crash.LogPath));
        StartActivity(Intent.CreateChooser(share, "Share the log"));
    }
}
