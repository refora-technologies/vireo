
using System.Text.Json;
using Vireo.Models;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Vireo's own error pages (MainWindow.ErrorPages.cs, Assets/error.html) in place of the engine's: a bare 403, 404, 500
    /// and 418 from a site, a site's own error page left as it is, nothing answering, a name that does not exist, a missing
    /// file, a page that crashes twice, certificate problems (on the internet: badssl.com), and a site without encryption.
    /// The address box keeps the address asked for; Try again, Go back and Continue anyway work; a page cannot press them.
    /// </summary>
    private async Task RunErrorPageStepsAsync()
    {
        var https = w.Settings.HttpsOnly;
        w.Settings.HttpsOnly = false; // the test server speaks plain http
        var deny = true;
        using var site = new PageSite();
        site.Html("/ok.html", "<!doctype html><title>OK page</title><p>fine");
        site.Html("/next.html", "<!doctype html><title>Next page</title><p>fine");
        site.Intercept = c =>
        {
            var path = c.Request.Url!.AbsolutePath;
            int code = path switch { "/deny" => deny ? 403 : 0, "/gone" => 404, "/broken" => 500, "/teapot" => 418, "/ownpage" => 404, _ => 0 };
            if (code == 0) { if (path == "/deny") { var b = System.Text.Encoding.UTF8.GetBytes("<!doctype html><title>Let in</title><p>now allowed"); c.Response.ContentType = "text/html"; c.Response.OutputStream.Write(b); return true; } return false; }
            c.Response.StatusCode = code;
            if (path == "/ownpage") { var b = System.Text.Encoding.UTF8.GetBytes("<!doctype html><title>Site's own 404</title><h1>We lost it</h1>"); c.Response.ContentType = "text/html"; c.Response.OutputStream.Write(b); }
            else c.Response.ContentLength64 = 0;
            return true;
        };
        var tab = await w.OpenTabAsync(site.Base + "/ok.html");
        await WaitFor(() => !tab.IsLoading && tab.Title == "OK page");
        async Task<string> Js(string s) => (await w.EvalAsync(tab, s)).Trim('"');
        var lastToken = "";
        // The kind of Vireo's page that came for this address: only a new page counts (the one before it may still be up).
        async Task<string> KindAfter(string url, int ms = 15000)
        {
            try { lastToken = await Js("window.ERR ? ERR.token : ''"); } catch { lastToken = ""; }
            w.NavigateActive(url);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(300);
            while (clock.ElapsedMilliseconds < ms)
            {
                string k;
                try { k = await Js("window.ERR ? ERR.token + ' ' + ERR.kind : ''"); } catch { k = ""; }
                if (k.Length > 0) { var parts = k.Split(' '); k = parts[0] == lastToken ? "" : parts[1]; }
                if (k.Length > 0) return k;
                if (!tab.IsLoading && clock.ElapsedMilliseconds > 4000 && !(await Js("location.href")).StartsWith("chrome-error")) return "";
                await Task.Delay(150);
            }
            return "";
        }
        async Task<bool> NoEdge() => !(await Js("document.body ? document.body.innerText : ''")).Contains("Microsoft Edge", StringComparison.OrdinalIgnoreCase);
        async Task Press(string action) => await Js($"(() => {{ const b = document.querySelector('[data-a={action}]'); if (b) b.click(); return !!b; }})()");
        try
        {
            // A site that answers 403 with nothing: Vireo's page, the address kept, no other browser's name on it.
            var deniedUrl = site.Base + "/deny";
            var kind = await KindAfter(deniedUrl);
            Check("a bare 403 shows Vireo's page for no access", kind == "forbidden", kind);
            Check("the address box keeps the address asked for", tab.Url == deniedUrl, tab.Url);
            Check("no other browser's name on the page", await NoEdge());
            Check("the page has its drawing and Vireo's fonts", await Js("!!document.querySelector('svg.ill') && document.fonts.check('600 16px Geist')") == "true");
            await Shot("40-error-forbidden");
            // A page cannot press its buttons: a message without the page's token is not heard.
            await Js("chrome.webview.postMessage({t:'err', a:'home', k:'not-the-token'})");
            await Task.Delay(800);
            Check("a message without the page's token does nothing", tab.Url == deniedUrl && await Js("window.ERR ? ERR.kind : ''") == "forbidden", tab.Url);
            // Try again, once the site lets you in.
            deny = false;
            await Press("retry");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Let in", 8000);
            Check("Try again loads the address again", tab.Title == "Let in", tab.Title);
            deny = true;
            // Go back: to the page before the failure (not onto the failed address, which would fail again).
            w.NavigateActive(site.Base + "/next.html");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Next page");
            await KindAfter(deniedUrl);
            await Press("back");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Next page", 8000);
            Check("Go back goes to the page before the failure", tab.Title == "Next page", tab.Title);

            Check("a bare 404 shows the page-not-found page", await KindAfter(site.Base + "/gone") == "notfound");
            await Shot("41-error-notfound");
            Check("a bare 500 shows the site-trouble page", await KindAfter(site.Base + "/broken") == "server");
            Check("another bare error (418) shows Vireo's page too", await KindAfter(site.Base + "/teapot") == "httpother");
            w.NavigateActive(site.Base + "/ownpage");
            await WaitFor(() => !tab.IsLoading && tab.Title == "Site's own 404", 8000);
            await Task.Delay(800);
            Check("a site's own error page is left as it is", tab.Title == "Site's own 404" && await Js("window.ERR ? 'ours' : 'theirs'") == "theirs", tab.Title);

            var refused = await KindAfter("http://127.0.0.1:1/");
            Check("nothing answering at an address shows the refused page", refused == "refused" && await Js("ERR.local") == "true", refused);
            var dns = await KindAfter("http://vireo-selftest-no-such-site.invalid/");
            Check("a name that does not exist shows can't-find-the-site", dns is "dns" or "offline", dns);
            var file = await KindAfter("file:///C:/vireo-selftest-missing/report.pdf");
            Check("a missing file shows the file page", file == "file" && await Js("ERR.facts && ERR.facts.name") == "report.pdf", file);
            await Shot("42-error-file");

            // A page that crashes twice in a short while: Vireo's page, and Reload brings it back.
            w.NavigateActive(site.Base + "/ok.html");
            await WaitFor(() => !tab.IsLoading && tab.Title == "OK page");
            var core = tab.View!.CoreWebView2;
            try { await core.CallDevToolsProtocolMethodAsync("Page.crash", "{}"); } catch { /* it went */ }
            await WaitFor(() => !tab.IsLoading && tab.Title == "OK page", 8000);
            await Task.Delay(800);
            try { await core.CallDevToolsProtocolMethodAsync("Page.crash", "{}"); } catch { /* it went */ }
            string crash = "";
            for (var i = 0; i < 40 && crash.Length == 0; i++) { await Task.Delay(250); try { crash = await Js("window.ERR ? ERR.kind : ''"); } catch { crash = ""; } }
            Check("a page that crashes twice shows the stopped-working page", crash == "crash", crash);
            await Shot("43-error-crash");
            if (crash == "crash")
            {
                await Press("retry");
                await WaitFor(() => !tab.IsLoading && tab.Title == "OK page", 8000);
                Check("and Reload brings it back", tab.Title == "OK page", tab.Title);
            }

            // Certificates (on the internet: badssl.com; skipped when it cannot be reached from here).
            var cert = await KindAfter("https://expired.badssl.com/", 25000);
            if (cert is "offline" or "timeout" or "dns" or "refused") Check($"certificate pages (skipped: badssl.com unreachable, {cert})", true);
            else
            {
                Check("an expired certificate shows Vireo's certificate page", cert == "cert" && await Js("ERR.facts && ERR.facts.reason") == "expired", cert);
                await Shot("44-error-cert");
                Check("the address box keeps the address asked for", tab.Url.StartsWith("https://expired.badssl.com"), tab.Url);
                Check("no other browser's name on it", await NoEdge());
                await Press("continue");
                await WaitFor(() => !tab.IsLoading && tab.Url.StartsWith("https://expired.badssl.com") && tab.Title.Contains("badssl", StringComparison.OrdinalIgnoreCase), 20000);
                Check("Continue anyway opens the site", tab.Title.Contains("badssl", StringComparison.OrdinalIgnoreCase) && await Js("window.ERR ? 'ours' : 'site'") == "site", tab.Title);
                var name = await KindAfter("https://wrong.host.badssl.com/", 25000);
                Check("a certificate for another name shows the certificate page", name == "cert" && await Js("ERR.facts.reason") == "name", name);
                MainWindow.CertSeenForTest = null;
                MainWindow.ErrorPagesForTest.Clear();
                var self = await KindAfter("https://self-signed.badssl.com/", 25000);
                await Task.Delay(1500);
                var why = self == "cert" ? await Js("window.ERR && ERR.facts ? ERR.kind + '/' + ERR.facts.reason : 'none'") : "";
                why = why.Contains('/') ? why.Split('/')[1] : why;
                Check("a self-made certificate shows the certificate page", self == "cert" && why is "untrusted" or "expired", $"{self}, {why}; engine said: {MainWindow.CertSeenForTest ?? "nothing"}; pages drawn: {string.Join(" | ", MainWindow.ErrorPagesForTest)}");
            }

            // The pages that cannot be brought about here (no encryption offered, offline): drawn as Vireo draws them.
            foreach (var (k, url) in new[] { (ErrorKind.Insecure, site.Local + "/plain"), (ErrorKind.Offline, "https://example.com/") })
            {
                w.ShowErrorPageForTest(tab, k, url);
                string shown = "";
                for (var i = 0; i < 30 && shown.Length == 0; i++) { await Task.Delay(150); try { shown = await Js("window.ERR ? ERR.kind : ''"); } catch { shown = ""; } }
                Check($"the {k} page draws", shown == k.ToString().ToLowerInvariant() && await Js("!!document.querySelector('svg.ill') && !!document.querySelector('[data-a]')") == "true", shown);
            }
            await Press("retry");
        }
        finally
        {
            w.Settings.HttpsOnly = https;
            await w.CloseTabAsync(tab, remember: false);
        }
    }
}
