using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Apps (Chrome's "install this site as an app", Prism's per-app windows): a site in a window of its own, with one tab, no tab
// strip, its own taskbar button and icon (pinnable: it starts again with "Vireo.exe --app=<id>"). It shares everything with
// the browser (sign-ins, downloads, blocking, extensions). Prism's memory: each app's window comes back where it was, and the
// apps open when Vireo closed come back with the browser.
public partial class MainWindow
{
    private readonly WebApp? _app;
    /// <summary>The app windows. Kept apart from the browser windows: they own no session and never receive outside links.</summary>
    private static readonly List<MainWindow> s_apps = [];
    private DispatcherTimer? _rememberTimer;
    private bool _uninstalled;

    internal bool IsApp => _app is not null;
    internal string? AppId => _app?.Id;

    /// <summary>The window of an app, if one is open.</summary>
    internal static MainWindow? AppWindowFor(string id, string profile = "") => s_apps.FirstOrDefault(w => w._app?.Id == id && w.Profile.Id == profile);
    internal static IReadOnlyList<MainWindow> AppWindows => s_apps;

    // ---- Opening ----

    /// <summary>The app's window comes forward, or opens (with <paramref name="adopt"/>'s page, alive, when given).</summary>
    /// <param name="link">An address of the app's own to show instead of its start (a link from another program).</param>
    internal static async Task<MainWindow> OpenAppAsync(WebApp app, bool forceNew = false, Point? at = null, BrowserTab? adopt = null, MainWindow? from = null, bool learn = true, bool behind = false, string? link = null)
    {
        if (learn) NoteAppUse(app.Id); // one more use, for "Order by use" (not when Vireo reopens the apps that were open)
        // A link for an app whose window is playing something (a video, music): a second window of the app takes the link,
        // so what plays is not replaced.
        if (link is not null && !forceNew && AppWindowFor(app.Id, app.Profile) is { Active.IsPlayingAudio: true }) forceNew = true;
        if (!forceNew && adopt is null && AppWindowFor(app.Id, app.Profile) is { } open)
        {
            open.OpenFromOutside("");
            if (link is not null)
            {
                await open.Ready;
                if (open.Active is { } shown) open.Navigate(shown, link);
                else await open.OpenTabAsync(link);
            }
            return open;
        }
        var done = new TaskCompletionSource<MainWindow>();
        var win = new MainWindow(app)
        {
            Profile = Core.ProfileContext.Get(app.Profile),
            _fill = async w =>
            {
                if (adopt is not null && from is not null) await w.AdoptAsync(adopt, from);
                else await w.OpenTabAsync(link ?? app.Url);
                done.TrySetResult(w);
            },
        };
        // Dragged out: it goes where it was dropped, not where the app was last.
        if (at is { } p) { win._place = null; win.WindowState = WindowState.Normal; win.Left = p.X - 60; win.Top = p.Y - 18; }
        if (behind) win.ShowActivated = false;
        win.Show();
        if (!behind && !win.IsActive) win.Activate();
        await done.Task;
        return win;
    }

    /// <summary>"Vireo.exe --app=&lt;id&gt;": an installed app, or one of the widget's Google apps.</summary>
    internal static WebApp? ResolveApp(string id, string profile = "") =>
        Core.ProfileContext.Get(profile).Apps.Find(id) ?? (Controls.PrismWidget.CatalogApp(id) is { } c ? c with { Profile = profile } : null);

    /// <summary>A link from another program that belongs to one of your apps (a site installed as an app, or an Apps popup app
    /// you have opened as one, such as Meet) opens in that app's window (it comes forward, or opens), not in a browser tab, as
    /// other browsers do. False when no app takes it.</summary>
    internal static bool OpenInApp(string link)
    {
        if (string.IsNullOrWhiteSpace(link) || AppForLink(link) is not { } app) return false;
        _ = OpenAppAsync(app, link: WebApps.Canonical(link));
        return true;
    }

    /// <summary>
    /// A link a page opens in a new tab or window (you clicked it), in the browser or in an app's window: when it belongs to
    /// one of your apps (this window's profile first), that app takes it, as a link from another program does. Not in a
    /// private window, and not for the app this window already is (its own links stay in it).
    /// </summary>
    private WebApp? AppForClickedLink(string link)
    {
        if (_private || string.IsNullOrWhiteSpace(link)) return null;
        var app = Profile.Apps.ForLink(link) ?? AppForLink(link);
        return app is null || (app.Id == _app?.Id && app.Profile == Profile.Id) ? null : app;
    }

    /// <summary>The app, in any profile, a link from another program belongs to (the first profile first).</summary>
    private static WebApp? AppForLink(string link) =>
        Profiles.All().Select(p => Core.ProfileContext.Get(p.Id).Apps.ForLink(link)).FirstOrDefault(a => a is not null);

    internal static void OpenAppById(string id, string profile = "")
    {
        if (ResolveApp(id, profile) is { } app) _ = OpenAppAsync(app);
        else if (LastActive is { } w) w.BringForward();
    }

    /// <summary>The apps that were open when Vireo last closed come back (the browser's first window calls this once ready).</summary>
    private void ReopenApps()
    {
        if (!_settings.RestoreTabs) return; // "Start fresh": the app windows of the last visit stay closed too
        var apps = Profile.Apps.All().Where(a => a.WasOpen && AppWindowFor(a.Id, a.Profile) is null).ToList();
        if (apps.Count == 0) return;
        foreach (var app in apps) _ = OpenAppAsync(app, learn: false, behind: true);
        // The browser is what was opened: the apps come back behind it, not over it.
        _ = Dispatcher.BeginInvoke(() => { if (IsVisible && WindowState != WindowState.Minimized) Activate(); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void JoinApps()
    {
        var app = _app!;
        s_apps.Add(this);
        Title = app.Name;
        // The up-to-date icon: Google apps take the widget's (Assets/prism/app-icons), installed sites their own.
        Profile.Apps.EnsureIcons(app.Id, Controls.PrismWidget.CatalogIcon(app.Id));
        if (!File.Exists(Profile.Apps.PngPath(app.Id))) Profile.Apps.WriteIcons(app.Id, WebApps.LetterIcon(app.Name));
        ShowAppIcon();
        PlaceAppWindow();
        SourceInitialized += (_, _) => SetTaskbarIdentity();
        // Opens with a calm fade, like everything else in Vireo.
        if (!Motion.Reduced) FadeInOnShow(260);
        _rememberTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _rememberTimer.Tick += (_, _) => { _rememberTimer.Stop(); Remember(stillOpen: true); };
        LocationChanged += (_, _) => RememberSoon();
        SizeChanged += (_, _) => RememberSoon();
        StateChanged += (_, _) => RememberSoon();
        MovedByHand += (_, _) => { _movedByHand = true; RememberSoon(); };
        ScreensChanged += (_, _) => _movedByHand = false; // where it goes now is Windows' doing, until it is moved again
        Loaded += (_, _) => Remember(stillOpen: true);
        Closed += (_, _) =>
        {
            _rememberTimer.Stop();
            // Closed by the person: it stays closed next time. Vireo quitting (or Windows ending): it comes back.
            Remember(stillOpen: s_leaving || s_quitting || EndingSession);
            s_apps.Remove(this);
            ReleaseSharedIfLast();
        };
    }

    private void SetTaskbarIdentity()
    {
        if (_app is not { } app || Environment.ProcessPath is not { } exe) return;
        Services.Shell.SetWindowIdentity(Handle, Profile.Apps.AppUserModelId(app.Id), $"\"{exe}\" {Profile.Apps.Arguments(app.Id)}", app.Name, Profile.Apps.IcoPath(app.Id) + ",0");
        // A pin made before its icon was last drawn again points at a file that is gone (a blank page on the taskbar): mended
        // once the window has settled.
        var id = Profile.Apps.AppUserModelId(app.Id);
        var icon = Profile.Apps.IcoPath(app.Id);
        Dispatcher.BeginInvoke(() => Services.Shell.RepointPins(id, icon), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private void ShowAppIcon()
    {
        if (_app is not { } app || !File.Exists(Profile.Apps.PngPath(app.Id))) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(Profile.Apps.PngPath(app.Id));
            image.EndInit();
            image.Freeze();
            Icon = (ImageSource?)WindowIcon(app) ?? image;
            _bar.AppIcon = IconUrl(image);
            QueueToolbar();
        }
        catch { /* the Vireo mark stays */ }
    }

    /// <summary>
    /// The window's icon from the app's .ico: its largest picture, which the window scales smoothly to each size Windows asks
    /// for (title bar, taskbar, Alt+Tab at every scaling). The first frame, 16 px, looked small and soft stretched up.
    /// </summary>
    private static BitmapFrame? WindowIcon(WebApp app)
    {
        var path = Core.ProfileContext.Get(app.Profile).Apps.IcoPath(app.Id);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path); // read now, so the file is never held open (it is replaced when the icon changes)
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
        }
        catch { return null; }
    }

    /// <summary>Where the app was, if that place is still on a screen; otherwise a comfortable size in the middle.</summary>
    private void PlaceAppWindow()
    {
        var saved = Profile.Apps.Find(_app!.Id) ?? _app;
        var sameAppOpen = s_apps.Any(a => a != this && IsSameApp(a));
        // The remembered place, in screen pixels with its screen: applied exactly once the window exists (ApplyRememberedPlace),
        // through the same screen fallback as browser windows. A second window of the same app does not take it (it would sit
        // exactly on top of the first).
        // It goes exactly there, also when another app's window is at that spot (two apps snapped to the same half): it is
        // where it was put.
        if (!sameAppOpen && SessionStore.Valid(saved.Place) is { } place) 
        {
            _place = place;
            var s = place.Dpi / 96.0;
            Left = place.X / s; Top = place.Y / s; Width = place.Width / s; Height = place.Height / s;
            return;
        }
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (saved.Bounds is [var x, var y, var w, var h] && w >= 320 && h >= 240)
        {
            var r = new Rect(x, y, w, h);
            var seen = Rect.Intersect(r, screen);
            if (!seen.IsEmpty && seen.Width >= 160 && seen.Height >= 80 && y >= screen.Top - 8)
            {
                Left = x; Top = y; Width = w; Height = h;
                // A second window of the app (or one remembered by an older Vireo): beside another that already starts here.
                StepAsideFromOtherApps();
                if (saved.Maximized) WindowState = WindowState.Maximized;
                return;
            }
        }
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1100, area.Width - 40);
        Height = Math.Min(760, area.Height - 40);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        // Apps opened for the first time (or a second window of one) cascade, so none is hidden exactly behind another.
        if (_place is null) StepAsideFromOtherApps();
        // ...and open on the screen of the browser window in use, in its pixels (not the primary screen's middle, which is
        // another screen when the browser is on a second one). Applied once the window exists (ApplyRememberedPlace).
        if (_place is null && FirstAppPlace(LastActive is { } b && b != this ? b.Handle : IntPtr.Zero) is { } first) _place = first;
    }

    /// <summary>
    /// A first-time app window's place: 1100 x 760 (at most the work area less 40), in the middle of the screen <paramref name="near"/>
    /// is on, stepped down and right by the number of app windows already open there. Null when that is the primary screen (WPF's
    /// own placement is exact there) or there is no such window.
    /// </summary>
    private WindowPlace? FirstAppPlace(IntPtr near)
    {
        if (near == IntPtr.Zero || Native.ScreenOf(near) is not { } screen) return null;
        if (screen.Primary) return null;
        var scale = screen.Dpi / 96.0;
        var work = screen.Work;
        var w = (int)Math.Min(1100 * scale, work.Width - 40 * scale);
        var h = (int)Math.Min(760 * scale, work.Height - 40 * scale);
        var step = (int)(28 * scale) * Math.Min(8, s_apps.Count(a => a != this));
        var x = work.X + (work.Width - w) / 2 + step;
        var y = work.Y + (work.Height - h) / 2 + step;
        return new WindowPlace(x, y, w, h, "normal", screen.Name, [work.X, work.Y, work.Width, work.Height], screen.Dpi);
    }

    /// <summary>Moves down and right, a step at a time, while another app window already starts at this spot.</summary>
    private void StepAsideFromOtherApps()
    {
        // On the screen the window is for, not always the main one (stepping aside on the second screen sent it there).
        var middle = new PixelRect((int)(Left + Width / 2), (int)(Top + Height / 2), 1, 1);
        var area = WindowMemory.ScreenFor(middle, Native.Screens()) is { Primary: false } s ? new Rect(s.Work.X, s.Work.Y, s.Work.Width, s.Work.Height) : SystemParameters.WorkArea;
        for (var i = 0; i < 12 && s_apps.Any(a => a != this && Math.Abs(a.Left - Left) < 8 && Math.Abs(a.Top - Top) < 8); i++)
        {
            Left += 28;
            Top += 28;
            // Stepped off the bottom or right of the screen: start again at its top left corner.
            if (Left + Width > area.Right || Top + Height > area.Bottom) { Left = area.Left + 28 * i; Top = area.Top; }
        }
    }

    private bool _movedByHand;
    /// <summary>The same app in the same profile (the same app in two profiles is two apps, each with its own place).</summary>
    private bool IsSameApp(MainWindow other) => other._app is { } a && _app is { } b && a.Id == b.Id && other.Profile.Id == Profile.Id;

    private void RememberSoon()
    {
        if (_rememberTimer is null || !IsLoaded) return;
        _rememberTimer.Stop();
        _rememberTimer.Start();
    }

    /// <summary>Writes where the window is and whether it is open (Prism's window and session memory).</summary>
    private void Remember(bool stillOpen)
    {
        if (_app is not { } app || _uninstalled) return;
        // The first window of an app speaks for it; extra windows ("Open in a new window") do not move its place.
        if (s_apps.FirstOrDefault(IsSameApp) is { } first && first != this) return;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height) : RestoreBounds;
        // Gone from the list while the window was open (uninstalled from the widget or another window): what is kept now is
        // only its place, never the old "installed" state.
        var current = Profile.Apps.Find(app.Id) ?? app with { Installed = false, Desktop = false };
        var bounds = b.IsEmpty || double.IsInfinity(b.Width) ? current.Bounds : [Math.Round(b.X), Math.Round(b.Y), Math.Round(b.Width), Math.Round(b.Height)];
        var place = WindowMemory.ToRemember(CurrentPlace(), current.Place, Native.Screens(), _movedByHand);
        // Once the window has closed, only its place is still known (what Windows says of it by then is where it started).
        if (place is not null && (Handle == IntPtr.Zero || place == current.Place)) bounds = [Math.Round(place.X * 96.0 / place.Dpi), Math.Round(place.Y * 96.0 / place.Dpi), Math.Round(place.Width * 96.0 / place.Dpi), Math.Round(place.Height * 96.0 / place.Dpi)];
        try { Profile.Apps.Save(current with { Bounds = bounds, Maximized = Handle == IntPtr.Zero ? place?.State == "maximized" : WindowState == WindowState.Maximized, Place = place, WasOpen = stillOpen }); }
        catch { /* the next move writes it */ }
    }

    // ---- The window's look ----

    /// <summary>One row: the app's icon, back, forward and reload, its title, and its own buttons. No tabs.</summary>
    private void LayOutApp()
    {
        Address.IsReadOnly = true;
        QueueWindow(); // the interface lays it out as an app window (one row: icon, back, forward, reload, title, buttons)
        UpdateAppChrome();
    }

    /// <summary>
    /// The page's title while it stays on the app's own site; the address (read only) once it goes elsewhere, so it is always
    /// clear where you are (as Chrome does for installed apps).
    /// </summary>
    private void UpdateAppChrome()
    {
        if (_app is not { } app) return;
        var tab = Active;
        var inScope = tab is null || InAppScope(app, tab.Url);
        SetAppTitle(tab is not null && !string.IsNullOrWhiteSpace(tab.Title) ? tab.Title : app.Name);
        if (_bar.AppOffSite != !inScope) { _bar.AppOffSite = !inScope; QueueToolbar(); }
    }

    private static bool InAppScope(WebApp app, string url)
    {
        if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return true;
        if (!Uri.TryCreate(app.Url, UriKind.Absolute, out var home)) return true;
        // Google's sign-in pages belong to every Google app.
        if (u.Host.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase) && home.Host.EndsWith("google.com", StringComparison.OrdinalIgnoreCase)) return true;
        return Media.MediaProbe.RootDomainOf(u.Host).Equals(Media.MediaProbe.RootDomainOf(home.Host), StringComparison.OrdinalIgnoreCase);
    }

    // ---- Links out of an app ----

    /// <summary>The browser window of this app's profile that links from the app go to; one opens when it has none.</summary>
    private Task<MainWindow> BrowserForAppsAsync() => BrowserForProfileAsync(Profile);

    /// <summary>A browser window of the profile (the one in front if it is), opened when the profile has none.</summary>
    private static async Task<MainWindow> BrowserForProfileAsync(Core.ProfileContext profile)
    {
        var w = LastActive is { } last && s_windows.Contains(last) && last.Profile == profile ? last : s_windows.LastOrDefault(x => x.Profile == profile);
        if (w is null && InBackground)
        {
            OpenBrowserFromBackground(null, profile.Id);
            w = s_windows.LastOrDefault(x => x.Profile == profile);
            if (w is not null) await w.Ready;
        }
        if (w is null)
        {
            w = new MainWindow { Profile = profile };
            w.Show();
            await w.Ready;
        }
        else w.OpenFromOutside(""); // in front (and back from behind the widget, if it was put away)
        return w;
    }

    // ---- The install offer (address bar) ----

    /// <summary>
    /// Whether the page is built to work as an app, as other browsers judge it: it links a web app manifest that names the app
    /// and asks for a window of its own (standalone, minimal-ui, fullscreen). Read from the page once it has loaded; nothing
    /// is sent anywhere but the site itself (the manifest is the site's own file). Never in private windows or app windows.
    /// </summary>
    internal async Task CheckInstallableAsync(BrowserTab tab, Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        if (_private || IsApp || !Uri.TryCreate(core.Source, UriKind.Absolute, out var u) || !(u.Scheme == "https" || u.IsLoopback)) return;
        const string probe = """
            (async () => {
              const l = document.querySelector('link[rel~="manifest"]');
              if (!l || !l.href) return false;
              try {
                const r = await fetch(l.href, { credentials: 'include' });
                if (!r.ok) return false;
                const m = await r.json();
                return !!(m.name || m.short_name) && ['standalone', 'minimal-ui', 'fullscreen', 'window-controls-overlay'].includes(m.display);
              } catch { return false; }
            })()
            """;
        try
        {
            var args = System.Text.Json.JsonSerializer.Serialize(new { expression = probe, returnByValue = true, userGesture = false, awaitPromise = true, silent = true });
            using var reply = System.Text.Json.JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args));
            var yes = reply.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
            if (core.Source != u.AbsoluteUri && !core.Source.StartsWith(u.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal)) return; // moved on meanwhile
            tab.Installable = yes;
            if (tab == Active) UpdateInstallOffer();
        }
        catch { /* the page went away */ }
    }

    /// <summary>The offer shows for an installable site that is not installed yet (it fades in; it never jumps in front).</summary>
    private void UpdateInstallOffer()
    {
        var tab = Active;
        // An extension's page in the Chrome Web Store or Edge Add-ons: "Add to Vireo" (MainWindow.Extensions.cs).
        if (StoreOffer() is { } store)
        {
            if (_bar.Install && _bar.InstallCmd == "store-add") return;
            _bar.Install = true;
            _bar.InstallCmd = "store-add";
            _bar.InstallLabel = "Add to Vireo";
            _bar.InstallTip = $"Add this extension to Vireo: it is checked, and you see what it can do before it is added";
            QueueToolbar();
            return;
        }
        if (_bar.InstallCmd == "store-add") { _bar.Install = false; _bar.InstallCmd = "install-app"; _bar.InstallLabel = "Install app"; QueueToolbar(); }
        // Not for a site Apps already has: the apps listed there (Gmail, YouTube, Drive...) and the sites you installed.
        var show = tab is { Installable: true } && !_private && !IsApp && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u)
            && Controls.PrismWidget.CatalogAppForHost(u.Host) is null
            && Controls.PrismWidget.CatalogAppForHost(u.Host.StartsWith("www.") ? u.Host[4..] : "www." + u.Host) is null
            && !Profile.Apps.All().Any(a => a.Installed && Uri.TryCreate(a.Url, UriKind.Absolute, out var au) && au.Host == u.Host);
        if (show == _bar.Install) return;
        _bar.Install = show;
        if (show)
        {
            var site = Uri.TryCreate(tab!.Url, UriKind.Absolute, out var su) ? su.Host.Replace("www.", "") : "this site";
            _bar.InstallTip = $"Install {site} as an app: its own window, and in {Shortcuts.Tip("Apps", "apps")}";
        }
        QueueToolbar(); // it fades in (the interface's own)
    }

    /// <summary>
    /// "Add a site" in Apps: once the site has loaded in the browser, the install window comes up for it (its name and icon
    /// read from the page), as if "Install as an app" had been chosen there.
    /// </summary>
    internal static async Task OfferInstallWhenLoadedAsync(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var want)) return;
        static string Bare(string host) => host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
        for (var i = 0; i < 100; i++)
        {
            await Task.Delay(200);
            if (LastActive is { } w && w.Active is { IsLoading: false } tab && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u)
                && Bare(u.Host).Equals(Bare(want.Host), StringComparison.OrdinalIgnoreCase))
            {
                w.BringForward();
                w.OnMenuInstallApp(w, new RoutedEventArgs());
                return;
            }
        }
    }

    /// <summary>For tests: the install offer is in the address bar.</summary>
    internal bool InstallOfferShowing => _bar.Install;

    // ---- Menu ----

    /// <summary>For tests: whether the menu offers "Install as an app" for the page shown.</summary>
    internal bool MenuOffersInstallForTest() => MainMenuItems().Any(i => i.Id == "install-app");

    /// <summary>Whether the menu offers installing the page shown (only in the browser: an app window is already an app).</summary>
    private bool OffersInstall => !_private && !IsApp && Active is { IsStartPage: false } tab
        && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host != StartHost;

    private async void OnMenuInstallApp(object sender, RoutedEventArgs e)
    {
        HideMenu();
        // Out of the interface's message first: the engine raises no other event (not even the check of a page's request)
        // until that handler returns, and the dialog below waits on the page for the site's icon, so inside it the icon
        // could never come (the app got a letter).
        await Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        if (Active is not { } tab) return;
        try
        {
            if (IsApp)
            {
                // An app already in its own window (a Google app from the widget, a tab opened as an app): it gets its shortcuts.
                var app = Profile.Apps.Find(_app!.Id) ?? _app;
                var dialog = new Controls.InstallAppDialog(DialogOwner, app.Name, WebApps.Load(File.ReadAllBytes(Profile.Apps.PngPath(app.Id))) ?? WebApps.LetterIcon(app.Name), null);
                if (dialog.ShowDialog() != true) return;
                Profile.Apps.Install(app with { Name = dialog.AppName, Desktop = dialog.Desktop }, dialog.AppIcon);
                Controls.PrismWidget.UserAppsChanged(); // it shows in Apps too
                ShowToast($"{dialog.AppName} is installed", $"In {Shortcuts.Tip("Apps", "apps")} and the Start menu" + (dialog.Desktop ? ", and on the desktop" : ""), null);
                return;
            }
            var core = tab.View?.CoreWebView2;
            var catalog = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? Controls.PrismWidget.CatalogAppForHost(u.Host) : null;
            var name = catalog?.Name ?? SiteName(tab);
            var icon = catalog is not null && Controls.PrismWidget.CatalogIcon(catalog.Id) is { } png ? WebApps.Load(File.ReadAllBytes(png)) : null;
            var ask = new Controls.InstallAppDialog(DialogOwner, name, icon, icon is null && core is not null ? () => PageIconAsync(core) : null);
            if (ask.ShowDialog() != true) return;
            var id = Profile.Apps.NewId(ask.AppName);
            var installedApp = Profile.Apps.Install(new WebApp(id, ask.AppName, tab.Url) { Desktop = ask.Desktop }, ask.AppIcon);
            Controls.PrismWidget.UserAppsChanged(); // it shows in Apps too
            // Like Chrome: the page moves into the app's new window, as it is.
            await MoveTabToAppAsync(tab, installedApp);
        }
        catch (Exception ex)
        {
            App.Log("Installing an app", ex);
            ShowToast("Could not install the app", ex.Message, null);
        }
    }

    private async void OnMenuOpenInBrowser(object sender, RoutedEventArgs e)
    {
        HideMenu();
        await MoveToBrowserAndCloseAsync();
    }

    private async void OnMenuUninstallApp(object sender, RoutedEventArgs e)
    {
        HideMenu();
        if (_app is not { } app || Profile.Apps.Find(app.Id) is not { Installed: true } installed) return;
        var where = new List<string> { "the Start menu" };
        if (File.Exists(Profile.Apps.DesktopShortcut(installed))) where.Add("the desktop");
        var answer = MessageBox.Show(DialogOwner, $"Uninstall {installed.Name}?\n\nIts shortcuts in {string.Join(" and ", where)} are removed. The page moves to a tab in Vireo; your sign-ins and data stay.",
            "Vireo", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        _uninstalled = true;
        Profile.Apps.Uninstall(installed);
        Controls.PrismWidget.UserAppsChanged();
        await MoveToBrowserAndCloseAsync();
    }

    /// <summary>The page goes to a tab in the browser (alive, as it is) and this app window closes.</summary>
    private async Task MoveToBrowserAndCloseAsync()
    {
        if (Active is not { } tab) { Close(); return; }
        var browser = await BrowserForAppsAsync();
        await browser.AdoptAsync(tab, this);
        Close();
    }

    /// <summary>A tab of this browser window becomes an app window (page alive). The window keeps a tab of its own.</summary>
    internal async Task MoveTabToAppAsync(BrowserTab tab, WebApp app)
    {
        if (IsApp || _private || !_tabs.Contains(tab)) return;
        var lastOne = _tabs.Count == 1;
        if (lastOne) await OpenTabAsync(null); // the browser is not left empty
        await OpenAppAsync(app, adopt: tab, from: this);
    }

    /// <summary>The tab's right-click "Open as app window": its site in a window of its own (not installed; Install is in that window's menu).</summary>
    internal async Task OpenTabAsAppAsync(BrowserTab tab)
    {
        if (!Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;
        var app = Controls.PrismWidget.CatalogAppForHost(u.Host) is { } google
            ? (Profile.Apps.Find(google.Id) ?? google)
            : new WebApp(Profile.Apps.NewId(SiteName(tab)), SiteName(tab), tab.Url);
        if (Profile.Apps.Find(app.Id) is null) Profile.Apps.Save(app);
        var fresh = Controls.PrismWidget.CatalogIcon(app.Id) is null && !File.Exists(Profile.Apps.PngPath(app.Id));
        await MoveTabToAppAsync(tab, app);
        // A site of its own: its best icon replaces the letter tile once found.
        if (fresh && tab.View?.CoreWebView2 is { } core && await PageIconAsync(core) is { } icon && AppWindowFor(app.Id, app.Profile) is { } win)
        {
            Profile.Apps.WriteIcons(app.Id, icon);
            win.ShowAppIcon();
            win.SetTaskbarIdentity();
        }
    }

    /// <summary>A short name for a site: "github.com" → "GitHub" from its title when it says so, otherwise the host.</summary>
    private static string SiteName(BrowserTab tab)
    {
        var host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host : tab.Url;
        if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        var title = (tab.Title ?? "").Trim();
        // Titles like "Inbox - Gmail" or "Home | Site": the site's name is usually the last part.
        var parts = title.Split([" - ", " | ", " – ", " — ", " · "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var last = parts.Length > 1 ? parts[^1] : title;
        return last.Length is > 0 and <= 30 ? last : host;
    }

    /// <summary>The best icon the page offers (manifest, apple-touch-icon, declared icons, favicon), or null.</summary>
    private static async Task<BitmapSource?> PageIconAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        try
        {
            // The script awaits the manifest, so it runs through DevTools (ExecuteScriptAsync does not wait for promises).
            var request = System.Text.Json.JsonSerializer.Serialize(new { expression = WebApps.IconScript, awaitPromise = true, returnByValue = true });
            var asked = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request);
            // (A page whose manifest never answers cannot hold the install up.)
            if (await Task.WhenAny(asked, Task.Delay(8000)) != asked) { _ = asked.ContinueWith(t => _ = t.Exception); return null; }
            using var doc = System.Text.Json.JsonDocument.Parse(await asked);
            var urls = doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Array
                ? v.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            if (await WebApps.BestIconAsync(urls, url => IconFromPageAsync(core, url)) is { } best) return best;
            // Nothing larger to be had: the icon the page shows in its tab (what the engine already loaded).
            using var fav = await core.GetFaviconAsync(Microsoft.Web.WebView2.Core.CoreWebView2FaviconImageFormat.Png);
            if (fav is null) return null;
            using var ms = new MemoryStream();
            await fav.CopyToAsync(ms);
            var bytes = ms.ToArray();
            return WebApps.IsPicture(bytes) && WebApps.Load(bytes) is { PixelWidth: >= 16 } shown ? shown : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// An icon fetched by the page itself (its cookies, its passed bot check), as base64; at most 1 MB and 5 seconds, so a
    /// page that never answers cannot hold the install up.
    /// </summary>
    private static async Task<byte[]?> IconFromPageAsync(Microsoft.Web.WebView2.Core.CoreWebView2 core, string url)
    {
        var script = $$"""
            (async () => {
              const c = new AbortController(); const t = setTimeout(() => c.abort(), 5000);
              try {
                const r = await fetch({{System.Text.Json.JsonSerializer.Serialize(url)}}, { credentials: 'include', signal: c.signal });
                if (!r.ok) return null;
                const b = new Uint8Array(await r.arrayBuffer());
                if (b.length > 1000000) return null;
                let s = '';
                for (let i = 0; i < b.length; i += 0x8000) s += String.fromCharCode.apply(null, b.subarray(i, i + 0x8000));
                return btoa(s);
              } catch { return null; } finally { clearTimeout(t); }
            })()
            """;
        var request = System.Text.Json.JsonSerializer.Serialize(new { expression = script, awaitPromise = true, returnByValue = true });
        var call = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request);
        if (await Task.WhenAny(call, Task.Delay(7000)) != call) { _ = call.ContinueWith(t => _ = t.Exception); return null; }
        using var doc = System.Text.Json.JsonDocument.Parse(await call);
        return doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
            ? Convert.FromBase64String(v.GetString()!) : null;
    }
}
