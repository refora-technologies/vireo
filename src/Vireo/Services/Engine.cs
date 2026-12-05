using System.Diagnostics;
using System.IO;

namespace Vireo.Services;

/// <summary>
/// The page engine Vireo runs on: its own copy of Chromium as Microsoft builds it for apps (the WebView2 Fixed Version runtime),
/// shipped in the Engine folder beside Vireo.exe. Every Vireo runs exactly the engine version it was tested with; Windows'
/// shared copy is never used. A new engine comes with a Vireo update.
/// </summary>
internal static class Engine
{
    /// <summary>The engine's folder: Engine beside Vireo.exe (VIREO_ENGINE points checks at another one).</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("VIREO_ENGINE") is { Length: > 0 } asked ? asked : Path.Combine(AppContext.BaseDirectory, "Engine");

    private static string Exe => Path.Combine(Folder, "msedgewebview2.exe");

    /// <summary>The engine's main files are all there (a damaged or partial install is caught before anything starts).</summary>
    public static bool IsComplete =>
        File.Exists(Exe) && File.Exists(Path.Combine(Folder, "msedge.dll")) && File.Exists(Path.Combine(Folder, "resources.pak"));

    private static Version? s_version;

    /// <summary>The engine's version (from its own file), or null when it is missing.</summary>
    public static Version? Version
    {
        get
        {
            if (s_version is not null) return s_version;
            try { return s_version = File.Exists(Exe) && System.Version.TryParse(FileVersionInfo.GetVersionInfo(Exe).FileVersion, out var v) ? v : null; }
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

    /// <summary>
    /// Says so, once, when the engine is missing or damaged: Vireo cannot open pages without it, and installing Vireo again
    /// puts it back. False: it is missing (Vireo then closes).
    /// </summary>
    public static bool EnsurePresent()
    {
        if (IsComplete) return true;
        App.Log($"The engine is missing or incomplete in {Folder}", null);
        var answer = System.Windows.MessageBox.Show(
            "Part of Vireo is missing or damaged (its page engine), so it cannot open pages.\n\nInstall Vireo again to repair it: your tabs, bookmarks and settings are kept.\n\nOpen the download page now?",
            "Vireo", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Error);
        if (answer == System.Windows.MessageBoxResult.Yes)
        {
            try { Process.Start(new ProcessStartInfo("https://vireo.reforatech.com/") { UseShellExecute = true }); } catch { /* no browser to open it */ }
        }
        return false;
    }
}
