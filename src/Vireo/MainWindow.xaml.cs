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
    private readonly Dictionary<BrowserTab, TabHeader> _headers = [];
    private readonly DispatcherTimer _sweep = new() { Interval = TimeSpan.FromSeconds(5) };
    private Button _newTabButton = null!;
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
    internal void ClickNewTabForTest() => _newTabButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private void Construct()
    {
        _newTabButton = new Button { Style = (Style)FindResource("IconButton"), Content = Glyph.Add, ToolTip = Shortcuts.Tip("New tab", "newtab") };
        _newTabButton.Click += async (_, _) => await OpenTabAsync(null);
        Tabs.Children.Add(_newTabButton);

        // Windows 11: the frame is Mica (see Native.UseMica). The glass frame covers the whole window so Windows can draw it
        // behind everything Vireo leaves see-through. A private window keeps its own solid colour, so it is never mistaken.
        // The black look stays pure black: Mica would tint it with the wallpaper.
        var wantMica = !_private && App.WindowsTheme && !App.BlackLook && Native.CanUseMica && Environment.GetEnvironmentVariable("VIREO_NOMICA") != "1";
        // Every window draws its own caption buttons, the bar's full height (see HookCaptionButtons): the glass then reaches
        // in from the sides and bottom only, so Windows does not draw its own a second time over them.
        // Every window has it, Mica or not: Windows' resize border beside the window (see FitClientArea) is then drawn as
        // nothing, rather than as an old grey frame.
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.GlassFrameThickness = new Thickness(Native.GlassReach, 0, Native.GlassReach, Native.GlassReach);
        SourceInitialized += (_, _) =>
        {
            Native.StyleWindow(this);
            if (!wantMica || !Native.UseMica(this, ownCaptionButtons: true)) return;
            Mica = true;
            Background = Brushes.Transparent;
            // Vireo's own caption buttons, browser and app windows alike (Windows' own sat in a short strip at the very top,
            // about 7 px above the tabs' centre line): their glyphs share the tabs' (or the bar's) centre line, the same
            // buttons float over the page when the bar is folded away (CaptionOverlay), and snap layouts still open from them.
            // The window can be laid out before Windows gives it Mica: lay it out again for the floating page.
            ApplyTabSide(_settings.TabSide, animate: false);
        };
        // Files (and links) dropped on the tabs, the toolbar or a panel open in tabs, as in other browsers. (A file dropped
        // on the page itself is the engine's: it opens there.)
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = DroppedTargets(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { var targets = DroppedTargets(e.Data); if (targets.Count > 0) { OpenDropped(targets); e.Handled = true; } };
        StateChanged += (_, _) => OnStateChanged();
        DpiChanged += (_, _) => OnStateChanged(); // moved to a screen with other scaling: the maximized overhang changes
        IsVisibleChanged += (_, _) => UpdateCaptionOverlay(); // hidden to the tray or mini mode: the floating caption buttons go too
        SizeChanged += (_, _) => UpdateCaptionOverlay();
        SourceInitialized += (_, _) => HookCaptionButtons();
        Loaded += (_, _) => { if (SelfTesting) Native.KeepOnTestScreen(this); }; // a test run stays on its own screen
        PreviewKeyDown += (_, e) => { if (HandleShortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) e.Handled = true; };
        Loaded += async (_, _) => await StartAsync();
        Closed += (_, _) => _sweep.Stop();
        SizeChanged += (_, _) => { if (_drawerOpen) Drawer.Width = TargetDrawerWidth; };
        _sweep.Tick += async (_, _) => await SweepNowAsync();
        MenuPopup.Opened += (_, _) => OnMenuOpened();
        WireHistoryMenus();
        MenuPopup.Closed += (_, _) => _menuClosedAt = MenuButton.IsMouseOver ? Environment.TickCount64 : 0;
        // A click anywhere else closes an extension's popup, as in other browsers.
        PreviewMouseDown += (_, e) => { if (_extensionPopup is { } p && !IsWithin(e.OriginalSource as DependencyObject, p.PlacementTarget)) CloseExtensionPopup(); };
        Deactivated += (_, _) => CloseExtensionPopup();
        Native.KeepWithWindow(MenuPopup, this);
        // Vireo's floating parts (menu, suggestions, find bar) are windows Windows keeps on top of everything: they must never
        // stay over another program. Switching away hides them; coming back brings the find bar back where it was.
        Deactivated += (_, _) =>
        {
            MenuPopup.IsOpen = false;
            HideSuggestions();
            HidePaletteHint();
            if (_findPopup is { IsOpen: true }) { _findPopup.IsOpen = false; _findWaiting = true; }
        };
        Activated += (_, _) =>
        {
            CheckUpdatesIfStale();
            if (_findWaiting && _findPopup is not null) { _findPopup.IsOpen = true; Native.KeepJustAbove(_findPopup, this); }
            _findWaiting = false;
        };
        // The mouse's side buttons over Vireo's own toolbar and tabs (inside the page the engine handles them itself).
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.XButton1) { OnBack(this, new RoutedEventArgs()); e.Handled = true; }
            else if (e.ChangedButton == MouseButton.XButton2) { OnForward(this, new RoutedEventArgs()); e.Handled = true; }
        };
        Address.TextChanged += (_, _) => { UpdateHint(); UpdateAddressView(); if (_typed) UpdateSuggestions(); };
        Address.PreviewTextInput += (_, _) => { _typed = true; _inlineArmed = true; }; // a letter typed: the site's name may be finished
        Address.PreviewMouseLeftButtonDown += OnAddressMouseDown;
        Address.ContextMenu = AddressMenu();
        System.Windows.DataObject.AddPastingHandler(Address, (_, _) => { _typed = true; _inlineArmed = false; });
        AnimateOmni(false);
    }

    // ---- Startup ----

    private async Task StartAsync()
    {
        var data = App.ProfileFolder();
        Directory.CreateDirectory(data);
        ShowProfile();
        _dataFolder = data;
        if (!_private && BlockDays.Folder.Length == 0) BlockDays.Folder = data;
        // Every normal window works on the same settings; a private window has its own copy that is never saved.
        _settings = _private ? Settings.Load(data) : (s_settings ??= Settings.Load(data));
        ApplyScrollbarLook();
        if (_private) { _settings.Detach(); Title = "Vireo (Private)"; PrivatePill.Visibility = Visibility.Visible; }
        // The welcome (a first start, or once after an update) opens with the window maximized, so it is seen whole.
        else if (!IsApp && s_windows.Count <= 1 && _settings.WelcomeSeen < WelcomeVersion && !SelfTest.TryParse(Environment.GetCommandLineArgs(), out _, out _))
            WindowState = WindowState.Maximized;
        if (!_private) SiteIcons.Use(data); // (was skipped on the welcome's start, so that session kept no site icons)
        ApplyTabSide(_settings.TabSide, animate: false);
        StartLibrary(data);
        // Menus and tips show the keys in effect, and follow them when they change in Settings.
        ApplyShortcutLabels();
        void KeysChanged() => Dispatcher.BeginInvoke(ApplyShortcutLabels);
        Shortcuts.Changed += KeysChanged;
        Closed += (_, _) => Shortcuts.Changed -= KeysChanged;
        StartDownloads();
        if (!_private) ApplyDownloadManagerChoices(); // the downloader's icon, for someone who uses Vireo as their download manager
        StartBlocking();
        StartYouTubeRules();
        StartMedia();
        _lowEnd = SuspensionPolicy.ForMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) == SuspensionSettings.LowEnd;
        // Every window of a profile shares one engine (it allows one set of options per folder); private windows simply do not offer extensions.
        _env = await EnvironmentFor(data, _lowEnd);
        _sweep.Start();

        var args = Environment.GetCommandLineArgs();
        var selfTest = SelfTest.TryParse(args, out var outDir, out var baseUrl);
        SelfTesting = selfTest;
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
            if (!selfTest) { s_places ??= new PlaceMemory(Path.Combine(data, "places.json")); crashed = CheckCrashMarker(); }
            var last = selfTest ? null : LastSession();
            restoredSession = last;
            var restored = !selfTest && !_private && _settings.RestoreTabs && last is not null && await RestoreSessionAsync(last);
            if (first is not null) await OpenTabAsync(UrlInput.Resolve(first, _settings.SearchTemplate));
            // "When Vireo opens: a new tab (tabs kept)": your tabs wait asleep, with a new one in front (as on the phone).
            else if (!restored || (_settings.OpenWith == "new" && Active is not { IsStartPage: true })) await OpenTabAsync(null);
            // Once, always: the welcome (a first start, or the update that brings something new), as a tab beside the restored
            // ones. In front, unless a link was being opened or Windows started Vireo quietly: then it waits as the next tab
            // (it comes back with the session until it is closed).
            if (WelcomeDue) await OpenWelcomeAsync(inFront: first is null && !QuietStart);
            if (crashed && restored) ShowToast("Vireo closed unexpectedly", "Your tabs are back.");
        }
        if (IsFirstWindow) { StartSession(); StartUpdates(); ForgetOldSync(); }
        if (IsFirstWindow && !selfTest) AfterRestore(restoredSession);
        StartHome();
        if (IsFirstWindow) { Watchdog = new UiWatchdog(Dispatcher); Closed += (_, _) => Watchdog?.Dispose(); }
        _ = RefreshExtensionsAsync();
        _settings.Changed += () => Dispatcher.BeginInvoke(ApplyEngineSettings);
        ApplyStartFullscreen();
        _ready.TrySetResult();
        ScheduleSpare(4000); // the next new tab's start page, made ahead once the start has settled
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
            ScheduleSpare(400); // the next one is made as soon as the window is calm again
            return spare;
        }
        var tab = new BrowserTab { IsStartPage = url is null && popup is null, Url = url ?? "", OpenedByPage = popup is not null, IsPinned = pinned, Owner = this, CountsDays = !_private };
        // Its icon from the start (the site's, kept from an earlier visit; Settings wears Vireo's mark), so a sleeping tab
        // brought back with the session is not a row of grey globes.
        // A link opened in a new tab shows its site's name and icon while it loads, not "New tab" and a grey globe; the start
        // page wears Vireo's mark.
        var first = url ?? popup?.Uri;
        if (first is not null) tab.Favicon = IsSettingsUrl(first) ? (ImageSource)FindResource("AppMark") : SiteIcons.For(first);
        else if (tab.IsStartPage) tab.Favicon = (ImageSource)FindResource("AppMark");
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

    /// <summary>The tab's header in the strip, with everything it can do.</summary>
    private void AttachHeader(BrowserTab tab, bool grow = true)
    {
        var header = new TabHeader(tab);
        header.Selected += async t => await ActivateAsync(t);
        header.CloseRequested += async t => await CloseTabAsync(t);
        header.DuplicateRequested += t => _ = OpenTabAsync(t.Url);
        header.PinToggled += TogglePin;
        // Pinned tabs stay when the others are closed in bulk, as in other browsers.
        header.CloseOthersRequested += async t => await CloseOthersAsync(t);
        header.CloseRightRequested += async t => await CloseRightAsync(t);
        header.MoveToWindowRequested += t => _ = MoveToNewWindowAsync(t);
        header.CanMoveToWindow = () => !_private && _tabs.Count > 1;
        header.OpenAsAppRequested += t => _ = OpenTabAsAppAsync(t);
        header.CanOpenAsApp = () => !_private && !IsApp && IsWebTab(tab);
        header.MuteToggled += ToggleMute;
        header.MuteSiteRequested += MuteSite;
        header.IsSiteMuted = () => IsSiteMuted(tab);
        header.CanMuteSite = () => !_private && IsWebTab(tab);
        header.CaptureClicked += async t => { await ActivateAsync(t); ShowPageInfo(); };
        header.Floating = Mica;
        header.ApplyLayout(_settings.TabSide, Compact);
        _headers[tab] = header;
        header.Dragged += DragTab;
        header.DragMoving += OnTabDragMoving;
        header.DragEnded += (t, screen, outside) => _ = OnTabDragEndedAsync(t, screen, outside);
        TabStrip.SetPresence(header, 0);
        Tabs.Children.Insert(Tabs.Children.Count - 1, header);
        if (grow) GrowHeader(tab);
    }

    private static bool IsWebTab(BrowserTab tab) => Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && !tab.IsStartPage;

    /// <summary>The tab's header grows into its place in the strip (once).</summary>
    private void GrowHeader(BrowserTab tab)
    {
        if (!_headers.TryGetValue(tab, out var header) || TabStrip.GetPresence(header) > 0) return;
        header.BeginAnimation(TabStrip.PresenceProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        // Zen-style: while it makes room, the new tab drifts gently into place and fades up (a calm move, never a pop).
        if (Motion.Reduced) return;
        var slide = new TranslateTransform();
        header.RenderTransform = slide;
        var side = _settings.TabSide;
        Motion.Run(header, slide, fromX: side == TabSide.Left ? -14 : side == TabSide.Right ? 14 : 0, toX: 0, fromOpacity: 0, toOpacity: 1,
            Motion.Ms(360), new QuinticEase { EasingMode = EasingMode.EaseOut },
            fromY: side == TabSide.Top ? 8 : side == TabSide.Bottom ? -8 : 0, toY: 0);
    }

    private readonly PopupPolicy _popups = new();

    /// <summary>
    /// A page asked for a new window. Allowed ones open as a tab that stays connected to the page that asked
    /// (so "sign in with ..." pop-ups can hand their answer back); blocked ones are counted on the shield.
    /// </summary>
    private void OnNewWindowRequested(BrowserTab tab, CoreWebView2 core, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Uri)) { e.Handled = true; return; }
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
                try { await Controls.PagePipWindow.OpenAsync(env, _private, e, this, view, core, site, Icon, !App.LightLook, new Size(asked.Width, asked.Height)); }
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

        // Open it as a tab, in front when the person clicked for it, and keep the link to the page that asked.
        // Ctrl+click and middle click: behind, as every browser does.
        var inFront = e.IsUserInitiated && !OpensInBackground(e.IsUserInitiated);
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

    private int _activateRun;
    private int _closedAt = -1; // where the tab being closed was in the row (it is out of it by the time the next one shows)

    /// <summary>The tab whose page is on screen (during a switch, still the one being left until the new page takes over).</summary>
    private BrowserTab? _onScreen;

    /// <summary>How the last switch went, stage by stage (for the self-test).</summary>
    internal static string LastSwitch = "";

    public async Task ActivateAsync(BrowserTab tab)
    {
        using var _crumb = Breadcrumbs.Scope("switching tab");
        CloseExtensionPopup();
        if (Active == tab || !_tabs.Contains(tab)) return;
        var previous = Active;
        var run = ++_activateRun;

        // The tab is the active one at once: its header, the address bar, the keys (a second Ctrl+Tab or Ctrl+W goes on from
        // it). Its page takes the screen a moment later, once it has drawn (ShowPageAsync).
        if (previous is not null)
        {
            previous.HiddenSince = DateTime.UtcNow;
            previous.LastShown = DateTime.UtcNow;
            previous.Life = TabLife.Background;
            // Background play off: what played in the tab you left stops (on, it goes on, as before).
            if (!_settings.BackgroundPlay && previous.IsPlayingAudio) PauseMedia(previous);
            if (_headers.TryGetValue(previous, out var left)) left.SetActive(false);
        }
        var wasSuspended = tab.Life == TabLife.Suspended;
        Active = tab;
        tab.HiddenSince = null;
        tab.LastShown = DateTime.UtcNow;
        tab.Life = TabLife.Active;
        _headers[tab].SetActive(true);
        Tabs.KeepInView(_headers[tab]); // with more tabs than room, the row scrolls to the one shown
        if (FindOpen) CloseFind();
        RefreshToolbar();
        UpdateShield();
        UpdateMediaButton();
        UpdateBookmarksBar();

        var wasFreed = tab.View is null;
        if (wasFreed)
        {
            // A start page being made: typing can begin now (what is typed and entered meanwhile is opened once it is made).
            if (tab.IsStartPage && !tab.OpenedByPage && run == _activateRun) FocusAddressBar();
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
        if (tab.View is { } waking && !await EngineAnswersAsync(waking)) return;
        if (run != _activateRun || !await ShowPageAsync(tab, run, wasSuspended)) return; // a newer switch took over
        ApplySiteZoom(tab); // its site's (or app's) zoom, also when it was changed in another tab meanwhile
        if (IsSettingsUrl(tab.Url)) _settingsPage?.Focus();
        else if ((tab.IsStartPage || string.IsNullOrEmpty(tab.Url)) && !tab.OpenedByPage) FocusAddressBar();
        else if (tab.View is { } shown && shown.IsVisible) FocusPage(shown);
    }

    /// <summary>
    /// The active tab's page takes the screen from the one on it: it draws out of sight first (so it never comes up empty),
    /// then glides in over a picture of the old one (Zen Glide), or shows at once (reduced motion, or a picture was slow to
    /// take). False: a newer switch took over meanwhile.
    /// </summary>
    private async Task<bool> ShowPageAsync(BrowserTab tab, int run, bool wasSuspended)
    {
        var leaving = _onScreen;
        var settings = IsSettingsUrl(tab.Url);
        var canPrepare = leaving is not null && leaving != tab && leaving.View is not null && !settings;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ready = canPrepare ? PrepareAsync(tab, picture: !Motion.Reduced) : Task.FromResult((false, (BitmapSource?)null));
        var outgoing = canPrepare ? await BeginGlideAsync(leaving) : null;
        var tOut = clock.ElapsedMilliseconds;
        // The pictures go on screen first, under the old page; only then does it go (nothing else shows in between).
        var glideRun = outgoing is not null && run == _activateRun && !OverviewShowing ? LayGlide(outgoing) : -1;
        var (drawn, incoming) = await ready;
        var tIn = clock.ElapsedMilliseconds;
        var kept = drawn && incoming is null && KeptShotOf(tab) is { } k ? k : null;
        incoming ??= kept;
        var glide = glideRun >= 0 && glideRun == _glideRun && incoming is not null && drawn && !OverviewShowing;
        if (glide) await ReadyGlideAsync(incoming!);
        LastSwitch = $"old picture {(outgoing is null ? "none" : "taken")} at {tOut} ms, new page {(drawn ? "drawn" : "not drawn")}{(kept is not null ? ", kept picture" : incoming is null ? "" : ", pictured")} at {tIn} ms, {(glide ? "glide" : "at once")} from {clock.ElapsedMilliseconds} ms";
        if (run != _activateRun)
        {
            if (glideRun >= 0 && glideRun == _glideRun) EndGlide();
            if (Active != tab) PutAway(tab);
            return false;
        }
        if (!glide) EndGlide();

        if (leaving is not null && leaving != tab && leaving.View is { } pv)
        {
            pv.Visibility = Visibility.Collapsed;
            s_heldOut.Remove(pv);
            if (pv.CoreWebView2 is { } pc) TrySetMemory(pc, CoreWebView2MemoryUsageTargetLevel.Low);
        }
        if (CoreOf(tab) is { } core)
        {
            if (wasSuspended && !drawn)
            {
                if (tab.View is not null && ControllerOf(tab.View) is { } controller) controller.IsVisible = true;
                try { core.Resume(); } catch { /* resumes as it shows */ }
            }
            TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Normal);
        }
        _onScreen = tab;
        if (tab.View is { } view)
        {
            view.Visibility = Visibility.Visible;
            if (glide)
            {
                var vertical = _settings.TabSide is TabSide.Left or TabSide.Right;
                var from = leaving is not null && _tabs.Contains(leaving) ? _tabs.IndexOf(leaving) : _closedAt;
                _ = GlideAsync(tab, _tabs.IndexOf(tab) >= from ? 1 : -1, vertical);
            }
            else LetIn(view); // drawn already (or not in time): it shows at once
        }
        UpdateSettingsHost(tab);
        if (OverviewShowing && tab.View is { } under) under.Visibility = Visibility.Collapsed; // the grid is still over it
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

        _tabs.Remove(tab);
        foreach (var t in _tabs) if (t.OpenedFrom == tab) t.OpenedFrom = null; // nothing holds on to a closed tab
        if (Active == tab)
        {
            // The closing page stays on screen until the next one glides in over it (see ShowPageAsync).
            Active = null;
            _closedAt = index;
            await ActivateAsync(_tabs[Math.Min(index, _tabs.Count - 1)]);
        }

        var header = _headers[tab];
        _headers.Remove(tab);
        var shrink = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        // The page goes out of sight (and silent) at once; its engine is freed after the header has shrunk away, so the work of
        // freeing it does not land in the middle of the animation.
        if (tab.View is { } closing)
        {
            closing.Visibility = Visibility.Collapsed;
            try { if (closing.CoreWebView2 is { } c) c.IsMuted = true; } catch { /* not started */ }
        }
        shrink.Completed += (_, _) => { Tabs.Children.Remove(header); DisposeView(tab); };
        header.IsHitTestVisible = false;
        header.BeginAnimation(TabStrip.PresenceProperty, shrink);
        // It fades and sinks a little as it goes, rather than only being squeezed away.
        if (!Motion.Reduced)
        {
            var away = header.RenderTransform as TranslateTransform ?? new TranslateTransform();
            header.RenderTransform = away;
            var vertical = _settings.TabSide is TabSide.Left or TabSide.Right;
            Motion.Run(header, away, fromX: 0, toX: vertical ? (_settings.TabSide == TabSide.Left ? -10 : 10) : 0, fromOpacity: header.Opacity, toOpacity: 0,
                Motion.Ms(200), new CubicEase { EasingMode = EasingMode.EaseIn }, fromY: 0, toY: vertical ? 0 : 6);
        }
    }

    private async Task ReopenClosedAsync()
    {
        if (_recentlyClosed.Count > 0) await ReopenAsync(_recentlyClosed[0]);
    }

    /// <summary>Takes the WPF WebView2 control's own "the page closed itself: close my window" handler off the page.</summary>
    internal static void DetachControlCloseHandler(WebView2 view, CoreWebView2 core)
    {
        try
        {
            // The control's handler is found in the page's own list of handlers (its name is the control's, not public).
            var field = typeof(CoreWebView2).GetField("privateWindowCloseRequested", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (field?.GetValue(core) is not Delegate list) { App.Log("The page view's close handler was not found", null); return; }
            foreach (var d in list.GetInvocationList())
                if (d.Method.Name == "CoreWebView2_WindowCloseRequested" && d is EventHandler<object> handler) core.WindowCloseRequested -= handler;
        }
        catch (Exception e) { App.Log("Taking the page view's close handler off", e); }
    }

    private void DisposeView(BrowserTab tab)
    {
        if (tab.View is not { } view) return;
        s_heldOut.Remove(view);
        tab.View = null;
        tab.YouTubeAdsText = null; // a new engine for this tab starts without the script
        tab.YouTubeAdsScript = null;
        Pages.Children.Remove(view);
        Controls.PagePipWindow.CloseFor(view); // the page's own picture in picture goes with it
        view.Dispose();
    }

    // ---- Pages ----

    /// <summary>The page's corners follow its card (square in full screen). The web page is a window of its own, so it is cut to shape.</summary>
    private void RoundPage(WebView2 view)
    {
        if (s_heldOut.Contains(view)) { if (view.Handle != IntPtr.Zero) Native.ShowNothingOf(view.Handle); return; } // drawing out of sight, see PrepareAsync
        if (!view.IsVisible || view.ActualWidth < 2) return;
        var dpi = VisualTreeHelper.GetDpi(view);
        Native.RoundWindow(view.Handle, (int)Math.Ceiling(view.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(view.ActualHeight * dpi.DpiScaleY),
            0, // edge to edge: the window's own rounded corners clip the page
            PageHoleIn(view), // cut under the lit caption pill's maximize button (snap layouts), see OnCaptionPillHot
            BarCutIn(view)); // the hidden top bar come down over the page's top, see ApplyReveal
    }

    private async Task EnsureViewAsync(BrowserTab tab, bool quiet = false)
    {
        if (tab.View is not null || _env is null) return;
        CoreWebView2ControllerOptions? controllerOptions = null;
        if (_private)
        {
            controllerOptions = _env.CreateCoreWebView2ControllerOptions();
            controllerOptions.IsInPrivateModeEnabled = true;
        }
        // Right after the engine of an earlier run was killed (a crash, the task manager) it can still be letting go of the profile:
        // "the resource is in use". That passes in a second or two, so the view is made again a few times before giving up.
        WebView2 view;
        for (var attempt = 1; ; attempt++)
        {
            view = new WebView2 { Visibility = Visibility.Collapsed, DefaultBackgroundColor = App.LightLook ? System.Drawing.Color.FromArgb(255, 255, 255, 255) : App.BlackLook ? System.Drawing.Color.FromArgb(255, 0, 0, 0) : System.Drawing.Color.FromArgb(255, 32, 32, 32) };
            var shown = view;
            view.SizeChanged += (_, _) => (tab.Owner ?? this).RoundPage(shown);
            view.IsVisibleChanged += (_, _) => (tab.Owner ?? this).RoundPage(shown);
            Pages.Children.Add(view);
            tab.View = view;
            try { await view.EnsureCoreWebView2Async(_env, controllerOptions); break; }
            catch (System.Runtime.InteropServices.COMException e) when (attempt < 8 && (e.HResult == unchecked((int)0x800700AA) || e.HResult == unchecked((int)0x8007139F)))
            {
                Pages.Children.Remove(view);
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
        var core = view.CoreWebView2;
        TellVisibilityWhenAnswering(view); // shown and hidden without waiting on a busy engine (MainWindow.EngineCalls.cs)
        NoteEngineProcess(core);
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
        core.NavigationStarting += (_, e) => O().OnPrivacyNavigation(tab, core, e);
        core.NavigationCompleted += (_, e) => O().OnPrivacyNavigated(tab, core, e);
        core.NavigationStarting += (_, _) => { if (tab.Installable) { tab.Installable = false; if (tab == O().Active) O().UpdateInstallOffer(); } };
        core.NavigationCompleted += (_, e) => { if (e.IsSuccess) _ = O().CheckInstallableAsync(tab, core); };
        ApplyEngineSettings();
        core.ContextMenuRequested += (_, e) => O().OnContextMenuRequested(tab, core, e);
        core.ProcessFailed += (_, e) => O().OnProcessFailed(tab, core, e);
        core.NavigationCompleted += (_, _) => O().ApplySiteZoom(tab);
        core.ContentLoading += (_, _) => O().ApplySiteZoom(tab); // before the page shows, not after it has loaded
        O().ApplySiteZoom(tab); // an app window's zoom, from its very first page
        view.ZoomFactorChanged += (_, _) => O().OnZoomChanged(tab);
        // The engine's own word too: a zoom it changes by itself does not always reach the control (ZoomOf).
        if (ControllerOf(view) is { } zoomController) zoomController.ZoomFactorChanged += (_, _) => O().OnZoomChanged(tab);
        view.GotFocus += (_, _) => O().CloseExtensionPopup(); // a click into the page
        core.DownloadStarting += (_, e) => O().OnDownloadStarting(tab, core, e);
        core.NewWindowRequested += (_, e) => O().OnNewWindowRequested(tab, core, e);
        core.WindowCloseRequested += (_, _) => Dispatcher.InvokeAsync(() => O().CloseTabAsync(tab));
        // A page closing itself (window.close(): a sign-in pop-up when it is done, a call's own window when you stop
        // presenting) closes its tab, above. The engine's WPF control would also close the whole window the tab is in, and
        // every other tab with it, so its own handler is taken off.
        DetachControlCloseHandler(view, core);
        core.DocumentTitleChanged += (_, _) => { tab.Title = core.DocumentTitle; if (tab == Active) UpdateAppChrome(); if (!_private && !tab.IsStartPage) _library.UpdateTitle(core.Source, core.DocumentTitle); };
        core.SourceChanged += (_, _) => O().OnSource(tab, core.Source);
        core.NavigationStarting += (_, _) => { tab.IsLoading = true; tab.InCall = false; if (tab == O().Active) O().RefreshToolbar(); };
        core.NavigationCompleted += (_, e) => { tab.IsLoading = false; UpdateHistory(tab, core); if (e.IsSuccess) { O().RecordVisit(tab, core); O().MaybeShowPaletteHint(); } if (tab == O().Active) O().RefreshToolbar(); };
        core.HistoryChanged += (_, _) => { UpdateHistory(tab, core); if (tab == O().Active) O().RefreshToolbar(); };
        core.IsDocumentPlayingAudioChanged += (_, _) => tab.IsPlayingAudio = core.IsDocumentPlayingAudio;
        core.FaviconChanged += async (_, _) =>
        {
            // Vireo's own Settings page wears Vireo's mark.
            if (IsSettingsUrl(core.Source) || tab.IsStartPage) { tab.Favicon = (ImageSource)FindResource("AppMark"); return; }
            tab.Favicon = await LoadFaviconAsync(core) ?? SiteIcons.For(core.Source);
            if (!_private) SiteIcons.Remember(core.Source, tab.Favicon);
        };
        core.ContainsFullScreenElementChanged += (_, _) => O().SetFullscreen(core.ContainsFullScreenElement, fromPage: true);
        view.CoreWebView2InitializationCompleted += (_, _) => { };

        // Shortcuts while the page has the keyboard: the WPF control hands the page's shortcut keys on to the window as
        // ordinary key presses, where the window's own key handling takes them (a second handler here ran each one twice).

        // The page scripts above are added without waiting. A page loaded at once (an app window loads its site straight
        // away) could start before they are in place, and a site that never reloads (a call, a mail app) would go on without
        // them all along: no picture-in-picture window, no microphone and camera indicator. The engine takes them in order,
        // so once this last one is in, all are.
        try { await core.AddScriptToExecuteOnDocumentCreatedAsync("void 0"); } catch { /* the view went away */ }
    }

    /// <summary>The WPF control keeps its controller internal; read it so keys pressed inside a page still reach us.</summary>
    /// <remarks>
    /// Newer versions of the control keep it on an inner helper (WebView2Base, held in one of the control's fields), older
    /// ones on the control itself: both are looked for, once. A miss is logged (keys in pages, showing and waking pages need it).
    /// </remarks>
    private static CoreWebView2Controller? ControllerOf(WebView2 view)
    {
        try
        {
            s_controllerPath ??= FindControllerPath();
            var (holderField, member) = s_controllerPath.Value;
            if (member is null) return null;
            var holder = holderField is null ? view : holderField.GetValue(view);
            return holder is null ? null : (member is System.Reflection.PropertyInfo p ? p.GetValue(holder) : ((System.Reflection.FieldInfo)member).GetValue(holder)) as CoreWebView2Controller;
        }
        catch { return null; }
    }

    private static (System.Reflection.FieldInfo? Holder, System.Reflection.MemberInfo? Member)? s_controllerPath;

    private static (System.Reflection.FieldInfo?, System.Reflection.MemberInfo?) FindControllerPath()
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        static System.Reflection.MemberInfo? On(Type type)
        {
            for (var t = type; t is not null; t = t.BaseType)
            {
                if (t.GetProperty("CoreWebView2Controller", any | System.Reflection.BindingFlags.DeclaredOnly) is { } p && typeof(CoreWebView2Controller).IsAssignableFrom(p.PropertyType)) return p;
                if (t.GetFields(any | System.Reflection.BindingFlags.DeclaredOnly).FirstOrDefault(f => f.FieldType == typeof(CoreWebView2Controller)) is { } f) return f;
            }
            return null;
        }
        if (On(typeof(WebView2)) is { } direct) return (null, direct);
        for (var t = typeof(WebView2); t is not null; t = t.BaseType)
            foreach (var field in t.GetFields(any | System.Reflection.BindingFlags.DeclaredOnly))
                if (!field.FieldType.IsValueType && field.FieldType != typeof(object) && On(field.FieldType) is { } inner) return (field, inner);
        App.Log("The page view's controller was not found", null);
        return (null, null);
    }

    /// <summary>The tab's engine, or null when it has none yet, or its engine has gone (the control throws then).</summary>
    private static CoreWebView2? CoreOf(BrowserTab tab)
    {
        try { return tab.View?.CoreWebView2; }
        catch (InvalidOperationException) { return null; } // the engine went: its crash handler brings the tab back
    }

    private void Navigate(BrowserTab tab, string? url)
    {
        if (CoreOf(tab) is not { } core)
        {
            // Its page is still being made (a new tab, typed into at once): it opens this when it is made (ActivateAsync).
            if (!string.IsNullOrEmpty(url) && url != StartPageUrl) { tab.Url = url; tab.IsStartPage = false; }
            return;
        }
        var target = string.IsNullOrEmpty(url) ? StartPageUrl : url;
        try { core.Navigate(target); }
        catch (ArgumentException)
        {
            // The engine refuses an address it cannot read (a broken link, an odd saved session): say so, never fail.
            ShowToast("That address could not be opened", target.Length > 80 ? target[..80] + "…" : target, null, isError: true);
            if (tab.Url.Length == 0 && !tab.IsStartPage) core.Navigate(StartPageUrl);
        }
    }

    private void OnSource(BrowserTab tab, string source)
    {
        using var _crumb = Breadcrumbs.Scope("address changed");
        var onStart = Uri.TryCreate(source, UriKind.Absolute, out var u) && u.Host == StartHost && !IsSettingsUrl(source) && !IsReaderUrl(source);
        tab.IsStartPage = onStart;
        tab.Url = onStart ? "" : source;
        if (onStart) tab.Title = "";
        var mark = (ImageSource)FindResource("AppMark");
        if (onStart || IsSettingsUrl(source)) tab.Favicon = mark;
        else if (tab.Favicon == mark || tab.Favicon is null) tab.Favicon = SiteIcons.For(source); // from the start page to a site
        if (tab == Active) { RefreshToolbar(); UpdateSettingsHost(tab); UpdateBookmarksBar(); }
    }

    /// <summary>A short name for a site while its page has no title yet: "youtube.com" for www.youtube.com.</summary>
    internal static string SiteName(Uri u) => u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;

    private static void UpdateHistory(BrowserTab tab, CoreWebView2 core)
    {
        tab.CanGoBack = core.CanGoBack;
        tab.CanGoForward = core.CanGoForward;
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
        foreach (var tab in _tabs.ToList())
        {
            if (tab == Active || tab.HiddenSince is not { } since) continue;
            var action = SuspensionPolicy.Decide(tab.Life, DateTime.UtcNow - since, tab.Facts, Suspension);
            if (action == TabAction.Suspend) await SuspendAsync(tab);
            else if (action == TabAction.Discard) Discard(tab);
            else continue;
            // One tab at a time, with a breath in between: closing a page's engine takes the window a moment,
            // and clicks and keys must get in between, not wait for the whole sweep.
            await Task.Delay(30);
        }
        ApplyMemoryBudget();
    }

    public async Task SuspendAsync(BrowserTab tab)
    {
        if (tab.Life != TabLife.Background || tab.View is null) return;
        try
        {
            // A view whose engine has just crashed throws here; its crash handler brings the tab back.
            if (tab.View.CoreWebView2 is not { } core) return;
            if (tab.View is not null && ControllerOf(tab.View) is { } controller) controller.IsVisible = false;
            TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
            if (await core.TrySuspendAsync()) tab.Life = TabLife.Suspended;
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
        BackButton.IsEnabled = tab.CanGoBack;
        ForwardButton.IsEnabled = tab.CanGoForward;
        ReloadButton.Content = tab.IsLoading ? Glyph.Stop : Glyph.Reload;
        ReloadButton.ToolTip = tab.IsLoading ? "Stop (Esc)" : Shortcuts.Tip("Reload", "reload");
        if (!Address.IsKeyboardFocused) Address.Text = UrlInput.Display(tab.Url);
        UpdateHint();
        UpdateBookmarkButton();
        OmniIcon.Text = IconFor(tab.Url);
        var web = (tab.Url.StartsWith("http://", StringComparison.Ordinal) || tab.Url.StartsWith("https://", StringComparison.Ordinal)) && !IsSettingsUrl(tab.Url) && !IsReaderUrl(tab.Url);
        if (IsReaderUrl(tab.Url)) OmniIcon.Text = "\uF001";
        UpdateReaderButton();
        UpdateInstallOffer();
        if (IsSettingsUrl(tab.Url)) OmniIcon.Text = "";
        ShieldButton.Visibility = web && !tab.IsStartPage ? Visibility.Visible : Visibility.Collapsed;
        OmniIcon.Visibility = ShieldButton.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        SetLoadingBar(tab.IsLoading);
        UpdateAppChrome();
        UpdateSoundChrome();
        NoteLoadingForBar();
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
        var text = Address.Text;
        // Vireo's own pages read "Vireo / Settings" and "Reader / the article's site".
        if (!Address.IsKeyboardFocused && Active is { } own && (IsSettingsUrl(own.Url) || IsReaderUrl(own.Url)))
        {
            AddressView.Inlines.Clear();
            var reader = IsReaderUrl(own.Url);
            var site = reader && own.ReaderArticle is { } art && System.Text.Json.JsonDocument.Parse(art).RootElement.TryGetProperty("site", out var sp) ? sp.GetString() ?? "" : "";
            AddressView.Inlines.Add(new System.Windows.Documents.Run(reader ? "Reader" : "Vireo") { Foreground = UiKit.Brush("Text") });
            AddressView.Inlines.Add(new System.Windows.Documents.Run(reader ? (site.Length > 0 ? " / " + site : "") : " / Settings") { Foreground = UiKit.Brush("Text3") });
            AddressView.Visibility = Visibility.Visible;
            Address.Opacity = 0;
            return;
        }
        if (Address.IsKeyboardFocused || text.Length == 0 || Active is not { } tab || !Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            AddressView.Visibility = Visibility.Collapsed;
            Address.Opacity = 1;
            return;
        }
        var host = u.Host + (u.IsDefaultPort ? "" : ":" + u.Port);
        var at = text.IndexOf(host, StringComparison.OrdinalIgnoreCase);
        if (at < 0) { AddressView.Visibility = Visibility.Collapsed; Address.Opacity = 1; return; }
        AddressView.Inlines.Clear();
        // No "https://" at rest (the site is what matters); a plain connection on the open internet says so with a warning.
        if (IconFor(tab.Url) == Glyph.Warning)
            AddressView.Inlines.Add(new System.Windows.Documents.Run(Glyph.Warning + " ") { FontFamily = (FontFamily)FindResource("Icons"), Foreground = UiKit.Brush("Warn"), ToolTip = "Not secure: what you send here can be read on the way" });
        if (at > 0 && !text[..at].Contains("://")) AddressView.Inlines.Add(new System.Windows.Documents.Run(text[..at]) { Foreground = UiKit.Brush("Text3") });
        AddressView.Inlines.Add(new System.Windows.Documents.Run(host) { Foreground = UiKit.Brush("Text") });
        if (at + host.Length < text.Length) AddressView.Inlines.Add(new System.Windows.Documents.Run(text[(at + host.Length)..]) { Foreground = UiKit.Brush("Text3") });
        AddressView.Visibility = Visibility.Visible;
        Address.Opacity = 0; // still there for the click that starts editing
    }

    private void UpdateHint() => Hint.Visibility = Address.Text.Length == 0 && !Address.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;

    private void OnAddressFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        AnimateOmni(true);
        if (Active is { } tab) Address.Text = tab.Url;
        Address.SelectAll();
        UpdateHint();
        UpdateAddressView();
    }

    private void OnAddressBlur(object sender, KeyboardFocusChangedEventArgs e)
    {
        AnimateOmni(false);
        _typed = false;
        Dispatcher.BeginInvoke(CloseSuggestions, System.Windows.Threading.DispatcherPriority.Background);
        if (Active is { } tab) Address.Text = UrlInput.Display(tab.Url);
        UpdateHint();
        UpdateAddressView();
    }

    private bool _typed;
    private long _addressFocusClickAt;

    /// <summary>
    /// As in other browsers: the first click into the address selects all of it (so typing replaces it), and a quick second
    /// click keeps it all selected. Once you are editing, clicks place the caret and a double-click picks a word.
    /// </summary>
    private void OnAddressMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!Address.IsKeyboardFocusWithin)
        {
            Address.Focus();
            Address.SelectAll();
            _addressFocusClickAt = Environment.TickCount64;
            e.Handled = true;
        }
        else if (e.ClickCount == 2 && Environment.TickCount64 - _addressFocusClickAt < 700)
        {
            Address.SelectAll();
            e.Handled = true;
        }
        else if (e.ClickCount >= 3)
        {
            Address.SelectAll();
            e.Handled = true;
        }
    }

    private ContextMenu AddressMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, string? keys, Action run, Func<bool>? enabled = null)
        {
            var m = new MenuItem { Header = header, InputGestureText = keys ?? "" };
            m.Click += (_, _) => run();
            menu.Opened += (_, _) => m.IsEnabled = enabled?.Invoke() ?? true;
            menu.Items.Add(m);
            return m;
        }
        Item("Cut", "Ctrl+X", () => Address.Cut(), () => Address.SelectionLength > 0);
        Item("Copy", "Ctrl+C", () => Address.Copy(), () => Address.SelectionLength > 0);
        Item("Paste", "Ctrl+V", () => Address.Paste(), () => Clipboard.ContainsText());
        Item("Paste and go", null, () =>
        {
            var text = Clipboard.GetText().Trim();
            if (text.Length == 0 || Active is not { } tab) return;
            if (TypedTarget(text) is { } target) { Navigate(tab, target); FocusPage(tab.View); }
        }, () => Clipboard.ContainsText());
        menu.Items.Add(new Separator());
        Item("Select all", "Ctrl+A", () => { Address.Focus(); Address.SelectAll(); });
        return menu;
    }

    private void OnAddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Back or Key.Delete) { _typed = true; _inlineArmed = false; } // deleting never brings the finished name back
        if (SuggestionKey(e.Key)) { e.Handled = true; return; }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Enter)
        {
            var typed = Address.Text.Trim();
            // Ctrl+Enter: "example" becomes www.example.com, as in other browsers.
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && typed.Length > 0 && !typed.Contains('.') && !typed.Contains(' ') && !typed.Contains('/'))
                typed = $"https://www.{typed}.com/";
            var target = TypedTarget(typed);
            if (target is not null && Active is { } tab)
            {
                // Alt+Enter: in a new tab, leaving this one as it is.
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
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
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (Active is { } tab) Address.Text = tab.Url;
            FocusPage(Active?.View);
            e.Handled = true;
        }
    }

    /// <summary>Where typed text goes: an address as it is, anything else to the search engine chosen in Settings.</summary>
    internal string? TypedTarget(string? typed) => SearchEngines.Resolve(typed, _settings);

    public void NavigateActive(string typed)
    {
        var target = TypedTarget(typed);
        if (target is not null && Active is { } tab) Navigate(tab, target);
    }

    private void AnimateOmni(bool focused)
    {
        // Signal: typing is shown by a 2 px outline in the text colour; the field keeps its tone.
        // Meniscus: the edge swells in (a faint rim first, then the full line) rather than popping on, and ebbs away quicker.
        Motion.Meniscus(OmniBorder, focused, (Color)FindResource("TextColor"));
    }

    private void SetLoadingBar(bool on)
    {
        if (on && _loadStory is null)
        {
            var slide = new DoubleAnimation(-180, Math.Max(ActualWidth, 800), TimeSpan.FromMilliseconds(1100)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(slide, LoadBar);
            Storyboard.SetTargetProperty(slide, new PropertyPath("(UIElement.RenderTransform).(TranslateTransform.X)"));
            _loadStory = new Storyboard();
            _loadStory.Children.Add(slide);
            _loadStory.Begin(this, true);
            LoadTrack.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
        }
        else if (!on && _loadStory is not null)
        {
            _loadStory.Stop(this);
            _loadStory = null;
            LoadTrack.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(280)));
        }
    }

    // A tab whose page engine has just gone (freed, or the engine restarting) has nothing to go back or reload: no error.
    private void OnBack(object sender, RoutedEventArgs e) { try { if (Active?.View?.CoreWebView2 is { CanGoBack: true } c) c.GoBack(); } catch (InvalidOperationException) { } }
    private void OnForward(object sender, RoutedEventArgs e) { try { if (Active?.View?.CoreWebView2 is { CanGoForward: true } c) c.GoForward(); } catch (InvalidOperationException) { } }

    private void OnReload(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Active?.View?.CoreWebView2 is not { } c) return;
            if (Active.IsLoading) c.Stop();
            else c.Reload();
        }
        catch (InvalidOperationException) { }
    }

    // ---- Keyboard ----

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, string> _tipNames = new();

    /// <summary>
    /// Menus and tips show the keys in effect: a menu's key (Tag "key:command") shows its first key, a tip (Tag
    /// "tip:command") its name with the key after it. Run at start and whenever the keys change in Settings.
    /// </summary>
    private void ApplyShortcutLabels()
    {
        void Walk(object node)
        {
            if (node is TextBlock { Tag: string k } text && k.StartsWith("key:", StringComparison.Ordinal)) text.Text = Shortcuts.Label(k[4..]);
            else if (node is FrameworkElement { Tag: string t } fe && t.StartsWith("tip:", StringComparison.Ordinal))
            {
                if (!_tipNames.TryGetValue(fe, out var name)) { name = fe.ToolTip as string ?? ""; _tipNames.Add(fe, name); }
                fe.ToolTip = Shortcuts.Tip(name, t[4..]);
            }
            if (node is DependencyObject d) foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
        }
        Walk(this);
        MenuMiniButton.ToolTip = "Puts the browser away behind the widget, exactly as it is" + (Shortcuts.Label("mini") is { Length: > 0 } m ? $" ({m} brings it back)" : "");
        _newTabButton.ToolTip = Shortcuts.Tip("New tab", "newtab");
        _refreshShortcutRows?.Invoke();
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
            case Key.Escape when mods == ModifierKeys.None && OverviewShowing && !_shredding: _ = ToggleOverviewAsync(); return true;
            case Key.Escape when mods == ModifierKeys.None && _extensionPopup is not null: CloseExtensionPopup(); return true;
            case Key.Escape when mods == ModifierKeys.None && _findPopup?.IsOpen == true: CloseFind(); return true;
            case Key.Escape when mods == ModifierKeys.None && _drawerOpen && Drawer.IsKeyboardFocusWithin: CloseDrawer(); return true;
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
            case "find": ShowFind(); return true;
            case "findnext" or "findprev":
                if (_findPopup?.IsOpen == true)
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
            case "history": ToggleDrawer("History", ShowHistory); return true;
            case "bookmarks": ToggleDrawer("Bookmarks", ShowBookmarks); return true;
            case "bookmarksbar": ToggleBookmarksBar(); return true;
            case "media": ToggleDrawer("Media", ShowMedia); return true;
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

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnStateChanged()
    {
        OnStateChangedDuringTrayHide(); // restored from the taskbar while minimizing to the tray: it stays
        // Background play off: minimizing the window pauses what its tabs play (not on its way to the tray: there music goes on).
        if (WindowState == WindowState.Minimized && !_settings.BackgroundPlay && !_trayHidePending)
            foreach (var t in _tabs.Where(t => t.IsPlayingAudio)) PauseMedia(t);
        MaxButton.Content = WindowState == WindowState.Maximized ? Glyph.Restore : Glyph.Maximize;
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, WindowState == WindowState.Maximized ? "Restore" : "Maximize");
        UpdateCaptionOverlay();
        // A maximized window with a custom frame overhangs the screen by its invisible border.
        // (Measured from Windows at the window's own scaling: a fixed 8 px cut the bar's top off at 125-150%.)
        // Only at its top: the left, right and bottom edges are Windows' own frame (NonClientFrameEdges), which keeps the window
        // resizable from just outside them, as other browsers are, and falls off the screen by itself when maximized.
        Frame.Margin = WindowState == WindowState.Maximized && !_fullscreen ? new Thickness(0, Native.MaximizedOverhang(this).Top, 0, 0) : new Thickness(0);
    }

    private void SetFullscreen(bool on, bool fromPage = false)
    {
        if (_fullscreen == on) return;
        _fullscreen = on;
        _fullscreenFromPage = on && fromPage;
        if (on)
        {
            _beforeFullscreen = WindowState;
            Frame.RowDefinitions[0].Height = new GridLength(0);
            Frame.RowDefinitions[1].Height = new GridLength(0);
            Frame.RowDefinitions[3].Height = new GridLength(0);
            ApplyReveal(_reveal); // no bar over the page in full screen
            Body.Margin = new Thickness(0);
            PageCard.Visibility = Visibility.Collapsed;
            Pages.Margin = new Thickness(0);
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            PageCard.Visibility = Visibility.Visible;
            Pages.Margin = new Thickness(1);
            ApplyTabSide(_settings.TabSide, animate: false);
            WindowState = _beforeFullscreen;
        }
        Native.RefreshFrame(new System.Windows.Interop.WindowInteropHelper(this).Handle); // full screen has no resize border
        OnStateChanged();
        foreach (var t in _tabs) if (t.View is { } v) RoundPage(v);
    }

    // ---- Menu ----

    private long _menuClosedAt;

    private void OnMenu(object sender, RoutedEventArgs e)
    {
        // A popup that stays open only while used closes on the mouse-down outside it, which for this button comes just before
        // its click: without this, a click meant to close the menu would open it again.
        if (!MenuPopup.IsOpen && Environment.TickCount64 - _menuClosedAt < 300) return;
        MenuPopup.IsOpen = !MenuPopup.IsOpen;
    }

    /// <summary>How many menu rows flowed in the last time the menu opened (0 with fewer animations; for the self-test).</summary>
    internal int MenuFlowed { get; private set; }

    internal void ShowMenu() => MenuPopup.IsOpen = true;
    internal void HideMenu() => MenuPopup.IsOpen = false;
    internal double MenuHeight => MenuCard.ActualHeight;
    internal string MemoryText => AllTabsText.Text;
    internal double TabStripWidth => Tabs.DesiredSize.Width;

    private void OnMenuOpened()
    {
        // Surface tension: from 96% with a fade, a hair past full size, and it settles (Motion.Settle; instant when reduced).
        Motion.Settle(MenuCard, MenuScale, 300);
        UpdateMenuZoomText();
        FillMenu();
        // Flow: the rows follow the card in, 18 ms apart and rising 6 px, the whole stagger capped at 200 ms.
        if (MenuScroll.Content is StackPanel rows) MenuFlowed = Motion.FlowChildren(rows, stepMs: 18, capMs: 200, drift: 6, durMs: 280, delayMs: 30);
    }

    private void OnMenuAllTabs(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; ShowAllTabs(); }

    /// <summary>Puts every hidden tab to sleep (the menu's and the Tabs panel's "Free now").</summary>
    internal Task FreeMemoryNowAsync() => FreeNowAsync();

    private async void OnMenuNewTab(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; await OpenTabAsync(null); }

    private async void OnMenuFreeNow(object sender, RoutedEventArgs e)
    {
        await FreeNowAsync();
        FillMenu();
    }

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

    /// <summary>
    /// The zoom the page is really shown at: the engine's own. The control's copy of it can be left behind when the engine
    /// changes it by itself (seen: the engine at 100% while the control still said 125%), and then a zoom put back by the
    /// control would be taken as already there.
    /// </summary>
    private static double ZoomOf(WebView2 view)
    {
        try { if (ControllerOf(view) is { } c) return c.ZoomFactor; } catch { /* the engine went */ }
        return view.ZoomFactor;
    }

    /// <summary>Sets the zoom on both the control and the engine (the control passes on only a change of its own copy).</summary>
    private void SetZoom(WebView2 view, double zoom)
    {
        _applyingZoom = true;
        try
        {
            view.ZoomFactor = zoom;
            if (ControllerOf(view) is { } c && Math.Abs(c.ZoomFactor - zoom) > 0.001) c.ZoomFactor = zoom;
        }
        catch { /* the engine went */ }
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
        if (Math.Abs(ZoomOf(view) - wanted) < 0.001 && Math.Abs(view.ZoomFactor - wanted) < 0.001) return;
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
        var pinnedBefore = _tabs.Count(t => t != tab && t.IsPinned);
        MoveTab(tab, pinnedBefore);
    }

    /// <summary>A dragged tab takes the place the mouse is over; pinned tabs stay in front of the others.</summary>
    private void DragTab(BrowserTab tab, Point at)
    {
        var vertical = Tabs.Orientation == Orientation.Vertical;
        var others = Tabs.Children.OfType<Controls.TabHeader>().Where(h => h.Tab != tab).ToList();
        var index = others.Count(h =>
        {
            var origin = h.TranslatePoint(new Point(0, 0), Tabs);
            return (vertical ? origin.Y + h.ActualHeight / 2 : origin.X + h.ActualWidth / 2) < (vertical ? at.Y : at.X);
        });
        var pinned = _tabs.Count(t => t != tab && t.IsPinned);
        index = tab.IsPinned ? Math.Min(index, pinned) : Math.Max(index, pinned);
        if (index == _tabs.IndexOf(tab)) return;
        MoveTab(tab, index);
        _headers[tab].KeepDragging();
        SaveSession();
    }

    /// <summary>
    /// A tab a page opened goes right after that page's tab (not at the end of the row), as in other browsers; several opened
    /// from the same page line up after it in the order they were opened.
    /// </summary>
    private void PlaceBeside(BrowserTab tab, BrowserTab? from)
    {
        if (from is null || from == tab || !_tabs.Contains(from)) return;
        tab.OpenedFrom = from;
        var index = _tabs.IndexOf(from) + 1;
        while (index < _tabs.Count && _tabs[index] != tab && _tabs[index].OpenedFrom == from) index++;
        index = Math.Max(index, _tabs.Count(t => t.IsPinned)); // never among the pinned tabs
        if (index < _tabs.IndexOf(tab)) MoveTab(tab, index);
    }

    private void MoveTab(BrowserTab tab, int index)
    {
        var from = _tabs.IndexOf(tab);
        if (from < 0 || from == index || !_headers.TryGetValue(tab, out var header)) return;
        _tabs.RemoveAt(from);
        _tabs.Insert(Math.Clamp(index, 0, _tabs.Count), tab);
        Tabs.Children.Remove(header);
        Tabs.Children.Insert(Math.Clamp(index, 0, Tabs.Children.Count - 1), header);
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
        if (dialog.ShowDialog(this) != true) return;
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

    internal void OpenDroppedForTest(params string[] paths) => OpenDropped(paths.Select(p => new Uri(p).AbsoluteUri).ToList());

    private void OnMenuOpenFile(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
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
        if (MenuZoomText is null) return;
        var z = Active?.View is { } zoomed ? ZoomOf(zoomed) : 1.0;
        var text = $"{Math.Round(z * 100):0}%";
        var was = MenuZoomText.Text;
        MenuZoomText.Text = text;
        // The zoom figure ticks: a new number rolls in from below when it grows, from above when it shrinks (220 ms).
        if (MenuPopup.IsOpen && was != text && int.TryParse(was.TrimEnd('%'), out var before))
            Motion.Flow([MenuZoomText], drift: Math.Round(z * 100) > before ? 5 : -5, durMs: 220);
    }

    private void OnMenuZoomIn(object sender, RoutedEventArgs e) => ZoomActive(1.15);
    private void OnMenuZoomOut(object sender, RoutedEventArgs e) => ZoomActive(1.0 / 1.15);
    private void OnMenuZoomReset(object sender, MouseButtonEventArgs e) => ResetZoomActive();
    private void OnMenuFullscreen(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        SetFullscreen(!_fullscreen);
    }
    private void OnMenuPrint(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        PrintActive();
    }
    private void OnMenuFind(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        ShowFind();
    }
    private void OnMenuDevTools(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        OpenDevTools();
    }
    private void OnMenuGrabber(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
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
