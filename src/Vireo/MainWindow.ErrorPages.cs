using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;

namespace Vireo;

/// <summary>What went wrong, for Vireo's own error page (Assets/error.html, drawn in place of the engine's).</summary>
internal enum ErrorKind { Dns, Offline, Timeout, Refused, BadAnswer, Forbidden, NotFound, Server, HttpOther, Cert, Insecure, File, Crash }

// Vireo's own error pages: every page the engine would draw itself for a failure (with another browser's name and logo) is
// drawn by Vireo instead, in its look: a small drawing with Vireo's bird for each kind of failure, what happened in plain
// words, and what to do (Assets/error.html; the design is design/prototype/errors2.html, direction A, his pick 2026-12-18).
// The page stands in for the address asked for (the address box keeps it, Reload tries it again), and only it can use its
// buttons: each page carries a fresh token that its messages must bring back.
public partial class MainWindow
{
    private static string? s_errorTemplate;

    /// <summary>Sites whose certificate problem was passed on purpose ("Continue anyway"), until Vireo closes; per profile.</summary>
    internal static string? CertSeenForTest;
    internal static readonly List<string> ErrorPagesForTest = [];
    private static readonly HashSet<string> s_certAllowed = new(StringComparer.OrdinalIgnoreCase);

    private string CertKey(string host) => (_private ? "private|" : Profile.Folder + "|") + host;

    /// <summary>The page with its fonts inside it (a page written straight into the tab cannot load Vireo's own files).</summary>
    private static string ErrorTemplate()
    {
        if (s_errorTemplate is { } t) return t;
        var dir = Path.Combine(AppContext.BaseDirectory, "Assets");
        string Font(string family, string file, int weight)
        {
            try { return $"@font-face{{font-family:\"{family}\";src:url(data:font/woff2;base64,{Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, "fonts", file)))}) format(\"woff2\");font-weight:{weight}}}"; }
            catch { return ""; }
        }
        string html;
        try { html = File.ReadAllText(Path.Combine(dir, "error.html")); }
        catch { html = "<!doctype html><meta charset=utf-8><title>Can't open the page</title><body style='font:15px Segoe UI;padding:15vh 32px;text-align:center'><h1>Vireo can't open this page</h1><script>/*MODEL*/</script>"; }
        var fonts = Font("Geist", "Geist-Regular.woff2", 400) + Font("Geist", "Geist-Medium.woff2", 500) + Font("Geist", "Geist-SemiBold.woff2", 600) + Font("Geist Mono", "GeistMono-Regular.woff2", 400);
        return s_errorTemplate = html.Replace("/*FONTS*/", fonts);
    }

    /// <summary>
    /// Draws Vireo's error page in the tab, standing in for <paramref name="asked"/>. <paramref name="facts"/> are what the
    /// page needs to say it plainly (the host, the error's code, and per kind: whether the address is on this computer or
    /// network, the certificate's problem and end date, the file's name and folder).
    /// </summary>
    internal void ShowErrorPage(BrowserTab tab, CoreWebView2 core, ErrorKind kind, string asked, string code, object? facts = null)
    {
        string host = "", home = "";
        if (Uri.TryCreate(asked, UriKind.Absolute, out var u))
        {
            host = u.IsFile ? Path.GetFileName(u.LocalPath) : (u.IsDefaultPort ? u.Host : $"{u.Host}:{u.Port}");
            if (u.Scheme is "http" or "https") home = $"{u.Scheme}://{host}/";
        }
        var token = Guid.NewGuid().ToString("N");
        ErrorPagesForTest.Add($"{kind} {asked}");
        tab.StandsInFor = asked;
        tab.StandInToken = token;
        tab.StandInKind = kind;
        var model = new
        {
            kind = kind.ToString().ToLowerInvariant(),
            host,
            asked,
            home,
            code,
            token,
            theme = _private ? "private" : App.LightLook ? "light" : "dark",
            local = u is not null && IsLocalAddress(u),
            reduced = !SystemParameters.ClientAreaAnimation,
            facts,
        };
        // In a <script>: the serializer writes <, > and & as \u escapes, so no address can end the script early.
        var json = JsonSerializer.Serialize(model);
        try { core.NavigateToString(ErrorTemplate().Replace("/*MODEL*/", "window.ERR=" + json + ";")); }
        catch (Exception x) when (x is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { /* the tab closed */ }
    }

    /// <summary>A button on Vireo's error page. Only the page Vireo drew last in this tab is heard (it brings its token).</summary>
    private void OnErrorPageAction(BrowserTab tab, CoreWebView2 core, string action, string? token)
    {
        if (token is null || token != tab.StandInToken || tab.StandsInFor is not { } asked) return;
        if (!(core.Source == "about:blank" || core.Source.StartsWith("data:", StringComparison.Ordinal))) return;
        Uri.TryCreate(asked, UriKind.Absolute, out var u);
        switch (action)
        {
            case "retry":
                TryAgain(tab, core);
                break;
            case "back":
                _ = GoBackPastFailureAsync(tab, core, asked);
                break;
            case "home":
                if (u is { Scheme: "http" or "https" }) core.Navigate($"{u.Scheme}://{u.Authority}/");
                break;
            case "search":
                if (u is not null) core.Navigate(_settings.SearchTemplate.Replace("{0}", Uri.EscapeDataString(u.Host)));
                break;
            case "continue": // a certificate problem, passed on purpose: this site, until Vireo closes
                if (tab.StandInKind != ErrorKind.Cert || u is null) return;
                s_certAllowed.Add(CertKey(u.Host));
                App.Log($"Certificate problem passed on purpose for a site (until Vireo closes)", null);
                core.Navigate(asked);
                break;
            case "http": // no encryption offered, gone on with on purpose
                if (tab.StandInKind != ErrorKind.Insecure) return;
                HandleContinueHttp(core, asked);
                break;
            case "folder":
                if (u is { IsFile: true }) OpenNearestFolder(u.LocalPath);
                break;
            case "network":
                try { Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true }); } catch (Exception x) { App.Log("Opening network settings", x); }
                break;
        }
    }

    /// <summary>The folder a missing file was in, or the nearest one above it that is still there.</summary>
    private static void OpenNearestFolder(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(path);
            while (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) dir = Path.GetDirectoryName(dir);
            if (string.IsNullOrEmpty(dir)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception x) { App.Log("Opening a file's folder", x); }
    }

    /// <summary>
    /// Back to the page before the one that failed. The failed address left an entry of its own in the tab's history (under
    /// Vireo's page), and going back onto it would only fail again: the entry before it is the one gone to. With none, the
    /// tab goes to the start page.
    /// </summary>
    private async Task GoBackPastFailureAsync(BrowserTab tab, CoreWebView2 core, string asked)
    {
        try
        {
            using var doc = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}"));
            var root = doc.RootElement;
            var at = root.GetProperty("currentIndex").GetInt32();
            var entries = root.GetProperty("entries");
            for (var i = Math.Min(at, entries.GetArrayLength()) - 1; i >= 0; i--)
            {
                var e = entries[i];
                var url = e.GetProperty("url").GetString() ?? "";
                if (url.Length == 0 || url == asked || url == "about:blank" || url.StartsWith("data:", StringComparison.Ordinal) || url.StartsWith("chrome-error:", StringComparison.Ordinal)) continue;
                await core.CallDevToolsProtocolMethodAsync("Page.navigateToHistoryEntry", JsonSerializer.Serialize(new { entryId = e.GetProperty("id").GetInt32() }));
                return;
            }
        }
        catch (Exception x) when (x is InvalidOperationException or System.Runtime.InteropServices.COMException or JsonException or KeyNotFoundException or ObjectDisposedException) { /* the tab is going */ }
        if (_tabs.Contains(tab)) Navigate(tab, StartPageUrl);
    }

    // ---- Certificates ----

    /// <summary>
    /// The engine found a problem with a site's certificate. A site passed on purpose this session goes on; otherwise the
    /// connection is stopped and, if it was the page itself (not one of its pictures or scripts), Vireo's page says why. A
    /// stopped page leaves the tab where it was (the engine drops the navigation), so the page is drawn from here.
    /// </summary>
    private void OnCertificateError(BrowserTab tab, CoreWebView2 core, CoreWebView2ServerCertificateErrorDetectedEventArgs e)
    {
        CertSeenForTest = $"{e.RequestUri} {e.ErrorStatus} (opening {tab.Opening})";
        if (!Uri.TryCreate(e.RequestUri, UriKind.Absolute, out var u)) return;
        if (s_certAllowed.Contains(CertKey(u.Host))) { e.Action = CoreWebView2ServerCertificateErrorAction.AlwaysAllow; return; }
        e.Action = CoreWebView2ServerCertificateErrorAction.Cancel;
        if (!IsAddressOpening(e.RequestUri, tab.Opening)) return; // a picture or script of the page: only it is left out
        var validTo = DateTime.MinValue;
        string issuer = "";
        try { validTo = e.ServerCertificate.ValidTo; issuer = e.ServerCertificate.Issuer ?? ""; } catch { /* not given */ }
        var status = e.ErrorStatus;
        var asked = e.RequestUri;
        Dispatcher.BeginInvoke(() =>
        {
            if (!_tabs.Contains(tab) || tab.View?.CoreWebView2 != core) return;
            var reason = status switch
            {
                CoreWebView2WebErrorStatus.CertificateExpired => "expired",
                CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => "name",
                CoreWebView2WebErrorStatus.CertificateRevoked => "revoked",
                _ => "untrusted",
            };
            string? ends = validTo > DateTime.MinValue.AddYears(1) ? validTo.ToLocalTime().ToString("d MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture) : null;
            tab.UpgradedFrom = null;
            ShowErrorPage(tab, core, ErrorKind.Cert, asked, CertCode(status), new { reason, ends, issuer });
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private static bool IsAddressOpening(string a, string? b) =>
        b is not null && string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static string CertCode(CoreWebView2WebErrorStatus s) => s switch
    {
        CoreWebView2WebErrorStatus.CertificateExpired => "ERR_CERT_DATE_INVALID",
        CoreWebView2WebErrorStatus.CertificateCommonNameIsIncorrect => "ERR_CERT_COMMON_NAME_INVALID",
        CoreWebView2WebErrorStatus.CertificateRevoked => "ERR_CERT_REVOKED",
        CoreWebView2WebErrorStatus.ClientCertificateContainsErrors => "ERR_BAD_SSL_CLIENT_AUTH_CERT",
        _ => "ERR_CERT_AUTHORITY_INVALID",
    };

    /// <summary>The engine's own name for a failure, for the page's Details (what a person can search for).</summary>
    private static string ErrorCode(CoreWebView2WebErrorStatus s, int http) => http >= 400 ? $"HTTP {http} {HttpReason(http)}".TrimEnd() : s switch
    {
        CoreWebView2WebErrorStatus.HostNameNotResolved => "ERR_NAME_NOT_RESOLVED",
        CoreWebView2WebErrorStatus.Disconnected => "ERR_INTERNET_DISCONNECTED",
        CoreWebView2WebErrorStatus.Timeout => "ERR_TIMED_OUT",
        CoreWebView2WebErrorStatus.ConnectionAborted => "ERR_CONNECTION_ABORTED",
        CoreWebView2WebErrorStatus.ConnectionReset => "ERR_CONNECTION_RESET",
        CoreWebView2WebErrorStatus.CannotConnect => "ERR_CONNECTION_REFUSED",
        CoreWebView2WebErrorStatus.ServerUnreachable => "ERR_ADDRESS_UNREACHABLE",
        CoreWebView2WebErrorStatus.ErrorHttpInvalidServerResponse => "ERR_INVALID_RESPONSE",
        CoreWebView2WebErrorStatus.RedirectFailed => "ERR_TOO_MANY_REDIRECTS",
        _ => "ERR_FAILED (" + s + ")",
    };

    private static string HttpReason(int code)
    {
        var name = ((HttpStatusCode)code).ToString();
        if (int.TryParse(name, out _)) return "";
        return System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
    }
}
