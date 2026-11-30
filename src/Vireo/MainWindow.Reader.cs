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
    internal string ReaderUrl => $"https://{StartHost}/reader.html";
    internal static bool IsReaderUrl(string url) => url.StartsWith($"https://{StartHost}/reader.html", StringComparison.Ordinal);

    private static string? s_readerCheck, s_readerFull;

    /// <summary>The reader's scripts, read from Vireo's files once and kept (off the window's thread).</summary>
    private static async Task<(string Check, string Full)> ReaderScriptsAsync()
    {
        if (s_readerCheck is not null && s_readerFull is not null) return (s_readerCheck, s_readerFull);
        return await Task.Run(() =>
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Assets", "reader");
            var readerable = File.ReadAllText(Path.Combine(dir, "Readability-readerable.js"));
            var api = File.ReadAllText(Path.Combine(dir, "reader.js"));
            var readability = File.ReadAllText(Path.Combine(dir, "Readability.js"));
            s_readerCheck = readerable + "\n" + api;
            s_readerFull = readability + "\n" + readerable + "\n" + api;
            return (s_readerCheck, s_readerFull);
        });
    }

    /// <summary>After a page loads: is it an article? Shows or hides the reader button (never on Vireo's own pages).</summary>
    private async Task CheckReaderableAsync(BrowserTab tab, CoreWebView2 core)
    {
        tab.Readable = false;
        if (tab == Active) UpdateReaderButton();
        var url = core.Source;
        if (!url.StartsWith("http", StringComparison.Ordinal) || Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host == StartHost) return;
        try
        {
            await Task.Delay(600); // after the page has settled
            if (core.Source != url) return;
            var (check, _) = await ReaderScriptsAsync();
            var answer = await core.ExecuteScriptAsync(check + "\n;window.__vireoReader.check()");
            tab.Readable = answer == "true";
        }
        catch { tab.Readable = false; }
        if (tab == Active) UpdateReaderButton();
    }

    private void UpdateReaderButton() =>
        ReaderButton.Visibility = Active is { Readable: true } t && !IsReaderUrl(t.Url) ? Visibility.Visible : Visibility.Collapsed;

    private void OnReader(object sender, RoutedEventArgs e) => _ = ToggleReaderAsync();
    internal bool ReaderButtonShown => ReaderButton.Visibility == Visibility.Visible;

    /// <summary>Opens the reader for the page shown (or, in the reader, goes back to the page).</summary>
    internal async Task ToggleReaderAsync()
    {
        if (Active is not { } tab || tab.View?.CoreWebView2 is not { } core) return;
        if (IsReaderUrl(tab.Url)) { if (core.CanGoBack) core.GoBack(); return; }
        if (!tab.Url.StartsWith("http", StringComparison.Ordinal)) return;
        try
        {
            var (_, full) = await ReaderScriptsAsync();
            var raw = await core.ExecuteScriptAsync(full + "\n;window.__vireoReader.extract()");
            var json = JsonSerializer.Deserialize<string?>(raw); // the page's string, given back as a JSON string
            if (string.IsNullOrEmpty(json)) { ShowToast("No article here", "This page has no text to show in the reader."); return; }
            tab.ReaderArticle = json;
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
