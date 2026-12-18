using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Several windows in one Vireo: they share one set of everything (settings, history and bookmarks, the download engine,
// the browser engine and the filter lists), and a tab can be moved from one window to another with its page alive.
public partial class MainWindow
{
    /// <summary>The normal (not private) windows, in the order they were opened. The first one owns the saved session.</summary>
    private static readonly List<MainWindow> s_windows = [];
    /// <summary>Private windows: in no session and never "the" browser window, but they take every setting as it changes.</summary>
    private static readonly List<MainWindow> s_privates = [];

    /// <summary>The window most recently in front: where links from other programs and download notices go.</summary>
    internal static MainWindow? LastActive { get; private set; }

    /// <summary>
    /// The profile used last (the one a browser opened from the clock or a plain start opens in). Kept on disk, so Vireo
    /// started again opens in the profile that was in use, not always the first one.
    /// </summary>
    internal static string LastProfileId
    {
        get => s_lastProfile;
        private set
        {
            if (value == s_lastProfile) return;
            s_lastProfile = value;
            try { File.WriteAllText(LastProfilePath, value.Length == 0 ? "-" : value); } catch { /* only a convenience */ }
        }
    }

    private static string s_lastProfile = App.StartProfileNamed ? App.StartProfileId : SavedLastProfile() ?? App.StartProfileId;

    private static string LastProfilePath => Path.Combine(Core.ProfileContext.Default.Folder, "last-profile.txt");

    /// <summary>The profile used last time, if it still exists.</summary>
    internal static string? SavedLastProfile()
    {
        try
        {
            if (!File.Exists(LastProfilePath)) return null;
            var line = File.ReadAllText(LastProfilePath).Trim();
            var id = line == "-" ? "" : line;
            return id.Length == 0 || (Profiles.ValidId(id) && Profiles.All().Any(p => p.Id == id)) ? id : null;
        }
        catch { return null; }
    }

    internal static IReadOnlyList<MainWindow> NormalWindows => s_windows;

    /// <summary>What a newly opened window does once it is ready (show a tab it was given, bring back a saved window, ...).</summary>
    private Func<MainWindow, Task>? _fill;

    /// <summary>The first normal window of this window's profile: it owns the profile's saved session.</summary>
    private bool IsFirstWindow => !_private && !IsApp && FirstWindowOf(Profile) == this;

    /// <summary>The first normal window of a profile (the one that saves its session), if it has one.</summary>
    private static MainWindow? FirstWindowOf(Core.ProfileContext p) => s_windows.FirstOrDefault(w => w.Profile == p);

    /// <summary>Something of the profile is open: a browser window, an app window or a private window.</summary>
    private static bool ProfileInUse(Core.ProfileContext p) =>
        s_windows.Any(w => w.Profile == p) || s_apps.Any(w => w.Profile == p) || s_privates.Any(w => w.Profile == p);

    private void JoinWindows()
    {
        Activated += (_, _) => { if (!_private && !IsApp) { LastActive = this; LastProfileId = Profile.Id; Controls.PrismWidget.FollowBrowser(this); } };
        // Minimizing the browser leaves Apps on screen: it lets go of the browser first (Windows minimizes the windows a
        // window owns along with it), and takes hold again when the browser comes back (Activated, above).
        Minimizing += (_, _) => Controls.PrismWidget.LetGoOf(this);
        if (_private)
        {
            s_privates.Add(this);
            Closed += (_, _) => s_privates.Remove(this);
            return;
        }
        if (IsApp) { JoinApps(); return; }
        s_windows.Add(this);
        Profile.SessionKeptForQuit = false; // a window opened again after a quit that left Vireo running
        LastActive ??= this;
        // Written once it is on screen, when its profile is settled (a window is made first, then given its profile): writing
        // here, while it is being made, put the first profile on the list on every start.
        Loaded += (_, _) => { if (s_windows.Contains(this) && !s_quitting && !s_leaving && !EndingSession) NoteOpenProfiles(); };
        Closed += (_, _) =>
        {
            var wasFirst = FirstWindowOf(Profile) == this;
            var othersStay = OtherWindowsOfProfile.Any();
            var quitting = s_quitting || s_leaving || EndingSession;
            // Closed on its own while others stay: it goes to Recently closed (whole), so Ctrl+Shift+T brings it back.
            if (othersStay && !quitting) RememberClosedWindow();
            // A profile's session is saved by its first window, with every window of it in it.
            if (wasFirst) SaveSession(closing: !othersStay);
            s_windows.Remove(this);
            if (LastActive == this) LastActive = s_windows.LastOrDefault();
            // The profile's next window takes over saving its session.
            if (wasFirst && FirstWindowOf(Profile) is { } next) next.StartSession();
            ReleaseProfileIfUnused(Profile);
            // Closed by you: the list follows (the last one leaves it empty: nothing else was open). Quitting, Windows ending or
            // Setup closing Vireo close the windows one by one: what was open before that is what comes back next time.
            if (!s_quitting && !s_leaving && !EndingSession) NoteOpenProfiles();
            if (s_windows.Count > 0) return;
            ReleaseSharedIfLast();
        };
    }

    // ---- The profiles open at the last quit come back ----

    private static string OpenProfilesPath => Path.Combine(Core.ProfileContext.Default.Folder, "open-profiles.txt");

    /// <summary>Which profiles have a browser window now (written as they open and close; a crash leaves it as it was).</summary>
    private static void NoteOpenProfiles()
    {
        try
        {
            Directory.CreateDirectory(Core.ProfileContext.Default.Folder);
            File.WriteAllLines(OpenProfilesPath, [OpenProfilesMark, .. OpenProfileLines(s_windows.Select(w => w.Profile.Id))]);
        }
        catch { /* only the start's own profile comes back next time */ }
    }

    /// <summary>The list's lines: each profile with a window, once, in order ("-" is the first profile).</summary>
    internal static List<string> OpenProfileLines(IEnumerable<string> ids) => ids.Distinct().Select(id => id.Length == 0 ? "-" : id).ToList();

    /// <summary>
    /// The list's first line. Lists written before it (1.3.0 test builds) named the first profile on every start, so one
    /// without it is not trusted: only the start's own profile comes back, once.
    /// </summary>
    internal const string OpenProfilesMark = "# open windows, v2";

    /// <summary>The profiles a saved list names; nothing for a list an older Vireo wrote (no mark) or none at all.</summary>
    internal static string[] OpenProfilesFrom(string[] lines) =>
        lines.Length > 0 && lines[0].Trim() == OpenProfilesMark ? lines[1..] : [];

    private static string[]? s_openAtStart;

    /// <summary>
    /// What was open when Vireo last ended, read before the first window is made (that window soon writes the list again).
    /// </summary>
    internal static void ReadOpenProfilesAtStart()
    {
        if (s_openAtStart is not null) return;
        try { s_openAtStart = File.Exists(OpenProfilesPath) ? OpenProfilesFrom(File.ReadAllLines(OpenProfilesPath)) : []; } catch { s_openAtStart = []; }
    }

    /// <summary>
    /// A plain start brings back the other profiles that had windows when Vireo last ended (closed, crashed, Windows or
    /// Setup ending it), each with its last session, behind the first window. Profiles that were not open stay closed.
    /// </summary>
    internal static void ReopenOtherProfiles(string started)
    {
        ReadOpenProfilesAtStart();
        ReopenOtherProfiles(started, s_openAtStart ?? []);
    }

    /// <summary>The same, from a given list (the self-test plays a quit and a new start with it).</summary>
    internal static void ReopenOtherProfiles(string started, string listPath)
    {
        string[] lines;
        try { lines = File.Exists(listPath) ? OpenProfilesFrom(File.ReadAllLines(listPath)) : []; } catch { return; }
        ReopenOtherProfiles(started, lines);
    }

    private static void ReopenOtherProfiles(string started, string[] lines)
    {
        // "Start fresh": nothing of the last visit comes back by itself, other profiles' windows included.
        if (!SettingsNow.RestoreTabs) return;
        var open = s_windows.Select(w => w.Profile.Id).ToHashSet();
        var back = ProfilesToReopen(lines, started, Profiles.All().Select(p => p.Id).ToHashSet(), open);
        foreach (var id in back)
            new MainWindow { Profile = Core.ProfileContext.Get(id), ShowActivated = false }.Show();
        // App windows that were open in a profile with no browser window come back too (a profile's first window brings
        // back its own). Only those that were open: one you closed stays closed.
        var withWindows = new HashSet<string>(open) { started };
        withWindows.UnionWith(back);
        foreach (var p in Profiles.All().Where(p => !withWindows.Contains(p.Id)))
        {
            try
            {
                foreach (var app in Core.ProfileContext.Get(p.Id).Apps.All().Where(a => a.WasOpen && AppWindowFor(a.Id, a.Profile) is null).ToList())
                    _ = OpenAppAsync(app, learn: false, behind: true);
            }
            catch (Exception e) { App.Log("Reopening apps of a profile", e); }
        }
    }

    /// <summary>
    /// Which profiles of the saved list come back: each once, known, not the one started, not one already open
    /// ("-" is the first profile).
    /// </summary>
    internal static List<string> ProfilesToReopen(IEnumerable<string> lines, string started, IReadOnlySet<string> known, IReadOnlySet<string> open) =>
        lines.Select(l => l.Trim()).Where(l => l.Length > 0).Select(l => l == "-" ? "" : l).Distinct()
            .Where(id => id != started && known.Contains(id) && !open.Contains(id)).ToList();

    /// <summary>
    /// The last window of any kind (browser or app) has closed: the shared things go away with it (and are made afresh if a
    /// window opens again in this process).
    /// </summary>
    private static void ReleaseSharedIfLast()
    {
        if (s_windows.Count > 0 || s_apps.Count > 0) return;
        s_parked = null;
        foreach (var p in Core.ProfileContext.Loaded) ReleaseProfileIfUnused(p);
        // "Free memory" (the default) or "Keep running": Vireo stays by the clock, the Apps popup (if open) and downloads carry
        // on, and the page engine goes unless the popup uses it. "Quit" ends everything, the popup too.
        var quitting = s_quitting || s_leaving || EndingSession || (SelfTesting && !SelfTestClosesForReal);
        // Apps was open when the browser's close button was pressed (that click alone hid it): it stays, and comes back.
        var appsStay = Controls.PrismWidget.IsShowing || Controls.PrismWidget.HiddenByClickJustNow;
        if (!quitting && (StaysInTray || s_keepDownloading || appsStay))
        {
            EnterBackground(SharedDownloads(Core.ProfileContext.Default), announce: !appsStay);
            if (Controls.PrismWidget.HiddenByClickJustNow) Controls.PrismWidget.ShowWidget();
            return;
        }
        if (s_keepDownloading && Core.ProfileContext.Default.Downloads is { } engine) { EnterBackground(engine); return; } // the downloads go on
        Controls.PrismWidget.CloseForGood();
        HideParkTray();
        LeaveTray();
        foreach (var p in Core.ProfileContext.Loaded) { p.Downloads?.Dispose(); p.Downloads = null; }
    }

    /// <summary>
    /// Nothing of the profile is open any more: its history and bookmarks are closed and its page engine goes (both are made
    /// again when something of it opens). The profile's downloads stay with the downloader by the clock.
    /// </summary>
    private static void ReleaseProfileIfUnused(Core.ProfileContext p)
    {
        if (ProfileInUse(p)) return;
        p.Library?.Dispose();
        p.Library = null;
        DropEngineIfUnused(p);
    }

    /// <summary>For the self-test's Apps steps: closing the last window behaves as for a person (Vireo stays by the clock).</summary>
    internal static bool SelfTestClosesForReal;

    /// <summary>For tests: whether the page engine is running.</summary>
    internal static bool EngineRunning => Core.ProfileContext.Loaded.Any(p => p.Env is not null);

    /// <summary>
    /// The settings that belong to Vireo as a whole (the look, closing, shortcuts, the downloader...: see Settings.AppWide),
    /// as the first profile keeps them (every open profile has the same ones). A profile's own settings are its window's.
    /// </summary>
    internal static Settings SettingsNow => Core.ProfileContext.Default.Settings;

    /// <summary>
    /// The Apps popup closed for real (its memory went back). With no browser or app window, Vireo stays by the clock (and
    /// the page engine goes), or ends when "When you close the browser" is "Quit Vireo".
    /// </summary>
    internal static void AppsPopupFreed()
    {
        DropEngineIfUnused();
        if (s_windows.Count > 0 || s_apps.Count > 0 || InBackground) return;
        if (StaysInTray) EnterBackground(SharedDownloads(Core.ProfileContext.Default), announce: false);
        else Application.Current.Shutdown();
    }

    /// <summary>Every open browser and app window (for things that refresh them all).</summary>
    internal static IEnumerable<MainWindow> EveryWindow => s_windows.Concat(s_apps).Concat(s_privates).ToList();

    /// <summary>One environment for every window of this profile (the engine allows only one set of options per folder).</summary>
    private Task<CoreWebView2Environment> EnvironmentFor(string data, bool lowEnd) => EnvironmentOf(Profile);

    /// <summary>
    /// The page engine every browser window, app window and the Apps popup share (one per profile). Started by whichever
    /// needs it first, so the popup works with no browser window open; dropped when none of them is left (see
    /// <see cref="DropEngineIfUnused"/>), and started again when one opens.
    /// </summary>
    /// <summary>The engine <paramref name="dead"/> stopped: the next page to ask starts a new one (unless that already happened).</summary>
    internal static void ForgetEngine(CoreWebView2Environment? dead)
    {
        if (dead is null) return;
        foreach (var p in Core.ProfileContext.Loaded)
            if (p.Env is { IsCompletedSuccessfully: true } env && env.Result == dead) p.Env = null;
    }

    /// <summary>The page engine of the profile Apps shows (Apps runs on that profile's engine, with its sign-ins).</summary>
    internal static Task<CoreWebView2Environment> SharedEnvironmentAsync() => EnvironmentOf(Controls.PrismWidget.Shown);

    /// <summary>
    /// A profile's page engine, over its own folder: every browser window, app window and Apps (while it shows the profile)
    /// share it. Started by whichever needs it first; dropped when none of them is left (see DropEngineIfUnused).
    /// </summary>
    internal static Task<CoreWebView2Environment> EnvironmentOf(Core.ProfileContext profile)
    {
        return profile.Env ??= Create(profile);
        static async Task<CoreWebView2Environment> Create(Core.ProfileContext profile)
        {
            await profile.EngineGone; // the profile's last engine has finished closing (a few seconds at most)
            var data = profile.Folder;
            Directory.CreateDirectory(data);
            var settings = profile.Settings;
            var lowEnd = SuspensionPolicy.ForMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes) == SuspensionSettings.LowEnd;
            var options = new CoreWebView2EnvironmentOptions(BrowserArguments(lowEnd, settings)) { AreBrowserExtensionsEnabled = true };
            if (Engine.LastUsedBy(data) is { } last && Engine.Version is { } ours && last > ours)
                App.Log($"The profile was last opened by engine {last}, newer than Windows' runtime {ours}", null); // for diagnosis
            var env = await CoreWebView2Environment.CreateAsync(null, data, options); // Windows' WebView2 Runtime
            WatchAudio(env); // its sound is called "Vireo" in Windows' volume mixer
            return env;
        }
    }

    /// <summary>Checks only (VIREO_KEEP_ENGINE=1): the engine stays while Vireo waits by the clock, to measure reopening.</summary>
    private static readonly bool KeepEngineForCheck = Environment.GetEnvironmentVariable("VIREO_KEEP_ENGINE") == "1";

    /// <summary>
    /// Nothing uses the page engine any more (no browser or app window, the Apps popup closed): it is let go, so its
    /// processes end and their memory goes back to Windows. The next window or the popup starts it again.
    /// </summary>
    internal static void DropEngineIfUnused()
    {
        foreach (var p in Core.ProfileContext.Loaded.ToList()) DropEngineIfUnused(p);
    }

    /// <summary>The profile's engine goes when nothing of it is open (no window, and Apps is closed or shows another profile).</summary>
    internal static void DropEngineIfUnused(Core.ProfileContext p)
    {
        if (ProfileInUse(p) || (Controls.PrismWidget.IsAlive && (Controls.PrismWidget.Shown == p || Controls.PrismWidget.PageProfile == p))) return;
        if (p.Env is null) return;
        if (KeepEngineForCheck) return; // checks only: what keeping the engine while by the clock would gain (and cost)
        p.Env = null;
        // Its processes take a moment to end. Until they have, a new start in the same folder would join the old engine as
        // it closes (and that page would die with it): the next start waits for it (see EnvironmentOf).
        var pid = p.EnginePid;
        p.EnginePid = 0;
        p.EngineGone = pid == 0 ? Task.CompletedTask : Task.Run(async () =>
        {
            try
            {
                using var old = System.Diagnostics.Process.GetProcessById(pid);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await old.WaitForExitAsync(limit.Token);
            }
            catch { /* already gone, or it took too long: go on */ }
        });
    }

    /// <summary>A page started on a profile's engine: its main process is noted (see DropEngineIfUnused).</summary>
    internal static void NoteEngineProcess(Core.ProfileContext p, Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        try { p.EnginePid = (int)core.BrowserProcessId; } catch { /* the page went away */ }
    }

    /// <summary>A new normal window beside this one (or at <paramref name="at"/>, in screen units), doing <paramref name="fill"/> once ready.</summary>
    internal MainWindow OpenWindow(Func<MainWindow, Task>? fill = null, Point? at = null, WindowPlace? place = null)
    {
        var normal = NormalBounds;
        var win = new MainWindow(false) { Profile = Profile, _fill = fill, _place = place, Width = normal.Width, Height = normal.Height };
        if (at is { } p) { win.Left = p.X; win.Top = p.Y; }
        else { win.Left = normal.Left + 36; win.Top = normal.Top + 36; }
        if (WindowState == WindowState.Maximized && at is null && place is null) win.WindowState = WindowState.Maximized;
        if (QuietStart) win.ShowActivated = false;
        win.Show();
        win.KeepOnScreen();
        return win;
    }

    /// <summary>This window's normal (not maximized or full screen) place and size, for a new window opened beside it.</summary>
    private Rect NormalBounds => WindowState == WindowState.Normal || RestoreBounds.IsEmpty ? new Rect(Left, Top, Width, Height) : RestoreBounds;

    /// <summary>A window opened where a tab was dropped stays whole on that screen (near its right or bottom edge it moves in).</summary>
    private void KeepOnScreen()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || WindowState != WindowState.Normal) return;
        var r = Native.PixelBounds(hwnd);
        var screens = Native.Screens();
        if ((WindowMemory.ScreenFor(r, screens) ?? screens.FirstOrDefault(s => s.Primary)) is not { } screen) return;
        var work = screen.Work;
        var w = Math.Min(r.Width, work.Width);
        var h = Math.Min(r.Height, work.Height);
        var fit = new PixelRect(Math.Clamp(r.X, work.X, work.Right - w), Math.Clamp(r.Y, work.Y, work.Bottom - h), w, h);
        if (fit != r) Native.MoveWindow(hwnd, fit);
    }

    private void OnMenuNewWindow(object sender, RoutedEventArgs e) { HideMenu(); OpenWindow(); }

    /// <summary>
    /// A profile's window comes forward (with <paramref name="link"/>, if any), or one opens: the first one of a profile
    /// brings back its last session. Every profile runs in this one Vireo.
    /// </summary>
    internal static MainWindow OpenProfile(string id, string? link = null)
    {
        var p = Core.ProfileContext.Get(id);
        if (s_windows.LastOrDefault(w => w.Profile == p) is { } open) { open.OpenFromOutside(link ?? ""); return open; }
        var win = new MainWindow { Profile = p };
        win.Show();
        if (!string.IsNullOrWhiteSpace(link)) win.OpenFromOutside(link);
        return win;
    }

    /// <summary>Closes everything of a profile (its browser and app windows), so its data can go.</summary>
    internal static void CloseProfile(string id)
    {
        foreach (var w in s_windows.Concat(s_apps).Concat(s_privates).Where(w => w.Profile.Id == id).ToList()) w.Close();
        if (Core.ProfileContext.Loaded.FirstOrDefault(p => p.Id == id) is { } gone)
        {
            gone.Downloads?.Dispose();
            gone.Downloads = null;
            Services.Schedule.Forget(id);
            DropEngineIfUnused(gone);
        }
    }

    // ---- Moving a tab to a window of its own ----

    /// <summary>
    /// Takes the tab out of this window into a new one, with its page as it is (scroll position, what was typed, back and forward
    /// history). <paramref name="screen"/> is where the mouse let go, in screen pixels.
    /// </summary>
    internal async Task<MainWindow?> MoveToNewWindowAsync(BrowserTab tab, Point? screen = null)
    {
        if (_private || !_tabs.Contains(tab) || _tabs.Count < 2) return null;
        Point? at = null;
        if (screen is { } s)
        {
            at = new Point(s.X / Scale - 120, s.Y / Scale - 18); // the tab lands under the mouse
        }
        var done = new TaskCompletionSource<MainWindow>();
        OpenWindow(async w => { await w.AdoptAsync(tab, this); done.TrySetResult(w); }, at);
        return await done.Task;
    }

    /// <summary>Takes a tab (and its page) from another window.</summary>
    private async Task AdoptAsync(BrowserTab tab, MainWindow from)
    {
        await from.ReleaseTabAsync(tab);
        tab.Owner = this;
        tab.Group = null; // a tab moved on its own leaves its group (a group moved whole is grouped again: MoveGroupToNewWindowAsync)
        _tabs.Add(tab);
        AttachHeader(tab);
        if (tab.View is { } view) { _frame.Attach(view); view.IsVisible = false; }
        await ActivateAsync(tab);
        SaveAnySession();
    }

    /// <summary>Lets go of a tab that moves to another window: its page is kept alive, only taken out of this window.</summary>
    private async Task ReleaseTabAsync(BrowserTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (Active == tab && _tabs.Count > 1)
        {
            // The same tab as when it closes: one right beside it (the place is counted without it, so one after it is +1).
            var n = NextAfterClose(_tabs, index);
            await ActivateAsync(_tabs[n >= index ? n + 1 : n]);
        }
        _tabs.Remove(tab);
        QueueTabs();
        if (tab.View is { } view) _frame.Detach(view);
        if (Active == tab) Active = null;
        if (_onScreen == tab) _onScreen = null;
    }

    // ---- Dragging a tab between windows ----

    private Window? _ghost;
    private System.Windows.Controls.Image? _ghostPicture;
    private BrowserTab? _ghostTab;

    /// <summary>While a tab is dragged away from the strip, a small picture of it follows the mouse (screen pixels).</summary>
    private void OnTabDragMoving(BrowserTab tab, Point screen, bool outside)
    {
        if (!outside || _private) { HideGhost(); return; }
        if (_ghost is null || _ghostTab != tab) ShowGhost(tab);
        Host.Win32.SetWindowPos(new System.Windows.Interop.WindowInteropHelper(_ghost!).Handle, IntPtr.Zero,
            (int)(screen.X - 24 * Scale), (int)(screen.Y - 18 * Scale), 0, 0, Host.Win32.SWP_NOACTIVATE | Host.Win32.SWP_NOZORDER | Host.Win32.SWP_NOSIZE);
    }

    /// <summary>
    /// The interface let go of a tab pulled out of the strip: the window follows the mouse from here (the picture of the tab
    /// under it) until the button is let go, then drops the tab onto another window's tabs, or into a window of its own.
    /// </summary>
    private Task DetachTabAsync(BrowserTab tab, Point screen, double offset)
    {
        if (_private || _tabDragTimer is not null) return Task.CompletedTask;
        var done = new TaskCompletionSource();
        _tabDragTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };
        _tabDragTimer.Tick += async (_, _) =>
        {
            if (!Host.Win32.GetCursorPos(out var c)) return;
            var at = new Point(c.X, c.Y);
            var held = (Host.Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
            var cancelled = (Host.Win32.GetAsyncKeyState(0x1B) & 0x8000) != 0; // Esc: the tab stays where it was
            if (held && !cancelled) { OnTabDragMoving(tab, at, true); return; }
            _tabDragTimer?.Stop();
            _tabDragTimer = null;
            if (cancelled) HideGhost();
            else await OnTabDragEndedAsync(tab, at, true);
            done.TrySetResult();
        };
        OnTabDragMoving(tab, CursorNow(), true);
        _tabDragTimer.Start();
        return done.Task;
    }

    private System.Windows.Threading.DispatcherTimer? _tabDragTimer;

    private static Point CursorNow() => Host.Win32.GetCursorPos(out var c) ? new Point(c.X, c.Y) : default;

    private void ShowGhost(BrowserTab tab)
    {
        HideGhost();
        _ghostTab = tab;
        _ghostPicture = new System.Windows.Controls.Image { Width = 240, Height = 135, Stretch = System.Windows.Media.Stretch.UniformToFill };
        var title = new System.Windows.Controls.TextBlock { Text = tab.DisplayTitle, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10, 7, 10, 8), MaxWidth = 220 };
        var card = new System.Windows.Controls.StackPanel();
        card.Children.Add(new System.Windows.Controls.Border { CornerRadius = new CornerRadius(9, 9, 0, 0), ClipToBounds = true, Background = UiKit.Brush("Surface1"), Child = _ghostPicture, Height = 135, Width = 240 });
        card.Children.Add(title);
        _ghost = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = System.Windows.Media.Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
            ShowActivated = false, Focusable = false, IsHitTestVisible = false, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            Content = new System.Windows.Controls.Border
            {
                Margin = new Thickness(16), CornerRadius = new CornerRadius(10), Background = UiKit.Brush("Surface2"), BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1),
                Opacity = 0.94, Child = card, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5 },
            },
        };
        new System.Windows.Interop.WindowInteropHelper(_ghost).Owner = Handle;
        _ghost.Show();
        _ = PictureOfAsync(tab);
    }

    /// <summary>A small picture of the page for the dragged tab (it arrives a moment later; the title shows meanwhile).</summary>
    private async Task PictureOfAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core) return;
        try
        {
            using var stream = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
            stream.Position = 0;
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 480;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            if (_ghostTab == tab && _ghostPicture is not null) _ghostPicture.Source = image;
        }
        catch { /* the title alone will do */ }
    }

    internal void PreviewTabDrag(BrowserTab tab, Point? screen) { if (screen is { } p) OnTabDragMoving(tab, p, true); else HideGhost(); }
    internal bool DragPreviewShown => _ghost is { IsVisible: true };

    private void HideGhost()
    {
        _ghost?.Close();
        _ghost = null;
        _ghostPicture = null;
        _ghostTab = null;
    }

    /// <summary>
    /// A tab let go away from its strip: onto another window's tabs, it joins that window there (and a window left with no
    /// tabs closes); anywhere else, it gets a window of its own.
    /// </summary>
    private async Task OnTabDragEndedAsync(BrowserTab tab, Point screen, bool outside)
    {
        HideGhost();
        if (!outside || _private || !_tabs.Contains(tab)) return;
        if (WindowWithTabsAt(screen) is { } target) await DropTabAsync(tab, target, screen);
        else if (_tabs.Count > 1) await MoveToNewWindowAsync(tab, screen);
    }

    /// <summary>The other normal window whose tab strip is under this point of the screen (pixels).</summary>
    internal MainWindow? WindowWithTabsAt(Point screen)
    {
        foreach (var w in s_windows.ToList())
        {
            // A tab keeps its profile: it only joins windows of the same one.
            if (w == this || w.Profile != Profile || !w.IsVisible || w.WindowState == WindowState.Minimized) continue;
            if (w.TabStripScreenRect() is { } r && r.Contains(screen)) return w;
        }
        return null;
    }

    /// <summary>Where this window's tabs are on the screen, in pixels, with a little room around them.</summary>
    internal Rect? TabStripScreenRect()
    {
        var t = Shell.Layout.Tabs;
        if (t.Width < 1 || t.Height < 1 || Handle == IntPtr.Zero) return null;
        var p = new Host.Win32.POINT(t.Left, t.Top);
        Host.Win32.ClientToScreen(Handle, ref p);
        var r = new Rect(p.X, p.Y, t.Width, t.Height);
        r.Inflate(24 * Scale, 24 * Scale);
        return r;
    }

    /// <summary>Moves a tab, page alive, into <paramref name="target"/>'s strip where it was dropped.</summary>
    internal async Task DropTabAsync(BrowserTab tab, MainWindow target, Point screen)
    {
        if (target._private || !_tabs.Contains(tab)) return;
        var lastOne = _tabs.Count == 1;
        await target.AdoptAsync(tab, this);
        // Its place among the target's tabs: where the mouse was (the tabs share the strip evenly).
        if (target.TabStripScreenRect() is { } strip && target._tabs.Count > 1)
        {
            var vertical = target._settings.TabSide is TabSide.Left or TabSide.Right;
            var share = vertical ? (screen.Y - strip.Top) / Math.Max(1, strip.Height) : (screen.X - strip.Left) / Math.Max(1, strip.Width);
            target.MoveTab(tab, (int)Math.Round(Math.Clamp(share, 0, 1) * (target._tabs.Count - 1)));
        }
        target.Activate();
        if (lastOne) Close();
    }

    /// <summary>The session is written by the first window, whichever window changed.</summary>
    private void SaveAnySession() => FirstWindowOf(Profile)?.SaveSession();

    /// <summary>Every open profile's session is written (each by its first window).</summary>
    private static void SaveAllSessions() { foreach (var p in Core.ProfileContext.Loaded.ToList()) FirstWindowOf(p)?.SaveSession(); }
}
