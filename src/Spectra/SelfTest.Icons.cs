using System.IO;

namespace Spectra;

/// <summary>
/// Sites' own icons: a few real sites are opened, and each tab must end up with its icon (for the tab row, the start page's
/// sites and "Jump back in"). Only when asked for (VIREO_STEPS=icons): it needs the internet.
/// </summary>
internal sealed partial class SelfTest
{
    private async Task RunIconStepsAsync()
    {
        string[] sites = ["https://en.wikipedia.org/wiki/Bird", "https://www.youtube.com/", "https://github.com/", "https://www.bbc.com/news"];
        foreach (var url in sites)
        {
            var tab = await w.OpenTabAsync(url);
            await WaitFor(() => !tab.IsLoading, 20000);
            await WaitFor(() => tab.Favicon is not null, 8000);
            var core = tab.View?.CoreWebView2;
            var uri = core?.FaviconUri ?? "";
            long bytes = -1;
            string error = "";
            try
            {
                if (core is not null)
                {
                    using var s = await core.GetFaviconAsync(Microsoft.Web.WebView2.Core.CoreWebView2FaviconImageFormat.Png);
                    if (s is not null) { using var m = new MemoryStream(); await s.CopyToAsync(m); bytes = m.Length; }
                }
            }
            catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
            Check($"{new Uri(url).Host} shows its own icon", tab.Favicon is not null, $"icon address '{uri}', engine gave {bytes} bytes {error}");
        }
        await Shot("icons-tabs");
    }
}
