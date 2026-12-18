using System.IO;
using System.Windows;
using System.Windows.Threading;
using Vireo.Services;

namespace Vireo;

public partial class App : Application
{
    private readonly Queue<DateTime> _recent = new();

    /// <summary>How many problems have been written to the log this run (the self-test expects none).</summary>
    internal static int Errors;

    /// <summary>Where problems are written down, so a crash leaves something to look at.</summary>
    /// A profile kept elsewhere (VIREO_DATA: tests and developers) keeps its own log, so a test run never writes into the
    /// person's real one.
    public static string CrashLogPath =>
        Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 } data
            ? Path.Combine(Path.GetFullPath(data), "crash.log")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vireo", "crash.log");

    /// <summary>The profile asked for when Vireo started ("--profile work"); empty for the default one. Every window has its
    /// own (see MainWindow.Profile): this is only where the first window starts.</summary>
    internal static string StartProfileId { get; private set; } = ProfileFrom(Environment.GetCommandLineArgs());

    /// <summary>The id after "--profile", if it is a valid one.</summary>
    internal static string ProfileFrom(string[] args)
    {
        var i = Array.IndexOf(args, "--profile");
        return i >= 0 && i + 1 < args.Length && Profiles.ValidId(args[i + 1]) ? args[i + 1] : "";
    }

    /// <summary>The first profile's folder, which also keeps what belongs to Vireo as a whole (the look, Apps' own choices).</summary>
    internal static string AppFolder() => Core.ProfileContext.Default.Folder;

    internal static SingleInstance? Instance;

    /// <summary>True for the value that follows an option taking one ("--profile Work"), so it is not taken for a link.</summary>
    internal static bool IsOptionValue(string arg)
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, arg);
        return i > 0 && args[i - 1] is "--profile";
    }

    /// <summary>The look in use: the light one (Settings "Look": light, or system with Windows' apps light), else dark.</summary>
    internal static bool LightLook { get; private set; }

    /// <summary>The black look: the dark one with pure black behind everything (Settings "Look": black).</summary>
    internal static bool BlackLook { get; private set; }

    /// <summary>The look a saved "Look" setting gives: light, dark or black ("system" follows Windows' apps).</summary>
    internal static string LookFor(string look) =>
        look == "light" || (look == "system" && WindowsAppsUseLight()) ? "light" : look == "black" ? "black" : "dark";

    /// <summary>The look Vireo is wearing now.</summary>
    internal static string CurrentLook => LightLook ? "light" : BlackLook ? "black" : "dark";

    /// <summary>The "Windows" colour theme is in use (else Vireo's own).</summary>
    internal static bool WindowsTheme { get; private set; }

    /// <summary>The look's two dictionaries in the app's resources (its colours, then the theme on them).</summary>
    private ResourceDictionary? _palette, _theme;

    /// <summary>The chosen look's colours, then the theme on them (its StaticResources find that look's colours).</summary>
    private void LoadLook()
    {
        var look = "system";
        var theme = "vireo";
        try { var s = Settings.Load(AppFolder()); look = s.Look; theme = s.ColorTheme; } catch { /* the defaults */ }
        PutOnLook(look, theme);
        // Vireo's mark in the theme's colours: the teal bird, or the grey theme's black-and-white one (as Spectra had it).
        GreyMark = WindowsTheme;
        Resources["AppMark"] = Resources[WindowsTheme ? "AppMarkGrey" : "AppMarkTeal"];
        // "Follow Windows": when Windows goes light or dark, Vireo follows at once.
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color)
                Dispatcher.BeginInvoke(() => ChangeLook(s_look, WindowsTheme ? "windows" : "vireo"));
        };
    }

    /// <summary>The look as chosen ("system" follows Windows).</summary>
    private static string s_look = "system";

    private void PutOnLook(string look, string theme)
    {
        s_look = look;
        LightLook = LookFor(look) == "light";
        BlackLook = LookFor(look) == "black";
        // The colour theme: Vireo's own (teal) or Windows' (its accent colour, Mica and greys, from Chethiya's Spectra).
        WindowsTheme = theme == "windows";
        var palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/Palette.{(WindowsTheme ? "Windows" : "")}{(LightLook ? "Light" : BlackLook ? "Black" : "Dark")}.xaml") };
        if (WindowsTheme) ApplyWindowsAccent(palette, LightLook);
        // The palette goes in first: the theme's StaticResources look its colours up as the theme is read.
        var at = _palette is null ? -1 : Resources.MergedDictionaries.IndexOf(_palette);
        if (at < 0) Resources.MergedDictionaries.Add(palette);
        else
        {
            Resources.MergedDictionaries.Remove(_theme!);
            Resources.MergedDictionaries[at] = palette;
        }
        var themeDict = new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Theme.xaml") };
        if (at < 0) Resources.MergedDictionaries.Add(themeDict); else Resources.MergedDictionaries.Insert(at + 1, themeDict);
        _palette = palette; _theme = themeDict;
    }

    /// <summary>
    /// The look or the colours were changed (in Settings, the welcome, or Windows went light or dark under "Follow Windows"):
    /// everything wears them at once, without starting again. Returns whether anything changed.
    /// </summary>
    internal static bool ChangeLook(string look, string theme)
    {
        if (Current is not App app) return false;
        var same = LookFor(look) == CurrentLook && (theme == "windows") == WindowsTheme;
        s_look = look;
        if (same) return false;
        app.PutOnLook(look, theme);
        Vireo.MainWindow.WearLookEverywhere();
        return true;
    }

    /// <summary>The black-and-white bird is worn (the grey theme, or the welcome showing it before it is chosen).</summary>
    internal static bool GreyMark { get; set; }

    /// <summary>Vireo's icon file for the colour theme (taskbar, notification area, volume mixer).</summary>
    internal static string IconPath => System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", GreyMark ? "vireo-grey.ico" : "vireo.ico");

    /// <summary>Windows' accent colour in use (as the look shows it), for the built-in pages; null when Windows gives none.</summary>
    internal static (System.Windows.Media.Color Fill, System.Windows.Media.Color Hover, System.Windows.Media.Color Ink)? WindowsAccent { get; private set; }

    /// <summary>
    /// Follows the Windows colour system: the accent the person picked in Windows Settings (Personalisation, Colours) replaces
    /// the palette's, in the shade Windows itself uses for the look (a lighter one on dark, a deeper one on light). Read at start.
    /// </summary>
    private static void ApplyWindowsAccent(ResourceDictionary palette, bool light)
    {
        if (ReadAccentPalette() is not { } shades) return;
        // AccentPalette: light 3, light 2, light 1, accent, dark 1, dark 2, dark 3.
        var fill = light ? shades[4] : shades[1];
        var hover = light ? shades[3] : shades[0];
        var text = light ? shades[5] : shades[1];
        static double Luma(System.Windows.Media.Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        static System.Windows.Media.Color Mix(System.Windows.Media.Color c, byte to, double t) =>
            System.Windows.Media.Color.FromRgb((byte)(c.R + (to - c.R) * t), (byte)(c.G + (to - c.G) * t), (byte)(c.B + (to - c.B) * t));
        // A muted accent (grey, say) would be hard to read as text: it is brightened (dark look) or deepened (light look) until it reads.
        for (var t = 0.1; t <= 1 && (light ? Luma(text) > 0.3 : Luma(text) < 0.62); t += 0.1) text = Mix(light ? shades[5] : shades[1], (byte)(light ? 0 : 255), t);
        if (!light && Luma(fill) < 0.45) fill = Mix(fill, 255, 0.35);
        if (!light && Luma(hover) <= Luma(fill)) hover = Mix(fill, 255, 0.2);
        var ink = Luma(fill) > 0.55 ? System.Windows.Media.Color.FromRgb(0x10, 0x10, 0x10) : System.Windows.Media.Colors.White;
        var soft = System.Windows.Media.Color.FromArgb((byte)(light ? 0x1F : 0x24), fill.R, fill.G, fill.B);
        WindowsAccent = (fill, hover, ink);
        void Set(string colorKey, string? brushKey, System.Windows.Media.Color c)
        {
            palette[colorKey] = c;
            if (brushKey is not null) palette[brushKey] = new System.Windows.Media.SolidColorBrush(c);
        }
        Set("AccentColor", "AccentFill", fill);
        Set("AccentHoverColor", "AccentHover", hover);
        Set("AccentInkColor", "AccentInk", ink);
        Set("AccentSoftColor", "AccentSoft", soft);
        Set("AccentTextColor", "Accent", text);
    }

    private static System.Windows.Media.Color[]? ReadAccentPalette()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
            if (key?.GetValue("AccentPalette") is not byte[] { Length: >= 28 } b) return null;
            return Enumerable.Range(0, 7).Select(i => System.Windows.Media.Color.FromRgb(b[i * 4], b[i * 4 + 1], b[i * 4 + 2])).ToArray();
        }
        catch { return null; }
    }

    internal static bool WindowsAppsUseLight()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    /// <summary>
    /// What ends Vireo: its last window closing (the default), or only Vireo itself (it stays by the clock). WPF's own rule
    /// cannot be used: browser windows are not WPF windows, so WPF would end Vireo when a small window of its own closed (a
    /// dialog's stand-in), with browser windows still open.
    /// </summary>
    internal static ShutdownMode EndWhen { get; set; } = ShutdownMode.OnLastWindowClose;

    private static void EndIfLastClosed()
    {
        if (EndWhen != ShutdownMode.OnLastWindowClose || Vireo.Host.Surface.OpenCount > 0) return;
        // A window of WPF's own still on screen (the Apps popup, the tray's downloads) keeps Vireo, as WPF's rule did.
        if (Current.Windows.OfType<Window>().Any(w => w.IsVisible && w.Width > 2)) return;
        Current.Shutdown();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Services.StartupTrace.Mark("app start");
        HookSessionEnd();
        ShutdownMode = ShutdownMode.OnExplicitShutdown; // Vireo decides (EndWhen)
        // A self-test, or any copy started on a data folder of its own (VIREO_DATA: tests and developers), keeps to its own
        // list of profiles: the person's own profiles (their names, their folders) never show and cannot be changed from it.
        if ((e.Args.Contains("--selftest") || Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 }) && Environment.GetEnvironmentVariable("VIREO_PROFILES_ROOT") is null)
            Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", System.IO.Path.Combine(Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 } data
                ? data : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-selftest"), "profiles-root"));
        // ...and never reaches Windows' real start-up list (the Run key): it keeps to the self-test's own key.
        if (e.Args.Contains("--selftest") || Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 })
            Vireo.MainWindow.AutoStartKey = Vireo.SelfTest.TestRunKey;
        Vireo.Host.Surface.AllClosed += () => Current?.Dispatcher.BeginInvoke(EndIfLastClosed); // none while the app itself is ending
        // "Vireo.exe --pin-apps <shortcut>": pins Vireo Apps to the taskbar, then ends (see Services/TaskbarPin).
        if (e.Args.Length >= 2 && e.Args[0] == "--pin-apps") { Shutdown(Services.TaskbarPin.Pin(e.Args[1]) ? 0 : 1); return; }
        // Checks only: draw everything without the graphics card, as on a PC whose graphics driver is missing or refused
        // (VIREO_SOFTWARE=1), to see what Vireo looks and feels like there.
        if (Environment.GetEnvironmentVariable("VIREO_SOFTWARE") == "1")
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        LoadLook();
        Accessibility.NameButtonsEverywhere();
        // "Vireo.exe --register" lists Vireo among the browsers Windows can use, then quits.
        // Setup's last step: in Windows' list of browsers, and "Start with Windows" (if on) starts this install, no other copy.
        if (e.Args.Contains("--register")) { DefaultBrowser.Register(Environment.ProcessPath!); AutoStart.Claim(Environment.ProcessPath!); Shutdown(0); return; }
        // Uninstalling: out of the list of browsers, and the downloader no longer starts with Windows.
        if (e.Args.Contains("--unregister")) { DefaultBrowser.Unregister(); AutoStart.RemoveAll(); Shutdown(0); return; }

        // Only one Vireo, whatever the profile: a second launch hands its request (and the profile it names) to the first and leaves.
        var instance = new SingleInstance(AppFolder());
        // "Vireo.exe --quit" (the uninstaller, before it removes the files): the running Vireo saves everything and quits,
        // as its own Quit does; with none running there is nothing to do.
        if (e.Args.Contains("--quit"))
        {
            if (!instance.IsFirst) instance.Send(ForProfile("", QuitRequest));
            instance.Dispose();
            Shutdown(0);
            return;
        }
        if (!instance.IsFirst)
        {
            // Windows starting Vireo at sign-in (or after an update) while it already runs: nothing to do, and nothing comes forward.
            if ((e.Args.Contains("--downloads") && e.Args.Contains("--quiet")) || e.Args.Contains("--startup") || e.Args.Contains("--restore")) { instance.Dispose(); Shutdown(0); return; }
            // "--downloads" (the Start menu's Vireo Downloads) brings the running Vireo's downloads forward.
            var link = e.Args.Contains("--downloads") ? DownloadsRequest : e.Args.Contains("--widget") ? WidgetRequest
                : e.Args.Contains("--private") ? PrivateWindowRequest : e.Args.Contains("--new-window") ? NewWindowRequest
                : AppArg(e.Args) is { } appId ? AppRequest + appId : e.Args.FirstOrDefault(a => !a.StartsWith("--") && !IsOptionValue(a)) ?? "";
            if (instance.Send(ForProfile(StartProfileId, link, StartProfileNamed))) { instance.Dispose(); Shutdown(0); return; }
        }
        else
        {
            Instance = instance;
            instance.Received += request => Dispatcher.BeginInvoke(() =>
            {
                var (profile, link) = ProfileOf(request);
                if (link == QuitRequest) { Vireo.MainWindow.QuitAll(); return; }
                if (link == DownloadsRequest) { Vireo.MainWindow.ShowDownloadsFromOutside(); return; }
                // A magnet link or a .torrent file opened with Vireo: the Add torrent sheet in the Downloads window.
                if (Vireo.MainWindow.OpenTorrentFromOutside(link)) return;
                // "Vireo.exe --widget" (Apps pinned on the taskbar, Alt+G from a shortcut): Apps comes up, with or without the browser.
                if (link == WidgetRequest) { Vireo.Controls.PrismWidget.ShowWidget(); return; }
                // The taskbar's "New window" and "New private window": in the profile named, else the one used last.
                if (link == NewWindowRequest || link == PrivateWindowRequest) { Vireo.MainWindow.NewWindowFromOutside(profile, inPrivate: link == PrivateWindowRequest); return; }
                // "Vireo.exe --app=gmail" (a pinned app, its shortcut): that app's window comes forward, or opens.
                if (link.StartsWith(AppRequest, StringComparison.Ordinal)) { Vireo.MainWindow.OpenAppById(link[AppRequest.Length..], profile ?? ""); return; }
                // The browser comes forward, or opens again (it was closed while the downloader, an app window or Apps ran).
                Vireo.MainWindow.OpenBrowserFromOutside(link, profile);
            });
        }
        // Vireo's own page engine must be there (a damaged install says so once, instead of failing page by page).
        if (!Services.Engine.EnsurePresent()) { Instance?.Dispose(); Shutdown(1); return; }
        // A steady 30 frames a second on machines that draw without a graphics card (see Motion).
        Motion.TuneForThisMachine();
        Motion.SettleContextMenus();
        // "When downloads finish: shut down" warns for a minute first, with Cancel in front.
        WhenDone.Warn = what => new Vireo.Controls.WhenDoneCountdown(what, WhenDone.Warning).Run();
        base.OnStartup(e);
        ForgetOldPrivateDownloads();
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log("Unhandled (fatal)", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { Log("Background task", args.Exception); args.SetObserved(); };

        // Alt+G (Apps) and Alt+M (mini mode) from anywhere, for as long as Vireo runs (unless turned off in Settings).
        if (!e.Args.Contains("--selftest")) Vireo.Controls.PrismWidget.RegisterHotkeys();
        // Profiles removed more than 7 days ago: their data goes now.
        if (!e.Args.Contains("--selftest")) _ = Task.Run(() => Profiles.Purge());
        // Right-click on the taskbar: "Open as <profile>", once Vireo is up.
        Dispatcher.BeginInvoke(Vireo.MainWindow.ShowJumpList, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Dispatcher.BeginInvoke(Vireo.MainWindow.ShowMarkOnShortcuts, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // Torrents find people through the internet, except in a self-test (only peers on this computer).
        Vireo.Downloads.TorrentHost.Network = !e.Args.Contains("--selftest");
        // "Vireo.exe --downloads": only the downloader, in the notification area; no browser window and no page engine.
        if (e.Args.Contains("--downloads") && !e.Args.Contains("--selftest")) Vireo.MainWindow.StartDownloaderOnly(quiet: e.Args.Contains("--quiet"));
        // Started for a magnet link or a .torrent file: only the downloader, with the Add torrent sheet.
        else if (!e.Args.Contains("--selftest") && e.Args.FirstOrDefault(a => !a.StartsWith("--") && !IsOptionValue(a)) is { } torrentLink && Vireo.MainWindow.IsTorrentLink(torrentLink))
        {
            Vireo.MainWindow.StartDownloaderOnly(quiet: true);
            Vireo.MainWindow.OpenTorrentFromOutside(torrentLink);
        }
        // At sign-in (Start Vireo with Windows): only the small icon by the clock, no browser and no page engine; the browser
        // and Apps open from it when wanted. "Keep Apps ready at sign-in" starts the page engine too, so Apps opens at once.
        else if (e.Args.Contains("--startup") && !e.Args.Contains("--selftest"))
        {
            Vireo.MainWindow.StartDownloaderOnly(quiet: true);
            if (Vireo.MainWindow.SettingsNow.KeepAppsReadyAtSignIn) _ = Vireo.MainWindow.SharedEnvironmentAsync();
        }
        // "Vireo.exe --widget" (Apps pinned on the taskbar): Apps alone, over the small icon by the clock; no browser window.
        else if (e.Args.Contains("--widget") && !e.Args.Contains("--selftest"))
        {
            Vireo.MainWindow.StartDownloaderOnly(quiet: true);
            Vireo.Controls.PrismWidget.ShowWidget();
        }
        // "Vireo.exe --frame-check [address]": one window of the new frame, to check the drawing path on a PC (Host/FrameCheck).
        else if (e.Args.Contains("--frame-check"))
            _ = Vireo.Host.FrameCheck.RunAsync(e.Args.FirstOrDefault(a => a.StartsWith("http", StringComparison.OrdinalIgnoreCase)) ?? "https://example.com/");
        // "Vireo.exe --app=<id>": only that app's window (the browser opens when a link from it needs one).
        else if (AppArg(e.Args) is { } startApp && Vireo.MainWindow.ResolveApp(startApp) is { } app) _ = Vireo.MainWindow.OpenAppAsync(app);
        // Started for a link of one of your apps (Vireo as the default browser): only that app's window, at the link.
        else if (!e.Args.Contains("--selftest") && e.Args.FirstOrDefault(a => !a.StartsWith("--") && !IsOptionValue(a)) is { } startLink
            && Vireo.MainWindow.OpenInApp(startLink))
            Vireo.MainWindow.StartLinkTaken();
        else
        {
            // Started by Windows: at sign-in ("--startup", Start Vireo with Windows) or after it restarted for an update ("--restore").
            // The last session comes back quietly: no welcome, nothing taking the keyboard or coming in front of what you do.
            var quiet = e.Args.Contains("--startup") || e.Args.Contains("--restore");
            Vireo.MainWindow.QuietStart = quiet;
            if (e.Args.Contains("--startup"))
                try { Vireo.MainWindow.StartMinimizedNow = Settings.Load(AppFolder()).StartMinimized; } catch { /* the default */ }
            // What was open when Vireo last ended, read before this window (which writes the list again) is made.
            Vireo.MainWindow.ReadOpenProfilesAtStart();
            Services.StartupTrace.Mark("making the window");
            var browser = new Vireo.MainWindow();
            // A plain start (no profile named, no link): the profile used last, in front; the others open at the last quit come
            // back behind it (below).
            var plain = !StartProfileNamed && !e.Args.Any(a => !a.StartsWith("--") && !IsOptionValue(a));
            if (plain && !e.Args.Contains("--selftest") && Vireo.MainWindow.SavedLastProfile() is { } last && last != browser.Profile.Id)
                browser.Profile = Core.ProfileContext.Get(last);
            // Started for a link with two or more profiles: the site's rule (or Settings' "always <profile>") says where it opens.
            if (!StartProfileNamed && e.Args.FirstOrDefault(a => !a.StartsWith("--") && !IsOptionValue(a)) is { } firstLink
                && Vireo.MainWindow.RouteLink(firstLink, canAsk: false) is (_, { } routed) && routed != browser.Profile.Id)
                browser.Profile = Core.ProfileContext.Get(routed);
            if (quiet) browser.ShowActivated = false;
            Services.StartupTrace.Mark("window made");
            // The engine starts now, for the profile this window opens with: its processes start while the window does its own
            // first work (history, downloads, the ad lists), instead of after it.
            _ = Vireo.MainWindow.EnvironmentOf(browser.Profile);
            browser.Show();
            Services.StartupTrace.Mark("window shown");
            // Started from the taskbar's "New private window": a private window comes with it.
            if (e.Args.Contains("--private")) _ = browser.Ready.ContinueWith(_ => browser.Dispatcher.BeginInvoke(browser.OpenPrivateWindow), TaskScheduler.Default);
            // The other profiles open at the last quit come back with it (not when this start named a profile or a link).
            if (plain && !e.Args.Contains("--selftest"))
                Vireo.MainWindow.ReopenOtherProfiles(browser.Profile.Id);
        }
    }

    /// <summary>What a second start sends for a profile named on its command line ("vireo:profile:work|" before the request).</summary>
    internal const string ProfileRequest = "vireo:profile:";

    internal static string ForProfile(string profile, string request, bool named = false) =>
        profile.Length > 0 || named ? $"{ProfileRequest}{profile}|{request}" : request;

    /// <summary>The start named its profile ("--profile work"; "--profile -" is the first profile, as the jump list opens it).</summary>
    internal static bool StartProfileNamed => Environment.GetCommandLineArgs().Contains("--profile");

    /// <summary>The profile a request names (null when it names none) and the request itself.</summary>
    internal static (string? Profile, string Request) ProfileOf(string request)
    {
        if (!request.StartsWith(ProfileRequest, StringComparison.Ordinal)) return (null, request);
        var bar = request.IndexOf('|');
        if (bar < 0) return (null, request);
        var id = request[ProfileRequest.Length..bar];
        return (id.Length == 0 || Profiles.ValidId(id) ? id : null, request[(bar + 1)..]);
    }

    /// <summary>What a second start sends for "New window" and "New private window" (the taskbar's right-click list).</summary>
    internal const string NewWindowRequest = "vireo:new-window";
    internal const string PrivateWindowRequest = "vireo:new-private";

    /// <summary>What a second start sends to ask for the downloads (not an address: it cannot be mistaken for one).</summary>
    internal const string DownloadsRequest = "vireo:downloads";

    /// <summary>What a second start sends to ask for an app's window ("Vireo.exe --app=gmail" → "vireo:app:gmail").</summary>
    internal const string AppRequest = "vireo:app:";

    /// <summary>The app id after "--app=", if it is a plain one.</summary>
    internal static string? AppArg(string[] args) =>
        args.FirstOrDefault(a => a.StartsWith("--app=", StringComparison.Ordinal))?[6..] is { Length: > 0 and <= 60 } id
        && System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]*$") ? id : null;

    /// <summary>What a second start sends to ask the running Vireo to save and quit ("Vireo.exe --quit").</summary>
    internal const string QuitRequest = "vireo:quit";

    /// <summary>What a second start sends to ask for the Prism widget ("Vireo.exe --widget").</summary>
    internal const string WidgetRequest = "vireo:widget";

    private static int s_sessionSaved, s_sessionEnded;

    /// <summary>Vireo's own windows say the session is ending (they are not WPF windows, so OnSessionEnding is not raised for them).</summary>
    private static void HookSessionEnd()
    {
        Host.Surface.SessionEndingAsked += () =>
        {
            if (Interlocked.Exchange(ref s_sessionSaved, 1) == 1) return;
            Vireo.MainWindow.EndingSession = true;
            Vireo.MainWindow.SaveEverythingNow();
        };
        Host.Surface.SessionEnded += () =>
        {
            if (Interlocked.Exchange(ref s_sessionEnded, 1) == 1) return;
            Vireo.MainWindow.EndingSession = true;
            if (Interlocked.Exchange(ref s_sessionSaved, 1) == 0) Vireo.MainWindow.SaveEverythingNow();
            // What OnExit does, now: Windows may end the process as soon as this message is answered.
            Services.Settings.WaitForWrites();
            Vireo.MainWindow.ClearCrashMarker();
            Services.TrayIcon.RemoveAll();
            Current.Shutdown();
        };
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows is shutting down or signing out: no question, no background; downloads are kept for next time.
        Vireo.MainWindow.EndingSession = true;
        // Everything is written now (windows, tabs, places, apps, the widget): Windows may not wait for the windows to close.
        Vireo.MainWindow.SaveEverythingNow();
        if (Vireo.MainWindow.InBackground) Vireo.MainWindow.QuitFromBackground();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Services.Settings.WaitForWrites(); // the last change is on disk before the process ends
        Vireo.MainWindow.ClearCrashMarker(); // a proper ending: the next start is not told Vireo crashed
        Services.TrayIcon.RemoveAll(); // no icon is left behind in the notification area, whichever way Vireo ends
        // A downloaded update installs as Vireo closes, ready for the next start.
        Vireo.MainWindow.InstallUpdateOnExit();
        base.OnExit(e);
    }

    /// <summary>
    /// Earlier versions kept a private window's download list in a temporary folder and could leave it behind (after a crash,
    /// or always): page addresses and sign-in cookies. Private windows now keep nothing on disk; whatever an older run left goes.
    /// </summary>
    internal static void ForgetOldPrivateDownloads()
    {
        try
        {
            var old = Path.Combine(Path.GetTempPath(), "VireoPrivate");
            if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
        }
        catch { /* in use or locked: tried again next start */ }
    }

    /// <summary>
    /// A mistake while drawing or handling a click should not take the browser and every open tab with it: it is written to the
    /// log and the app carries on. If the same thing keeps happening (a loop), it stops with a message instead of spinning.
    /// </summary>
    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("Window", e.Exception);
        var now = DateTime.UtcNow;
        _recent.Enqueue(now);
        while (_recent.Count > 0 && now - _recent.Peek() > TimeSpan.FromSeconds(10)) _recent.Dequeue();
        if (_recent.Count > 5)
        {
            // A test run never waits on a message nobody is there to read: it says so and ends.
            if (Vireo.MainWindow.SelfTesting)
            {
                Console.WriteLine($"FAIL  the window keeps hitting the same problem  {e.Exception.GetType().Name}: {e.Exception.Message}");
                e.Handled = true;
                Shutdown(1);
                return;
            }
            MessageBox.Show($"Vireo keeps hitting the same problem and has to close.\n\n{e.Exception.Message}\n\nDetails are in:\n{CrashLogPath}", "Vireo", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
        e.Handled = true;
    }

    private static readonly System.Text.RegularExpressions.Regex Address = new(@"\b(?:https?|file|wss?|ftp)://[^\s'""<>()\[\]]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The log may be read by someone helping with a problem: it never says which pages were open. Any web or file address in
    /// what is written (an error's message can carry one) becomes "&lt;address&gt;".
    /// </summary>
    internal static string NoAddresses(string text) => Address.Replace(text, "<address>");

    internal static void Log(string where, Exception? error)
    {
        Interlocked.Increment(ref Errors);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            File.AppendAllText(CrashLogPath, NoAddresses($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {error?.GetType().Name}: {error?.Message}\n{error}\n\n"));
        }
        catch { /* nowhere to write; nothing more to do */ }
    }
}
