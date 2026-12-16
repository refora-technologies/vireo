using System.Net;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Privacy: strip tracking from links, prefer secure connections, tracking prevention, private windows.
public partial class MainWindow
{
    private readonly bool _private;

    /// <summary>The profile this window belongs to (its settings, history, downloads, engine and apps). Set before the window shows.</summary>
    internal Core.ProfileContext Profile { get; set; } = Core.ProfileContext.Get(App.StartProfileId);
    private readonly HashSet<string> _httpAllowed = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow() : this(false) { }

    public MainWindow(bool isPrivate) : this(isPrivate, null) { }

    /// <summary>A window for an app (see <see cref="WebApp"/>): one tab, no tab strip, its own taskbar button.</summary>
    internal MainWindow(WebApp app) : this(false, app) { }

    private MainWindow(bool isPrivate, WebApp? app)
    {
        _private = isPrivate;
        _app = app;
        // Its profile from the very start: where the app's window was, its icon and which other windows are the same app are
        // looked up while the window is made (they were looked up in the first profile, so a second profile's apps opened
        // where the first one's had been).
        if (app is not null) Profile = Core.ProfileContext.Get(app.Profile);
        Address = new OmniboxModel(this);
        var outer = UiKit.Scope;
        if (isPrivate)
        {
            // Navy, whatever the look: the theme is loaded again on the private colours (its StaticResources find them in the
            // scope's own resources), for this window's interface and for what Vireo still draws itself for it.
            _privateLook = new System.Windows.Controls.Border();
            _privateLook.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/Palette.{(App.WindowsTheme ? "Windows" : "")}Private.xaml") });
            _privateLook.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Theme.xaml") });
            UiKit.Scope = _privateLook;
            Activated += (_, _) => UiKit.Scope = _privateLook;
            Closed += (_, _) => { if (UiKit.Scope == _privateLook) UiKit.Scope = null; };
        }
        else Activated += (_, _) => UiKit.Scope = null;
        // The grey colour theme wears its black-and-white mark on the taskbar too (the exe's own icon is the teal one).
        if (App.GreyMark && System.IO.File.Exists(App.IconPath)) SetIcon(App.IconPath);
        try
        {
            BuildFrame();
            Construct();
            JoinWindows();
            InitTopBar();
            InitMemory();
        }
        finally { if (isPrivate) UiKit.Scope = outer; }
    }

    internal bool IsPrivate => _private;

    /// <summary>A private window's colours (null: the application's own look).</summary>
    private System.Windows.Controls.Border? _privateLook;

    /// <summary>A colour or brush of this window's look (a private window's own, else Vireo's).</summary>
    internal FrameworkElement? PrivateLook => _privateLook;
    internal object Look(string key) => _privateLook?.TryFindResource(key) ?? Application.Current.FindResource(key);

    internal void OpenPrivateWindow()
    {
        // Beside this window at its normal size (a maximized window's size is the whole screen and more), maximized like it.
        var normal = NormalBounds;
        var win = new MainWindow(true) { Profile = Profile, Left = normal.Left + 36, Top = normal.Top + 36, Width = normal.Width, Height = normal.Height };
        if (WindowState == WindowState.Maximized) win.WindowState = WindowState.Maximized;
        win.Show();
        win.KeepOnScreen();
    }

    private static bool IsLocalAddress(Uri u)
    {
        if (u.IsLoopback || u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || !u.Host.Contains('.')) return true;
        if (!IPAddress.TryParse(u.Host, out var ip)) return false;
        var b = ip.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31));
    }

    /// <summary>Called as a page starts to load: cleans the link and upgrades plain http where asked.</summary>
    private void OnPrivacyNavigation(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return;

        if (_settings.StripTrackingParams)
        {
            var clean = UrlCleaner.Clean(e.Uri);
            if (clean != e.Uri)
            {
                e.Cancel = true;
                Dispatcher.BeginInvoke(() => core.Navigate(clean));
                return;
            }
        }

        if (_settings.HttpsOnly && u.Scheme == "http" && !IsLocalAddress(u) && !_httpAllowed.Contains(u.Host))
        {
            e.Cancel = true;
            tab.UpgradedFrom = e.Uri;
            var secure = new UriBuilder(u) { Scheme = "https", Port = u.IsDefaultPort ? -1 : u.Port }.Uri.ToString();
            Dispatcher.BeginInvoke(() => core.Navigate(secure));
        }
    }

    /// <summary>If a page we upgraded to https could not be reached, say so and let the person choose.</summary>
    private void OnPrivacyNavigated(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        var from = tab.UpgradedFrom;
        if (from is null) { ShowCannotReach(tab, core, e); return; }
        if (e.IsSuccess) { tab.UpgradedFrom = null; return; }
        if (e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled) return;
        tab.UpgradedFrom = null;
        var safe = WebUtility.HtmlEncode(from);
        // The address goes into an HTML attribute, so its quotes must be encoded too.
        var json = WebUtility.HtmlEncode(System.Text.Json.JsonSerializer.Serialize(from));
        tab.StandsInFor = from; // the address box keeps showing what was asked for (the page itself has no address)
        // Vireo's own look, light or dark.
        var (bg, fg, dim, line, hover, bar) = App.LightLook
            ? ("#F6F8F7", "#17201E", "#55635F", "rgba(0,0,0,.18)", "rgba(0,0,0,.05)", "#C98A1B")
            : ("#161D1C", "#EAF2F0", "#A9BAB6", "rgba(255,255,255,.2)", "rgba(255,255,255,.07)", "#F2C46D");
        core.NavigateToString($$"""
            <!doctype html><meta charset="utf-8"><title>Not secure</title>
            <style>
              html,body{height:100%;margin:0;background:{{bg}};color:{{fg}};font:15px/1.55 "Segoe UI Variable Text","Segoe UI",sans-serif}
              main{max-width:540px;margin:0 auto;padding-top:18vh;padding-inline:24px}
              main:before{content:"";display:block;width:36px;height:3px;background:{{bar}};margin-bottom:22px}
              h1{font-size:22px;font-weight:600;margin:0 0 10px} p{color:{{dim}}} code{color:{{fg}};word-break:break-all;font-family:Consolas,monospace;font-size:13.5px}
              button{margin-top:18px;font:inherit;font-size:13.5px;border:1px solid {{line}};border-radius:10px;padding:9px 18px;background:transparent;color:{{fg}};cursor:pointer}
              button:hover{background:{{hover}}}
            </style>
            <main>
              <h1>This site isn't available securely</h1>
              <p>Vireo tried <code>{{safe.Replace("http://", "https://")}}</code> and could not connect. The site may only offer an unencrypted connection, which means others on the network could read what you send and receive.</p>
              <button onclick="chrome.webview.postMessage({t:'http-continue',u:{{json}}})">Continue to the unsecured site</button>
            </main>
            """);
    }

    // Certificate problems keep the engine's own warning: only there can it be passed, on purpose.
    private static bool IsCertificateError(CoreWebView2WebErrorStatus s) => s is CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
        or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors
        or CoreWebView2WebErrorStatus.CertificateRevoked or CoreWebView2WebErrorStatus.CertificateIsInvalid;


    /// <summary>
    /// A site that cannot be reached gets Vireo's own page in its look (as "isn't available securely"), not the engine's,
    /// which wears another browser's name and logo. Certificate problems keep the engine's own warning (it can be overridden
    /// only there, on purpose). Reload and "Try again" go back to the address asked for.
    /// </summary>
    private async void ShowCannotReach(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess || e.HttpStatusCode != 0 || e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled || IsCertificateError(e.WebErrorStatus)) return;
        if (e.NavigationId != tab.LastNavigationId) return; // a newer navigation has begun: it decides what shows
        var status = e.WebErrorStatus;
        var asked = core.Source;
        if (!Uri.TryCreate(asked, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host == StartHost) return;
        // A navigation cut short (a site moving on, a link that became a download) ends with an error too, but leaves the
        // page as it was: only when the engine really shows its own error page does Vireo's take its place.
        string where;
        try { where = await EvaluateQuietlyAsync(core, "location.href"); } catch { return; }
        if (!where.Contains("chrome-error://", StringComparison.Ordinal) || tab.LastNavigationId != e.NavigationId || core.Source != asked) return;
        var host = WebUtility.HtmlEncode(u.IsDefaultPort ? u.Host : $"{u.Host}:{u.Port}");
        var (title, heading, text) = status switch
        {
            CoreWebView2WebErrorStatus.HostNameNotResolved => ("Can't find the site", $"Vireo can't find {host}", "Check the spelling of the address. If it is right, check the internet connection."),
            CoreWebView2WebErrorStatus.Disconnected => ("No connection", "You're not connected to the internet", "Check the network or Wi-Fi, then try again."),
            CoreWebView2WebErrorStatus.Timeout => ("Took too long", $"{host} took too long to answer", "The site may be busy or down. Try again in a moment."),
            CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse => ("Can't open the page", $"{host} sent an answer Vireo couldn't read", "The site may be having trouble. Try again in a moment."),
            _ when IsLocalAddress(u) => ("Can't reach the page", $"Nothing is answering at {host}", "The program that serves this address on this computer or network may not be running."),
            _ => ("Can't reach the page", $"{host} can't be reached", "The site may be down, or it may not accept connections from here. Try again in a moment."),
        };
        tab.StandsInFor = asked; // the address box keeps showing what was asked for; Reload tries it again
        var (bg, fg, dim, line, hover, bar) = App.LightLook
            ? ("#F6F8F7", "#17201E", "#55635F", "rgba(0,0,0,.18)", "rgba(0,0,0,.05)", "#8A9A95")
            : ("#161D1C", "#EAF2F0", "#A9BAB6", "rgba(255,255,255,.2)", "rgba(255,255,255,.07)", "#5E6E6A");
        try
        {
            core.NavigateToString($$"""
            <!doctype html><meta charset="utf-8"><title>{{title}}</title>
            <style>
              html,body{height:100%;margin:0;background:{{bg}};color:{{fg}};font:15px/1.55 "Segoe UI Variable Text","Segoe UI",sans-serif}
              main{max-width:540px;margin:0 auto;padding-top:18vh;padding-inline:24px}
              main:before{content:"";display:block;width:36px;height:3px;background:{{bar}};margin-bottom:22px}
              h1{font-size:22px;font-weight:600;margin:0 0 10px;overflow-wrap:anywhere} p{color:{{dim}}}
              button{margin-top:18px;font:inherit;font-size:13.5px;border:1px solid {{line}};border-radius:10px;padding:9px 18px;background:transparent;color:{{fg}};cursor:pointer}
              button:hover{background:{{hover}}}
            </style>
            <main>
              <h1>{{heading}}</h1>
              <p>{{text}}</p>
              <button autofocus onclick="chrome.webview.postMessage({t:'try-again'})">Try again</button>
            </main>
            """);
        }
        catch (Exception x) when (x is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { /* the tab closed */ }
    }

    /// <summary>Back to the address a stand-in page (cannot reach, not secure) stands for.</summary>
    private static bool TryAgain(BrowserTab tab, CoreWebView2 core)
    {
        if (tab.StandsInFor is not { } asked || !(core.Source == "about:blank" || core.Source.StartsWith("data:", StringComparison.Ordinal))) return false;
        core.Navigate(asked);
        return true;
    }

    private void HandleContinueHttp(CoreWebView2 core, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "http") return;
        _httpAllowed.Add(u.Host);
        core.Navigate(url);
    }

    // ---- Settings that reach into the engine ----

    private static CoreWebView2TrackingPreventionLevel Level(TrackingLevel l) => l switch
    {
        TrackingLevel.Off => CoreWebView2TrackingPreventionLevel.None,
        TrackingLevel.Basic => CoreWebView2TrackingPreventionLevel.Basic,
        TrackingLevel.Strict => CoreWebView2TrackingPreventionLevel.Strict,
        _ => CoreWebView2TrackingPreventionLevel.Balanced,
    };

    internal void ApplyEngineSettings()
    {
        var levelSet = false;
        foreach (var tab in _tabs)
        {
            if (tab.View?.CoreWebView2 is not { } core) continue;
            if (!levelSet)
            {
                try { core.Profile.PreferredTrackingPreventionLevel = Level(_settings.Tracking); } catch { /* older runtime */ }
                // Dark pages: sites that have a dark look of their own show it (the engine asks them for it).
                try { core.Profile.PreferredColorScheme = _settings.DarkPages ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Auto; } catch { /* older runtime */ }
                levelSet = true; // the profile is shared by every tab
            }
            try
            {
                // Passwords and form data are not kept at all in a private window.
                core.Settings.IsPasswordAutosaveEnabled = _settings.SavePasswords && !_private; // the engine's own password manager (Vireo never handles passwords itself)
                core.Settings.IsGeneralAutofillEnabled = _settings.FillForms && !_private;
            }
            catch { /* older runtime */ }
        }
    }

    private static string BrowserArguments(bool lowEnd, Settings settings)
    {
        // Fewer helper processes and a smaller disk cache keep memory down. Tabs of one site sharing a process only on small
        // computers, where the saving matters more than a crash in one tab taking its neighbours of the same site along.
        var args = new List<string>
        {
            lowEnd ? "--renderer-process-limit=4" : "--renderer-process-limit=10",
            "--disk-cache-size=157286400",
            "--disable-features=Translate,OptimizationHints,MediaRouter,DialMediaRouteProvider"
        };
        if (lowEnd) { args.Add("--enable-low-end-device-mode"); args.Add("--process-per-site"); }
        if (settings.BlockWebRtcLeak) args.Add("--force-webrtc-ip-handling-policy=default_public_interface_only");
        // The self-test's made-up sites (dwell-a.example and so on) are served by its local test server: Vireo treats local
        // addresses differently (habits are never learned from them), so some steps need real-looking names.
        if (Environment.GetCommandLineArgs().Contains("--selftest")) args.Add("--host-resolver-rules=\"MAP *.example 127.0.0.1\"");
        return string.Join(' ', args);
    }

    // ---- Clearing data by hand ----

    /// <summary>Removes one kind of data: "history", "cookies", "cache" or "passwords".</summary>
    internal async Task ClearBrowsingDataAsync(string what)
    {
        var profile = _tabs.Select(t => t.View?.CoreWebView2?.Profile).FirstOrDefault(p => p is not null);
        try
        {
            switch (what)
            {
                case "history":
                    _library.ClearHistory();
                    ForgetHabits(); // habits are learned from history: they go with it
                    ForgetClosedSince(null); // and what was closed, and the earlier sessions
                    BlockDays.Clear();
                    if (profile is not null) await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.BrowsingHistory | CoreWebView2BrowsingDataKinds.DownloadHistory);
                    break;
                case "cookies":
                    if (profile is not null) await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.Cookies | CoreWebView2BrowsingDataKinds.AllDomStorage);
                    break;
                case "cache":
                    if (profile is not null) await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage);
                    break;
                case "passwords":
                    if (profile is not null) await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.PasswordAutosave | CoreWebView2BrowsingDataKinds.GeneralAutofill);
                    break;
            }
        }
        catch { /* an older engine may not know every kind */ }
    }

    // ---- Closing: optionally forget everything ----

    private bool _cleared;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        Controls.PrismWidget.LetGoOf(this); // (it takes hold again if this window stays)
        // "Keep running in the tray": the last browser window hides instead of closing (its music and downloads carry on).
        if (!e.Cancel && HideInsteadOfClosing()) { e.Cancel = true; return; }
        // An app window playing music (YouTube as an app, say) hides to the tray too, so the music carries on.
        if (!e.Cancel && HideAppInsteadOfClosing()) { e.Cancel = true; return; }
        // A private window forgets its downloads when it closes, so one still running would be lost: say so first.
        if (!e.Cancel && _private && !SelfTesting && _downloads is { } dl && dl.Items.Count(i => i.State is Vireo.Downloads.DownloadState.Downloading or Vireo.Downloads.DownloadState.Queued) is var running and > 0)
        {
            var answer = MessageBox.Show(DialogOwner,
                $"{running} download{(running == 1 ? " is" : "s are")} still running in this private window.\n\nClosing it cancels {(running == 1 ? "it" : "them")} and deletes what was saved so far. Close anyway?",
                "Vireo (Private)", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        // The last window with downloads still running: keep them going in the background, stop them, or stay open.
        // (Self-tests are asked only when a test answers the question.)
        var mayAsk = !SelfTesting || AnswerCloseQuestion is not null;
        if (!e.Cancel && !_private && mayAsk && !DecideClosingWithDownloads()) { e.Cancel = true; return; }
        if (!e.Cancel && !_private && !IsApp)
        {
            if (_settings.ClearDataOnExit) SessionStore.Delete(SessionPath);
            else SaveSession();
        }
        // Forget everything clears all; Shred when closing clears what sites keep (cookies, storage, cache) and leaves history.
        if (e.Cancel || _cleared || _private || IsApp || !(_settings.ClearDataOnExit || _settings.ShredOnExit)) return;
        var profile = _tabs.Select(t => t.View?.CoreWebView2?.Profile).FirstOrDefault(p => p is not null);
        if (profile is null) return;
        e.Cancel = true;
        _cleared = true;
        try
        {
            if (_settings.ClearDataOnExit) await profile.ClearBrowsingDataAsync();
            else await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache);
        }
        catch { /* closing anyway */ }
        Close();
    }
}
