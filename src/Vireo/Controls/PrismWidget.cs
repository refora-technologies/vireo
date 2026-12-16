using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// The Prism widget (from the Prism / GoogleAP app), now part of Vireo: a small see-through window with your Google profile,
/// a search box and your Google apps. Its page is Prism's own (Assets/prism: widget.html, widget.css, widget.js, apps.js),
/// unchanged; bridge.js gives it the window.prism engine it had in Electron, answered here. It shares the browser's engine and
/// sign-in, so the profile is whoever is signed in to Google in Vireo, and every app opens as a Vireo tab.
/// Alt+G (anywhere in Windows), the toolbar's Prism button or "Vireo.exe --widget" shows it.
/// </summary>
internal sealed partial class PrismWidget : Window
{
    private const string Host = "vireo.test";
    private static PrismWidget? s_one;
    private static DateTime s_hiddenByFocus = DateTime.MinValue;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly WebView2 _view = new() { DefaultBackgroundColor = System.Drawing.Color.Transparent };
    private readonly DispatcherTimer _appsTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private JsonObject _prefs;
    /// <summary>The corner of its screen Apps belongs to, and that corner's point (pixels): it grows and shrinks around it (Services/WidgetPlacement.cs).</summary>
    private (int X, int Y)? _anchor;
    private ScreenCorner _corner = ScreenCorner.TopRight;
    private bool _placing; // Vireo moving it (not the person): its corner stays as it was
    private string _openApps = "";
    private bool _syncing;
    /// <summary>The widget's page has drawn its first frame (until then the window is kept out of sight, never a grey box).</summary>
    private readonly TaskCompletionSource _pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Waits (at most <paramref name="ms"/>) for the widget to show its page: mini mode shrinks into the real widget.</summary>
    internal static Task ReadyAsync(int ms) => s_one is { } w && !w._pageReady.Task.IsCompleted ? Task.WhenAny(w._pageReady.Task, Task.Delay(ms)) : Task.CompletedTask;

    /// <summary>
    /// The profile whose apps Apps shows. Apps is one window for all profiles; it shows one at a time, the one shown last
    /// (Settings.AppsProfile) unless Vireo was started for a profile by name.
    /// </summary>
    internal static Core.ProfileContext Shown { get; set; } = FirstShown();

    /// <summary>The profile whose page engine runs Apps' own page (the profile shown when it opened).</summary>
    internal static Core.ProfileContext? PageProfile { get; private set; }

    private static Core.ProfileContext FirstShown()
    {
        if (App.StartProfileNamed) return Core.ProfileContext.Get(App.StartProfileId);
        try
        {
            var last = Vireo.MainWindow.SettingsNow.AppsProfile;
            if (last.Length > 0 && Profiles.All().Any(p => p.Id == last)) return Core.ProfileContext.Get(last);
        }
        catch { /* the first profile */ }
        return Core.ProfileContext.Get(App.StartProfileId);
    }

    /// <summary>The profiles as Apps' profile bar shows them: colour, name, how many apps, and whether something is open.</summary>
    private static JsonObject ProfilesJson()
    {
        var list = new JsonArray();
        foreach (var p in Profiles.All())
        {
            var ctx = Core.ProfileContext.Loaded.FirstOrDefault(c => c.Id == p.Id);
            var apps = (ctx ?? Core.ProfileContext.Get(p.Id)).Apps.All().Count(a => a.Installed);
            var windows = Vireo.MainWindow.NormalWindows.Count(w => w.Profile.Id == p.Id);
            list.Add(new JsonObject
            {
                ["id"] = p.Id, ["name"] = p.Name, ["color"] = p.Color,
                ["initial"] = p.Name.Trim().Length > 0 ? p.Name.Trim()[..1].ToUpperInvariant() : "?",
                ["apps"] = apps,
                ["status"] = p.Id == Shown.Id ? "Shown now" : windows > 0 ? (windows == 1 ? "1 window open" : $"{windows} windows open") : "Not open",
            });
        }
        return new JsonObject { ["shown"] = Shown.Id, ["list"] = list };
    }

    /// <summary>Apps shows another profile's apps (Ctrl+1..9, the profile bar, the list): remembered for next time.</summary>
    internal static void ShowProfile(string id)
    {
        if (Profiles.All().All(p => p.Id != id) || id == Shown.Id) return;
        Shown = Core.ProfileContext.Get(id);
        var s = Vireo.MainWindow.SettingsNow;
        s.AppsProfile = id;
        s.Commit();
        if (s_one is not { } w) return;
        w.Post(new JsonObject { ["event"] = "profiles", ["data"] = ProfilesJson() });
        w.Post(new JsonObject { ["event"] = "userApps", ["data"] = UserAppsJson() });
        w.Post(new JsonObject { ["event"] = "openApps", ["data"] = new JsonArray(OpenAppIds().Select(x => (JsonNode)x!).ToArray()) });
        // Its own Google account (or none): never the one of the profile shown before.
        w.Post(new JsonObject { ["event"] = "profile", ["data"] = w.AccountOf(id)?.DeepClone() });
        _ = w.RefreshProfileAsync(force: false);
    }

    /// <summary>Apps' own choices (icon size, names, favourites...): kept with the first profile, the same for every profile.</summary>
    private static string PrefsPath => Path.Combine(Core.ProfileContext.Default.Folder, "prism-widget.json");

    /// <summary>Shows the widget (made the first time), or hides it when it is already in front.</summary>
    public static void Toggle()
    {
        // The widget hid itself a moment ago because this very click (the toolbar button) took the focus from it: that click
        // meant "close it", not "open it again".
        if (DateTime.UtcNow - s_hiddenByFocus < TimeSpan.FromMilliseconds(400)) return;
        if (s_one is { IsVisible: true, _hiding: false } w && w.IsActive) // one fading out counts as gone: Alt+G brings it back
        {
            if (Vireo.MainWindow.Parked) Vireo.MainWindow.WidgetClosedInMini(); // mini mode: Vireo goes to the tray
            else w.SoftHide();
            return;
        }
        ShowWidget();
    }

    public static void ShowWidget() => ShowWidget(quiet: false);

    /// <summary>
    /// Shows the widget. <paramref name="quiet"/> (starting with Windows): it appears without taking the keyboard or coming in
    /// front of what the person is doing.
    /// </summary>
    public static void ShowWidget(bool quiet)
    {
        s_one ??= new PrismWidget();
        s_one._freeTimer?.Stop();
        // Appearing (or brought back while fading out): it fades in as its page settles. Already showing: it just comes forward.
        var appearing = !s_one.IsVisible || s_one._hiding;
        if (quiet)
        {
            s_one.ShowActivated = false;
            s_one.Show();
            s_one.ShowActivated = true;
            if (appearing && s_one._pageReady.Task.IsCompleted) s_one.Enter();
            return;
        }
        s_one.Show();
        if (appearing && s_one._pageReady.Task.IsCompleted) s_one.Enter(); // the first time, once its page has drawn (below)
        if (s_one.WindowState == WindowState.Minimized) s_one.WindowState = WindowState.Normal;
        var top = s_one.Topmost;
        s_one.Topmost = true; // Windows only lets a window come forward by itself this way
        s_one.Activate();
        s_one.Topmost = top;
        FollowBrowser(Vireo.MainWindow.LastActive);
        _ = s_one.RefreshProfileAsync(force: false);
    }

    private PrismWidget()
    {
        _prefs = LoadPrefs();
        Title = "Vireo apps";
        // Its own icon (the coloured grid), on its taskbar button and when pinned; an older pinned shortcut gets it too (once a run).
        try { if (File.Exists(AppsIcon)) Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(AppsIcon)); } catch { /* Vireo's icon */ }
        if (!s_shortcutsRefreshed && !Vireo.MainWindow.SelfTesting) { s_shortcutsRefreshed = true; RefreshAppsShortcuts(); }
        Width = 380;
        Height = 560;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = _prefs["widgetAlwaysOnTop"]?.GetValue<bool>() == true;
        Background = (System.Windows.Media.Brush)FindResource("Bg");
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(0), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0) });
        Content = _view;
        SourceInitialized += (_, _) =>
        {
            Native.StyleWindow(this);
            { var me = new WindowInteropHelper(this).Handle; if (GetWindowLongPtr(me, GWLP_HWNDPARENT) == 0) SetWindowLongPtr(me, GWLP_HWNDPARENT, HiddenOwner()); }
            PlaceOnScreen(); // in screen pixels, once it has a window (before it is seen)
            // Acrylic, as Prism had: the desktop shows softly through the widget.
            if (Native.UseMica(this, Native.Backdrop.Acrylic)) Background = System.Windows.Media.Brushes.Transparent;
            // The first show of a session: out of sight until the page has drawn (the engine takes a moment to start), so the
            // widget never appears as an empty grey panel. Never longer than a few seconds, whatever happens.
            if (!_pageReady.Task.IsCompleted)
            {
                Native.Cloak(this, true);
                _ = Task.WhenAny(_pageReady.Task, Task.Delay(3000)).ContinueWith(_ => Dispatcher.BeginInvoke(async () =>
                {
                    // Seen at last: its content fades in (the page is told first, and is in its starting place when seen).
                    if (IsVisible && !Instant) { Enter(); await Task.Delay(50); }
                    Native.Cloak(this, false);
                }));
            }
        };
        Loaded += async (_, _) => await StartAsync();
        LocationChanged += (_, _) =>
        {
            // Where it was moved to, in screen pixels (Windows' units changed with each screen's scaling), and the corner of
            // its screen it now belongs to.
            if (_placing || !IsVisible) return;
            var hwnd = new WindowInteropHelper(this).Handle;
            if (!Native.TryWindowRect(hwnd, out var r)) return;
            _prefs.Remove("widgetPos");
            _prefs["widgetPx"] = new JsonArray(r.Left, r.Top);
            if (Native.ScreenOf(hwnd) is { } screen)
            {
                var now = new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                _corner = WidgetPlacement.CornerOf(now, screen.Work);
                _anchor = WidgetPlacement.AnchorOf(now, _corner);
                _prefs["widgetAnchor"] = new JsonArray(_anchor.Value.X, _anchor.Value.Y, (int)_corner);
            }
            SavePrefsSoon();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && Vireo.MainWindow.SelfTesting) Native.KeepOnTestScreen(this); // a test run stays on its own screen
            if (IsVisible) { _appsTimer.Start(); PushOpenApps(); PushNowPlaying(); } else { _appsTimer.Stop(); StopLevels(); }
            // Remembered: the widget comes back at the next start only if it was showing (never noted while Vireo closes).
            if (!_closing && !Vireo.MainWindow.EndingSession && !Vireo.MainWindow.Leaving && _prefs["wasVisible"]?.GetValue<bool>() != IsVisible)
            {
                _prefs["wasVisible"] = IsVisible;
                SavePrefsSoon();
            }
        };
        _appsTimer.Tick += (_, _) => { PushOpenApps(); PushNowPlaying(); };
        // Browser mode: the widget is a quick panel over the browser and goes when you go back to the browser (or open an app),
        // unless it is pinned ("Keep with the browser": both stay open). In mini mode it is all there is, so it always stays.
        // Apps is a window of its own: it stays open while you use the browser or anything else, and when the browser closes.
        // It goes only when you close it (its X, Alt+G or the toolbar button). (Spectra hid it on every click elsewhere.)
        // Closing only hides it (it comes back with Alt+G); it really closes with the last browser window. It never brings the
        // browser back: in mini mode Vireo goes to the tray.
        Closing += (_, e) => { if (_closing || Vireo.MainWindow.EndingSession) return; e.Cancel = true; PutAway(); };
    }

    private bool _closing;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint value);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);
    private const int GWLP_HWNDPARENT = -8;

    /// <summary>
    /// Pinned, the widget rides above the browser window it is used with (owned by it, the way Windows keeps a tool window over
    /// its main window): it never sinks behind a maximized browser, yet does not float over other programs. When the browser
    /// is minimized it lets go first and stays on screen. Unpinned or in mini mode it stands on its own.
    /// </summary>
    internal static void FollowBrowser(Vireo.MainWindow? browser)
    {
        if (s_one is not { } w) return;
        var me = new WindowInteropHelper(w).Handle;
        if (me == 0) return;
        nint owner = HiddenOwner();
        if (browser is not null && KeepBoth && !Vireo.MainWindow.Parked && browser.IsVisible && w.IsVisible)
            owner = browser.Handle;
        if (GetWindowLongPtr(me, GWLP_HWNDPARENT) != owner) SetWindowLongPtr(me, GWLP_HWNDPARENT, owner);
    }

    /// <summary>A browser window is closing or going away: the widget lets go of it first (Windows would take it down too).</summary>
    internal static void LetGoOf(Vireo.MainWindow browser)
    {
        if (s_one is not { } w) return;
        var me = new WindowInteropHelper(w).Handle;
        if (me != 0 && GetWindowLongPtr(me, GWLP_HWNDPARENT) == browser.Handle) SetWindowLongPtr(me, GWLP_HWNDPARENT, HiddenOwner());
    }

    private static System.Windows.Interop.HwndSource? s_hiddenOwner;
    /// <summary>
    /// A window that is never shown, owning Apps whenever no browser does: an owned window gets no taskbar button, so Apps
    /// never shows on the taskbar as a running app (an owner of 0 would put it there).
    /// </summary>
    private static nint HiddenOwner()
    {
        s_hiddenOwner ??= new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Vireo apps")
        {
            Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80, // a hidden tool pop-up
        });
        return s_hiddenOwner.Handle;
    }

    /// <summary>Pinned: the widget stays open beside the browser (both at once). Off: browser mode is the browser alone.</summary>
    public static bool KeepBoth => (s_one?._prefs ?? LoadPrefs())["keepBoth"]?.GetValue<bool>() == true;

    /// <summary>
    /// The widget goes away. In browser mode only the widget hides (the browser is untouched); in mini mode Vireo goes to the
    /// tray, the browser staying put away (its music carries on). Closing never swaps the widget for the browser.
    /// </summary>
    private void PutAway()
    {
        if (Vireo.MainWindow.Parked) { Vireo.MainWindow.WidgetClosedInMini(); return; }
        SoftHide();
        if (!KeepReady) FreeSoon(TimeSpan.FromMilliseconds(400)); // gone from the screen first, then its memory
    }

    /// <summary>"When you close Apps": keep it ready (it opens at once) instead of freeing its memory (the default).</summary>
    internal static bool KeepReady => Vireo.MainWindow.SettingsNow.AppsCloseAction == "ready";

    /// <summary>
    /// It was on screen a moment ago and hid only because the click went to the browser (its close button, say). Closing the
    /// browser then must not take Apps with it: it comes back.
    /// </summary>
    internal static bool HiddenByClickJustNow => s_one is not null && !IsShowing && DateTime.UtcNow - s_hiddenByFocus < TimeSpan.FromSeconds(3);

    /// <summary>For tests: the popup window and its page.</summary>
    internal static Window? WindowForTest => s_one;
    internal static Microsoft.Web.WebView2.Core.CoreWebView2? PageForTest => Page;
    /// <summary>The popup's page, once it has one (Settings changes reach it: smooth scrolling).</summary>
    internal static Microsoft.Web.WebView2.Core.CoreWebView2? Page => s_one?._view.CoreWebView2;
    internal static bool PageReadyForTest => s_one?._pageReady.Task.IsCompleted == true;

    /// <summary>The popup exists (open or hidden): it holds the page engine.</summary>
    internal static bool IsAlive => s_one is not null;

    private DispatcherTimer? _freeTimer;

    /// <summary>Out of sight for <paramref name="after"/> (and not shown again meanwhile): its window and page go, and the engine with them if nothing else uses it.</summary>
    private void FreeSoon(TimeSpan after)
    {
        _freeTimer?.Stop();
        _freeTimer = new DispatcherTimer { Interval = after };
        _freeTimer.Tick += (_, _) =>
        {
            _freeTimer?.Stop();
            if (s_one != this || IsShowing || KeepBoth || Vireo.MainWindow.Parked) return;
            CloseForGood();
            Vireo.MainWindow.AppsPopupFreed();
        };
        _freeTimer.Start();
    }

    /// <summary>The last browser window closed: the widget goes too (it runs on that window's engine), so Vireo can end.</summary>
    public static void CloseForGood()
    {
        if (s_one is not { } w) return;
        s_one = null;
        w._closing = true;
        w._appsTimer.Stop();
        if (w._saveSoon is { IsEnabled: true }) { w._saveSoon.Stop(); w.SavePrefs(); } // a move just made is kept
        w._freeTimer?.Stop();
        w.Close();
        // The page view goes with the window (WPF does not dispose it): its process ends and the memory goes back.
        try { w._view.Dispose(); } catch { /* already gone */ }
    }

    /// <summary>
    /// The page engine failed. Its page alone: it loads again. The whole engine (it crashed, or was ended): this popup can
    /// never draw again, so it goes, and comes back on the new engine if it was showing (otherwise the next Alt+G makes it).
    /// </summary>
    private void OnProcessFailed(CoreWebView2ProcessFailedKind kind)
    {
        if (_closing || s_one != this) return;
        if (kind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            try { _view.CoreWebView2?.Reload(); return; } catch { /* the engine went with it: as below */ }
        }
        else if (kind != CoreWebView2ProcessFailedKind.BrowserProcessExited) return; // a frame or a helper: the page goes on
        var showing = IsVisible && !_hiding;
        Vireo.MainWindow.ForgetEngine(_engine);
        CloseForGood();
        if (showing) Dispatcher.BeginInvoke(() => ShowWidget(quiet: true), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>What the grid shows: "all" (every app, the default) or "favs" (favourites and installed sites).</summary>
    internal static string Home => ((s_one?._prefs ?? LoadPrefs())["lumaWidget"] as JsonObject)?["home"]?.GetValue<string>() == "favs" ? "favs" : "all";

    /// <summary>Chosen in the welcome (or elsewhere outside the popup): saved, and an open popup follows at once.</summary>
    internal static void SetHome(string home)
    {
        var prefs = s_one?._prefs ?? LoadPrefs();
        var ui = prefs["lumaWidget"] as JsonObject ?? new JsonObject();
        ui["home"] = home == "favs" ? "favs" : "all";
        prefs["lumaWidget"] = ui;
        if (s_one is { } w) { w.SavePrefs(); w.Post(new JsonObject { ["event"] = "prefs", ["data"] = new JsonObject { ["lumaWidget"] = ui.DeepClone() } }); }
        else SaveTo(prefs);
    }

    private static void SaveTo(JsonObject prefs)
    {
        try { File.WriteAllText(PrefsPath, prefs.ToJsonString(new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { App.Log("Apps prefs", ex); }
    }

    /// <summary>The widget was showing when Vireo last closed (it comes back at the next start).</summary>
    public static bool WasVisible => (s_one?._prefs ?? LoadPrefs())["wasVisible"]?.GetValue<bool>() == true;

    /// <summary>On screen (one fading out counts as gone already).</summary>
    public static bool IsShowing => s_one is { IsVisible: true, _hiding: false };

    /// <summary>Where the widget is on the screen, in pixels (for the move into mini mode); null when it is not showing.</summary>
    internal static PixelRect? ScreenRect => s_one is { IsVisible: true } w ? Native.PixelBounds(new WindowInteropHelper(w).Handle) : null;

    /// <summary>Hides the widget, softly (at once while the move to or from mini mode runs its own picture).</summary>
    internal static void HideWidget() => s_one?.SoftHide();

    /// <summary>Saves where the widget is now (Windows is ending the session).</summary>
    internal static void SaveNow() => s_one?.SavePrefs();

    // ---- Now playing (Prism's mini player) ----

    private string _nowPlaying = "";
    private bool _askingNowPlaying;

    /// <summary>
    /// The tab playing sound while the widget shows (mostly in mini mode, the browser put away): its site and icon, and what
    /// the page tells the system about what it plays (title, artist, picture, where it is in it, previous and next), with
    /// pause and play. Asked again every 2 seconds while the widget shows.
    /// </summary>
    private async void PushNowPlaying()
    {
        if (_askingNowPlaying) return;
        JsonObject? data = null;
        _askingNowPlaying = true;
        try
        {
            // The first playing tab whose page shows real media (a call's or a game's sound is passed over, and the next
            // playing tab is asked): each answer is kept on the tab, so a passed-over one is not asked again for a while.
            for (var tries = 0; tries < 6 && data is null && Vireo.MainWindow.NowPlaying() is { } now; tries++)
            {
                var tab = now.Tab;
                JsonObject? page = null;
                if (tab.View?.CoreWebView2 is { } core)
                {
                    try { page = JsonNode.Parse(await Vireo.MainWindow.EvaluateQuietlyAsync(core, Vireo.MainWindow.NowPlayingScript)) as JsonObject; }
                    catch (Exception e) when (e is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the page went away */ }
                    if (now.Playing && page?["kind"]?.GetValue<string>() is { } said && NowPlayingRules.Parse(said) is { } kind)
                    {
                        tab.SoundKind = kind;
                        tab.SoundKindAt = DateTime.UtcNow;
                        if (kind is NowPlayingRules.Sound.Call or NowPlayingRules.Sound.Other) continue;
                    }
                }
                data = new JsonObject
                {
                    ["title"] = tab.DisplayTitle,
                    ["host"] = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host : "",
                    ["playing"] = now.Playing,
                    ["muted"] = tab.IsMuted,
                    ["icon"] = Vireo.MainWindow.IconUrl(tab.Favicon),
                    ["app"] = Vireo.MainWindow.AppNameOf(tab), // where it plays: an app's window by name, else a browser tab
                };
                if (page is not null) { page.Remove("kind"); data["page"] = page; }
            }
        }
        finally { _askingNowPlaying = false; }
        FollowSound(data);
        var key = data?.ToJsonString() ?? "";
        if (key == _nowPlaying) return;
        _nowPlaying = key;
        Post(new JsonObject { ["event"] = "nowPlaying", ["data"] = data });
    }

    // ---- The bars: what plays, measured in its own page (Services/PageLevels.cs), else the volume mixer's meter ----

    private SoundMeter? _meter;
    private uint _meterFor;
    private Models.BrowserTab? _levelsTab;
    private bool _pageLevels;
    private long _levelsPosted;

    /// <summary>Levels posted to the page since Vireo started (for the self-test).</summary>
    internal static long LevelsPosted => s_one?._levelsPosted ?? 0;

    /// <summary>The newest levels (for the self-test: which band is loudest).</summary>
    internal static float[]? LastLevels { get; private set; }

    /// <summary>Where the bars' levels come from now: "page", "mixer" or "none" (for the self-test).</summary>
    internal static string LevelsSource => s_one is not { } w ? "none" : w._pageLevels ? "page" : w._meter is not null ? "mixer" : "none";

    /// <summary>For the self-test: the page is taken as unable to measure, so the volume mixer's meter is used.</summary>
    internal static bool PageLevelsOffForTest;

    /// <summary>Why the mixer's meter could not be read, if it could not (for the self-test).</summary>
    internal static string? MeterProblem => SoundMeter.LastError;

    /// <summary>
    /// Levels are measured only while bars can show (the Island's pill, or an open player with bars), Apps is on screen and
    /// something plays out loud; asked again every 2 seconds (the page stops by itself when no longer asked). The page
    /// measures its own sound; where it cannot, the volume mixer's meter for Vireo's page engine is read. Never the
    /// microphone, and nothing is recorded.
    /// </summary>
    private async void FollowSound(JsonObject? data)
    {
        Models.BrowserTab? tab = null;
        CoreWebView2? core = null;
        uint pid = 0;
        if (data?["playing"]?.GetValue<bool>() == true && data["muted"]?.GetValue<bool>() != true && IsVisible && !_hiding
            && NowPlayingStyles.ShowsBars(Vireo.MainWindow.AppsNowPlayingStyle, Vireo.MainWindow.AppsNowPlaying) && Vireo.MainWindow.NowPlaying() is { } now)
            try { tab = now.Tab; core = tab.View?.CoreWebView2; pid = core?.BrowserProcessId ?? 0; } catch { core = null; /* the page went away */ }
        if (core is null) { StopLevels(); return; }
        if (_levelsTab is { } old && old != tab) StopPage(old);
        _levelsTab = tab;
        string answer;
        try { answer = PageLevels.Answer(await Vireo.MainWindow.EvaluateQuietlyAsync(core, PageLevels.Start)); }
        catch { answer = "failed"; }
        if (_levelsTab != tab) return; // something else plays now
        if (PageLevelsOffForTest) answer = "blocked";
        // "On", but nothing comes (the page may not start its own sound until it has been clicked): the mixer's meter moves
        // the bars meanwhile, and the page takes over again as soon as its levels come.
        var at = DateTime.UtcNow;
        if (answer == "on")
        {
            if (_pageSince == default) _pageSince = at;
            if (at - _pageLevelsAt > TimeSpan.FromSeconds(1.5) && at - _pageSince > TimeSpan.FromSeconds(1.2)) answer = "silent";
        }
        else _pageSince = default;
        _pageLevels = answer == "on";
        if (_pageLevels) { StopMeter(); return; }
        if (answer == "none" || pid == 0) { StopMeter(); return; } // nothing audible in the page right now
        if (_meterFor == pid && _meter is not null) return;
        StopMeter();
        _meterFor = pid;
        _meter = new SoundMeter(pid, levels => Dispatcher.BeginInvoke(() => { if (_meter is not null && !_pageLevels) PostLevels(levels); }));
    }

    /// <summary>A levels message from a page: heard only from the tab Vireo asked, while it measures there.</summary>
    internal static void FromPage(Models.BrowserTab tab, System.Text.Json.JsonElement root)
    {
        if (s_one is not { } w || w._levelsTab != tab || !w.IsVisible) return;
        w._pageLevelsAt = DateTime.UtcNow; // the page's levels come (the next check hands the bars back to it)
        if (!w._pageLevels) return;
        if (root.TryGetProperty("b", out var b) && PageLevels.Clean(b) is { } levels) w.PostLevels(levels);
    }

    private void PostLevels(float[] levels)
    {
        var arr = new JsonArray();
        foreach (var l in levels) arr.Add(Math.Round(l, 1));
        _levelsPosted++;
        LastLevels = levels;
        Post(new JsonObject { ["event"] = "levels", ["data"] = arr });
    }

    private DateTime _pageLevelsAt, _pageSince;

    private void StopLevels()
    {
        _pageSince = default;
        StopMeter();
        if (_levelsTab is { } tab) StopPage(tab);
        _levelsTab = null;
        _pageLevels = false;
    }

    private static void StopPage(Models.BrowserTab tab)
    {
        try { if (tab.View?.CoreWebView2 is { } c) _ = Vireo.MainWindow.EvaluateQuietlyAsync(c, PageLevels.Stop); } catch { /* gone */ }
    }

    private void StopMeter()
    {
        var m = _meter;
        _meter = null;
        _meterFor = 0;
        if (m is not null) _ = Task.Run(m.Dispose); // never waits on the window's thread
    }

    /// <summary>"Now playing in Apps" changed (in Settings or the options): the page follows at once, and the meter.</summary>
    internal static void NowPlayingLookChanged()
    {
        if (s_one is not { } w) return;
        w.Post(new JsonObject { ["event"] = "prefs", ["data"] = new JsonObject { ["nowPlayingLook"] = Vireo.MainWindow.AppsNowPlaying, ["nowPlayingStyle"] = Vireo.MainWindow.AppsNowPlayingStyle } });
        w._nowPlaying = ""; // asked again, so the meter starts or stops
        w.PushNowPlaying();
    }

    /// <summary>
    /// Where it opens, in screen pixels: where it was last moved to, if that is still on a screen; else at the top right of
    /// the work area of the screen the pointer is on (the toolbar's button, the taskbar or the tray was just used there), at
    /// that screen's scaling. Moved twice, as the tray downloader is: onto its screen, then exactly in place.
    /// </summary>
    private void PlaceOnScreen()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var screens = Native.Screens();
        if (screens.Count == 0) return;
        PixelRect r;
        if (_prefs["widgetAnchor"] is JsonArray { Count: 3 } a && a[0]?.GetValue<int>() is int ax && a[1]?.GetValue<int>() is int ay
            && a[2]?.GetValue<int>() is int ac && ac is >= 0 and <= 3
            && screens.FirstOrDefault(s => ax >= s.Work.X - 1 && ax <= s.Work.Right + 1 && ay >= s.Work.Y - 1 && ay <= s.Work.Bottom + 1) is { } home)
        {
            // Its corner, as it was put: its size now grows from there.
            var scale = Math.Max(96, home.Dpi) / 96.0;
            _anchor = (ax, ay);
            _corner = (ScreenCorner)ac;
            r = WidgetPlacement.Place(_anchor.Value, _corner, (int)Math.Round(Width * scale), (int)Math.Round(Height * scale), home.Work);
        }
        else if (_prefs["widgetPx"] is JsonArray { Count: 2 } p && p[0]?.GetValue<int>() is int x && p[1]?.GetValue<int>() is int y
            && screens.FirstOrDefault(s => x + 40 >= s.Work.X && x + 40 < s.Work.Right && y + 20 >= s.Work.Y && y + 20 < s.Work.Bottom) is { } was)
        {
            var scale = Math.Max(96, was.Dpi) / 96.0;
            int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale);
            r = new PixelRect(Math.Clamp(x, was.Work.X, Math.Max(was.Work.X, was.Work.Right - w)), Math.Clamp(y, was.Work.Y, Math.Max(was.Work.Y, was.Work.Bottom - h)), w, h);
        }
        else
        {
            Vireo.Host.Win32.GetCursorPos(out var pt);
            // Opened from a browser window's toolbar (that window in front): its screen. From the taskbar or the tray: the
            // pointer's.
            var front = Vireo.Host.Win32.GetForegroundWindow();
            var on = (Vireo.MainWindow.LastActive is { } browser && front != IntPtr.Zero && browser.Handle == front ? Native.ScreenOf(front) : null)
                ?? TrayPlacement.ScreenOf(null, (pt.X, pt.Y), screens)!;
            var scale = Math.Max(96, on.Dpi) / 96.0;
            int w = (int)Math.Round(Width * scale), h = (int)Math.Round(Height * scale), m = (int)Math.Round(16 * scale);
            r = new PixelRect(on.Work.Right - m - w, on.Work.Y + m, w, h);
        }
        _placing = true;
        try
        {
            Native.PlaceWindow(hwnd, r.X, r.Y, r.Width, r.Height);
            Native.PlaceWindow(hwnd, r.X, r.Y, r.Width, r.Height);
        }
        finally { _placing = false; }
        if (_anchor is null && Native.ScreenOf(hwnd) is { } placed)
        {
            _corner = WidgetPlacement.CornerOf(r, placed.Work);
            _anchor = WidgetPlacement.AnchorOf(r, _corner);
        }
    }

    /// <summary>
    /// The new size the page asked for (its options, a longer list), around the corner Apps belongs to: put at the bottom
    /// right it grows upward, and shrinking brings it back exactly where it was. Inside its own screen's work area.
    /// </summary>
    private void FitTo(double width, double height)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var screen = hwnd == IntPtr.Zero ? null : Native.ScreenOf(hwnd);
        var areaHeight = screen is null ? SystemParameters.WorkArea.Height : screen.Work.Height / dpi.DpiScaleY;
        var w = Math.Clamp(width, 240, 720);
        var h = Math.Clamp(height, 200, Math.Max(200, areaHeight - 32));
        if (screen is null || !Native.TryWindowRect(hwnd, out var now)) { Width = w; Height = h; return; }
        var current = new PixelRect(now.Left, now.Top, now.Right - now.Left, now.Bottom - now.Top);
        if (_anchor is null)
        {
            _corner = WidgetPlacement.CornerOf(current, screen.Work);
            _anchor = WidgetPlacement.AnchorOf(current, _corner);
        }
        var r = WidgetPlacement.Place(_anchor.Value, _corner, (int)Math.Round(w * dpi.DpiScaleX), (int)Math.Round(h * dpi.DpiScaleY), screen.Work);
        _placing = true;
        try
        {
            Width = w; Height = h;
            Native.PlaceWindow(hwnd, r.X, r.Y, r.Width, r.Height);
        }
        finally { _placing = false; }
    }

    /// <summary>For the self-test: the widget's place in pixels.</summary>
    internal static PixelRect? RectForTest => s_one is { } w && Native.TryWindowRect(new WindowInteropHelper(w).Handle, out var r)
        ? new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;

    /// <summary>For the self-test: put where a person would drop it (its corner is worked out from there).</summary>
    internal static void MoveForTest(int x, int y)
    {
        if (s_one is not { } w) return;
        var hwnd = new WindowInteropHelper(w).Handle;
        if (!Native.TryWindowRect(hwnd, out var r)) return;
        Native.PlaceWindow(hwnd, x, y, r.Right - r.Left, r.Bottom - r.Top); // LocationChanged notes its corner, as after a drag
    }

    private CoreWebView2Environment? _engine;

    private async Task StartAsync()
    {
        // The engine the browser shares, started now if nothing else has (the popup works with no browser window open).
        PageProfile = Shown;
        var env = _engine = await Vireo.MainWindow.SharedEnvironmentAsync();
        if (_closing) return;
        await _view.EnsureCoreWebView2Async(env);
        Vireo.MainWindow.TellVisibilityWhenAnswering(_view); // shown and hidden without waiting on the engine, never after it went
        Vireo.MainWindow.NoteEngineProcess(PageProfile ?? Shown, _view.CoreWebView2);
        if (Vireo.MainWindow.ScrollbarsHidden) _ = _view.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(Vireo.MainWindow.NoScrollbarsScript);
        var core = _view.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
        await Vireo.MainWindow.SmoothScrollInAsync(core); // its list of apps glides with the wheel, as pages do
        if (_closing) return;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, e) => Dispatcher.InvokeAsync(() => OnProcessFailed(e.ProcessFailedKind));
        // A link that tries to open inside the widget goes to the browser instead.
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenInBrowser(e.Uri); };
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Host == Host) return;
            e.Cancel = true;
            OpenInBrowser(e.Uri);
        };
        core.NavigationCompleted += async (_, _) =>
        {
            if (_pageReady.Task.IsCompleted) return;
            await Task.Delay(90); // its first frame (fonts and icons are local)
            _pageReady.TrySetResult();
        };
        core.Navigate($"https://{Host}/prism/widget.html");
    }

    // ---- The bridge (see Assets/prism/bridge.js) ----

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? m;
        try { m = JsonNode.Parse(e.WebMessageAsJson); } catch { return; }
        var name = m?["name"]?.GetValue<string>() ?? "";
        var args = m?["args"] as JsonArray ?? [];
        var id = m?["id"]?.GetValue<int>() ?? 0;
        JsonNode? result = null;
        try { result = await HandleAsync(name, args); }
        catch (Exception ex) { App.Log("Prism widget: " + name, ex); }
        if (id != 0) Post(new JsonObject { ["id"] = id, ["result"] = result?.DeepClone() });
    }

    private async Task<JsonNode?> HandleAsync(string name, JsonArray args)
    {
        switch (name)
        {
            case "drag": Native.DragWindow(this); return null;
            case "getProfiles": return ProfilesJson();
            case "showProfile": if (args.Count > 0 && args[0]?.GetValue<string>() is { } shown) ShowProfile(shown); return true;
            case "openProfileBrowser":
                if (args.Count > 0 && args[0]?.GetValue<string>() is { } pid && Profiles.All().Any(p => p.Id == pid)) Vireo.MainWindow.OpenProfile(pid);
                return true;
            case "addProfile":
                {
                    var win = Vireo.MainWindow.OpenProfile(Shown.Id);
                    _ = win.Ready.ContinueWith(_ => win.Dispatcher.BeginInvoke(win.ShowAddProfile), TaskScheduler.Default);
                    return true;
                }
            case "getPrefs":
                _prefs["launchOnStartup"] = AutoStartOn(); // Vireo's own "Start with Windows", the one switch for both
                _prefs["closeToTray"] = Vireo.MainWindow.CloseToTray; // Vireo's own "When you close Vireo", the one switch for both
                _prefs["saveRamInMini"] = Vireo.MainWindow.SaveRamInMini; // Vireo's own "Save memory in mini mode"
                _prefs["nowPlayingLook"] = Vireo.MainWindow.AppsNowPlaying; // Vireo's own "Now playing in Apps"
                _prefs["nowPlayingStyle"] = Vireo.MainWindow.AppsNowPlayingStyle;
                _prefs.Remove("swapOnClose"); // the old "Swap with browser" is gone
                {
                    // Vireo's own "Order by use", and how much each app is really used (never saved in the widget's file).
                    var answer = (JsonObject)_prefs.DeepClone();
                    answer["orderByUse"] = Vireo.MainWindow.OrderByUse;
                    var use = new JsonObject();
                    foreach (var (appId, score) in Vireo.MainWindow.AppUse(CatalogApps())) use[appId] = score;
                    answer["appUse"] = use;
                    answer["userApps"] = UserAppsJson();
                    answer.Remove("accounts");
                    answer["userProfile"] = AccountOf(Shown.Id)?.DeepClone(); // the shown profile's own Google account
                    return answer;
                }
            case "toggleMini": Vireo.MainWindow.ToggleMini(); return true;
            case "getKeepBoth": return KeepBoth;
            case "setKeepBoth":
                _prefs["keepBoth"] = args.Count > 0 && args[0]?.GetValue<bool>() == true;
                SavePrefs();
                FollowBrowser(KeepBoth ? Vireo.MainWindow.LastActive : null);
                return KeepBoth;
            case "mediaShow": Vireo.MainWindow.ShowNowPlaying(); return true;
            case "mediaToggle": Vireo.MainWindow.ToggleNowPlaying(); _ = Task.Delay(400).ContinueWith(_ => Dispatcher.BeginInvoke(PushNowPlaying)); return true;
            case "mediaMute": Vireo.MainWindow.ToggleNowPlayingMute(); _ = Task.Delay(150).ContinueWith(_ => Dispatcher.BeginInvoke(PushNowPlaying)); return true;
            case "mediaPrev": Vireo.MainWindow.PressNowPlaying("previoustrack"); _ = Task.Delay(700).ContinueWith(_ => Dispatcher.BeginInvoke(PushNowPlaying)); return true;
            case "mediaNext": Vireo.MainWindow.PressNowPlaying("nexttrack"); _ = Task.Delay(700).ContinueWith(_ => Dispatcher.BeginInvoke(PushNowPlaying)); return true;
            case "mediaSeek":
                if (args.Count > 0 && args[0] is JsonValue fv && fv.TryGetValue<double>(out var fraction)) Vireo.MainWindow.SeekNowPlaying(fraction);
                _ = Task.Delay(300).ContinueWith(_ => Dispatcher.BeginInvoke(PushNowPlaying));
                return true;
            case "savePrefs":
                if (args.Count > 0 && args[0] is JsonObject patch)
                    foreach (var (k, v) in patch.ToList())
                    {
                        if (k == "closeToTray") { Vireo.MainWindow.CloseToTray = v?.GetValue<bool>() != false; continue; } // kept in Vireo's settings
                        if (k == "saveRamInMini") { Vireo.MainWindow.SaveRamInMini = v?.GetValue<bool>() == true; continue; }
                        if (k == "nowPlayingLook") { Vireo.MainWindow.AppsNowPlaying = v?.GetValue<string>() ?? "island"; continue; }
                        if (k == "nowPlayingStyle") { Vireo.MainWindow.AppsNowPlayingStyle = v?.GetValue<string>() ?? NowPlayingStyles.Default; continue; }
                        if (k == "orderByUse") { Vireo.MainWindow.OrderByUse = v?.GetValue<bool>() == true; continue; }
                        if (k == "appUse") continue; // worked out by Vireo, never stored
                        _prefs[k] = v?.DeepClone();
                        if (k == "launchOnStartup") SetStartWithWindows(v?.GetValue<bool>() == true);
                    }
                SavePrefs();
                return true;
            case "launchApp": await LaunchAsync(args.Count > 0 ? args[0] as JsonObject : null); return true;
            case "closeApp": await CloseAppAsync(args.Count > 0 ? args[0]?.GetValue<string>() : null); return true;
            case "getInstalledApps": return new JsonArray(Shown.Apps.All().Where(a => a.Installed).Select(a => (JsonNode)a.Id!).ToArray());
            case "installApp": return InstallApp(args.Count > 0 ? args[0]?.GetValue<string>() : null);
            case "uninstallApp":
                if (args.Count > 0 && args[0]?.GetValue<string>() is { } gone && Shown.Apps.Find(gone) is { Installed: true } installed) { Shown.Apps.Uninstall(installed); UserAppsChanged(); return true; }
                return false;
            case "pinToTaskbar": return await PinToTaskbarAsync();
            case "addSite":
                {
                    // Only an address (words would be a search, not a site): it opens in the browser, which offers to install it.
                    var typed = args.Count > 0 ? args[0]?.GetValue<string>() ?? "" : "";
                    if (UrlInput.Resolve(typed, "") is not { Length: > 0 } site || !Uri.TryCreate(site, UriKind.Absolute, out var su) || su.Scheme is not ("http" or "https")) return false;
                    OpenInBrowser(site);
                    _ = Vireo.MainWindow.OfferInstallWhenLoadedAsync(site);
                    return true;
                }
            case "getOpenApps": return new JsonArray(OpenAppIds().Select(x => (JsonNode)x!).ToArray());
            case "openPrimaryBrowser": OpenInBrowser(args.Count > 0 ? args[0]?.GetValue<string>() ?? "" : ""); return true;
            case "setDefaultBrowser":
                DefaultBrowser.Register(Environment.ProcessPath!);
                DefaultBrowser.OpenSettings();
                return true;
            case "setAlwaysOnTop":
                Topmost = args.Count > 0 && args[0]?.GetValue<bool>() == true;
                _prefs["widgetAlwaysOnTop"] = Topmost;
                SavePrefs();
                return Topmost;
            case "fitWidget":
                if (args.Count >= 2 && args[0]?.GetValue<double>() is double w && args[1]?.GetValue<double>() is double h)
                {
                    FitTo(w, h);
                }
                return true;
            case "minimize":
                // Minimized while the browser is put away: Vireo goes to the tray (as closing it does).
                if (Vireo.MainWindow.Parked) Vireo.MainWindow.WidgetClosedInMini();
                else SoftHide();
                return true;
            case "close": PutAway(); return true;
            case "quit": Vireo.MainWindow.QuitAll(); return true;
            case "getLiveAccent": return AccentHex();
            case "getAccentInk": return AccentInkHex();
            default: return null;
        }
    }

    private void Post(JsonNode message)
    {
        try { _view.CoreWebView2?.PostWebMessageAsJson(message.ToJsonString()); } catch { /* the page is reloading */ }
    }

    /// <summary>The popup's accent: Vireo's teal, or Windows' accent colour with the "Windows" colour theme.</summary>
    private static string AccentHex() => App.WindowsTheme && App.WindowsAccent is { } a ? $"#{a.Fill.R:X2}{a.Fill.G:X2}{a.Fill.B:X2}" : "#3DDBB9";

    /// <summary>Text and marks drawn on the accent (dark on teal; what Windows pairs with its accent otherwise).</summary>
    private static string AccentInkHex() => App.WindowsTheme && App.WindowsAccent is { } a ? $"#{a.Ink.R:X2}{a.Ink.G:X2}{a.Ink.B:X2}" : "#04241D";

    // ---- Apps: opening, closing, which are open ----

    private static Vireo.MainWindow? Browser => Vireo.MainWindow.LastActive ?? Vireo.MainWindow.NormalWindows.FirstOrDefault();

    private static void OpenInBrowser(string url)
    {
        // Words typed in Apps: Vireo's own address-or-search rule, with the person's search engine.
        if (url.Length > 0 && !Uri.TryCreate(url, UriKind.Absolute, out _)) url = SearchEngines.Resolve(url, Vireo.MainWindow.SettingsNow) ?? url;
        if (Browser is { } w) { w.OpenFromOutside(url); return; }
        if (Vireo.MainWindow.InBackground) { Vireo.MainWindow.OpenBrowserFromBackground(url); return; }
        // Only app windows are open: the browser opens for it.
        var fresh = new Vireo.MainWindow { Profile = Shown };
        fresh.Show();
        fresh.OpenFromOutside(url);
    }

    /// <summary>
    /// An app opens in a window of its own (one tab, its own taskbar button and up-to-date icon), as Prism did; already open,
    /// that window comes forward. "Open in a new window" makes another; dropped outside the widget, it opens where it was dropped.
    /// </summary>
    private async Task LaunchAsync(JsonObject? payload)
    {
        var id = payload?["id"]?.GetValue<string>();
        var url = payload?["url"]?.GetValue<string>();
        if (string.IsNullOrEmpty(url)) return;
        var app = (id is not null ? Shown.Apps.Find(id) ?? CatalogApp(id) : null) ?? new WebApp(Shown.Apps.NewId(payload?["name"]?.GetValue<string>() ?? "app"), payload?["name"]?.GetValue<string>() ?? url, url);
        if (url != app.Url) app = app with { Url = url };
        Point? at = null;
        if (payload?["at"] is JsonArray { Count: 2 } p && p[0]?.GetValue<double>() is double x && p[1]?.GetValue<double>() is double y) at = new Point(x, y);
        await Vireo.MainWindow.OpenAppAsync(app, forceNew: payload?["forceNew"]?.GetValue<bool>() == true, at: at);
        PushOpenApps();
    }

    private async Task CloseAppAsync(string? id)
    {
        if (id is null) return;
        foreach (var w in Vireo.MainWindow.AppWindows.Where(w => w.AppId == id).ToList()) w.Close();
        if (Catalog.TryGetValue(id, out var url))
            foreach (var (window, tab) in FindTabs(url).ToList()) await window.CloseTabAsync(tab);
        PushOpenApps();
    }

    /// <summary>Browser tabs on an app's address (an app opened before it had a window of its own, or by hand).</summary>
    private static IEnumerable<(Vireo.MainWindow Window, Models.BrowserTab Tab)> FindTabs(string appUrl)
    {
        if (!Uri.TryCreate(appUrl, UriKind.Absolute, out var app)) yield break;
        foreach (var w in Vireo.MainWindow.NormalWindows)
            foreach (var t in w.AllTabs)
                if (Matches(app, t.Url)) yield return (w, t);
    }

    private static bool Matches(Uri app, string? tabUrl)
    {
        if (!Uri.TryCreate(tabUrl, UriKind.Absolute, out var t)) return false;
        if (!t.Host.Equals(app.Host, StringComparison.OrdinalIgnoreCase)) return false;
        var path = app.AbsolutePath.TrimEnd('/');
        return path.Length == 0 || t.AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> OpenAppIds() =>
        Catalog.Where(c => Vireo.MainWindow.AppWindowFor(c.Key, Shown.Id) is not null || FindTabs(c.Value).Any()).Select(c => c.Key)
            .Concat(Shown.Apps.All().Where(a => a.Installed && !Catalog.ContainsKey(a.Id) && Vireo.MainWindow.AppWindowFor(a.Id, a.Profile) is not null).Select(a => a.Id))
            .ToList();

    private void PushOpenApps()
    {
        var ids = OpenAppIds().ToList();
        var key = string.Join(",", ids);
        if (key == _openApps) return;
        _openApps = key;
        Post(new JsonObject { ["event"] = "openApps", ["data"] = new JsonArray(ids.Select(x => (JsonNode)x!).ToArray()) });
    }

    /// <summary>The apps' names (id → name), filled with the catalogue.</summary>
    private static readonly Dictionary<string, string> s_names = [];
    /// <summary>The Google apps (id → address), read from the widget's own catalogue (apps.js), so the two never disagree.</summary>
    private static readonly Lazy<Dictionary<string, string>> s_catalog = new(() =>
    {
        var map = new Dictionary<string, string>();
        try
        {
            var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "apps.js"));
            foreach (Match m in AppEntry().Matches(text)) { map[m.Groups[1].Value] = m.Groups[3].Value; s_names[m.Groups[1].Value] = m.Groups[2].Value; }
        }
        catch { /* no catalogue: nothing is marked open */ }
        return map;
    });
    private static Dictionary<string, string> Catalog => s_catalog.Value;

    /// <summary>"Show scrollbars" changed: the open widget follows at once (and from its next start).</summary>
    internal static void ApplyScrollbars()
    {
        if (s_one?._view?.CoreWebView2 is not { } core) return;
        Vireo.MainWindow.RunQuietly(core, Vireo.MainWindow.ScrollbarsHidden ? Vireo.MainWindow.NoScrollbarsScript : Vireo.MainWindow.ShowScrollbarsNow);
    }

    /// <summary>Installs a Google app: Start menu shortcut with its up-to-date icon; it opens in its own window from there and when pinned.</summary>
    private static bool InstallApp(string? id)
    {
        if (id is null || CatalogApp(id) is not { } app || CatalogIcon(id) is not { } png || WebApps.Load(File.ReadAllBytes(png)) is not { } icon) return false;
        var known = Shown.Apps.Find(id);
        Shown.Apps.Install((known ?? app) with { Name = known?.Name ?? app.Name }, icon);
        return true;
    }

    /// <summary>A Google app of the widget's catalogue as an app of its own (for "Vireo.exe --app=gmail" and the widget).</summary>
    internal static WebApp? CatalogApp(string id) =>
        Catalog.TryGetValue(id, out var url) ? new WebApp(id, s_names.GetValueOrDefault(id, id), url) { Profile = Shown.Id } : null;

    /// <summary>Every app of the catalogue (with an installed copy's own name and place when there is one).</summary>
    internal static List<WebApp> CatalogApps() => [.. Catalog.Keys.Select(id => Shown.Apps.Find(id) ?? CatalogApp(id)).OfType<WebApp>()];

    /// <summary>The catalogue's app for a site (so a YouTube tab opened as an app gets YouTube's own icon).</summary>
    internal static WebApp? CatalogAppForHost(string host) =>
        Catalog.Where(c => Uri.TryCreate(c.Value, UriKind.Absolute, out var u) && u.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
            .Select(c => CatalogApp(c.Key)).FirstOrDefault();

    /// <summary>The widget's up-to-date icon for a Google app (Assets/prism/app-icons), if it has one.</summary>
    internal static string? CatalogIcon(string id)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "app-icons", id + ".png");
        return File.Exists(path) ? path : null;
    }

    [GeneratedRegex(@"id:\s*'([^']+)',\s*name:\s*'([^']*)',\s*url:\s*'([^']+)'")]
    private static partial Regex AppEntry();

    // ---- Sites installed as apps in Vireo, shown in the popup with their own icons ----

    /// <summary>The sites installed in Vireo ("Install this site as an app"), not the catalogue's own apps: id, name, address and icon.</summary>
    private static JsonArray UserAppsJson()
    {
        var list = new JsonArray();
        foreach (var a in Shown.Apps.All().Where(a => a.Installed && CatalogApp(a.Id) is null).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var icon = "";
            try { var png = Shown.Apps.PngPath(a.Id); if (File.Exists(png) && new FileInfo(png).Length < 400_000) icon = "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(png)); }
            catch { /* the letter tile the page draws */ }
            list.Add(new JsonObject { ["id"] = a.Id, ["name"] = a.Name, ["url"] = a.Url, ["icon"] = icon });
        }
        return list;
    }

    /// <summary>A profile was added, removed, renamed or recoloured: the open popup shows it.</summary>
    internal static void ProfilesChanged()
    {
        // The shown profile was removed: Apps shows the first one.
        if (Profiles.All().All(p => p.Id != Shown.Id)) Shown = Core.ProfileContext.Default;
        s_one?.Post(new JsonObject { ["event"] = "profiles", ["data"] = ProfilesJson() });
        UserAppsChanged();
    }

    /// <summary>The colours changed while Vireo runs: Apps takes the new accent.</summary>
    internal static void LookChanged()
    {
        s_one?.Post(new JsonObject { ["event"] = "accent", ["data"] = AccentHex() });
    }

    /// <summary>A site was installed or removed in Vireo: the open popup shows the new list.</summary>
    internal static void UserAppsChanged() => s_one?.Post(new JsonObject { ["event"] = "userApps", ["data"] = UserAppsJson() });

    /// <summary>The popup's own taskbar identity (also its Start menu shortcut's), one for every profile.</summary>
    private static string AppsUserModelId => "Vireo.Apps";

    /// <summary>Its Start menu shortcut: "Vireo Apps", opening only the popup (no browser).</summary>
    internal static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "Vireo Apps.lnk");

    /// <summary>
    /// "Apps on the taskbar": a Start menu shortcut that opens only the popup, shown selected in Explorer, where a right-click
    /// pins it (Windows lets only the person pin a program, never the program itself). The pinned button then opens Apps
    /// directly, with or without the browser.
    /// </summary>
    /// <summary>Apps' own icon (the coloured grid of the toolbar button), for its shortcut, its taskbar button and its window.</summary>
    private static bool s_shortcutsRefreshed;

    /// <summary>The copy of the Vireo Apps shortcut Windows keeps once it is pinned to the taskbar.</summary>
    private static string PinnedShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar", "Vireo Apps.lnk");

    internal static string AppsIcon => Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "apps.ico");

    /// <summary>
    /// The "Vireo Apps" shortcuts Vireo made (Start menu, and the copy Windows keeps when it is pinned to the taskbar) get Apps'
    /// own icon, so one pinned while it still showed the bird shows the grid from then on. Only Vireo's own shortcuts.
    /// </summary>
    internal static void RefreshAppsShortcuts()
    {
        if (Environment.ProcessPath is not { } exe || !File.Exists(AppsIcon)) return;
        var args = "--widget";
        foreach (var link in new[] { StartMenuShortcut, PinnedShortcut })
            try { if (File.Exists(link)) Shell.CreateShortcut(link, exe, args, AppsIcon, AppsUserModelId, "Vireo Apps: your apps, without the browser"); }
            catch (Exception e) { App.Log("Apps shortcut icon", e); }
        // 1.3 made a "Vireo Apps (<profile>)" entry per profile: one Apps shows every profile now, so those go.
        if (Vireo.MainWindow.SelfTesting) return;
        try
        {
            foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(StartMenuShortcut)!, "Vireo Apps (*).lnk"))
                File.Delete(old);
        }
        catch (Exception e) { App.Log("Old Apps shortcuts", e); }
    }

    private async Task<bool> PinToTaskbarAsync()
    {
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            var args = "--widget";
            Shell.CreateShortcut(StartMenuShortcut, exe, args, AppsIcon, AppsUserModelId, "Vireo Apps: your apps, without the browser");
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) Shell.SetWindowIdentity(hwnd, AppsUserModelId, $"\"{exe}\" {args}", "Vireo Apps", AppsIcon);
            // Pinned straight away, by a short-lived Vireo of its own (it cannot take this one down if Windows refuses).
            var link = StartMenuShortcut;
            var pinned = await Task.Run(() =>
            {
                using var pin = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { ArgumentList = { "--pin-apps", link }, UseShellExecute = false });
                if (pin is null || !pin.WaitForExit(10000) || pin.ExitCode != 0) return false;
                // Believed only when the taskbar really has it (some Windows versions accept the request and ignore it).
                for (var i = 0; i < 15; i++) { if (File.Exists(PinnedShortcut)) return true; Thread.Sleep(200); }
                return false;
            });
            // Windows did not take it. Apps stays off the taskbar all the same (it is a pop-up, not a running app): the person
            // pins it from Start instead (the toast says how).
            return pinned;
        }
        catch (Exception e) { App.Log("Pinning Apps", e); return false; }
    }

    // ---- Your Google profile, from the browser's own sign-in (as Prism read it) ----

    /// <summary>
    /// Each profile's Google account as Apps last read it (its name, address and picture), kept by profile: profiles have
    /// their own sign-ins. The one account kept before profiles existed belongs to the first profile.
    /// </summary>
    private JsonObject Accounts()
    {
        if (_prefs["accounts"] is not JsonObject all) _prefs["accounts"] = all = new JsonObject();
        if (_prefs["userProfile"] is JsonObject old) { _prefs.Remove("userProfile"); all["-"] ??= old; SavePrefsSoon(); }
        return all;
    }

    private static string AccountKey(string profileId) => profileId.Length == 0 ? "-" : profileId;

    internal JsonObject? AccountOf(string profileId) => Accounts()[AccountKey(profileId)] as JsonObject;

    /// <summary>For the self-test: a profile's account as if Apps had read it.</summary>
    internal static void SetAccountForTest(string profileId, JsonObject? account)
    {
        if (s_one is not { } w) return;
        if (account is null) w.Accounts().Remove(AccountKey(profileId)); else w.Accounts()[AccountKey(profileId)] = account;
        s_accountsSetByTest = w.Accounts().Count > 0; // while the test plays accounts, the real reading (no sign-in there) waits
        if (profileId == Shown.Id) w.Post(new JsonObject { ["event"] = "profile", ["data"] = account?.DeepClone() });
    }

    /// <summary>For the self-test: the header as the popup shows it (name, line under it).</summary>
    internal static async Task<string> HeaderForTest() =>
        s_one?._view.CoreWebView2 is { } core
            ? JsonSerializer.Deserialize<string>(await core.ExecuteScriptAsync("document.getElementById('pName').textContent + '|' + document.getElementById('pMail').textContent")) ?? ""
            : "";

    private static bool s_accountsSetByTest;

    private async Task RefreshProfileAsync(bool force)
    {
        if (_syncing || s_accountsSetByTest) return;
        // Each profile has its own sign-in: whether it is signed in to Google is read from that profile's own cookies on this
        // computer (no page, no network); only then are the name and picture fetched, at most every 12 hours. Signed out,
        // the header says "Sign in" again. A profile whose page engine is not running is not started just for this: its
        // account as last read is shown until it runs.
        await Task.WhenAny(_pageReady.Task, Task.Delay(15000)); // its engine first (it starts with the popup)
        var who = Shown;
        if (_closing || _view.CoreWebView2 is null) return;
        if (who != PageProfile && who.Env is null) return;
        _syncing = true;
        CoreWebView2Controller? hidden = null;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var env = await Vireo.MainWindow.EnvironmentOf(who);
            // The popup's own page runs on the profile it started with; another profile's cookies are read through a
            // hidden view of that profile's engine.
            CoreWebView2CookieManager jar;
            if (who == PageProfile) jar = _view.CoreWebView2.CookieManager;
            else
            {
                hidden = await env.CreateCoreWebView2ControllerAsync(hwnd);
                hidden.IsVisible = false;
                jar = hidden.CoreWebView2.CookieManager;
            }
            var signedIn = await SignedInToGoogleAsync(jar);
            var key = AccountKey(who.Id);
            var p = Accounts()[key] as JsonObject;
            if (!signedIn)
            {
                if (p is not null) { Accounts().Remove(key); SavePrefs(); if (Shown == who) Post(new JsonObject { ["event"] = "profile", ["data"] = null }); }
                return;
            }
            var updated = p?["updatedAt"]?.GetValue<long>() ?? 0;
            if (!force && p is not null && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - updated < 12 * 3600 * 1000) return;
            hidden ??= await env.CreateCoreWebView2ControllerAsync(hwnd);
            hidden.IsVisible = false;
            var done = new TaskCompletionSource<bool>();
            hidden.CoreWebView2.NavigationCompleted += (_, e) => done.TrySetResult(e.IsSuccess);
            hidden.CoreWebView2.Navigate("https://www.google.com/");
            if (await Task.WhenAny(done.Task, Task.Delay(9000)) != done.Task || !done.Task.Result) return;
            await Task.Delay(700);
            var json = await hidden.CoreWebView2.ExecuteScriptAsync(ProfileScript);
            if (JsonNode.Parse(json) is not JsonObject found) return;
            var name = found["name"]?.GetValue<string>() ?? "";
            var email = found["email"]?.GetValue<string>() ?? "";
            var avatar = found["avatarUrl"]?.GetValue<string>() ?? "";
            var profile = new JsonObject
            {
                ["name"] = name.Length > 0 ? name : p?["name"]?.GetValue<string>() ?? "",
                ["email"] = email.Length > 0 ? email : p?["email"]?.GetValue<string>() ?? "",
                ["avatarSourceUrl"] = avatar,
                ["avatarDataUrl"] = p?["avatarDataUrl"]?.GetValue<string>() ?? "",
                ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            if (avatar.Length > 0 && (avatar != p?["avatarSourceUrl"]?.GetValue<string>() || profile["avatarDataUrl"]!.GetValue<string>().Length == 0)
                && Uri.TryCreate(avatar, UriKind.Absolute, out var au) && (au.Host.EndsWith("googleusercontent.com") || au.Host.EndsWith("ggpht.com")))
            {
                try
                {
                    using var r = await Http.GetAsync(au);
                    var bytes = await r.Content.ReadAsByteArrayAsync();
                    if (r.IsSuccessStatusCode && bytes.Length < 2_000_000)
                        profile["avatarDataUrl"] = $"data:{r.Content.Headers.ContentType?.MediaType ?? "image/jpeg"};base64,{Convert.ToBase64String(bytes)}";
                }
                catch { /* keep the old picture */ }
            }
            Accounts()[key] = profile;
            SavePrefs();
            if (Shown == who) Post(new JsonObject { ["event"] = "profile", ["data"] = profile.DeepClone() });
        }
        catch (Exception ex) { App.Log("Prism widget profile", ex); }
        finally
        {
            hidden?.Close();
            _syncing = false;
        }
    }

    /// <summary>A Google sign-in in a profile: its session cookie, read locally from that profile's engine.</summary>
    private static async Task<bool> SignedInToGoogleAsync(CoreWebView2CookieManager jar)
    {
        try
        {
            var cookies = await jar.GetCookiesAsync("https://accounts.google.com/");
            return cookies.Any(c => c.Name is "SID" or "__Secure-1PSID" or "SAPISID");
        }
        catch { return false; }
    }

    /// <summary>Prism's own reading of the Google bar: the account button's name, address and picture.</summary>
    private const string ProfileScript = """
        (() => {
          try {
            const a = document.querySelector('a[aria-label*="Google Account"], a[aria-label*="@"]');
            const aria = a ? (a.getAttribute('aria-label') || '') : '';
            let name = '', email = '';
            if (aria) {
              const m = aria.match(/Google Account:\s*([^(]+?)\s*\(([^()@]+@[^()]+)\)/i) || aria.match(/([^:(]+?)\s*\(([^()@]+@[^()]+)\)/i);
              if (m) { name = m[1].replace(/\s+/g, ' ').trim(); email = m[2].trim(); }
            }
            const imgs = [...(a ? a.querySelectorAll('img') : []), ...document.querySelectorAll('img[src*="googleusercontent.com"], img[src*="ggpht.com"]')];
            const img = imgs.find((im) => { const s = (im.currentSrc || im.src || '').toLowerCase(); return s && (s.includes('googleusercontent.com') || s.includes('ggpht.com')) && !s.includes('default-user') && !s.includes('/ring/'); });
            const avatarUrl = img ? (img.currentSrc || img.src || '') : '';
            if (!name && !email && !avatarUrl) return null;
            return { name, email, avatarUrl };
          } catch { return null; }
        })()
        """;

    // ---- Settings of the widget (its own file in the profile folder) ----

    private static JsonObject LoadPrefs()
    {
        try { if (File.Exists(PrefsPath) && JsonNode.Parse(File.ReadAllText(PrefsPath)) is JsonObject o) { o["launchOnStartup"] = AutoStartOn(); o.Remove("swapOnClose"); return o; } }
        catch { /* start fresh */ }
        return new JsonObject { ["launchOnStartup"] = AutoStartOn() };
    }

    private DispatcherTimer? _saveSoon;
    private void SavePrefsSoon()
    {
        _saveSoon ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _saveSoon.Tick -= OnSaveSoon;
        _saveSoon.Tick += OnSaveSoon;
        _saveSoon.Stop();
        _saveSoon.Start();
    }
    private void OnSaveSoon(object? s, EventArgs e) { _saveSoon!.Stop(); SavePrefs(); }

    private void SavePrefs()
    {
        try { File.WriteAllText(PrefsPath, _prefs.ToJsonString(new JsonSerializerOptions { WriteIndented = true })); }
        catch (Exception ex) { App.Log("Prism widget prefs", ex); }
    }

    // "Start with Windows" in the widget's options is Vireo's own setting (one Run entry; see AutoStart): the same switch as
    // in Settings. At sign-in Vireo restores where it was, and the widget shows if it was showing.
    private static bool AutoStartOn() => AutoStart.IsOn("", Vireo.MainWindow.AutoStartKey);

    private static void SetStartWithWindows(bool on) => Vireo.MainWindow.SetStartWithWindows(on);

    // ---- Apps and mini mode, anywhere in Windows (Alt+G and Alt+M unless changed in Settings, Shortcuts) ----

    private static HwndSource? s_hotkeyHost;
    private static readonly List<(int Id, string Command)> s_hotkeys = [];
    private static readonly bool s_selfTest = Environment.GetCommandLineArgs().Contains("--selftest");

    /// <summary>The keys that another program already had when they were registered (Settings says so).</summary>
    public static IReadOnlyList<string> TakenElsewhere => s_taken;
    private static readonly List<string> s_taken = [];

    /// <summary>
    /// Registers the keys of Apps and mini mode anywhere in Windows, on a small window of their own that lives as long as
    /// Vireo does (they used to belong to the first browser window and stopped with it). Quietly skips a key another program
    /// already has (noted in <see cref="TakenElsewhere"/>). Off in Settings: nothing is registered. Called again when the
    /// keys change.
    /// </summary>
    public static void RegisterHotkeys()
    {
        UnregisterHotkeys();
        s_taken.Clear();
        // Never during the self-test: it must not take keys from the rest of Windows.
        if (s_selfTest || !Vireo.MainWindow.SettingsNow.GlobalShortcuts) return;
        var host = new HwndSource(new HwndSourceParameters("Vireo shortcuts") { Width = 0, Height = 0, WindowStyle = 0, ParentWindow = new IntPtr(-3) /* message-only */ });
        var id = HotkeyId;
        foreach (var command in new[] { "apps", "mini" })
            foreach (var keys in Vireo.Services.Shortcuts.KeysOf(command))
            {
                if (!Vireo.Services.Shortcuts.TryParse(keys, out var key, out var mods)) continue;
                uint m = 0x4000; // no repeat
                if (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt)) m |= 0x0001;
                if (mods.HasFlag(System.Windows.Input.ModifierKeys.Control)) m |= 0x0002;
                if (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift)) m |= 0x0004;
                if (Native.RegisterHotKey(host.Handle, id, m, (uint)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key))) s_hotkeys.Add((id, command));
                else s_taken.Add(keys);
                id++;
            }
        if (s_hotkeys.Count == 0) { host.Dispose(); return; }
        s_hotkeyHost = host;
        host.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg != 0x0312 /* WM_HOTKEY */) return IntPtr.Zero;
            var hit = s_hotkeys.FirstOrDefault(x => x.Id == w.ToInt32());
            if (hit.Command == "apps") { Toggle(); handled = true; }
            else if (hit.Command == "mini") { Vireo.MainWindow.ToggleMini(); handled = true; }
            return IntPtr.Zero;
        });
    }

    /// <summary>Lets go of those keys (turned off in Settings, changed, or Vireo ending).</summary>
    public static void UnregisterHotkeys()
    {
        if (s_hotkeyHost is not { } host) return;
        foreach (var (id, _) in s_hotkeys) Native.UnregisterHotKey(host.Handle, id);
        s_hotkeys.Clear();
        host.Dispose();
        s_hotkeyHost = null;
    }

    private const int HotkeyId = 0x5350;
}
