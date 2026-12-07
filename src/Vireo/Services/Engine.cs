using System.Diagnostics;
using System.IO;
using Microsoft.Web.WebView2.Core;

namespace Vireo.Services;

/// <summary>
/// The page engine Vireo runs on: Microsoft's WebView2 Runtime that Windows keeps (Chromium, updated by Windows itself with
/// its security fixes). Windows 11 and up-to-date Windows 10 have it; Vireo's installer adds it where it is missing.
/// </summary>
internal static class Engine
{
    private static Version? s_version;

    /// <summary>The runtime's version, or null when this computer has none.</summary>
    public static Version? Version
    {
        get
        {
            if (s_version is not null) return s_version;
            try
            {
                var said = CoreWebView2Environment.GetAvailableBrowserVersionString();
                // "158.0.4370.61" (a channel name may follow it, after a space).
                return s_version = System.Version.TryParse(said?.Split(' ')[0], out var v) ? v : null;
            }
            catch (WebView2RuntimeNotFoundException) { return null; }
            catch { return null; }
        }
    }

    /// <summary>
    /// The version of the engine that last opened <paramref name="profile"/> (Chromium writes it there), if any. A profile is
    /// never meant to be opened by an older engine than the one that last used it.
    /// </summary>
    public static Version? LastUsedBy(string profile)
    {
        try
        {
            var file = Path.Combine(profile, "EBWebView", "Last Version");
            return File.Exists(file) && System.Version.TryParse(File.ReadAllText(file).Trim(), out var v) ? v : null;
        }
        catch { return null; }
    }

    /// <summary>Where Microsoft offers the runtime, for a computer that has none.</summary>
    public const string DownloadPage = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>
    /// Says so, once, when this computer has no WebView2 Runtime (removed by hand, or a Windows 10 that never got it): Vireo
    /// cannot open pages without it, and installing Vireo again adds it. False: it is missing (Vireo then closes).
    /// </summary>
    public static bool EnsurePresent()
    {
        if (Version is not null) return true;
        App.Log("Windows' WebView2 Runtime is missing", null);
        var answer = System.Windows.MessageBox.Show(
            "Vireo needs Microsoft's WebView2 Runtime to open pages, and this computer does not have it.\n\nInstall Vireo again (it adds it), or get it from Microsoft. Your tabs, bookmarks and settings are kept.\n\nOpen Microsoft's download page now?",
            "Vireo", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Error);
        if (answer == System.Windows.MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo(DownloadPage) { UseShellExecute = true }); } catch { /* no browser to open it */ }
        }
        return false;
    }
}
