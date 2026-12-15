using System.IO;
using System.Windows;
using Vireo.Controls;
using Vireo.Downloads;

namespace Vireo;

/// <summary>
/// The Downloads window (Controls/DownloadsStudio): Vireo's download manager as an app of its own. It opens from the
/// flyout by the clock, the Downloads icon's menu, the browser's Downloads panel and Ctrl+Shift+J, the Start menu's "Vireo
/// Downloads" (Vireo.exe --downloads), and a magnet link or .torrent file opened with Vireo. It needs no browser window and no
/// page engine: with the browser closed, Vireo stays by the clock and the window keeps working.
/// </summary>
public partial class MainWindow
{
    private static DownloadsStudio? s_studio;
    private static string? s_studioPlace;

    /// <summary>Every profile's downloads; a row from a profile carries its name once more than one has downloads.</summary>
    private static IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)> StudioSources()
    {
        var profiles = ProfilesDownloading();
        if (profiles.Count == 0 && Core.ProfileContext.Default.Downloads is { } only) return [(only, null)];
        var withItems = profiles.Count(p => p.Engine.Items.Count > 0);
        return profiles.Select(p => (p.Engine, withItems > 1 && p.Name.Length > 0 ? new ProfileTag(p.Name, p.Color) : null)).ToList();
    }

    /// <summary>Opens the Downloads window (or brings it forward).</summary>
    internal static DownloadsStudio ShowStudio(bool activate = true)
    {
        // The first profile's downloads are always there, even before any browser window used them.
        var engine = SharedDownloads(Core.ProfileContext.Default);
        if (s_studio is null)
        {
            var settings = SettingsNow;
            s_studio = new DownloadsStudio(StudioSources, () => SettingsNow.SpeedLimitKBps, kbps =>
            {
                var s = SettingsNow;
                s.SpeedLimitKBps = kbps;
                s.Commit(); // every profile's downloads follow it (SharedDownloads listens)
            }, settings.DownloadsWindowPlace);
            s_studio.PlaceChanged += place => s_studioPlace = place;
            s_studio.SettingsRequested += () =>
            {
                if (s_background) OpenBrowserFromBackground(null);
                if (LastActive is { } w) { w._settings.SettingsSection = "Downloads"; w.BringForward(); w.ShowSettings(); }
            };
            s_studio.Closed += (_, _) =>
            {
                if (s_studioPlace is { } place && SettingsNow is { } s && s.DownloadsWindowPlace != place) { s.DownloadsWindowPlace = place; s.Commit(); }
                s_studio = null;
                // With the browser closed and nothing left to do, Vireo may end now (UpdateTray decides, as for the flyout).
                if (s_background && Core.ProfileContext.Default.Downloads is { } e) UpdateTray(e);
            };
            if (SelfTesting) { s_studio.ShowActivated = false; s_studio.Left = -4000; s_studio.Top = 0; s_studio.WindowStartupLocation = WindowStartupLocation.Manual; }
        }
        s_trayWindow?.Hide();
        if (s_studio.WindowState == WindowState.Minimized) s_studio.WindowState = WindowState.Normal;
        s_studio.Show();
        if (activate && !SelfTesting) s_studio.Activate();
        _ = engine;
        return s_studio;
    }

    /// <summary>
    /// A magnet link or a .torrent file opened with Vireo (a page's link, a file double-clicked, another program): the Add torrent
    /// sheet in the Downloads window. Answers whether it was one.
    /// </summary>
    internal static bool OpenTorrentFromOutside(string link)
    {
        if (!IsTorrentLink(link)) return false;
        var studio = ShowStudio();
        studio.OpenTorrent(SharedDownloads(Core.ProfileContext.Default), link.Trim());
        return true;
    }

    internal static bool IsTorrentLink(string link)
    {
        link = link.Trim().Trim('"');
        if (link.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return true;
        try { return link.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(link) && File.Exists(link); }
        catch (ArgumentException) { return false; }
    }

    internal static DownloadsStudio? StudioForTest => s_studio;
}
