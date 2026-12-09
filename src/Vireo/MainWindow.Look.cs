using Vireo.Models;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Vireo;

/// <summary>
/// The look (light, dark, black, following Windows) and the colours (Teal, Grey) are put on while Vireo runs, as other
/// browsers do: the frame, Mica, the bar's colours, the page backgrounds, Vireo's own pages and the bird all change at once.
/// </summary>
public partial class MainWindow
{
    /// <summary>What shows behind a page before it draws: white, black or Vireo's dark grey, with the look.</summary>
    private static System.Drawing.Color PageBackground =>
        App.LightLook ? System.Drawing.Color.FromArgb(255, 255, 255, 255) : App.BlackLook ? System.Drawing.Color.FromArgb(255, 0, 0, 0) : System.Drawing.Color.FromArgb(255, 32, 32, 32);

    /// <summary>
    /// What shows behind a page that paints no background of its own: Vireo's own pages wear the look; every other page gets
    /// white, as in Chrome and Edge, so a plain page (a text file, an older site, a server's bare error) keeps its black text
    /// readable in the dark looks. A site with a dark look of its own still shows it ("Dark pages").
    /// </summary>
    private static System.Drawing.Color BackgroundFor(string? url) =>
        url is null || url.Length == 0 || url == "about:blank" || url.StartsWith($"https://{StartHost}/", StringComparison.Ordinal)
            ? PageBackground : System.Drawing.Color.White;

    /// <summary>A page's background follows the page it shows: set when a new page takes over (not before, so nothing flashes).</summary>
    private static void FollowPageBackground(BrowserTab tab, Host.PageView view, Microsoft.Web.WebView2.Core.CoreWebView2 core)
    {
        // Set only when it really changes (a tab going from the start page to a site): setting it on a page that has
        // loaded stops the page's own smooth scrolling from taking the wheel in an app window.
        core.ContentLoading += (_, _) =>
        {
            try { if (BackgroundFor(core.Source) is var want && want.ToArgb() != view.DefaultBackgroundColor.ToArgb()) view.DefaultBackgroundColor = want; }
            catch { /* closing */ }
        };
        core.NavigationStarting += (_, e) => tab.LastNavigationId = e.NavigationId; // which navigation is the latest (ShowCannotReach)
    }

    /// <summary>
    /// The frame in the look: Windows 11 draws Mica behind a Grey window (the interface leaves the frame see-through over
    /// it). A private window keeps its own solid colour, so it is never mistaken; the black look stays pure black.
    /// </summary>
    private void WearFrame()
    {
        var wantMica = !_private && App.WindowsTheme && !App.BlackLook && Host.Surface.CanUseMaterial && Environment.GetEnvironmentVariable("VIREO_NOMICA") != "1";
        SetBackground(((SolidColorBrush)Look("FrameBrush")).Color);
        DarkFrame = !App.LightLook;
        Mica = wantMica;
        Material = wantMica ? (int)Native.Backdrop.Mica : 0;
    }

    /// <summary>Every window, Apps and the bird wear the look and colours just chosen.</summary>
    internal static void WearLookEverywhere()
    {
        foreach (var w in EveryWindow) w.WearLook();
        WearMark(App.WindowsTheme);
        Controls.PrismWidget.LookChanged();
        TrayWindowLookChanged();
    }

    private void WearLook()
    {
        // A private window: its own navy, on the colours' palette (Teal's or Grey's).
        if (_privateLook is not null)
        {
            _privateLook.Resources.MergedDictionaries.Clear();
            _privateLook.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"pack://application:,,,/Themes/Palette.{(App.WindowsTheme ? "Windows" : "")}Private.xaml") });
            _privateLook.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/Themes/Theme.xaml") });
        }
        WearFrame();
        PushTheme();
        if (_settingsCore is not null) PostSettings();
        QueueToolbar();
        QueueWindow();
        foreach (var tab in _tabs)
        {
            if (tab.View is not { } view) continue;
            if (view.CoreWebView2 is not { } core) { view.DefaultBackgroundColor = PageBackground; continue; }
            // A website's stays white (left alone: see FollowPageBackground); Vireo's own pages take the new look.
            if (BackgroundFor(core.Source) is var want && want.ToArgb() != view.DefaultBackgroundColor.ToArgb()) view.DefaultBackgroundColor = want;
            // Vireo's own pages read the look from their address: the start page and the reader open again in it.
            // Settings is told directly (PushTheme), and the welcome changes itself.
            string? again = core.Source.StartsWith($"https://{StartHost}/newtab.html", StringComparison.Ordinal) ? (_private ? null : StartPageUrl)
                : IsReaderUrl(core.Source) ? ReaderUrl : null;
            if (again is null) continue;
            try { _ = core.ExecuteScriptAsync($"location.replace({JsonSerializer.Serialize(again)}); location.reload();"); } catch { /* closing */ }
        }
    }
}
