using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Spectra.Controls;
using Spectra.Services;

namespace Spectra;

// Mini mode and browser mode. The browser and the Google-apps widget take turns: Alt+M (anywhere), "Mini mode" in the menu
// or the widget's Browser button puts the browser away (hidden, not closed: every tab, scroll position, video and panel
// stays exactly as it was, nothing reloads) and the widget is left, or brings the browser back where it was. The move between
// the two is a picture of the browser shrinking into the widget (and growing back out of it), see Controls/MiniMotion.
// Closing never swaps: closing the last browser window (or the widget in mini mode) hides Spectra in the tray, with music,
// videos and downloads carrying on (see CloseRules); the tray icon brings back what was on screen. One icon in the
// notification area says Spectra is still there whenever the browser is put away (in mini mode or in the tray).
// Mini mode and the tray are remembered across a Windows restart. "Quit Spectra" really ends it.
public partial class MainWindow
{
    private static MainWindow? s_parked;
    /// <summary>Every browser window put away with it (all of them go to mini mode together, and come back together).</summary>
    private static readonly List<MainWindow> s_parkedAll = [];
    private static BitmapSource? s_parkPicture;
    private static bool s_moving;
    private static TrayIcon? s_parkTray;
    /// <summary>Quitting for real: no putting away, every window closes.</summary>
    private static bool s_leaving;
    /// <summary>Quit while in mini mode: the next start is in mini mode too.</summary>
    private static bool s_quitFromMini;
    /// <summary>What the tray icon brings back while Spectra is hidden in the tray.</summary>
    private static TrayRestore s_trayRestore = TrayRestore.Browser;
    private static System.Windows.Threading.DispatcherTimer? s_trayTipTimer;

    /// <summary>The browser is put away behind the widget.</summary>
    internal static bool Parked => s_parked is not null;

    /// <summary>Moving between mini mode and browser mode right now (the picture is shrinking or growing).</summary>
    internal static bool Moving => s_moving;

    /// <summary>Spectra is quitting (the widget does not note itself as closed then).</summary>
    internal static bool Leaving => s_leaving;

    /// <summary>Hidden in the tray: the browser is put away and the widget is not showing either (nothing on screen).</summary>
    internal static bool InTray => Parked && !PrismWidget.IsShowing && !s_moving;

    /// <summary>In mini mode, as the session remembers it (in the tray after mini mode, the widget is what comes back).</summary>
    private static bool InMiniMode => (Parked && (!InTray || s_trayRestore == TrayRestore.Widget)) || s_quitFromMini;

    /// <summary>The last browser window is closing: with "Keep running in the tray" it hides instead (true = do not close).</summary>
    private bool HideInsteadOfClosing()
    {
        var facts = new CloseFacts(_settings.CloseAction, _private, IsApp, EndingSession, s_quitting || s_leaving,
            s_windows.Count == 1 && s_windows[0] == this, _visitEnded, SelfTesting);
        if (CloseRules.ForBrowserWindow(facts) != CloseOutcome.HideToTray) return false;
        HideToTray(CloseRules.Restore(fromMini: false, widgetPinnedAndShowing: PrismWidget.KeepBoth && PrismWidget.IsShowing));
        return true;
    }

    /// <summary>App windows hidden in the tray while they play (they come back from the tray icon, the menu, or opening the app).</summary>
    private static readonly List<MainWindow> s_hiddenApps = [];
    private bool _trayWatched;

    /// <summary>
    /// An app window playing sound is closing: with "Keep running in the tray" it hides instead, so the music goes on (true = do
    /// not close). A quiet app window closes as it always did: each is its own app.
    /// </summary>
    private bool HideAppInsteadOfClosing()
    {
        if (!IsApp || _private || EndingSession || s_quitting || s_leaving || SelfTesting || _visitEnded) return false;
        if (!CloseRules.ToTray(_settings.CloseAction) || Active?.IsPlayingAudio != true) return false;
        if (!_trayWatched)
        {
            _trayWatched = true;
            // Shown again any way at all (the tray, its menu, opening the app from the widget or the Start menu): no longer hidden.
            IsVisibleChanged += (_, _) => { if (IsVisible && s_hiddenApps.Remove(this)) HideParkTrayIfIdle(); };
            Closed += (_, _) => { if (s_hiddenApps.Remove(this)) HideParkTrayIfIdle(); };
        }
        if (!s_hiddenApps.Contains(this)) s_hiddenApps.Add(this);
        ShowParkTray();
        FirstTimeTrayHint();
        // Windows' own minimize animation, then hidden (brought back from its taskbar button meanwhile, it simply stays).
        MinimizeThenHide(cancelled: () => { if (s_hiddenApps.Remove(this)) HideParkTrayIfIdle(); });
        return true;
    }

    /// <summary>The app windows hidden in the tray come back, in front.</summary>
    private static void ShowHiddenApps()
    {
        foreach (var w in s_hiddenApps.ToList()) w.ShowFromTray();
    }

    /// <summary>
    /// A window hidden in the tray comes back: shown still minimized, then restored, so Windows plays its grow-from-the-taskbar
    /// animation (maximized or full screen as it was). Brought back during its minimize, it simply stays.
    /// </summary>
    private void ShowFromTray()
    {
        CancelTrayHide();
        if (!IsVisible) Show();
        UnminimizeAsItWas();
        Activate();
    }

    /// <summary>The tray icon goes once nothing is put away any more: no browser behind the widget and no app hidden in the tray.</summary>
    private static void HideParkTrayIfIdle() { if (!Parked && s_hiddenApps.Count == 0) HideParkTray(); }

    /// <summary>
    /// Spectra goes to the tray: every browser window hides (nothing closes, so music, videos and downloads carry on) and so does
    /// the widget. <paramref name="restore"/> is what the tray icon brings back. <paramref name="quiet"/>: starting with Windows.
    /// </summary>
    internal static void HideToTray(TrayRestore restore, bool quiet = false)
    {
        if (s_moving) return;
        s_trayRestore = restore;
        if (!Parked)
        {
            var w = LastActive is { } last && s_windows.Contains(last) ? last : s_windows.FirstOrDefault();
            if (w is null) return;
            w.PutAwayAll(toTray: true, animate: !quiet);
        }
        PrismWidget.HideWidget();
        ShowParkTray();
        if (s_windows.Count > 0) s_windows[0].SaveSession();
        if (!quiet) FirstTimeTrayHint();
    }

    /// <summary>The first time Spectra hides in the tray, one calm note says where it went (only ever once).</summary>
    private static void FirstTimeTrayHint()
    {
        if (s_parkTray is null || s_settings is not { CloseToTrayHintShown: false } s || SelfTesting) return;
        s.CloseToTrayHintShown = true;
        s.Commit();
        s_parkTray.Balloon("Spectra is still running in the tray", "Right-click the icon to quit.");
    }

    /// <summary>"When you close Spectra": keep running in the tray (true, the default) or quit. One setting for Settings and the widget.</summary>
    internal static bool CloseToTray
    {
        get => CloseRules.ToTray((s_settings ??= Settings.Load(App.ProfileFolder())).CloseAction);
        set
        {
            var s = s_settings ??= Settings.Load(App.ProfileFolder());
            var action = value ? CloseRules.Tray : CloseRules.Quit;
            if (s.CloseAction == action) return;
            s.CloseAction = action;
            s.Commit();
        }
    }

    /// <summary>"Save memory in mini mode" (off by default). One setting for Settings and the widget.</summary>
    internal static bool SaveRamInMini
    {
        get => (s_settings ??= Settings.Load(App.ProfileFolder())).SaveRamInMini;
        set
        {
            var s = s_settings ??= Settings.Load(App.ProfileFolder());
            if (s.SaveRamInMini == value) return;
            s.SaveRamInMini = value;
            s.Commit();
        }
    }

    /// <summary>The tray icon's click: what was on screen before Spectra went to the tray comes back.</summary>
    private static void RestoreFromTray()
    {
        if (s_moving) return;
        var hadApps = s_hiddenApps.Count > 0;
        if (hadApps) ShowHiddenApps(); // the music that was hidden comes back first
        if (!Parked) { if (!hadApps) LastActive?.BringForward(); return; }
        if (!InTray) { PrismWidget.ShowWidget(); return; } // mini mode: the widget comes in front
        switch (s_trayRestore)
        {
            case TrayRestore.Widget: ShowMini(); break;
            case TrayRestore.BrowserAndWidget:
                Unpark(fromWidget: false);
                if (PrismWidget.KeepBoth) { PrismWidget.ShowWidget(quiet: true); PrismWidget.FollowBrowser(LastActive); }
                break;
            default: Unpark(fromWidget: false); break;
        }
    }

    /// <summary>From the tray to mini mode: the widget shows (the browser stays put away).</summary>
    private static void ShowMini()
    {
        PrismWidget.ShowWidget();
        if (s_windows.Count > 0) s_windows[0].SaveSession();
    }

    /// <summary>The widget was closed (or minimized) in mini mode: Spectra goes to the tray, the browser stays put away.</summary>
    internal static void WidgetClosedInMini() => HideToTray(TrayRestore.Widget);

    /// <summary>Alt+M, the menu's Mini mode, the widget's Browser button: from one mode to the other.</summary>
    internal static void ToggleMini()
    {
        if (s_moving) return;
        if (InTray) { ShowMini(); return; } // nothing on screen: mini mode
        if (Parked) { Unpark(); return; }
        var w = LastActive is { } last && s_windows.Contains(last) ? last : s_windows.FirstOrDefault();
        if (w is null)
        {
            // Only app windows (or nothing) are open: the browser opens.
            if (InBackground) OpenBrowserFromBackground(null);
            else { var fresh = new MainWindow(); fresh.Show(); }
            return;
        }
        w.Park();
    }

    private void OnMenuMini(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; if (IsApp) ToggleMini(); else Park(); }

    /// <summary>Hides every browser window (their tabs stay exactly as they are) and leaves the widget in their place.</summary>
    internal void Park(bool animate = true)
    {
        if (InTray) { ShowMini(); return; }
        PutAwayAll(toTray: false, animate);
    }

    /// <summary>
    /// Hides every browser window. For mini mode the widget is left in their place (the picture shrinks into it); for the tray
    /// they simply hide, at once, and nothing takes their place.
    /// </summary>
    private async void PutAwayAll(bool toTray, bool animate = true)
    {
        if (_private || IsApp || Parked || s_moving) return;
        if (toTray) PrismWidget.HideWidget(); // fades out as the browser minimizes (before the move starts: no picture here)
        s_moving = true;
        try
        {
            var windows = s_windows.Where(w => w == this || w.IsVisible).ToList();
            foreach (var w in windows) PrismWidget.LetGoOf(w); // mini mode: the widget stands on its own
            foreach (var w in windows) { w.HideGhost(); w.MenuPopup.IsOpen = false; }
            var hwnd = new WindowInteropHelper(this).Handle;
            var showing = IsVisible && WindowState != WindowState.Minimized;
            var picture = animate && showing && !toTray ? Native.Picture(hwnd) : null;
            var from = Native.PixelBounds(hwnd);
            s_parked = this;
            s_parkedAll.Clear();
            s_parkedAll.AddRange(windows);
            s_parkPicture = picture ?? s_parkPicture;
            ShowParkTray();
            if (toTray)
            {
                // Each window plays Windows' own minimize animation, then hides (a window already out of sight hides at once).
                foreach (var w in windows) w.MinimizeThenHide(quiet: !animate, hidden: w.SettleStartPlace, cancelled: w.BackDuringTrayMinimize);
                SleepPutAwayTabs(windows);
                return;
            }
            PrismWidget.ShowWidget(quiet: QuietStart && !IsActive);
            SaveSession();
            // The first time in a session the widget's page is still starting: the browser waits (on screen, as it is) for it,
            // so the picture shrinks into the real widget rather than an empty grey one.
            await PrismWidget.ReadyAsync(1500);
            void HideAll() { foreach (var w in windows) w.Hide(); }
            if (picture is not null && PrismWidget.ScreenRect is { } to) await MiniMotion.RunAsync(picture, from, to, 1, 0.12, started: HideAll);
            else HideAll();
            // Out of sight now: a window that started in mini mode goes to its remembered place, ready to come back there.
            foreach (var w in windows) w.SettleStartPlace();
            SleepPutAwayTabs(windows);
        }
        finally { s_moving = false; }
    }

    /// <summary>The put-away browser comes back (from Alt+M, the widget, the tray icon, a link, or another start).</summary>
    /// <param name="fromWidget">The widget goes as the browser grows out of it (mini mode ends); from the tray the browser just shows.</param>
    internal static async void Unpark(bool fromWidget = true)
    {
        if (s_parked is not { } w) { LastActive?.BringForward(); return; }
        if (s_moving) return;
        s_moving = true;
        try
        {
            var from = PrismWidget.ScreenRect;
            var hwnd = new WindowInteropHelper(w).Handle;
            var to = Native.PixelBounds(hwnd);
            var picture = w.WindowState == WindowState.Minimized || w._fullscreen ? null : s_parkPicture;
            if (fromWidget && from is { } f && picture is not null)
                await MiniMotion.RunAsync(picture, f, to, 0.12, 1, started: HideWidgetUnlessPinned, ending: () => w.OpenFromOutside(""));
            else
            {
                HideWidgetUnlessPinned();
                w.OpenFromOutside(""); // shows it again (see ComeBack) and brings it in front
            }
        }
        finally { s_moving = false; }
    }

    /// <summary>
    /// Its taskbar button was clicked while it was minimizing to the tray: Spectra stays on screen (every window put away with
    /// it comes back, and the pinned widget too if it was showing).
    /// </summary>
    private void BackDuringTrayMinimize()
    {
        if (!Parked) return; // already coming back (ComeBack calls off every pending hide)
        var restore = s_trayRestore;
        ComeBack();
        if (restore == TrayRestore.BrowserAndWidget && PrismWidget.KeepBoth) { PrismWidget.ShowWidget(quiet: true); PrismWidget.FollowBrowser(this); }
    }

    /// <summary>Browser mode is the browser alone, unless the widget is pinned to stay with it (both at once).</summary>
    private static void HideWidgetUnlessPinned() { if (!PrismWidget.KeepBoth) PrismWidget.HideWidget(); }

    /// <summary>Called as a window is shown again: mini mode is over, every window put away with it comes back.</summary>
    private void ComeBack()
    {
        if (!Parked || (s_parked != this && !s_parkedAll.Contains(this))) return;
        var all = s_parkedAll.Count > 0 ? s_parkedAll.ToList() : [s_parked!];
        s_parked = null;
        s_parkedAll.Clear();
        s_parkPicture = null;
        HideWidgetUnlessPinned(); // browser mode is the browser alone, unless the widget is pinned beside it
        foreach (var w in all.Where(w => s_windows.Contains(w)))
        {
            // Still minimizing on its way to the tray: it stays (and is restored below, with the others).
            var pending = w.TrayHidePending;
            w.CancelTrayHide();
            w.WakeActiveTab();
            if (w.IsVisible && !pending) continue;
            if (!w.IsVisible)
            {
                if (w != this) w.ShowActivated = false;
                w.Show(); // a window hidden minimized shows on the taskbar first, then grows back out of it
                w.ShowActivated = true;
            }
            if (w != this) w.UnminimizeAsItWas();
        }
        HideParkTrayIfIdle();
        if (s_windows.Count > 0) s_windows[0].SaveSession();
    }

    /// <summary>
    /// Spectra's one icon in the notification area while the browser is put away (mini mode or the tray): a click brings back
    /// what was on screen, a right-click opens its menu, and the tooltip says what is playing.
    /// </summary>
    private static void ShowParkTray()
    {
        if (s_parkTray is not null) return;
        s_parkTray = new TrayIcon(CloseRules.Tip(PlayingTitle()));
        // (After the click's message is handled: the menu runs a loop of its own.)
        s_parkTray.Clicked += () => Application.Current.Dispatcher.BeginInvoke(RestoreFromTray);
        s_parkTray.RightClicked += () => Application.Current.Dispatcher.BeginInvoke(ShowTrayMenu);
        s_trayTipTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        s_trayTipTimer.Tick += (_, _) => { if (s_parkTray is { } t) t.Tip = CloseRules.Tip(PlayingTitle(), NowPlaying()?.Tab.IsMuted == true); };
        s_trayTipTimer.Start();
    }

    /// <summary>The title of the tab playing sound now, if one is.</summary>
    private static string? PlayingTitle() => NowPlaying() is { Playing: true } now ? now.Tab.DisplayTitle : null;

    /// <summary>Open browser · Mini mode · Pause/Play "title" (with something playing) · Quit Spectra.</summary>
    private static void ShowTrayMenu()
    {
        if (s_parkTray is not { } tray) return;
        var now = NowPlaying();
        var labels = CloseRules.Menu(now?.Tab.DisplayTitle, now?.Playing == true, now?.Tab.IsMuted == true);
        var items = labels.Select(label => label switch
        {
            null => ((string, Action)?)null,
            "Open browser" => (label, () => Unpark(fromWidget: false)),
            "Mini mode" => (label, () => { if (Parked) ShowMini(); else ToggleMini(); }),
            "Quit Spectra" => (label, QuitAll),
            CloseRules.Unmute => (label, ToggleNowPlayingMute),
            _ => (label, ToggleNowPlaying),
        }).ToList();
        // Each app window hidden in the tray can be opened from here too ("Open YouTube").
        items.InsertRange(0, s_hiddenApps.Select(w => ((string, Action)?)($"Open {w._app?.Name ?? w.Title}", w.ShowFromTray)));
        tray.ShowMenu(items);
    }

    private static void HideParkTray()
    {
        s_trayTipTimer?.Stop();
        s_trayTipTimer = null;
        s_parkTray?.Dispose();
        s_parkTray = null;
    }

    /// <summary>For tests: the tray icon is there, its tooltip, the menu last shown, and its click.</summary>
    internal static bool ParkTrayShown => s_parkTray is not null;
    internal static string? ParkTrayTip => s_parkTray?.Tip;
    internal static IReadOnlyList<string?> ParkTrayMenu => CloseRules.Menu(NowPlaying()?.Tab.DisplayTitle, NowPlaying()?.Playing == true, NowPlaying()?.Tab.IsMuted == true);
    internal static void ClickParkTrayForTest() => RestoreFromTray();

    /// <summary>Ends Spectra: every window closes (a put-away one is shown first, in case it has a question to ask).</summary>
    internal static void QuitAll()
    {
        s_leaving = true;
        s_quitFromMini = InMiniMode;
        try
        {
            foreach (var w in EveryWindow)
            {
                // A put-away window is closed hidden (its session is saved as it closes); it is shown only if downloads would ask.
                if (!w.IsVisible && w.NeedsToAskBeforeClosing) { w.ComeBack(); w.Show(); }
                w.Close();
            }
        }
        finally { s_leaving = false; }
        if (s_windows.Count == 0 && s_apps.Count == 0) HideParkTray();
    }

    /// <summary>Closing would ask about running downloads (so the window must be on screen to ask).</summary>
    private bool NeedsToAskBeforeClosing =>
        !_private && !IsApp && s_windows.Count == 1 && s_apps.Count == 0 && !Resident && _settings.CloseWithDownloads == "ask"
        && Downloads.Items.Any(i => i.State is Spectra.Downloads.DownloadState.Downloading or Spectra.Downloads.DownloadState.Queued);

    private void OnMenuQuit(object sender, RoutedEventArgs e) { MenuPopup.IsOpen = false; QuitAll(); }
}
