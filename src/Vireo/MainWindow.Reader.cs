using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;

namespace Vireo;

/// <summary>
/// Reader view (the Classic layout's): on an article, a reader button shows in the address field; it (or F9) shows the
/// text alone on Vireo's calm reader page, where nothing from the site runs. The quick "is this an article?" check runs
/// once a page has loaded; Mozilla's Readability (the big part) loads only when the reader is opened.
/// </summary>
public partial class MainWindow
{
    internal string ReaderUrl => $"https://{StartHost}/reader.html" + (_private ? "" : App.LightLook ? "#light" : App.BlackLook ? "#black" : "");
    internal static bool IsReaderUrl(string url) => url.StartsWith($"https://{StartHost}/reader.html", StringComparison.Ordinal);

    private static string? s_readerDoc, s_readerFull;

    /// <summary>
    /// The quick check, as part of the page's own start (never run from outside: a script the browser runs in a page
    /// counts as a click there, and a page could open windows or redirect on the strength of it). Once the page has
    /// loaded it says, in a message, whether it is an article. Everything stays inside it (no names left in the page).
    /// </summary>
    internal static string ReaderDocScript => s_readerDoc ??= BuildReaderDoc();

    private static string BuildReaderDoc()
    {
        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "reader");
            return "(() => {\n" + File.ReadAllText(Path.Combine(dir, "Readability-readerable.js")) + "\n" + File.ReadAllText(Path.Combine(dir, "reader.js")) + """

                const say = () => { try { if (window.top !== window || !window.chrome || !window.chrome.webview) return; window.chrome.webview.postMessage({ t: 'readerable', ok: !!window.__vireoReader.check() }); } catch (e) { } };
                const later = () => setTimeout(say, 600);
                if (document.readyState === 'complete') later(); else addEventListener('load', later, { once: true });
                })();
                """;
        }
        catch { return ""; }
    }

    /// <summary>The reader itself (Readability), read from Vireo's files once and kept, off the window's thread.</summary>
    private static async Task<string> ReaderFullAsync()
    {
        if (s_readerFull is not null) return s_readerFull;
        return await Task.Run(() =>
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "reader");
            s_readerFull = "(() => {\n" + File.ReadAllText(Path.Combine(dir, "Readability.js")) + "\n" + File.ReadAllText(Path.Combine(dir, "Readability-readerable.js")) + "\n"
                + File.ReadAllText(Path.Combine(dir, "reader.js")) + "\nreturn window.__vireoReader.extract();\n})()";
            return s_readerFull;
        });
    }

    /// <summary>The page said whether it is an article (its top frame only).</summary>
    internal void OnReaderable(BrowserTab tab, bool ok)
    {
        // Vireo's own pages are not articles (What's new has enough text to look like one).
        tab.Readable = ok && !(Uri.TryCreate(tab.View?.CoreWebView2?.Source ?? tab.Url, UriKind.Absolute, out var u) && u.Host.Equals(StartHost, StringComparison.OrdinalIgnoreCase));
        if (tab == Active) UpdateReaderButton();
    }

    private void UpdateReaderButton()
    {
        _bar.Reader = Active is { Readable: true } t && !IsReaderUrl(t.Url);
        QueueToolbar();
    }

    private void OnReader(object sender, RoutedEventArgs e) => _ = ToggleReaderAsync();
    internal bool ReaderButtonShown => _bar.Reader;

    /// <summary>Opens the reader for the page shown (or, in the reader, goes back to the page).</summary>
    internal async Task ToggleReaderAsync()
    {
        if (Active is not { } tab || tab.View?.CoreWebView2 is not { } core) return;
        if (IsReaderUrl(tab.Url)) { if (core.CanGoBack) core.GoBack(); return; }
        if (!tab.Url.StartsWith("http", StringComparison.Ordinal)) return;
        try
        {
            var full = await ReaderFullAsync();
            var raw = await core.ExecuteScriptAsync(full); // you asked for it: this runs only on your click or key
            var json = JsonSerializer.Deserialize<string?>(raw); // the page's string, given back as a JSON string
            if (string.IsNullOrEmpty(json)) { ShowToast("No article here", "This page has no text to show in the reader."); return; }
            tab.ReaderArticle = json;
            tab.OwnNavigationAt = Environment.TickCount64;
            tab.OwnPageTarget = ReaderUrl;
            core.Navigate(ReaderUrl);
        }
        catch { ShowToast("The reader could not open", "The page did not let Vireo read it."); }
    }

    /// <summary>The reader page asked for its article, or to go back.</summary>
    private bool OnReaderMessage(BrowserTab tab, CoreWebView2 core, string type)
    {
        if (!IsReaderUrl(core.Source)) return false;
        if (type == "reader-hello" && tab.ReaderArticle is { } article)
        {
            using var doc = JsonDocument.Parse(article);
            var obj = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
            obj["t"] = "reader";
            obj["look"] = App.LightLook ? "light" : "dark";
            core.PostWebMessageAsJson(JsonSerializer.Serialize(obj));
            return true;
        }
        if (type == "reader-close") { if (core.CanGoBack) core.GoBack(); return true; }
        return false;
    }
}
