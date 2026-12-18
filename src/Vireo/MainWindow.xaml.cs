using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vireo.Blocking;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Vireo;

public partial class MainWindow : Vireo.Host.Surface
{
    private const string StartHost = "vireo.test";

    private readonly List<BrowserTab> _tabs = [];
    private readonly DispatcherTimer _sweep = new() { Interval = TimeSpan.FromSeconds(5) };
    private CoreWebView2Environment? _env;
    private bool _fullscreen;
    private WindowState _beforeFullscreen;
    private Storyboard? _loadStory;
    private string _dataFolder = "";
    private bool _lowEnd;
    internal UiWatchdog? Watchdog { get; private set; }

    /// <summary>
    /// The "Windows" colour theme on Vireo's own pages (start page, settings, welcome, reader, Page Grabber): their root gets
    /// class "win" (Spectra's greys, see each page's :root.win) and Windows' accent colour, only on Vireo's own host. Null with
    /// Vireo's own colour theme (the pages keep their teal).
    /// </summary>
    private static string? WindowsAccentScript => !App.WindowsTheme ? null :
        // Runs at document creation, before <html> exists: it waits for the root element (a MutationObserver, so the colours
        // still land before the first paint) instead of reading document.documentElement too early.
        "(() => { if (location.host !== '" + StartHost + "') return;" +
        (App.WindowsAccent is { } a
            ? $"const fill = '{Hex(a.Fill)}', hover = '{Hex(a.Hover)}', ink = '{Hex(a.Ink)}', text = '{Hex(((System.Windows.Media.SolidColorBrush)UiKit.Brush("Accent")).Color)}';" +
              "const accent = (r) => { for (const [k, v] of [['--sig', fill], ['--sigtext', text], ['--ink', ink], ['--charttoday', fill], ['--accent', fill], ['--accent-strong', hover]]) r.setProperty(k, v); };"
            : "const accent = () => {};") +
        "const apply = () => { document.documentElement.classList.add('win'); accent(document.documentElement.style); };" +
        "if (document.documentElement) apply(); else new MutationObserver((_, o) => { if (document.documentElement) { o.disconnect(); apply(); } }).observe(document, { childList: true }); })();";

    private static string Hex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>Windows draws the Mica material behind the window (the frame and toolbar are see-through over it).</summary>
    internal bool Mica { get; private set; }

    /// <summary>This window's page engine (the Prism widget shares it, and with it the sign-ins).</summary>
    internal CoreWebView2Environment? Env => _env;

    public BrowserTab? Active { get; private set; }
    public IReadOnlyList<BrowserTab> AllTabs => _tabs;
    public Task Ready => _ready.Task;
    private readonly TaskCompletionSource _ready = new();

    /// <summary>The "+" beside the tabs, clicked (for the self-test).</summary>
    internal void ClickNewTabForTest() => _ = OpenTabAsync(null);

    private void Construct()
    {
        // Windows 11: the frame is Mica, drawn by Windows behind the window; the interface leaves the frame see-through over
        // it. A private window keeps its own solid colour, so it is never mistaken. The black look stays pure black: Mica
        // would tint it with the wallpaper.
        WearFrame();
        StateChanged += (_, _) => OnStateChanged();
        DpiChanged += (_, _) => OnStateChanged();
        Loaded += (_, _) => { if (SelfTesting) Native.KeepOnTestScreen(Handle); }; // a test run stays on its own screen
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) => _sweep.Stop();
        SizeChanged += (_, _) => { if (_drawerOpen) Shell.Post("drawer", new { open = true, width = TargetDrawerWidth }); };
        _sweep.Tick += async (_, _) => await SweepNowAsync();
        // The interface's own keys (the address box, the tab strip) go through the same shortcuts as a page's.
        WireKeys(Shell);
        Input.Pressed += (target, kind, data) =>
        {
            // A click into the page closes what floats over it (the menu, an extension's popup), as a click outside a menu does.
            if (target != Shell) { HideMenu(); ClosePageInfo(); CloseExtensionPopup(); return; }
            // The mouse's side buttons over Vireo's own toolbar and tabs (inside the page the engine handles them itself).
            if (kind is CoreWebView2MouseEventKind.XButtonDown or CoreWebView2MouseEventKind.XButtonDoubleClick)
            {
                if (data == 1) OnBack(this, new RoutedEventArgs());
                else if (data == 2) OnForward(this, new RoutedEventArgs());
            }
        };
        Activated += (_, _) => QueueWindow();
        // Vireo's floating parts close when the window is left, as menus do.
        Deactivated += (_, _) =>
        {
            QueueWindow();
            HideMenu();
            ClosePageInfo();
            HideSuggestions();
            HidePaletteHint();
            CloseExtensionPopup();
        };
        Activated += (_, _) =>
        {
            CheckUpdatesIfStale();
        };
        Address.TextChanged += () => { UpdateAddressView(); if (_typed) UpdateSuggestions(); };
        Address.TextInput += () => { _typed = true; _inlineArmed = true; }; // a letter typed: the site's name may be finished
        Address.Pasted += () => { _typed = true; _inlineArmed = false; };
        Address.GotKeyboardFocus += OnAddressFocus;
        Address.LostKeyboardFocus += OnAddressBlur;
        Address.KeyDown += OnAddressKey;
        Address.ContextMenuRequested += ShowAddressMenu;
        Address.SuggestionClicked += OnSuggestionPicked;
        Address.SuggestionHovered += OnSuggestionHovered;
        Address.SuggestionForgotten += OnSuggestionForgotten;
    }

    /// <summary>
    /// The keys a web view did not take (pages, the interface) come to Vireo's shortcuts first, the way the window's own keys
    /// did: Ctrl+T, Ctrl+W, F11 and the rest work wherever the keyboard is.
    /// </summary>
    private void WireKeys(Host.WebLayer layer)
    {
        void Hook()
        {
            if (layer.Controller is not { } c) return;
            c.AcceleratorKeyPressed += (_, e) =>
            {
                if (e.KeyEventKind is not (CoreWebView2KeyEventKind.KeyDown or CoreWebView2KeyEventKind.SystemKeyDown)) return;
                // The mouse's side buttons are the engine's own inside a page; keys only here.
                var key = KeyInterop.KeyFromVirtualKey((int)e.VirtualKey);
                if (key == Key.None) return;
                // Settings, Shortcuts is waiting for keys: they are judged there, and nothing else sees them.
                if (CapturingKeys) { e.Handled = true; CaptureKey(key, Keyboard.Modifiers); return; }
                if (HandleShortcut(key, Keyboard.Modifiers)) e.Handled = true;
            };
        }
        if (layer.Controller is not null) Hook();
        else layer.CoreWebView2InitializationCompleted += (_, _) => Hook();
    }

    // ---- Startup ----

    private async Task StartAsync()
    {
        Services.StartupTrace.Mark("window loaded, start");
        var data = Profile.Folder;
        Directory.CreateDirectory(data);
        ShowProfile();
        _dataFolder = data;
        if (!_private && BlockDays.Folder.Length == 0) BlockDays.Folder = data;
        // Every normal window works on the same settings; a private window has its own copy that is never saved.
        _settings = _private ? Settings.Load(data) : Profile.Settings;
        ApplyScrollbarLook();
        if (_private) { _settings.Detach(); Title = "Vireo (Private)"; QueueWindow(); }
        // The welcome (a first start) opens with the window maximized, so it is seen whole.
        else if (!IsApp && s_windows.Count <= 1 && WelcomeIsDue && !SelfTest.TryParse(Environment.GetCommandLineArgs(), out _, out _))
            WindowState = WindowState.Maximized;
        if (!_private) SiteIcons.Use(data); // (was skipped on the welcome's start, so that session kept no site icons)
        ApplyTabSide(_settings.TabSide, animate: false);
        // The toolbar's outline in the look's colours until the interface has drawn (the standard layout only: tabs on top, the
        // bar showing, a solid frame): never a black, empty window while the engine starts.
        if (!IsApp && !_private && !Mica && _settings.TabSide == TabSide.Top && !HidesTopBar
            && Look("TabLayer") is SolidColorBrush band && Look("Line") is SolidColorBrush line && Look("OmniFill") is SolidColorBrush field)
            _frame.ShowSkeleton(band.Color, line.Color, field.Color);
        StartLibrary(data);
        Services.StartupTrace.Mark("library");
        // Menus and tips show the keys in effect, and follow them when they change in Settings.
        ApplyShortcutLabels();
        void KeysChanged() => Dispatcher.BeginInvoke(ApplyShortcutLabels);
        Shortcuts.Changed += KeysChanged;
        Closed += (_, _) => Shortcuts.Changed -= KeysChanged;
        StartDownloads();
        Services.StartupTrace.Mark("downloads");
        if (!_private) ApplyDownloadManagerChoices(); // Vireo's Apps and Downloads icons by the clock
        StartBlocking();
        Services.StartupTrace.Mark("blocking");
        StartYouTubeRules();
        StartMedia();
        Services.StartupTrace.Mark("media");
        _lowEnd = SuspensionPolicy.ForMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) == SuspensionSettings.LowEnd;
        // Every window of a profile shares one engine (it allows one set of options per folder); private windows simply do not offer extensions.
        _env = await EnvironmentFor(data, _lowEnd);
        Services.StartupTrace.Mark("engine ready");
        // The window's interface (the tabs, the toolbar, everything around the page) on the same engine as its pages.
        await _frame.StartAsync(_env);
        Services.StartupTrace.Mark("interface page made");
        _sweep.Start();

        var args = Environment.GetCommandLineArgs();
        var selfTest = SelfTest.TryParse(args, out var outDir, out var baseUrl);
        SelfTesting = selfTest;
        if (selfTest) DefaultBrowser.Pretend = true; // the computer's own browser list and Settings app stay as they are
        var crashed = false;
        SessionState? restoredSession = null;
        if (_fill is not null || !IsFirstWindow)
        {
            // A window opened for something (a tab moved here, a window of the last session) or a plain new window.
            if (_fill is not null) await _fill(this);
            if (_tabs.Count == 0) await OpenTabAsync(null);
        }
        else
        {
            // The link Vireo was started with is opened once: a browser opened again later (from the tray) does not open it again.
            var first = selfTest || s_startLinkUsed ? null : args.Skip(1).FirstOrDefault(a => !a.StartsWith("--") && !App.IsOptionValue(a));
            s_startLinkUsed = true;
            // The first pages wait (briefly) for the ad and tracker lists, so none of them loads before blocking is complete.
            await FiltersReady(TimeSpan.FromSeconds(3));
            Services.StartupTrace.Mark("ad lists ready (or 3 s)");
            var realStart = !selfTest || SessionTest; // the crash test starts as Vireo does
            if (realStart) { crashed = CheckCrashMarker(); }
            var last = realStart ? LastSession() : null;
            restoredSession = last;
            // "Start fresh" (now, or when the session was saved): the tabs come back only by asking, after a crash.
            var resume = realStart && !_private && last is not null && _settings.RestoreTabs && !last.Fresh;
            var restored = resume && await RestoreSessionAsync(last);
            Services.StartupTrace.Mark($"tabs restored: {restored}, {_tabs.Count} tabs");
            if (Active?.View?.CoreWebView2 is { } shownCore)
            {
                void FirstPage(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) { shownCore.NavigationCompleted -= FirstPage; Services.StartupTrace.Mark("the tab in front loaded"); }
                shownCore.NavigationCompleted += FirstPage;
            }
            _ = Task.Delay(12000).ContinueWith(_ => Services.StartupTrace.Write(data), TaskScheduler.Default);
            // A link to open: the new tab brought back in front takes it (no empty new tab left behind it).
            if (first is not null && restored && Active is { IsStartPage: true, View: not null } blank && UrlInput.Resolve(first, _settings.SearchTemplate) is { } link)
                Navigate(blank, link);
            else if (first is not null) await OpenTabAsync(UrlInput.Resolve(first, _settings.SearchTemplate));
            // "When Vireo opens: a new tab (tabs kept)": your tabs wait asleep, with a new one in front (as on the phone).
            else if (!restored || (_settings.OpenWith == "new" && Active is not { IsStartPage: true })) await OpenTabAsync(null);
            // Once: the welcome (to someone who never saw one), as a tab beside the restored
            // ones. In front, unless a link was being opened or Windows started Vireo quietly: then it waits as the next tab
            // (it comes back with the session until it is closed).
            if (WelcomeDue) await OpenWelcomeAsync(inFront: first is null && !QuietStart);
            // An update: what is new in it, once, the same way.
            else if (!selfTest && WhatsNewPageDue) await OpenWhatsNewAsync(inFront: first is null && !QuietStart);
            if (crashed && restored) ShowToast("Vireo closed unexpectedly", "Your tabs are back.");
            else if (crashed && !resume && realStart && !_private && last is not null) OfferCrashedSession(last);
        }
        if (IsFirstWindow) { StartSession(); StartUpdates(); ForgetOldSync(); }
        if (IsFirstWindow && !selfTest) AfterRestore(restoredSession);
        StartHome();
        if (IsFirstWindow) { Watchdog = new UiWatchdog(Dispatcher); Closed += (_, _) => Watchdog?.Dispose(); }
        _ = RefreshExtensionsAsync();
        if (!selfTest) ScheduleStoreUpdates(); // extensions from the stores, kept up to date once a day
        _settings.Changed += () => Dispatcher.BeginInvoke(ApplyEngineSettings);
        ApplyStartFullscreen();
        _ready.TrySetResult();
        // The next new tab's start page, made ahead at the first quiet moment after the start (as Firefox preloads its new-tab
        // page): as soon as the tab in front has loaded, not seconds later. A new tab opened before it is ready made its page
        // process on the click and held the window still for a moment (176 ms on the test laptop). The timer is idle-only,
        // so it never comes before anything you do; the later one stays as a fallback for a page that never finishes.
        ScheduleSpare(4000);
        if (Active is { IsLoading: true, View.CoreWebView2: { } front })
        {
            void FrontLoaded(object? s, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) { front.NavigationCompleted -= FrontLoaded; ScheduleSpare(500); }
            front.NavigationCompleted += FrontLoaded;
        }
        else ScheduleSpare(500);
        if (IsFirstWindow && !selfTest) ReopenApps(); // the apps that were open when Vireo closed come back (Prism's memory)
        // Once per run: a browser opened again later (from the tray or Apps) is the first window again, but not a new test.
        if (selfTest && IsFirstWindow && !s_selfTestStarted) { s_selfTestStarted = true; _ = new SelfTest(this, outDir, baseUrl).RunAsync(); }
    }

    // ---- Tabs ----

    /// <summary>Opens a tab. With no address it shows the start page.</summary>
    /// <summary>
    /// <paramref name="lazy"/> makes a sleeping tab that shows <paramref name="title"/> and loads when clicked (used to bring back a
    /// session without starting a page process for every tab).
    /// </summary>
    public async Task<BrowserTab> OpenTabAsync(string? url, bool activate = true, CoreWebView2NewWindowRequestedEventArgs? popup = null, bool lazy = false, string? title = null, bool pinned = false, Action<BrowserTab>? prepare = null, BrowserTab? from = null)
    {
        // An app window keeps its one tab: anything more (links to new windows, Ctrl+T, pop-ups) goes to the browser.
        if (IsApp && _tabs.Count > 0) return await (await BrowserForAppsAsync()).OpenTabAsync(url, activate, popup, lazy, title, pinned, prepare);
        var newStart = url is null && popup is null && !lazy;
        if (newStart && activate && TakeSpare() is { } spare)
        {
            // The start page made ahead (MainWindow.Spare.cs): on screen at once.
            spare.IsPinned = pinned;
            prepare?.Invoke(spare);
            _tabs.Add(spare);
            AttachHeader(spare);
            PlaceBeside(spare, from);
            var showing = ActivateAsync(spare); // the new tab is the active one from here
            if (spare.View?.CoreWebView2 is { } home) SendHome(home); // what it shows, as of now (it was made a while ago)
            await showing;
            // The next one is made at once (behind what is on screen), so a second "+" soon after finds it ready too.
            _ = Dispatcher.BeginInvoke(MakeSpareAsync, System.Windows.Threading.DispatcherPriority.Background);
            return spare;
        }
        var tab = new BrowserTab { IsStartPage = url is null && popup is null, Url = url ?? "", OpenedByPage = popup is not null, IsPinned = pinned, Owner = this, CountsDays = !_private };
        // Its icon from the start (the site's, kept from an earlier visit; Settings wears Vireo's mark), so a sleeping tab
        // brought back with the session is not a row of grey globes.
        // A link opened in a new tab shows its site's name and icon while it loads, not "New tab" and a grey globe; the start
        // page wears Vireo's mark.
        var first = url ?? popup?.Uri;
        if (first is not null) tab.Favicon = IsSettingsUrl(first) ? (ImageSource)Look("AppMark") : SiteIcons.For(first);
        else if (tab.IsStartPage) tab.Favicon = (ImageSource)Look("AppMark");
        if (popup is not null && Uri.TryCreate(popup.Uri, UriKind.Absolute, out var pu)) tab.Title = SiteName(pu);
        prepare?.Invoke(tab); // a restored tab knows where it was before its page loads
        _tabs.Add(tab);
        AttachHeader(tab);
        PlaceBeside(tab, from);

        if (lazy)
        {
            tab.Title = string.IsNullOrWhiteSpace(title) ? (Uri.TryCreate(url, UriKind.Absolute, out var lu) ? lu.Host : url ?? "") : title;
            tab.Life = TabLife.Discarded;
            // A tab waiting from last time shows the site's icon from before (it has no page yet to ask).
            if (!_private && url is not null) tab.Favicon = SiteIcons.For(url);
            return tab;
        }
        // A tab opened in front is selected at once (its header lit, the address bar ready for typing), and its page is made
        // while it shows: making a page can take the engine a moment (more when it is busy), and a click must answer at once.
        if (activate && popup is null)
        {
            await ActivateAsync(tab);
            if (newStart) ScheduleSpare(400); // none was ready: the next one will be
            return tab;
        }
        await EnsureViewAsync(tab);
        if (popup is not null && tab.View?.CoreWebView2 is { } adopted) popup.NewWindow = adopted; // the page that asked loads into this tab
        else Navigate(tab, url);
        if (activate) await ActivateAsync(tab);
        return tab;
    }

    /// <summary>The tab joins the strip (the interface draws it, growing into its place).</summary>
    private void AttachHeader(BrowserTab tab, bool grow = true)
    {
        WatchTab(tab);
        QueueTabs();
    }

    private static bool IsWebTab(BrowserTab tab) => Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !tab.IsStartPage;

    private readonly PopupPolicy _popups = new();

    /// <summary>
    /// A page asked for a new window. Allowed ones open as a tab that stays connected to the page that asked
    /// (so "sign in with ..." pop-ups can hand their answer back); blocked ones are counted on the shield.
    /// </summary>
    private void OnNewWindowRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Uri)) { e.Handled = true; return; }
        // A magnet link opened in a new tab (many torrent sites do): the torrent sheet in Vireo Downloads, never a blank tab.
        if (e.Uri.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && TorrentHost.Enabled)
        {
            e.Handled = true;
            if (e.IsUserInitiated && !_private) Dispatcher.BeginInvoke(() => OpenTorrentFromOutside(e.Uri));
            return;
        }
        // A blank window may be the page's own picture in picture (Meet's call while you present). The page's word on it
        // (capture.js) can arrive just after the request when the page is busy, so it is waited for briefly before deciding.
        if (e.Uri == "about:blank" && !PipJustAsked(tab) && _env is not null)
        {
            var held = e.GetDeferral();
            _ = Dispatcher.InvokeAsync(async () =>
            {
                for (var i = 0; i < 24 && !PipJustAsked(tab); i++) await Task.Delay(25);
                try { DecideNewWindow(tab, core, e, held); }
                catch { e.Handled = true; held.Complete(); }
            });
            return;
        }
        DecideNewWindow(tab, core, e, null);
    }

    private static bool PipJustAsked(BrowserTab tab) => tab.PipAsked is { } a && DateTime.UtcNow - a.At < TimeSpan.FromSeconds(3);

    /// <summary>
    /// Opens, or blocks, what the page asked for. <paramref name="held"/>: the request is already waiting (its deferral), and
    /// is let go here once decided.
    /// </summary>
    private void DecideNewWindow(BrowserTab tab, CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e, CoreWebView2Deferral? held)
    {
        // The page's own picture-in-picture window: a small window on top, as in other browsers, never a tab (in an app window
        // it went to the browser as a blank tab, in front of everything, and into the screen being shared).
        if (e.Uri == "about:blank" && PipJustAsked(tab) && tab.PipAsked is { } asked && _env is { } env && tab.View is { } view)
        {
            tab.PipAsked = null;
            var site = Uri.TryCreate(core.Source, UriKind.Absolute, out var su) ? SiteName(su) : "Picture in picture";
            var pipDeferral = held ?? e.GetDeferral();
            _ = Dispatcher.InvokeAsync(async () =>
            {
                // "Back to the tab": this window comes in front with the page's tab shown (the small window stays).
                void Back() { OpenFromOutside(""); if (_tabs.Contains(tab)) _ = ActivateAsync(tab); }
                try { await Controls.PagePipWindow.OpenAsync(env, _private, e, Handle, view, core, site, tab.Favicon ?? Icon, !App.LightLook, new Size(asked.Width, asked.Height), Back); }
                catch { e.Handled = true; }
                finally { pipDeferral.Complete(); }
            });
            return;
        }
        var frame = e.OriginalSourceFrameInfo;
        var fromFrame = frame?.ParentFrameInfo is not null;
        var frameSource = frame?.Source;
        var otherSite = fromFrame && Uri.TryCreate(frameSource, UriKind.Absolute, out var fu) && Uri.TryCreate(core.Source, UriKind.Absolute, out var pu)
            && !Media.MediaProbe.RootDomainOf(fu.Host).Equals(Media.MediaProbe.RootDomainOf(pu.Host), StringComparison.OrdinalIgnoreCase);
        var listed = _settings.BlockAds && !IsAllowedSite(core.Source)
            && (_filters.Check(e.Uri, core.Source, Blocking.ResourceType.Popup).Block || _filters.Check(e.Uri, core.Source, Blocking.ResourceType.Other).Block);

        // Right after picture in picture (a click Vireo made for the engine), a window the page asks for is not the person's.
        var userInitiated = e.IsUserInitiated && DateTime.UtcNow >= _pipClickUntil;
        var verdict = _popups.Decide(new PopupRequest(userInitiated, fromFrame, otherSite, listed), BlockPopupsOn(core.Source), _settings.BlockAds);
        if (verdict != PopupVerdict.Open)
        {
            e.Handled = true;
            held?.Complete();
            RecordPopupBlocked(tab, e.Uri);
            return;
        }

        // Ctrl+click and middle click open behind, in a tab (asked once: asking takes the click's mark).
        var behind = OpensInBackground(e.IsUserInitiated);
        // A link you clicked that belongs to one of your apps (YouTube, Gmail, a site you installed): it opens in that app.
        if (userInitiated && !behind && AppForClickedLink(e.Uri) is { } app)
        {
            e.Handled = true;
            held?.Complete();
            _ = OpenAppAsync(app, link: WebApps.Canonical(e.Uri));
            return;
        }

        // Open it as a tab, in front when the person clicked for it, and keep the link to the page that asked.
        // Ctrl+click and middle click: behind, as every browser does.
        var inFront = e.IsUserInitiated && !behind;
        var deferral = held ?? e.GetDeferral();
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try { await OpenTabAsync(null, activate: inFront, popup: e, from: tab); }
            catch { e.Handled = true; }
            finally { deferral.Complete(); }
        });
    }

    private static bool s_selfTestStarted;
    private static bool s_startLinkUsed;
    /// <summary>The link Vireo started with went elsewhere (an installed app): the browser, when it opens later, does not open it.</summary>
    internal static void StartLinkTaken() => s_startLinkUsed = true;

    private int _activateRun;
    private int _closedAt = -1; // where the tab being closed was in the row (it is out of it by the time the next one shows)

    /// <summary>The tab whose page is on screen (during a switch, still the one being left until the new page takes over).</summary>
    private BrowserTab? _onScreen;

    /// <summary>How the last switch went, stage by stage (for the self-test).</summary>
    internal static string LastSwitch = "";
    /// <summary>Where the last switch's time went (ms): making the page, waiting for the engine, drawing it (for the self-test).</summary>
    internal static (long Make, long Engine, long Show) LastSwitchParts;

    public async Task ActivateAsync(BrowserTab tab)
    {
        using var _crumb = Breadcrumbs.Scope("switching tab");
        CloseExtensionPopup();
        if (Active == tab || !_tabs.Contains(tab)) return;
        DropPermissionAsk(tab); // a site's question goes with its tab (refused this time)
        var previous = Active;
        var run = ++_activateRun;
        // Another tab while a page is full screen (a video): that ends, as in Chrome (F11's full screen stays).
        if (_fullscreenFromPage) SetFullscreen(false);

        // The tab is the active one at once: its header, the address bar, the keys (a second Ctrl+Tab or Ctrl+W goes on from
        // it). Its page takes the screen a moment later, once it has drawn (ShowPageAsync).
        if (previous is not null)
        {
            previous.HiddenSince = DateTime.UtcNow;
            previous.LastShown = DateTime.UtcNow;
            previous.Life = TabLife.Background;
            // Background play off: what played in the tab you left stops (on, it goes on, as before).
            if (!_settings.BackgroundPlay && previous.IsPlayingAudio) PauseMedia(previous);
        }
        var wasSuspended = tab.Life == TabLife.Suspended;
        if (tab.Group is { Folded: true } folded) { folded.Folded = false; SaveSession(); } // a tab in a folded group opens it
        Active = tab;
        tab.HiddenSince = null;
        tab.LastShown = DateTime.UtcNow;
        tab.ShownCount++;
        tab.FreedForMemory = false;
        tab.Life = TabLife.Active;
        if (!tab.IsStartPage && tab.Url.Length > 0) LearnHabit(tab, tab.Url, tab.Title); // coming back to a site is using it
        QueueTabs(); // its header lit (the strip keeps it in view)
        if (FindOpen) CloseFind();
        // What was typed belonged to the tab left (or closed): the address box shows this tab's own address, even while it
        // has the keyboard (Ctrl+T, type, Ctrl+W, Ctrl+T starts empty again).
        if (previous is not null && previous != tab)
        {
            _typed = false;
            CloseSuggestions();
            Address.Text = UrlInput.Display(tab.Url);
        }
        RefreshToolbar();
        UpdateShield();
        UpdateMediaButton();
        // The Media panel open: it shows what this tab plays (not the tab left).
        if (IsDrawerShowing("Media") && _mediaTab != tab) { _mediaOpen.Clear(); WatchMedia(tab); RefreshPanel("Media"); }
        UpdateBookmarksBar();

        var parts = System.Diagnostics.Stopwatch.StartNew();
        long make = 0, engine = 0;
        var wasFreed = tab.View is null;
        if (wasFreed)
        {
            // A start page being made: typing can begin now (what is typed and entered meanwhile is opened once it is made).
            if (tab.IsStartPage && !tab.OpenedByPage && run == _activateRun) FocusAddressBar();
            // The page area is this tab's from the click: the page left goes now (it is not left up, looking like this tab's
            // page that will not load), and the tab shows it is loading while its page is made.
            if (!tab.IsStartPage && run == _activateRun)
            {
                if (_onScreen is { View: { } old } left && left != tab)
                {
                    SettleGlide(old);
                    old.IsVisible = false;
                    if (old.CoreWebView2 is { } oc) TrySetMemory(oc, CoreWebView2MemoryUsageTargetLevel.Low);
                    _onScreen = null;
                }
                if (!string.IsNullOrEmpty(tab.Url)) { tab.IsLoading = true; RefreshToolbar(); QueueTabs(); }
            }
            // The click is answered first (the tab lit and drawn, the address field ready); making its page, which can hold
            // the window a moment when many pages are busy, comes in the next turn.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!_tabs.Contains(tab)) return; // closed meanwhile
            if (tab.View is null)
            {
                await EnsureViewAsync(tab);
                if (!string.IsNullOrEmpty(tab.Url) || tab.IsStartPage) Navigate(tab, tab.Url);
            }
        }
        // Waking a sleeping page and showing it are calls the engine is waited on: they wait (without holding the window) until
        // it answers. Almost always at once (MainWindow.EngineCalls.cs).
        make = parts.ElapsedMilliseconds;
        if (tab.View is { } waking && !await EngineAnswersAsync(waking)) return;
        engine = parts.ElapsedMilliseconds - make;
        if (run != _activateRun || !await ShowPageAsync(tab, run, wasSuspended)) return; // a newer switch took over
        LastSwitchParts = (make, engine, parts.ElapsedMilliseconds - make - engine);
        // Shown, and the engine agrees: a page put to sleep as it was opened is woken, and a "shown" the engine missed is said again.
        if (tab == Active && tab.View is { } onScreen)
        {
            try { if (onScreen.CoreWebView2 is { IsSuspended: true } sleeping) sleeping.Resume(); } catch { /* it resumes as it shows */ }
            onScreen.Reassert();
        }
        ApplySiteZoom(tab); // its site's (or app's) zoom, also when it was changed in another tab meanwhile
        if ((tab.IsStartPage || string.IsNullOrEmpty(tab.Url)) && !tab.OpenedByPage) FocusAddressBar();
        else if (tab.View is { } shown && shown.IsVisible) FocusPage(shown);
    }

    /// <summary>
    /// The active tab's page takes the screen from the one on it: it draws unseen over it first (so it never comes up
    /// empty), then glides in (Zen Glide), or shows at once (reduced motion, or it was slow to draw). False: a newer switch
    /// took over meanwhile.
    /// </summary>
    private async Task<bool> ShowPageAsync(BrowserTab tab, int run, bool wasSuspended)
    {
        var leaving = _onScreen;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (leaving?.View is { } stillGliding) SettleGlide(stillGliding); // a glide still running ends where it is
        var drawn = await PrepareAsync(tab);
        var tIn = clock.ElapsedMilliseconds;
        if (run != _activateRun)
        {
            if (Active != tab) PutAway(tab);
            return false;
        }
        var glide = drawn && !Motion.Reduced && !OverviewShowing && leaving is not null && leaving != tab && leaving.View is { IsVisible: true };
        LastSwitch = $"new page {(drawn ? "drawn" : "not drawn")} at {tIn} ms, {(glide ? "glide" : "at once")} from {clock.ElapsedMilliseconds} ms";

        if (CoreOf(tab) is { } core)
        {
            if (wasSuspended && !drawn)
            {
                if (tab.View is { } waking) waking.IsVisible = true;
                try { core.Resume(); } catch { /* resumes as it shows */ }
            }
            TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Normal);
        }
        _onScreen = tab;
        // The page left goes out of sight once the new one covers it (at once, or when the glide is over).
        void HideLeaving()
        {
            if (leaving is null || leaving == _onScreen || leaving.View is not { } pv) return;
            SettleGlide(pv);
            pv.IsVisible = false;
            if (pv.CoreWebView2 is { } pc) TrySetMemory(pc, CoreWebView2MemoryUsageTargetLevel.Low);
        }
        if (tab.View is { } view)
        {
            view.IsVisible = true;
            _frame.BringToFront(view);
            if (glide)
            {
                var vertical = _settings.TabSide is TabSide.Left or TabSide.Right;
                var from = leaving is not null && _tabs.Contains(leaving) ? _tabs.IndexOf(leaving) : _closedAt;
                Glide(view, _tabs.IndexOf(tab) >= from ? 1 : -1, vertical, HideLeaving);
            }
            else
            {
                view.Visual.Opacity = 1;
                HideLeaving();
            }
        }
        else HideLeaving();
        if (OverviewShowing && !_overviewLeaving && tab.View is { } under) under.IsVisible = false; // the grid is still over it
        return true;
    }

    public async Task CloseTabAsync(BrowserTab tab, bool remember = true)
    {
        if (!_tabs.Contains(tab)) return;
        var index = _tabs.IndexOf(tab);
        if (_tabs.Count == 1)
        {
            // Closing the last tab ends the visit; the next start is a fresh one, as in other browsers (the window's place and
            // the recently closed tabs are still remembered).
            if (!tab.IsStartPage && !string.IsNullOrEmpty(tab.Url)) RememberClosed(tab);
            _visitEnded = true;
            SaveSession();
            _noSessionSave = true;
            Close();
            return;
        }
        if (remember && !tab.IsStartPage && !string.IsNullOrEmpty(tab.Url)) RememberClosed(tab);

        // Worked out while the tab is still in the row; tabs folded away in a group are passed over (they are not beside it).
        var next = NextAfterClose(_tabs, index, t => t.Group is { Folded: true } g && g != tab.Group);
        _tabs.Remove(tab);
        foreach (var t in _tabs) if (t.OpenedFrom == tab) t.OpenedFrom = null; // nothing holds on to a closed tab
        var wasShown = _onScreen == tab;
        if (tab.View is { } quiet) { try { if (quiet.CoreWebView2 is { } c) c.IsMuted = true; } catch { /* not started */ } }
        if (Active == tab)
        {
            // The closing page stays on screen until the next one glides in over it (see ShowPageAsync).
            Active = null;
            _closedAt = index;
            await ActivateAsync(_tabs[Math.Clamp(next, 0, _tabs.Count - 1)]);
        }

        // A page not on screen goes out of sight at once; the one that was on screen goes when the next one covers it (the
        // glide's end hides it: hiding it sooner would show the empty window through the page fading in). Its engine is
        // freed after that and after the header has shrunk away in the strip, so the freeing does not land mid-animation.
        if (tab.View is { } closing && !wasShown) closing.IsVisible = false;
        QueueTabs();
        var until = Environment.TickCount64 + (Motion.Reduced ? 0 : 600);
        await Task.Delay(Motion.Reduced ? 0 : 220);
        while (tab.View is { IsVisible: true } && Environment.TickCount64 < until) await Task.Delay(16);
        if (KeepAsSpare(tab)) return; // an unused start page is the next new tab's (no new page to make)
        DisposeView(tab);
    }

    /// <summary>
    /// The tab that takes over when the one at <paramref name="index"/> (the one on screen) closes: always one right beside
    /// it, never one elsewhere in the row. The one to its right (it moves into the closed tab's place); the one to its left
    /// when it was the last. A tab a page opened, closed at the end of the tabs that page opened, goes back to its left (towards
    /// the page it came from) rather than on to a tab that has nothing to do with it. The result is the place in the row as it
    /// is once the tab is out of it (-1: no other tab).
    /// </summary>
    internal static int NextAfterClose(IReadOnlyList<BrowserTab> tabs, int index, Func<BrowserTab, bool>? hidden = null)
    {
        if (tabs.Count <= 1 || index < 0 || index >= tabs.Count) return -1;
        // The nearest tab to be seen on each side (with every other tab hidden, the plain neighbours).
        int right = -1, left = -1;
        for (var i = index + 1; i < tabs.Count && right < 0; i++) if (hidden?.Invoke(tabs[i]) != true) right = i;
        for (var i = index - 1; i >= 0 && left < 0; i--) if (hidden?.Invoke(tabs[i]) != true) left = i;
        if (right < 0 && left < 0) { right = index + 1 < tabs.Count ? index + 1 : -1; left = index - 1; }
        if (right < 0) return left; // the last: the one to its left
        var closing = tabs[index];
        var r = tabs[right];
        if (left >= 0 && closing.OpenedFrom is { } from && from != r && tabs.Contains(from) && r.OpenedFrom != from)
            return left;
        return right - 1; // the one to its right (one place nearer once the closed tab is out of the row)
    }

    private async Task ReopenClosedAsync()
    {
        if (_recentlyClosed.Count > 0) await ReopenAsync(_recentlyClosed[0]);
    }

    private void DisposeView(BrowserTab tab)
    {
        if (tab.View is not { } view) return;
        tab.Trail.Detach(); // its Back and Forward stay for when it wakes
        tab.View = null;
        tab.YouTubeAdsText = null; // a new engine for this tab starts without the script
        tab.YouTubeAdsScript = null;
        (tab.Owner ?? this)._frame.Detach(view);
        _frame.Detach(view);
        Controls.PagePipWindow.CloseFor(view); // the page's own picture in picture goes with it
        view.Dispose();
    }

    // ---- Pages ----

    private async Task EnsureViewAsync(BrowserTab tab, bool quiet = false)
    {
        // A window that closed meanwhile gets no page: one made now would run on, unseen, until Vireo quits (an app window
        // closed the moment it opened; its opening went on and made the page again).
        if (tab.View is not null || _env is null || IsClosed) return;
        CoreWebView2ControllerOptions? controllerOptions = null;
        if (_private)
        {
            controllerOptions = _env.CreateCoreWebView2ControllerOptions();
            controllerOptions.IsInPrivateModeEnabled = true;
        }
        // Right after the engine of an earlier run was killed (a crash, the task manager) it can still be letting go of the profile:
        // "the resource is in use". That passes in a second or two, so the view is made again a few times before giving up.
        Host.PageView view;
        for (var attempt = 1; ; attempt++)
        {
            view = new Host.PageView(this) { DefaultBackgroundColor = BackgroundFor(tab.Url) }; // right from the start: no change once it has loaded
            _frame.Attach(view);
            tab.View = view;
            try { await view.EnsureCoreWebView2Async(_env, controllerOptions); break; }
            catch (System.Runtime.InteropServices.COMException e) when (attempt < 8 && (e.HResult == unchecked((int)0x800700AA) || e.HResult == unchecked((int)0x8007139F)))
            {
                _frame.Detach(view);
                tab.View = null;
                try { view.Dispose(); } catch { /* never started */ }
                await Task.Delay(600 * attempt);
            }
            catch
            {
                if (!quiet) ShowToast("Browser engine", "Could not start. Close other Vireo windows and try again.", null, isError: true);
                throw;
            }
        }
        // The window (or the tab) was closed while its page was being made: the view is gone, and there is nothing to set up.
        if (view.CoreWebView2 is not { } core || tab.View != view || IsClosed)
        {
            _frame.Detach(view);
            if (tab.View == view) tab.View = null;
            try { view.Dispose(); } catch { /* already gone */ }
            return;
        }
        tab.MadeWith = SpareKey(); // what it was made with (a start page closed unused can be the next new tab's)
        FollowPageBackground(tab, view, core);
        WireKeys(view); // Vireo's shortcuts while the page has the keyboard
        NoteEngineProcess(Profile, core);
        // The start page's files are for the start page: other sites may not load or frame them.
        core.SetVirtualHostNameToFolderMapping(StartHost, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
        if (!_private && WindowsAccentScript is { } accentScript) _ = core.AddScriptToExecuteOnDocumentCreatedAsync(accentScript);
        if (ScrollbarsHidden) HideScrollbarsIn(core); // no scrollbars to be seen (Settings: Show scrollbars)
        // Microsoft Defender SmartScreen: known phishing and malware sites and downloads are stopped with a warning.
        try { core.Settings.IsReputationCheckingRequired = true; } catch { /* an older engine has it on by default */ }

        // Every event of the page goes to the window the tab is in *now*: a tab can be dragged to another window.
        MainWindow O() => tab.Owner ?? this;
        AttachBlocking(tab, core);
        // Page scripts: added without waiting for each in turn (every wait is a round trip to the engine, and a new tab waits
        // on them). They are in place before the first page loads all the same: see the last line.
        _ = UpdateYouTubeAdsAsync(tab, core); // YouTube's first page is covered too
        AttachMedia(tab, core);
        AttachMemory(tab, core);
        AttachSmoothScroll(core);
        AttachFeatures(core);
        AttachSound(tab, core);
        core.NavigationStarting += (_, e) => { GuardOwnPages(tab, core, e); NoteHow(tab, e); };
        core.NavigationStarting += (_, e) => O().OnPrivacyNavigation(tab, core, e);
        core.NavigationCompleted += (_, e) => O().OnPrivacyNavigated(tab, core, e);
        // Certificate problems get Vireo's own page (MainWindow.ErrorPages.cs), not the engine's.
        try { core.ServerCertificateErrorDetected += (_, e) => O().OnCertificateError(tab, core, e); } catch (NotImplementedException) { /* older runtime: the engine's page */ }
        core.NavigationStarting += (_, _) => { if (tab.Installable) { tab.Installable = false; if (tab == O().Active) O().UpdateInstallOffer(); } };
        core.NavigationCompleted += (_, e) => { if (e.IsSuccess) _ = O().CheckInstallableAsync(tab, core); };
        ApplyEngineSettings();
        core.ContextMenuRequested += (_, e) => O().OnContextMenuRequested(tab, core, e);
        core.ProcessFailed += (_, e) => O().OnProcessFailed(tab, core, e);
        core.NavigationCompleted += (_, _) => O().ApplySiteZoom(tab);
        core.ContentLoading += (_, _) => O().ApplySiteZoom(tab); // before the page shows, not after it has loaded
        O().ApplySiteZoom(tab); // an app window's zoom, from its very first page
        view.ZoomFactorChanged += (_, _) => O().OnZoomChanged(tab);
        // A click into the page (or the page given the keyboard): the address box no longer has it, whatever the interface said.
        view.GotFocus += (_, _) => { O().CloseExtensionPopup(); O().Address.KeyboardWentToPage(); };
        core.DownloadStarting += (_, e) => O().OnDownloadStarting(tab, core, e);
        core.NewWindowRequested += (_, e) => O().OnNewWindowRequested(tab, core, e);
        core.WindowCloseRequested += (_, _) => Dispatcher.InvokeAsync(() => O().CloseTabAsync(tab));
        // A page closing itself (window.close(): a sign-in pop-up when it is done, a call's own window when you stop
        // presenting) closes its tab, above, and only its tab.
        core.DocumentTitleChanged += (_, _) => { tab.Title = core.DocumentTitle; tab.Trail.Titled(core.Source, core.DocumentTitle); if (tab == Active) UpdateAppChrome(); if (!_private && !tab.IsStartPage) _library.UpdateTitle(core.Source, core.DocumentTitle); };
        core.SourceChanged += (_, _) => { tab.SoundKind = null; O().OnSource(tab, core.Source); };
        core.NavigationStarting += (_, _) => { tab.IsLoading = true; tab.InCall = false; if (tab == O().Active) O().RefreshToolbar(); };
        core.NavigationCompleted += (_, e) => { tab.IsLoading = false; UpdateHistory(tab, core); if (e.IsSuccess) { O().RecordVisit(tab, core); O().MaybeShowPaletteHint(); } if (tab == O().Active) O().RefreshToolbar(); };
        core.HistoryChanged += (_, _) => { UpdateHistory(tab, core); if (tab == O().Active) O().RefreshToolbar(); _ = O().ReadTrailAsync(tab, core); };
        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
        core.FaviconChanged += async (_, _) =>
        {
            // Vireo's own Settings page wears Vireo's mark.
            if (IsSettingsUrl(core.Source) || tab.IsStartPage) { tab.Favicon = (ImageSource)Look("AppMark"); return; }
            tab.Favicon = await LoadFaviconAsync(core) ?? SiteIcons.For(core.Source);
            if (!_private) SiteIcons.Remember(core.Source, tab.Favicon);
        };
        core.ContainsFullScreenElementChanged += (_, _) => O().SetFullscreen(core.ContainsFullScreenElement, fromPage: true);

        // The page scripts above are added without waiting. A page loaded at once (an app window loads its site straight
        // away) could start before they are in place, and a site that never reloads (a call, a mail app) would go on without
        // them all along: no picture-in-picture window, no microphone and camera indicator. The engine takes them in order,
        // so once this last one is in, all are.
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync("void 0"); } catch { /* the view went away */ }
    }

    /// <summary>The tab's engine, or null when it has none yet, or its engine has gone (the control throws then).</summary>
    private static CoreWebView2? CoreOf(BrowserTab tab)
    {
        try { return tab.View?.CoreWebView2; }
        catch (InvalidOperationException) { return null; } // the engine went: its crash handler brings the tab back
    }

    internal void Navigate(BrowserTab tab, string? url)
    {
        if (CoreOf(tab) is not { } core)
        {
            // Its page is still being made (a new tab, typed into at once): it opens this when it is made (ActivateAsync).
            if (!string.IsNullOrEmpty(url) && url != StartPageUrl) { tab.Url = url; tab.IsStartPage = false; }
            return;
        }
        var target = string.IsNullOrEmpty(url) ? StartPageUrl : url;
        tab.OwnNavigationAt = Environment.TickCount64;
        tab.OwnPageTarget = target;
        try { core.Navigate(target); }
        catch (ArgumentException)
        {
            // The engine refuses an address it cannot read (a broken link, an odd saved session): say so, never fail.
            ShowToast("That address could not be opened", target.Length > 80 ? target[..80] + "…" : target, null, isError: true);
            if (tab.Url.Length == 0 && !tab.IsStartPage) core.Navigate(StartPageUrl);
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The engine went in between (it is restarting): the address is kept, and the tab opens it when it comes back,
            // as a tab still being made does. Never an error for typing an address.
            if (!string.IsNullOrEmpty(url) && url != StartPageUrl) { tab.Url = url; tab.IsStartPage = false; }
        }
    }

    private void OnSource(BrowserTab tab, string source)
    {
        using var _crumb = Breadcrumbs.Scope("address changed");
        if (_asking?.Tab == tab && (!Uri.TryCreate(source, UriKind.Absolute, out var now) || !_asking.Host.StartsWith(now.Host, StringComparison.OrdinalIgnoreCase)))
            DropPermissionAsk(null); // the site that asked has gone
        var onStart = Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Host == StartHost && !IsSettingsUrl(source) && !IsReaderUrl(source);
        // A page Vireo drew in place of a site keeps the site's address in the box; anything else ends that.
        if (tab.StandsInFor is { } standIn && (source == "about:blank" || source.StartsWith("data:", StringComparison.Ordinal))) source = standIn;
        else tab.StandsInFor = null;
        tab.IsStartPage = onStart;
        tab.Url = onStart ? "" : source;
        if (onStart) tab.Title = "";
        var mark = (ImageSource)Look("AppMark");
        if (onStart || IsSettingsUrl(source)) tab.Favicon = mark;
        else if (tab.Favicon == mark || tab.Favicon is null) tab.Favicon = SiteIcons.For(source); // from the start page to a site
        if (tab == Active) { RefreshToolbar(); UpdateBookmarksBar(); }
    }

    /// <summary>A short name for a site while its page has no title yet: "youtube.com" for www.youtube.com.</summary>
    internal static string SiteName(Uri u) => u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;

    /// <summary>
    /// Vireo's own pages (the start page, Settings, the reader) open only when Vireo opens them: a website cannot send a tab
    /// to them (a link, a script, a redirect), so none of them ever shows its contents to a page that asked for it. Going
    /// back to the start page a tab began on is still fine.
    /// </summary>
    private static void GuardOwnPages(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        // Vireo's mark is for the next navigation only (the one it started): used up here, whatever it is.
        var own = e.IsRedirected ? null : tab.OwnPageTarget;
        if (!e.IsRedirected) tab.OwnPageTarget = null;
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var to) || !to.Host.Equals(StartHost, StringComparison.OrdinalIgnoreCase)) return;
        // Vireo never reaches its own pages through a redirect: a server sending a tab there is refused, wherever it began.
        if (e.IsRedirected) { e.Cancel = true; return; }
        string here;
        try { here = core.Source; } catch { return; }
        var fromWeb = Uri.TryCreate(here, UriKind.Absolute, out var from) && from.Scheme is "http" or "https" or "file"
            && !from.Host.Equals(StartHost, StringComparison.OrdinalIgnoreCase);
        if (!fromWeb) return;
        // Vireo sent it to exactly this address (the address bar, the reader): allowed, once. Any other address of
        // Vireo's pages, or the same one asked for again by the page, is the page's own doing.
        if (own is not null && string.Equals(StripHash(own), StripHash(e.Uri), StringComparison.Ordinal)) return;
        try { if (e.NavigationKind == CoreWebView2NavigationKind.BackOrForward) return; } catch { /* an older engine: refused */ }
        e.Cancel = true;

        static string StripHash(string u) { var i = u.IndexOf('#'); return i < 0 ? u : u[..i]; }
    }

    /// <summary>How a page was reached (for the history's timeline). Redirects keep what started them.</summary>
    private static void NoteHow(BrowserTab tab, CoreWebView2NavigationStartingEventArgs e)
    {
        if (e.IsRedirected) return;
        CoreWebView2NavigationKind kind;
        try { kind = e.NavigationKind; } catch { kind = CoreWebView2NavigationKind.NewDocument; }
        tab.How = kind switch
        {
            CoreWebView2NavigationKind.BackOrForward => "back",
            CoreWebView2NavigationKind.Reload => "reload",
            _ => Environment.TickCount64 - tab.OwnNavigationAt < 3000 ? "you" : "link",
        };
    }

    private static void UpdateHistory(BrowserTab tab, CoreWebView2 core)
    {
        // The engine's own history, and beyond it the pages Vireo kept (from before a restart or the tab's sleep).
        tab.CanGoBack = core.CanGoBack || tab.Trail.CanBackBeyond;
        tab.CanGoForward = core.CanGoForward || tab.Trail.CanForwardBeyond;
    }

    /// <summary>The engine's history changed: Vireo's copy of it is brought up to date (it is what a restart brings back).</summary>
    internal async Task ReadTrailAsync(BrowserTab tab, CoreWebView2 core)
    {
        try
        {
            var json = await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            if (tab.View?.CoreWebView2 != core) return; // the tab went to sleep or closed meanwhile
            tab.Trail.FromEngineJson(json);
            UpdateHistory(tab, core);
            if (tab == Active) RefreshToolbar();
        }
        catch { /* the page is going away */ }
    }

    /// <summary>
    /// Back or Forward past what the engine knows (pages from before a restart or the tab's sleep). Back moves the page in
    /// place (the engine's list gains no step that would make its own Back go the wrong way); Forward opens the next page.
    /// </summary>
    private void StepBeyond(BrowserTab tab, bool back)
    {
        if (tab.View?.CoreWebView2 is not { } core) return;
        var step = back ? tab.Trail.StepBack() : tab.Trail.StepForward();
        if (step is null) return;
        if (!back) { Navigate(tab, step.Url); return; }
        var from = core.Source;
        _ = Replace();
        async Task Replace()
        {
            try { await core.ExecuteScriptAsync($"location.replace({System.Text.Json.JsonSerializer.Serialize(step.Url)})"); }
            catch { /* no script here (a built-in page): the plain way below */ }
            // A page where no script runs (a PDF, an error page) did not move: it goes the plain way.
            await Task.Delay(700);
            try { if (tab.View?.CoreWebView2 == core && core.Source == from && !tab.IsLoading) Navigate(tab, step.Url); } catch { /* gone */ }
        }
    }

    private static void TrySetMemory(CoreWebView2 core, CoreWebView2MemoryUsageTargetLevel level)
    {
        try { core.MemoryUsageTargetLevel = level; } catch { /* older runtime: no memory hint */ }
    }

    private static async Task<ImageSource?> LoadFaviconAsync(CoreWebView2 core)
    {
        try
        {
            using var source = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (source is null) return null;
            // The engine's stream cannot seek, and a picture read from such a stream cannot be frozen (it decoded later, on
            // its own): copied first, so every tab, the start page and the saved icons get their site's icon.
            using var stream = new System.IO.MemoryStream();
            await source.CopyToAsync(stream);
            if (stream.Length == 0) return null;
            stream.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception e) { App.Log("reading a site's icon", e); return null; }
    }

    // ---- Freezing and freeing hidden tabs ----

    public async Task SweepNowAsync()
    {
        using var _crumb = Breadcrumbs.Scope("putting tabs to sleep");
        // Settings, Tab sleeping (MainWindow.Sleep.cs); a test that set fixed times uses those instead.
        if (_suspensionOverride is null) { await SweepSmartAsync(); return; }
        foreach (var tab in _tabs.ToList())
        {
            if (tab == Active || tab.HiddenSince is not { } since) continue;
            var action = SuspensionPolicy.Decide(tab.Life, DateTime.UtcNow - since, tab.Facts, _suspensionOverride);
            if (action == TabAction.Suspend) await SuspendAsync(tab);
            else if (action == TabAction.Discard) Discard(tab);
            else continue;
            // One tab at a time, with a breath in between: closing a page's engine takes the window a moment,
            // and clicks and keys must get in between, not wait for the whole sweep.
            await Task.Delay(30);
        }
    }

    public async Task SuspendAsync(BrowserTab tab)
    {
        if (tab.Life != TabLife.Background || tab.View is null) return;
        try
        {
            // A view whose engine has just crashed throws here; its crash handler brings the tab back.
            if (tab.View.CoreWebView2 is not { } core) return;
            if (tab.View is { } asleep) asleep.IsVisible = false;
            TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
            var paused = await core.TrySuspendAsync();
            // Opened (or woken) while it was being put to sleep: it must not stay asleep on screen. It wakes at once.
            if (paused && (tab == Active || tab.Life != TabLife.Background || !_tabs.Contains(tab)))
            {
                try { core.Resume(); } catch { /* it resumes as it shows */ }
                if (tab == Active && tab.View is { } shown) { shown.IsVisible = true; shown.Reassert(); }
                return;
            }
            if (paused) { tab.Life = TabLife.Suspended; QueueTabs(); } // its moon in the strip
        }
        catch { /* stays awake */ }
    }

    public void Discard(BrowserTab tab)
    {
        if (tab == Active || tab.Life == TabLife.Discarded) return;
        // Freed to save memory: when it wakes, the page goes back to where you were in it.
        if (tab.ScrollY > 0 || tab.VideoTime > 0) tab.RestorePending = SameAddress(tab.MemUrl, tab.Url);
        DisposeView(tab);
        tab.IsLoading = false;
        tab.IsPlayingAudio = false;
        tab.Life = TabLife.Discarded;
        QueueTabs(); // its moon in the strip
        // (Vireo's own memory is not squeezed here: the pages live in the engine's processes, and forcing the window's memory
        // out only makes the next click slower.)
    }

    /// <summary>Puts every hidden tab to sleep now, except music, loading and pinned tabs.</summary>
    public async Task FreeNowAsync()
    {
        DropSpare(); // made again when it is next needed
        foreach (var tab in _tabs.ToList())
        {
            if (tab == Active) continue;
            var f = tab.Facts;
            if (f.IsPlayingAudio || f.IsLoading || f.IsPinned) continue;
            if (f.HasAddress) Discard(tab);
            else await SuspendAsync(tab);
        }
    }

    /// <summary>Total memory used by the pages (all WebView2 processes of this browser), in bytes.</summary>
    public (long Bytes, int Processes) MeasureMemory()
    {
        long bytes = 0;
        var count = 0;
        if (_env is null) return (0, 0);
        foreach (var info in _env.GetProcessInfos())
        {
            if (Native.WorkingSetOf(info.ProcessId) is not { } used) continue; // the process ended
            bytes += used;
            count++;
        }
        return (bytes, count);
    }

    // ---- Toolbar and address bar ----

    private void RefreshToolbar()
    {
        using var _crumb = Breadcrumbs.Scope("toolbar");
        var tab = Active;
        if (tab is null) return;
        var b = _bar;
        b.CanBack = tab.CanGoBack;
        b.CanForward = tab.CanGoForward;
        b.Loading = tab.IsLoading;
        b.ReloadTip = tab.IsLoading ? "Stop (Esc)" : Shortcuts.Tip("Reload", "reload");
        if (!Address.IsKeyboardFocused) Address.Text = UrlInput.Display(tab.Url);
        UpdateBookmarkButton();
        var web = (tab.Url.StartsWith("http://", StringComparison.Ordinal) || tab.Url.StartsWith("https://", StringComparison.Ordinal)) && !IsSettingsUrl(tab.Url) && !IsReaderUrl(tab.Url);
        b.Icon = IsSettingsUrl(tab.Url) ? "" : IsReaderUrl(tab.Url) ? "\uF001" : IconFor(tab.Url);
        UpdateReaderButton();
        UpdateInstallOffer();
        b.Web = web && !tab.IsStartPage;
        UpdateAddressView();
        UpdateAppChrome();
        UpdateSoundChrome();
        NoteLoadingForBar();
        QueueToolbar();
    }

    /// <summary>Lock for secure pages, a warning for plain http on the open internet, a globe for the rest.</summary>
    private static string IconFor(string url)
    {
        if (string.IsNullOrEmpty(url)) return Glyph.Search;
        if (url.StartsWith("https://")) return Glyph.Lock;
        if (!url.StartsWith("http://")) return Glyph.Globe;
        var local = Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.EndsWith(".local"));
        return local ? Glyph.Globe : Glyph.Warning;
    }

    /// <summary>The address as other browsers show it at rest: "youtube.com" bright, "/watch?v=…" quieter; "http://" in amber.</summary>
    private void UpdateAddressView()
    {
        var parts = new List<object>();
        void Part(string text, string tone, string? tip = null) => parts.Add(new { t = text, k = tone, tip });
        var text = Address.Text;
        // Vireo's own pages read "Vireo / Settings" and "Reader / the article's site".
        if (!Address.IsKeyboardFocused && Active is { } own && (IsSettingsUrl(own.Url) || IsReaderUrl(own.Url)))
        {
            var reader = IsReaderUrl(own.Url);
            var site = reader && own.ReaderArticle is { } art && System.Text.Json.JsonDocument.Parse(art).RootElement.TryGetProperty("site", out var sp) ? sp.GetString() ?? "" : "";
            Part(reader ? "Reader" : "Vireo", "site");
            Part(reader ? (site.Length > 0 ? " / " + site : "") : " / Settings", "dim");
        }
        else if (!Address.IsKeyboardFocused && text.Length > 0 && Active is { } tab && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            var host = u.Host + (u.IsDefaultPort ? "" : ":" + u.Port);
            var at = text.IndexOf(host, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                // No "https://" at rest (the site is what matters); a plain connection on the open internet says so with a warning.
                if (IconFor(tab.Url) == Glyph.Warning) Part(Glyph.Warning + " ", "warn", "Not secure: what you send here can be read on the way");
                if (at > 0 && !text[..at].Contains("://")) Part(text[..at], "dim");
                Part(host, "site");
                if (at + host.Length < text.Length) Part(text[(at + host.Length)..], "dim");
            }
        }
        _bar.AddressParts = [.. parts];
        QueueToolbar();
    }

    private void OnAddressFocus()
    {
        if (Active is { } tab) Address.Text = tab.Url;
        Address.SelectAll();
        UpdateAddressView();
        RevealBar();
    }

    private void OnAddressBlur()
    {
        _typed = false;
        Dispatcher.BeginInvoke(CloseSuggestions, System.Windows.Threading.DispatcherPriority.Background);
        if (Active is { } tab) Address.Text = UrlInput.Display(tab.Url);
        UpdateAddressView();
    }

    private bool _typed;

    /// <summary>The address box's own menu: cut, copy, paste, paste and go, select all.</summary>
    private void ShowAddressMenu(double x, double y)
    {
        var selected = Address.SelectionLength > 0;
        var canPaste = Clipboard.ContainsText();
        ShowShellMenu("address", x, y,
        [
            new MenuEntry("cut", "Cut", Key: "Ctrl+X", Disabled: !selected),
            new MenuEntry("copy", "Copy", Key: "Ctrl+C", Disabled: !selected),
            new MenuEntry("paste", "Paste", Key: "Ctrl+V", Disabled: !canPaste),
            new MenuEntry("paste-go", "Paste and go", Disabled: !canPaste),
            MenuEntry.Line,
            new MenuEntry("select-all", "Select all", Key: "Ctrl+A"),
        ], item =>
        {
            switch (item)
            {
                case "cut":
                    if (Address.SelectedText is { Length: > 0 } cut) { Clipboard.SetText(cut); Address.ReplaceSelection(""); }
                    Address.Focus();
                    break;
                case "copy":
                    if (Address.SelectedText is { Length: > 0 } copy) Clipboard.SetText(copy);
                    break;
                case "paste":
                    Address.Focus();
                    Address.ReplaceSelection(Clipboard.GetText());
                    break;
                case "paste-go":
                    var text = Clipboard.GetText().Trim();
                    if (text.Length == 0 || Active is not { } tab) return;
                    if (TypedTarget(text) is { } target) { Navigate(tab, target); FocusPage(tab.View); }
                    break;
                case "select-all":
                    Address.Focus();
                    Address.SelectAll();
                    break;
            }
        });
    }

    /// <summary>A key the address box gave the window: true when it was used.</summary>
    private bool OnAddressKey(Key key, ModifierKeys mods)
    {
        if (key is Key.Back or Key.Delete) { _typed = true; _inlineArmed = false; } // deleting never brings the finished name back
        if (SuggestionKey(key)) return true;
        if (key == Key.Enter)
        {
            var typed = Address.Text.Trim();
            // Ctrl+Enter: "example" becomes www.example.com, as in other browsers.
            if (mods.HasFlag(ModifierKeys.Control) && typed.Length > 0 && !typed.Contains('.') && !typed.Contains(' ') && !typed.Contains('/'))
                typed = $"https://www.{typed}.com/";
            var target = TypedTarget(typed);
            if (target is not null && Active is { } tab)
            {
                // Alt+Enter: in a new tab, leaving this one as it is.
                if (mods.HasFlag(ModifierKeys.Alt))
                {
                    Address.Text = UrlInput.Display(tab.Url);
                    _ = OpenTabAsync(target);
                }
                else
                {
                    Navigate(tab, target);
                    FocusPage(tab.View);
                }
            }
            CloseSuggestions();
            return true;
        }
        if (key == Key.Escape)
        {
            if (Active is { } tab) Address.Text = tab.Url;
            FocusPage(Active?.View);
            return true;
        }
        return false;
    }

    /// <summary>Where typed text goes: an address as it is, anything else to the search engine chosen in Settings.</summary>
    internal string? TypedTarget(string? typed) => SearchEngines.Resolve(typed, _settings);

    public void NavigateActive(string typed)
    {
        var target = TypedTarget(typed);
        if (target is not null && Active is { } tab) Navigate(tab, target);
    }

    // A tab whose page engine has just gone (freed, or the engine restarting) has nothing to go back or reload: no error.
    private void OnBack(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Active?.View?.CoreWebView2 is { CanGoBack: true } c) c.GoBack();
            else if (Active is { } tab) StepBeyond(tab, back: true);
        }
        catch (InvalidOperationException) { }
    }

    private void OnForward(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Active?.View?.CoreWebView2 is { CanGoForward: true } c) c.GoForward();
            else if (Active is { } tab) StepBeyond(tab, back: false);
        }
        catch (InvalidOperationException) { }
    }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Active?.View?.CoreWebView2 is not { } c) return;
            if (Active.IsLoading) c.Stop();
            else if (!TryAgain(Active, c)) c.Reload();
        }
        catch (InvalidOperationException) { }
    }

    // ---- Keyboard ----

    /// <summary>
    /// Menus and tips show the keys in effect. Run at start and whenever the keys change in Settings.
    /// </summary>
    private void ApplyShortcutLabels()
    {
        PushTips();
        if (!CapturingKeys) RedrawSettings("shortcuts");
        if (Active is not null) { RefreshToolbar(); UpdateBookmarkButton(); }
    }

    /// <summary>
    /// Browser shortcuts: the keys are looked up in the list of commands (Settings, Shortcuts: each can be changed), then
    /// the few that always do the same (Esc). Returns true when the key was used.
    /// </summary>
    public bool HandleShortcut(Key key, ModifierKeys mods)
    {
        if (CapturingKeys) return false; // Settings, Shortcuts is waiting for keys: they go there
        if (key is Key.LeftAlt or Key.RightAlt) HoldBar(2500); // Alt brings the folded top bar back
        if (Shortcuts.CommandFor(key, mods) is { } id && RunCommand(id)) return true;
        switch (key)
        {
            // A page's own full screen (a video) ends with Esc wherever the keyboard is, as in other browsers.
            case Key.Escape when mods == ModifierKeys.None && _fullscreenFromPage: SetFullscreen(false); return true;
            case Key.Escape when mods == ModifierKeys.None && OverviewShowing && !_shredding: _ = ToggleOverviewAsync(); return true;
            case Key.Escape when mods == ModifierKeys.None && _extensionPopup is not null: CloseExtensionPopup(); return true;
            case Key.Escape when mods == ModifierKeys.None && _paletteOpen: ClosePalette(); return true;
            case Key.Escape when mods == ModifierKeys.None && _pageInfoOpen: ClosePageInfo(); return true;
            case Key.Escape when mods == ModifierKeys.None && _findOpen: CloseFind(); return true;
            case Key.Escape when mods == ModifierKeys.None && Active?.IsLoading == true: Active.View?.CoreWebView2?.Stop(); return true;
        }
        return false;
    }

    /// <summary>Does what a shortcut's command does (see <see cref="Shortcuts.All"/>). False: nothing to do here.</summary>
    internal bool RunCommand(string id)
    {
        switch (id)
        {
            case "newtab": _ = OpenTabAsync(null); return true;
            case "closetab": if (Active is { } w) _ = CloseTabAsync(w); return true;
            case "reopen": _ = ReopenClosedAsync(); return true;
            case "nexttab": _ = StepTabAsync(1); return true;
            case "prevtab": _ = StepTabAsync(-1); return true;
            case "tab1" or "tab2" or "tab3" or "tab4" or "tab5" or "tab6" or "tab7" or "tab8":
                var n = id[3] - '1';
                if (n < _tabs.Count) _ = ActivateAsync(_tabs[n]);
                return true;
            case "lasttab": if (_tabs.Count > 0) _ = ActivateAsync(_tabs[^1]); return true;
            case "alltabs": ShowAllTabs(); return true;
            case "back": OnBack(this, new RoutedEventArgs()); return true;
            case "forward": OnForward(this, new RoutedEventArgs()); return true;
            case "home": GoHome(); return true;
            case "reload": OnReload(this, new RoutedEventArgs()); return true;
            case "hardreload": HardReload(); return true;
            // In Settings, Ctrl+F goes to its own search box (as it did in the old page).
            case "find" when Active is { } shown && IsSettingsUrl(shown.Url) && _settingsCore is not null: PostToSettings("settings-find", new { }); return true;
            case "find": ShowFind(); return true;
            case "findnext" or "findprev":
                if (_findOpen)
                {
                    if (id == "findprev") Active?.View?.CoreWebView2?.Find.FindPrevious();
                    else Active?.View?.CoreWebView2?.Find.FindNext();
                }
                else ShowFind();
                return true;
            case "zoomin": ZoomActive(1.15); return true;
            case "zoomout": ZoomActive(1.0 / 1.15); return true;
            case "zoomreset": ResetZoomActive(); return true;
            case "bookmark": BookmarkActive(); return true;
            case "reader": _ = ToggleReaderAsync(); return true;
            case "print": PrintActive(); return true;
            case "save": _ = SavePageAsync(); return true;
            case "screenshot": _ = ScreenshotAsync(); return true;
            case "source": ViewSource(); return true;
            case "devtools": OpenDevTools(); return true;
            case "address": Address.Focus(); return true;
            case "palette": TogglePalette(); return true;
            case "downloads": ToggleDrawer("Downloads", ShowDownloads); return true;
            case "downloadswindow": ShowStudio(); return true;
            case "history": ToggleDrawer("History", ShowHistory); return true;
            case "bookmarks": ToggleDrawer("Bookmarks", ShowBookmarks); return true;
            case "bookmarksbar": ToggleBookmarksBar(); return true;
            case "media": ToggleDrawer("Media", ShowMedia); return true;
            case "profiles": if (!IsApp) ShowProfileMenu(); return true;
            case "grabber": _ = ShowBatchGrabberAsync(); return true;
            case "extensions": ToggleDrawer("Extensions", ShowExtensions); return true;
            case "settings": ShowSettings(); return true;
            case "clear": _ = ShowClearDataAsync(); return true;
            case "openfile": OpenLocalFile(); return true;
            case "newwindow": OpenWindow(); return true;
            case "private": OpenPrivateWindow(); return true;
            case "closewindow": Close(); return true;
            case "fullscreen": SetFullscreen(!_fullscreen); return true;
            // Anywhere in Windows when that is on (Settings); inside Vireo's windows always.
            case "apps": Controls.PrismWidget.Toggle(); return true;
            case "mini": ToggleMini(); return true;
        }
        return false;
    }

    private async Task StepTabAsync(int step)
    {
        if (Active is null || _tabs.Count < 2) return;
        var i = (_tabs.IndexOf(Active) + step + _tabs.Count) % _tabs.Count;
        await ActivateAsync(_tabs[i]);
    }

    // ---- Window ----

    private void OnStateChanged()
    {
        OnStateChangedDuringTrayHide(); // restored from the taskbar while minimizing to the tray: it stays
        // Background play off: minimizing the window pauses what its tabs play (not on its way to the tray: there music goes on).
        if (WindowState == WindowState.Minimized && !_settings.BackgroundPlay && !_trayHidePending)
            foreach (var t in _tabs.Where(t => t.IsPlayingAudio)) PauseMedia(t);
        QueueWindow(); // the maximize button's glyph and name
    }

    /// <summary>
    /// Real full screen: the window covers its whole screen, taskbar included, with no frame. The bar comes down over the page
    /// from the top edge (the window's full screen: all of it, Close included; a page's own: only the way out, as in Chrome).
    /// Leaving puts the window back exactly as it was (its place and size, or maximized).
    /// </summary>
    internal bool FullscreenForTest => _fullscreen;
    internal bool PageFullscreenForTest => _fullscreenFromPage;
    internal void SetFullscreenForTest(bool on) => SetFullscreen(on);

    private void SetFullscreen(bool on, bool fromPage = false)
    {
        if (_fullscreen == on) { if (on && !fromPage && _fullscreenFromPage) { _fullscreenFromPage = false; QueueWindow(); UpdateBarWatch(); } return; }
        _fullscreen = on;
        _fullscreenFromPage = on && fromPage;
        if (on) _beforeFullscreen = WindowState;
        else if (Active?.View?.CoreWebView2 is { ContainsFullScreenElement: true } core)
        {
            // Leaving by F11, Esc or the bar's button while a page (a video) is full screen: the page leaves it too.
            RunQuietly(core, "document.fullscreenElement && document.exitFullscreen()");
        }
        Fullscreen = on;
        QueueWindow();
        UpdateBarWatch();
        UpdateBookmarksBar();
        OnStateChanged();
    }

    // ---- Menu ----

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        // A click on the menu's own button while it is open closes it (the menu closes on the press, before this click).
        if (MenuOpen) { HideMenu(); return; }
        if (Environment.TickCount64 - _menuClosedAt < 300) return;
        ShowMenu();
    }

    /// <summary>How many menu rows flowed in the last time the menu opened (0 with fewer animations; for the self-test).</summary>
    internal int MenuFlowed { get; private set; }

    internal string MemoryText => MemoryLine() is var (line, under) && under is not null ? $"{line} | {under}" : line;
    internal double TabStripWidth => Shell.Layout.Interactive.Length > 0 ? Shell.Layout.Interactive.Max(r => r.Right) / Scale : 0;

    private void OnMenuAllTabs(object sender, RoutedEventArgs e) { HideMenu(); ShowAllTabs(); }

    /// <summary>Puts every hidden tab to sleep (the menu's and the Tabs panel's "Free now").</summary>
    internal Task FreeMemoryNowAsync() => FreeNowAsync();

    private async void OnMenuNewTab(object sender, RoutedEventArgs e) { HideMenu(); await OpenTabAsync(null); }

    public void ZoomActive(double factor)
    {
        if (Active?.View is not { } view) return;
        SetZoom(view, Math.Clamp(Math.Round(ZoomOf(view) * factor, 2), 0.25, 5.0));
        RememberZoom(Active!);
    }

    public void ResetZoomActive()
    {
        if (Active?.View is not { } view) return;
        SetZoom(view, 1.0);
        RememberZoom(Active!);
    }

    private bool _applyingZoom;

    /// <summary>The zoom the page is shown at (the engine's own).</summary>
    private static double ZoomOf(Host.PageView view) => view.ZoomFactor;

    private void SetZoom(Host.PageView view, double zoom)
    {
        _applyingZoom = true;
        try { view.ZoomFactor = zoom; }
        finally { _applyingZoom = false; }
    }

    private static string? ZoomKey(string? source) =>
        Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : null;

    /// <summary>Where a tab's zoom is kept: an app window's by its app (whichever of the app's sites it is on), a tab's by site.</summary>
    private (Dictionary<string, double> Map, string Key, bool IsApp)? ZoomPlace(BrowserTab tab)
    {
        if (_app is { } app) return (_settings.AppZoom, app.Id, true);
        return ZoomKey(CoreOf(tab)?.Source) is { } host ? (_settings.SiteZoom, host, false) : null;
    }

    /// <summary>
    /// A page opens at the zoom the person last chose for its site (an app window: for the app). Put on as soon as the page
    /// view is made (an app), as each page starts showing, when it has loaded, and whenever the engine changes it by itself.
    /// </summary>
    private void ApplySiteZoom(BrowserTab tab)
    {
        if (tab.View is not { } view || CoreOf(tab) is null || ZoomPlace(tab) is not { } place) return;
        var wanted = place.Map.GetValueOrDefault(place.Key, 1.0);
        if (Math.Abs(ZoomOf(view) - wanted) < 0.001) return;
        SetZoom(view, wanted);
        if (tab == Active) UpdateMenuZoomText();
    }

    /// <summary>
    /// The zoom changed (the control's word or the engine's own). The person's doing (Ctrl + the wheel or keys over the page)
    /// is remembered. Anything else (the engine setting it back by itself: a reload, another site, a crash of the page) is
    /// not: the chosen zoom is put back.
    /// </summary>
    private void OnZoomChanged(BrowserTab tab)
    {
        if (_applyingZoom || tab.View is not { } view) return;
        if (Native.CtrlIsDown()) { RememberZoom(tab); return; }
        if (ZoomPlace(tab) is { } place && Math.Abs(ZoomOf(view) - place.Map.GetValueOrDefault(place.Key, 1.0)) > 0.001)
            Dispatcher.BeginInvoke(() => ApplySiteZoom(tab));
    }

    internal static double EngineZoomForTest(BrowserTab tab) => tab.View is { } v ? ZoomOf(v) : 0;

    /// <summary>Zoom changed (menu, keys or Ctrl + wheel): remember it for the site (an app window: for the app).</summary>
    private void RememberZoom(BrowserTab tab)
    {
        if (tab.View is not { } view || CoreOf(tab) is null) return;
        if (tab == Active) { UpdateMenuZoomText(); ShowZoomNote(); }
        if (ZoomPlace(tab) is not { } place) return;
        var zoom = Math.Round(ZoomOf(view), 2);
        if (Math.Abs(zoom - 1) < 0.005) place.Map.Remove(place.Key);
        else
        {
            // Sites' zooms are kept for the last few hundred sites; an app's always.
            if (!place.IsApp && !place.Map.ContainsKey(place.Key) && place.Map.Count >= Settings.MaxSiteZooms) place.Map.Remove(place.Map.Keys.First());
            place.Map[place.Key] = zoom;
        }
        _settings.Commit();
    }

    /// <summary>Pinning moves a tab to the front group; unpinning moves it just behind that group.</summary>
    internal async Task CloseOthersAsync(BrowserTab keep)
    {
        foreach (var other in _tabs.Where(x => x != keep && !x.IsPinned).ToList()) await CloseTabAsync(other);
    }

    internal async Task CloseRightAsync(BrowserTab of)
    {
        var index = _tabs.IndexOf(of);
        if (index < 0) return;
        foreach (var right in _tabs.Skip(index + 1).Where(x => !x.IsPinned).ToList()) await CloseTabAsync(right);
    }

    internal void TogglePin(BrowserTab tab)
    {
        tab.IsPinned = !tab.IsPinned;
        if (tab.IsPinned) tab.Group = null; // pinned tabs are in no group
        var pinnedBefore = _tabs.Count(t => t != tab && t.IsPinned);
        MoveTab(tab, pinnedBefore);
        KeepGroupsTogether(); // unpinned at the front, it does not split a group
        QueueTabs();
    }

    /// <summary>
    /// A tab a page opened goes right after that page's tab (not at the end of the row), as in other browsers; several opened
    /// from the same page line up after it in the order they were opened.
    /// </summary>
    private void PlaceBeside(BrowserTab tab, BrowserTab? from)
    {
        if (from is null || from == tab || !_tabs.Contains(from)) return;
        tab.OpenedFrom = from;
        if (from.Group is { } group && !tab.IsPinned) tab.Group = group; // a link from a grouped tab opens in its group
        var index = _tabs.IndexOf(from) + 1;
        while (index < _tabs.Count && _tabs[index] != tab && _tabs[index].OpenedFrom == from) index++;
        index = Math.Max(index, _tabs.Count(t => t.IsPinned)); // never among the pinned tabs
        if (index < _tabs.IndexOf(tab)) MoveTab(tab, index);
        if (tab.Group is not null) KeepGroupsTogether();
    }

    private void MoveTab(BrowserTab tab, int index)
    {
        var from = _tabs.IndexOf(tab);
        if (from < 0 || from == index) return;
        // Pinned tabs stay in front of the others.
        var pinned = _tabs.Count(t => t != tab && t.IsPinned);
        index = tab.IsPinned ? Math.Min(index, pinned) : Math.Max(index, pinned);
        _tabs.RemoveAt(from);
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        QueueTabs();
        SaveSession();
    }

    public void PrintActive()
    {
        if (Active?.View?.CoreWebView2 is not { } core) return;
        try { core.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); } catch { }
    }

    /// <summary>
    /// A file from this computer: pages, PDFs (the engine's own viewer), pictures, video, sound and plain text all open
    /// in a tab. In the tab on screen when it is an empty start page, otherwise in a new one.
    /// </summary>
    public void OpenLocalFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Open a file",
            Filter = "Files Vireo can show|*.html;*.htm;*.xhtml;*.mhtml;*.pdf;*.svg;*.png;*.jpg;*.jpeg;*.gif;*.webp;*.avif;*.bmp;*.ico;*.mp4;*.webm;*.mp3;*.m4a;*.ogg;*.wav;*.flac;*.txt;*.json;*.xml;*.csv;*.md;*.log" +
                     "|All files|*.*",
        };
        if (dialog.ShowDialog(DialogOwner) != true) return;
        var target = new Uri(dialog.FileName).AbsoluteUri;
        if (Active is { IsStartPage: true } blank && blank.View is not null) Navigate(blank, target);
        else _ = OpenTabAsync(target);
    }

    /// <summary>What a drop carries that Vireo can open: files and folders from this computer, or a web link.</summary>
    private static List<string> DroppedTargets(IDataObject data)
    {
        var list = new List<string>();
        try
        {
            if (data.GetData(DataFormats.FileDrop) is string[] files)
                list.AddRange(files.Where(f => File.Exists(f) || Directory.Exists(f)).Take(20).Select(f => new Uri(Directory.Exists(f) ? Path.TrimEndingDirectorySeparator(f) + Path.DirectorySeparatorChar : f).AbsoluteUri));
            else if (data.GetData(DataFormats.UnicodeText) is string text && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                list.Add(u.AbsoluteUri);
        }
        catch { /* a drop from a program that went away */ }
        return list;
    }

    /// <summary>Opens what was dropped: the first in the tab on screen when it is an empty start page, the rest in new tabs.</summary>
    private void OpenDropped(List<string> targets)
    {
        Activate();
        var first = true;
        foreach (var target in targets)
        {
            if (first && Active is { IsStartPage: true } blank && blank.View is not null) Navigate(blank, target);
            else _ = OpenTabAsync(target);
            first = false;
        }
    }

    internal void OpenDroppedForTest(params string[] paths) => OpenDropped(paths.Select(p => new Uri(Path.GetFullPath(p)).AbsoluteUri).ToList());

    private void OnMenuOpenFile(object sender, RoutedEventArgs e)
    {
        HideMenu();
        OpenLocalFile();
    }

    /// <summary>Pauses every video and sound on a tab's page (and in its frames that allow it).</summary>
    private static void PauseMedia(Models.BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core) return;
        const string pause = "(()=>{const p=d=>{try{d.querySelectorAll('video,audio').forEach(m=>{try{m.pause()}catch(e){}});d.querySelectorAll('iframe').forEach(f=>{try{p(f.contentDocument)}catch(e){}})}catch(e){}};p(document)})()";
        try { _ = EvaluateQuietlyAsync(core, pause).ContinueWith(t => _ = t.Exception); } catch { /* the page went away */ }
    }

    public void OpenDevTools()
    {
        if (Active?.View?.CoreWebView2 is not { } core) return;
        try { core.OpenDevToolsWindow(); } catch { }
    }

    private void UpdateMenuZoomText()
    {
        var z = Active?.View is { } zoomed ? ZoomOf(zoomed) : 1.0;
        UpdateShellMenuZoom($"{Math.Round(z * 100):0}%"); // the open menu's figure ticks to it
    }

    private void OnMenuZoomIn(object sender, RoutedEventArgs e) => ZoomActive(1.15);
    private void OnMenuZoomOut(object sender, RoutedEventArgs e) => ZoomActive(1.0 / 1.15);
    private void OnMenuZoomReset(object sender, MouseButtonEventArgs e) => ResetZoomActive();
    private void OnMenuFullscreen(object sender, RoutedEventArgs e)
    {
        HideMenu();
        SetFullscreen(!_fullscreen);
    }
    private void OnMenuPrint(object sender, RoutedEventArgs e)
    {
        HideMenu();
        PrintActive();
    }
    private void OnMenuFind(object sender, RoutedEventArgs e)
    {
        HideMenu();
        ShowFind();
    }
    private void OnMenuDevTools(object sender, RoutedEventArgs e)
    {
        HideMenu();
        OpenDevTools();
    }
    private void OnMenuGrabber(object sender, RoutedEventArgs e)
    {
        HideMenu();
        _ = ShowBatchGrabberAsync();
    }

    /// <summary>Adds Vireo's own entries to the page's right-click menu: save a link, image or video, search for the selection, grab everything.</summary>
    private void OnContextMenuRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (_env is null) return;
        var target = e.ContextMenuTarget;
        var items = e.MenuItems;
        var added = 0;

        CoreWebView2ContextMenuItem Command(string label, Action run)
        {
            var item = _env.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (_, _) => Dispatcher.InvokeAsync(run);
            return item;
        }

        void Save(string url)
        {
            _ = Dispatcher.InvokeAsync(async () =>
            {
                var cookie = await CookieHeaderAsync(core, url);
                var item = Downloads.Add(new DownloadRequest(url, null, core.Source, core.Settings.UserAgent, string.IsNullOrEmpty(cookie) ? null : cookie));
                ShowToast("Downloading", item.FileName.Length > 0 ? item.FileName : HostOnly(url), ShowDownloads);
            });
        }

        // Newest first at the top: search, then the media, then the link.
        if (target.HasLinkUri && target.LinkUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var link = target.LinkUri;
            items.Insert(0, Command("Download link with Vireo", () => Save(link)));
            added++;
            // The engine's "Open link in new window" opened a tab in front: here it opens a real window, with "in new tab" (behind) above it.
            var engineWindow = items.FirstOrDefault(i => i.Name == "openLinkInNewWindow" || i.Label.Contains("new window", StringComparison.OrdinalIgnoreCase));
            var at = engineWindow is not null ? items.IndexOf(engineWindow) : -1;
            if (engineWindow is not null) items.Remove(engineWindow);
            var own = new List<CoreWebView2ContextMenuItem> { Command("Open link in new tab", () => _ = OpenTabAsync(link, activate: false, from: Active)) };
            if (!_private && !IsApp) own.Add(Command("Open link in new window", () => OpenWindow(w => w.OpenTabAsync(link))));
            if (at < 0) { at = 0; added += own.Count; }
            for (var i = own.Count - 1; i >= 0; i--) items.Insert(at, own[i]);
        }
        if (target.HasSourceUri && target.SourceUri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            var src = target.SourceUri;
            var kind = target.Kind switch
            {
                CoreWebView2ContextMenuTargetKind.Image => "image",
                CoreWebView2ContextMenuTargetKind.Video => "video",
                CoreWebView2ContextMenuTargetKind.Audio => "audio",
                _ => "file",
            };
            items.Insert(0, Command($"Download {kind} with Vireo", () => Save(src)));
            added++;
            if (target.Kind == CoreWebView2ContextMenuTargetKind.Video && tab == Active)
            {
                items.Insert(0, Command("Picture in picture", () => _ = TogglePictureInPictureAsync()));
                added++;
            }
        }
        if (!string.IsNullOrWhiteSpace(target.SelectionText))
        {
            var text = target.SelectionText.Trim();
            var shown = text.Length > 24 ? text[..24] + "…" : text;
            items.Insert(0, Command($"Search for \"{shown}\"", () => _ = OpenTabAsync(string.Format(_settings.SearchTemplate, Uri.EscapeDataString(text)))));
            added++;
        }
        if (added > 0) items.Insert(added, _env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));

        // On the page itself (not on a link, picture or selection) offer the bulk tools.
        if (added == 0 && target.Kind == CoreWebView2ContextMenuTargetKind.Page)
        {
            items.Add(_env.CreateContextMenuItem("", null, CoreWebView2ContextMenuItemKind.Separator));
            items.Add(Command("Download all with Vireo (Page Grabber)…", () => _ = ShowBatchGrabberAsync()));
            items.Add(Command("Videos and audio on this page…", ShowMedia));
        }
    }
}
