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
    internal static MainWindow? AppWindowFor(string id) => s_apps.FirstOrDefault(w => w._app?.Id == id);
    internal static IReadOnlyList<MainWindow> AppWindows => s_apps;

    // ---- Opening ----

    /// <summary>The app's window comes forward, or opens (with <paramref name="adopt"/>'s page, alive, when given).</summary>
    internal static async Task<MainWindow> OpenAppAsync(WebApp app, bool forceNew = false, Point? at = null, BrowserTab? adopt = null, MainWindow? from = null, bool learn = true, bool behind = false)
    {
        if (learn) NoteAppUse(app.Id); // one more use, for "Order by use" (not when Vireo reopens the apps that were open)
        if (!forceNew && adopt is null && AppWindowFor(app.Id) is { } open) { open.OpenFromOutside(""); return open; }
        var done = new TaskCompletionSource<MainWindow>();
        var win = new MainWindow(app)
        {
            _fill = async w =>
            {
                if (adopt is not null && from is not null) await w.AdoptAsync(adopt, from);
                else await w.OpenTabAsync(app.Url);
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
    internal static WebApp? ResolveApp(string id) => WebApps.Find(id) ?? Controls.PrismWidget.CatalogApp(id);

    internal static void OpenAppById(string id)
    {
        if (ResolveApp(id) is { } app) _ = OpenAppAsync(app);
        else if (LastActive is { } w) w.BringForward();
    }

    /// <summary>The apps that were open when Vireo last closed come back (the browser's first window calls this once ready).</summary>
    private void ReopenApps()
    {
        var apps = WebApps.All().Where(a => a.WasOpen && AppWindowFor(a.Id) is null).ToList();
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
        WebApps.EnsureIcons(app.Id, Controls.PrismWidget.CatalogIcon(app.Id));
        if (!File.Exists(WebApps.PngPath(app.Id))) WebApps.WriteIcons(app.Id, WebApps.LetterIcon(app.Name));
        ShowAppIcon();
        PlaceAppWindow();
        SourceInitialized += (_, _) => SetTaskbarIdentity();
        // Opens with a calm fade, like everything else in Vireo.
        if (!Motion.Reduced)
        {
            Opacity = 0;
            Loaded += (_, _) => BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        _rememberTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _rememberTimer.Tick += (_, _) => { _rememberTimer.Stop(); Remember(stillOpen: true); };
        LocationChanged += (_, _) => RememberSoon();
        SizeChanged += (_, _) => RememberSoon();
        StateChanged += (_, _) => RememberSoon();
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
        Shell.SetWindowIdentity(new WindowInteropHelper(this).Handle, WebApps.AppUserModelId(app.Id), $"\"{exe}\" {WebApps.Arguments(app.Id)}", app.Name, WebApps.IcoPath(app.Id) + ",0");
    }

    private void ShowAppIcon()
    {
        if (_app is not { } app || !File.Exists(WebApps.PngPath(app.Id))) return;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.UriSource = new Uri(WebApps.PngPath(app.Id));
            image.EndInit();
            image.Freeze();
            Icon = (ImageSource?)WindowIcon(app.Id) ?? image;
            var mark = new Image { Source = image, Width = 22, Height = 22 };
            RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
            Brand.Child = mark;
            Brand.ToolTip = app.Name;
        }
        catch { /* the Vireo mark stays */ }
    }

    /// <summary>
    /// The window's icon from the app's multi-size .ico: WPF picks the frame that fits each size Windows asks for (title bar,
    /// taskbar, Alt+Tab at every scaling), instead of shrinking one large PNG, which looks soft at 16-24 px.
    /// </summary>
    private static BitmapFrame? WindowIcon(string id)
    {
        var path = WebApps.IcoPath(id);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path); // read now, so the file is never held open (it is replaced when the icon changes)
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.Count > 0 ? decoder.Frames[0] : null;
        }
        catch { return null; }
    }

    /// <summary>Where the app was, if that place is still on a screen; otherwise a comfortable size in the middle.</summary>
    private void PlaceAppWindow()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        var saved = WebApps.Find(_app!.Id) ?? _app;
        var sameAppOpen = s_apps.Any(a => a != this && a._app?.Id == _app.Id);
        // The remembered place, in screen pixels with its screen: applied exactly once the window exists (ApplyRememberedPlace),
        // through the same screen fallback as browser windows. A second window of the same app does not take it (it would sit
        // exactly on top of the first).
        if (!sameAppOpen && SessionStore.Valid(saved.Place) is { } place) _place = place;
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (saved.Bounds is [var x, var y, var w, var h] && w >= 320 && h >= 240)
        {
            var r = new Rect(x, y, w, h);
            var seen = Rect.Intersect(r, screen);
            if (!seen.IsEmpty && seen.Width >= 160 && seen.Height >= 80 && y >= screen.Top - 8)
            {
                Left = x; Top = y; Width = w; Height = h;
                // Another app window already starts exactly here (two apps that last opened at the same spot): this one steps
                // aside, and so does not take its remembered pixel place either.
                var (left, top) = (Left, Top);
                StepAsideFromOtherApps();
                if (Left != left || Top != top) _place = null;
                else if (saved.Maximized && _place is null) WindowState = WindowState.Maximized;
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
    }

    /// <summary>Moves down and right, a step at a time, while another app window already starts at this spot.</summary>
    private void StepAsideFromOtherApps()
    {
        var area = SystemParameters.WorkArea;
        for (var i = 0; i < 12 && s_apps.Any(a => a != this && Math.Abs(a.Left - Left) < 8 && Math.Abs(a.Top - Top) < 8); i++)
        {
            Left += 28;
            Top += 28;
            // Stepped off the bottom or right of the screen: start again at its top left corner.
            if (Left + Width > area.Right || Top + Height > area.Bottom) { Left = area.Left + 28 * i; Top = area.Top; }
        }
    }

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
        if (s_apps.FirstOrDefault(w => w._app?.Id == app.Id) is { } first && first != this) return;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height) : RestoreBounds;
        // Gone from the list while the window was open (uninstalled from the widget or another window): what is kept now is
        // only its place, never the old "installed" state.
        var current = WebApps.Find(app.Id) ?? app with { Installed = false, Desktop = false };
        var bounds = b.IsEmpty || double.IsInfinity(b.Width) ? current.Bounds : [Math.Round(b.X), Math.Round(b.Y), Math.Round(b.Width), Math.Round(b.Height)];
        try { WebApps.Save(current with { Bounds = bounds, Maximized = WindowState == WindowState.Maximized, Place = CurrentPlace() ?? current.Place, WasOpen = stillOpen }); }
        catch { /* the next move writes it */ }
    }

    // ---- The window's look ----

    /// <summary>One row: the app's icon, back, forward and reload, its title, and its own buttons. No tabs.</summary>
    private void LayOutApp()
    {
        Tabs.Visibility = SideTabs.Visibility = Visibility.Collapsed;
        Toolbar.Visibility = Visibility.Visible;
        TopRow.Height = new GridLength(48);
        ToolbarRow.Height = new GridLength(0);
        BottomRow.Height = new GridLength(0);
        TopHost.Child = Toolbar;
        // The title is the place to grab the window, so the bar's own buttons sit beside the caption buttons with one small
        // gap, as in Chrome's and Edge's app windows (the browser's 56 px drag gap left the ⋯ button stranded).
        TopHost.Margin = new Thickness(0, 0, 4, 0);
        TabRowMark.Visibility = Visibility.Collapsed;
        Brand.Visibility = Visibility.Visible;
        PrismButton.Visibility = ProfileButton.Visibility = Visibility.Collapsed;
        BookmarksBar.Visibility = Visibility.Collapsed;
        Address.IsReadOnly = true;
        UpdateAppChrome();
    }

    /// <summary>
    /// The page's title while it stays on the app's own site; the address (read only) once it goes elsewhere, so it is always
    /// clear where you are (as Chrome does for installed apps).
    /// </summary>
    private void UpdateAppChrome()
    {
        if (_app is not { } app || AppTitle is null) return;
        var tab = Active;
        var inScope = tab is null || InAppScope(app, tab.Url);
        SetAppTitle(tab is not null && !string.IsNullOrWhiteSpace(tab.Title) ? tab.Title : app.Name);
        AppTitle.Visibility = inScope ? Visibility.Visible : Visibility.Collapsed;
        OmniBox.Visibility = inScope ? Visibility.Collapsed : Visibility.Visible;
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

    /// <summary>The browser window links from apps go to; one is opened when the browser is closed.</summary>
    private static async Task<MainWindow> BrowserForAppsAsync()
    {
        var w = LastActive is { } last && s_windows.Contains(last) ? last : s_windows.FirstOrDefault();
        if (w is null && InBackground)
        {
            OpenBrowserFromBackground(null);
            w = LastActive ?? s_windows.FirstOrDefault();
            if (w is not null) await w.Ready;
        }
        if (w is null)
        {
            w = new MainWindow();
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
        // Not for a site Apps already has: the apps listed there (Gmail, YouTube, Drive...) and the sites you installed.
        var show = tab is { Installable: true } && !_private && !IsApp && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u)
            && Controls.PrismWidget.CatalogAppForHost(u.Host) is null
            && Controls.PrismWidget.CatalogAppForHost(u.Host.StartsWith("www.") ? u.Host[4..] : "www." + u.Host) is null
            && !WebApps.All().Any(a => a.Installed && Uri.TryCreate(a.Url, UriKind.Absolute, out var au) && au.Host == u.Host);
        var shown = InstallOfferButton.Visibility == Visibility.Visible;
        if (show == shown) return;
        if (show)
        {
            var site = Uri.TryCreate(tab!.Url, UriKind.Absolute, out var su) ? su.Host.Replace("www.", "") : "this site";
            InstallOfferButton.ToolTip = $"Install {site} as an app: its own window, and in {Shortcuts.Tip("Apps", "apps")}";
            InstallOfferButton.Visibility = Visibility.Visible;
            if (!Motion.Reduced) InstallOfferButton.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
        }
        else InstallOfferButton.Visibility = Visibility.Collapsed;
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
    internal bool InstallOfferShowing => InstallOfferButton.Visibility == Visibility.Visible;

    // ---- Menu ----

    /// <summary>For tests: whether the menu offers "Install as an app" for the page shown.</summary>
    internal bool MenuOffersInstallForTest() { FillAppMenu(); return MenuInstallButton.Visibility == Visibility.Visible; }

    private void FillAppMenu()
    {
        var tab = Active;
        var installed = IsApp && WebApps.Find(_app!.Id) is { Installed: true };
        var site = tab is not null && !tab.IsStartPage && Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host != StartHost;
        // Only in the browser: an app window is already an app (in Apps, or installed), so it is never offered there.
        MenuInstallButton.Visibility = !_private && !IsApp && site ? Visibility.Visible : Visibility.Collapsed;
        MenuOpenInBrowserButton.Visibility = IsApp ? Visibility.Visible : Visibility.Collapsed;
        MenuUninstallButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        if (installed) MenuUninstallText.Text = $"Uninstall {_app!.Name}…";
        var browserOnly = IsApp ? Visibility.Collapsed : Visibility.Visible;
        MenuNewTabButton.Visibility = MenuRecentButton.Visibility = MenuTabsRow.Visibility = browserOnly;
        FillSoundMenu();
    }

    private async void OnMenuInstallApp(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        if (Active is not { } tab) return;
        try
        {
            if (IsApp)
            {
                // An app already in its own window (a Google app from the widget, a tab opened as an app): it gets its shortcuts.
                var app = WebApps.Find(_app!.Id) ?? _app;
                var dialog = new Controls.InstallAppDialog(this, app.Name, WebApps.Load(File.ReadAllBytes(WebApps.PngPath(app.Id))) ?? WebApps.LetterIcon(app.Name), null);
                if (dialog.ShowDialog() != true) return;
                WebApps.Install(app with { Name = dialog.AppName, Desktop = dialog.Desktop }, dialog.AppIcon);
                Controls.PrismWidget.UserAppsChanged(); // it shows in Apps too
                ShowToast($"{dialog.AppName} is installed", $"In {Shortcuts.Tip("Apps", "apps")} and the Start menu" + (dialog.Desktop ? ", and on the desktop" : ""), null);
                return;
            }
            var core = tab.View?.CoreWebView2;
            var catalog = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? Controls.PrismWidget.CatalogAppForHost(u.Host) : null;
            var name = catalog?.Name ?? SiteName(tab);
            var icon = catalog is not null && Controls.PrismWidget.CatalogIcon(catalog.Id) is { } png ? WebApps.Load(File.ReadAllBytes(png)) : null;
            var ask = new Controls.InstallAppDialog(this, name, icon, icon is null && core is not null ? () => PageIconAsync(core) : null);
            if (ask.ShowDialog() != true) return;
            var id = WebApps.NewId(ask.AppName);
            var installedApp = WebApps.Install(new WebApp(id, ask.AppName, tab.Url) { Desktop = ask.Desktop }, ask.AppIcon);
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
        MenuPopup.IsOpen = false;
        await MoveToBrowserAndCloseAsync();
    }

    private async void OnMenuUninstallApp(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        if (_app is not { } app || WebApps.Find(app.Id) is not { Installed: true } installed) return;
        var where = new List<string> { "the Start menu" };
        if (File.Exists(WebApps.DesktopShortcut(installed))) where.Add("the desktop");
        var answer = MessageBox.Show(this, $"Uninstall {installed.Name}?\n\nIts shortcuts in {string.Join(" and ", where)} are removed. The page moves to a tab in Vireo; your sign-ins and data stay.",
            "Vireo", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        _uninstalled = true;
        WebApps.Uninstall(installed);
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
            ? (WebApps.Find(google.Id) ?? google)
            : new WebApp(WebApps.NewId(SiteName(tab)), SiteName(tab), tab.Url);
        if (WebApps.Find(app.Id) is null) WebApps.Save(app);
        var fresh = Controls.PrismWidget.CatalogIcon(app.Id) is null && !File.Exists(WebApps.PngPath(app.Id));
        await MoveTabToAppAsync(tab, app);
        // A site of its own: its best icon replaces the letter tile once found.
        if (fresh && tab.View?.CoreWebView2 is { } core && await PageIconAsync(core) is { } icon && AppWindowFor(app.Id) is { } win)
        {
            WebApps.WriteIcons(app.Id, icon);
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
            var reply = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", request);
            using var doc = System.Text.Json.JsonDocument.Parse(reply);
            var urls = doc.RootElement.TryGetProperty("result", out var r) && r.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Array
                ? v.EnumerateArray().Select(x => x.GetString()).OfType<string>().ToList() : [];
            return await WebApps.BestIconAsync(urls);
        }
        catch { return null; }
    }
}
