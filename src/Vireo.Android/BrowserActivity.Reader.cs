using System.Text.Json;
using Android.Print;

namespace Vireo.Mobile;

/// <summary>
/// Reader view and printing, as on desktop. The reader is desktop's own page (reader.html) and Mozilla's Readability: the
/// article is read from the page only when you ask, and shown on Vireo's calm reader page, where nothing from the site runs.
/// Print goes to Android's print screen, which also saves the page as a PDF.
/// </summary>
public sealed partial class BrowserActivity
{
    public static bool IsReaderUrl(string url) => url.StartsWith("https://" + PageAssets.Host + "/reader.html", StringComparison.Ordinal);

    /// <summary>The reader in the tab's look (a private tab's reader is dark, as on desktop).</summary>
    private static string ReaderUrlFor(Tab tab) =>
        "https://" + PageAssets.Host + "/reader.html" + (tab.Private ? "" : Ui.Base.Light ? "#light" : Ui.Base.Black ? "#black" : "");

    private static string? s_readerScript;
    private static string ReaderScript() => s_readerScript ??=
        "(() => {\n" + Script("reader/Readability.js") + "\n" + Script("reader/Readability-readerable.js") + "\n" + Script("reader/reader.js")
        + "\nreturn window.__vireoReader.extract();\n})()";

    /// <summary>The article of the page on screen, in the reader (or, in the reader, back to the page).</summary>
    public void ToggleReader(Tab tab)
    {
        if (tab.View is not { } view) return;
        if (IsReaderUrl(tab.Url)) { if (view.CanGoBack()) view.GoBack(); return; }
        if (!tab.Url.StartsWith("http", StringComparison.Ordinal)) return;
        view.EvaluateJavascript(ReaderScript(), new JsResult(raw => RunOnUiThread(() =>
        {
            string? article = null;
            try { article = JsonSerializer.Deserialize<string?>(raw ?? "null"); } catch { /* the page gave nothing readable */ }
            if (string.IsNullOrEmpty(article)) { Say("No article to read on this page"); return; }
            if (tab.View != view) return; // the tab closed or slept meanwhile
            tab.ReaderArticle = article;
            view.LoadUrl(ReaderUrlFor(tab));
        })));
    }

    /// <summary>The reader page asked for its article.</summary>
    public object? ReaderArticleFor(Tab tab)
    {
        if (tab.ReaderArticle is not { } article) return null;
        using var doc = JsonDocument.Parse(article);
        var message = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
        message["t"] = "reader";
        return message;
    }

    /// <summary>The reader's back arrow: the page again.</summary>
    public void CloseReader(Tab tab) { if (tab.View is { } v && v.CanGoBack()) v.GoBack(); }

    /// <summary>Android's print screen for the page: a printer, or "Save as PDF".</summary>
    public void PrintPage(Tab tab)
    {
        if (tab.View is not { } view) return;
        try
        {
            var name = (tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url)).Trim();
            var printer = (PrintManager)GetSystemService(PrintService)!;
            printer.Print(name, view.CreatePrintDocumentAdapter(name), new PrintAttributes.Builder().Build());
        }
        catch (Exception e) { Crash.Log("printing", e); Say("This page could not be printed"); }
    }
}
