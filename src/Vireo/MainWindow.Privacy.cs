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
        tab.Opening = e.Uri;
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
        ShowErrorPage(tab, core, ErrorKind.Insecure, from, "HTTPS not offered");
    }

    /// <summary>
    /// A page that cannot be shown gets Vireo's own page in its look (MainWindow.ErrorPages.cs), not the engine's, which wears
    /// another browser's name and logo: a site that cannot be reached, a site that answers with an error and no page of its own
    /// (a bare 403, 404 or 500), and a file that is not there. A site's own error page (with something in it) is left as it is.
    /// </summary>
    private async void ShowCannotReach(BrowserTab tab, CoreWebView2 core, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess || e.WebErrorStatus is CoreWebView2WebErrorStatus.OperationCanceled || IsCertificateError(e.WebErrorStatus)) return;
        if (e.NavigationId != tab.LastNavigationId) return; // a newer navigation has begun: it decides what shows
        var status = e.WebErrorStatus;
        var http = e.HttpStatusCode;
        var asked = core.Source;
        if (!Uri.TryCreate(asked, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https" or "file") || u.Host == StartHost) return;
        // A navigation cut short (a site moving on, a link that became a download) ends with an error too, but leaves the
        // page as it was: only when the engine really shows its own error page does Vireo's take its place.
        string where;
        try { where = await EvaluateQuietlyAsync(core, "location.href"); } catch { return; }
        if (!where.Contains("chrome-error://", StringComparison.Ordinal) || tab.LastNavigationId != e.NavigationId || core.Source != asked) return;
        var offline = false;
        try { offline = !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); } catch { /* unknown */ }
        var kind = u.IsFile ? ErrorKind.File
            : http is 401 or 403 or 407 or 451 ? ErrorKind.Forbidden
            : http is 404 or 410 ? ErrorKind.NotFound
            : http >= 500 ? ErrorKind.Server
            : http >= 400 ? ErrorKind.HttpOther
            : status == CoreWebView2WebErrorStatus.Disconnected || (offline && !IsLocalAddress(u)) ? ErrorKind.Offline
            : status == CoreWebView2WebErrorStatus.HostNameNotResolved ? ErrorKind.Dns
            : status == CoreWebView2WebErrorStatus.Timeout ? ErrorKind.Timeout
            : status == CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse ? ErrorKind.BadAnswer
            : ErrorKind.Refused;
        object? facts = null;
        if (u.IsFile)
        {
            var path = u.LocalPath;
            var folder = System.IO.Path.GetDirectoryName(path) ?? "";
            facts = new { name = System.IO.Path.GetFileName(path), folder = System.IO.Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } f ? f : folder, folderThere = System.IO.Directory.Exists(folder) };
        }
        else if (http >= 400) facts = new { status = http };
        ShowErrorPage(tab, core, kind, asked, u.IsFile ? "ERR_FILE_NOT_FOUND" : ErrorCode(status, http), facts);
    }

    private static bool IsCertificateError(CoreWebView2WebErrorStatus s) => s is CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect
        or CoreWebView2WebErrorStatus.CertificateExpired or CoreWebView2WebErrorStatus.ClientCertificateContainsErrors
        or CoreWebView2WebErrorStatus.CertificateRevoked or CoreWebView2WebErrorStatus.CertificateIsInvalid;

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
