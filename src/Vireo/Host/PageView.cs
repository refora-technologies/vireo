using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Vireo.Host;

/// <summary>
/// A tab's page: a <see cref="WebLayer"/> in a browser window's frame (<see cref="BrowserFrame"/>), with what the rest of Vireo
/// asks of a page (its address, scripts). Shown, hidden, resized and given the keyboard straight on the engine's controller:
/// there is no window of the engine's in Vireo's to wait on (with the old page control there was, and a busy engine could
/// hold Vireo's window while it was shown or hidden).
/// </summary>
public sealed class PageView(Surface owner) : WebLayer(owner)
{
    public Dispatcher Dispatcher => Owner.Dispatcher;

    /// <summary>The page's address; setting it goes there.</summary>
    public Uri? Source
    {
        get => CoreWebView2?.Source is { Length: > 0 } s && Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : null;
        set { if (value is not null) CoreWebView2?.Navigate(value.AbsoluteUri); }
    }

    /// <summary>Runs a script in the page (null when the page has gone).</summary>
    public async Task<string?> ExecuteScriptAsync(string script)
    {
        if (CoreWebView2 is not { } core) return null;
        try { return await core.ExecuteScriptAsync(script); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
    }
}
