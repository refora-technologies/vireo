using System.IO;
using System.Windows;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Services;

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
            s_studio.Closed += (_, _) =>
            {
                if (s_studioPlace is { } place && SettingsNow is { } s && s.DownloadsWindowPlace != place) { s.DownloadsWindowPlace = place; s.Commit(); }
                s_studio = null;
                // With the browser closed and nothing left to do, Vireo may end now (UpdateTray decides, as for the flyout).
                if (s_background && Core.ProfileContext.Default.Downloads is { } e) UpdateTray(e);
            };
            if (SelfTesting) { s_studio.ShowActivated = false; s_studio.Left = -4000; s_studio.Top = 0; s_studio.WindowStartupLocation = WindowStartupLocation.Manual; }
        }
        if (activate) s_trayWindow?.Hide();
        if (s_studio.WindowState == WindowState.Minimized) s_studio.WindowState = WindowState.Normal;
        // Opened by itself (a big download started): shown without taking the keyboard from what the person is doing.
        if (!activate && !s_studio.IsVisible) s_studio.ShowActivated = false;
        s_studio.Show();
        if (!SelfTesting) s_studio.ShowActivated = true;
        if (activate && !SelfTesting) s_studio.Activate();
        _ = engine;
        return s_studio;
    }

    /// <summary>Settings > Downloads, in a browser window (one opens if Vireo is only by the clock).</summary>
    internal static void OpenDownloadSettings()
    {
        // In the Downloads window itself (his ask, 2026-12-16): no browser window has to open for it.
        s_trayWindow?.Hide();
        HookStudio();
        ShowStudio().ShowSettingsPage();
    }

    /// <summary>Settings > Downloads in a browser window (the rest of Vireo's settings, and private window downloads).</summary>
    internal static void OpenBrowserDownloadSettings()
    {
        s_trayWindow?.Hide();
        if (s_background) OpenBrowserFromBackground(null);
        if (LastActive is { } w) { w._settings.SettingsSection = "Downloads"; w.BringForward(); w.ShowSettings(); }
    }

    private static bool s_studioHooked;
    /// <summary>The window's ties to Settings: torrents on or off, and what to say when one is offered while they are off.</summary>
    private static void HookStudio()
    {
        if (s_studioHooked) return;
        s_studioHooked = true;
        DownloadsStudio.TorrentsOn = () => TorrentHost.Enabled;
        DownloadActions.TorrentOpener = OpenTorrentFromOutside;
        DownloadsStudio.TorrentsOff += SayTorrentsOff;
        // Download settings inside the Downloads window: the shared settings, and what only the browser side can do.
        DownloadSettingsView.Source = () => SettingsNow;
        DownloadSettingsView.ApplyManager = ApplyDownloadManagerChoices;
        DownloadSettingsView.StartsWithWindows = () => AutoStart.IsOn("", AutoStartKey);
        DownloadSettingsView.SetStartsWithWindows = on => Environment.ProcessPath is { } exe && AutoStart.Set(on, exe, "", AutoStartKey);
        DownloadSettingsView.ChooseMagnetApp = () =>
        {
            try { DefaultBrowser.Register(Environment.ProcessPath!); } catch { /* the registry is locked down: Windows may still list it */ }
            DefaultBrowser.OpenSettings();
        };
        DownloadSettingsView.MoreSettings = OpenBrowserDownloadSettings;
    }

    /// <summary>A torrent offered while torrents are off: where to turn them on (a note in the browser, or by the clock).</summary>
    private static void SayTorrentsOff()
    {
        s_torrentsOffSaid++;
        const string title = "Torrents are off", detail = "Turn them on in Settings > Downloads to open magnet links and .torrent files in Vireo.";
        if (!s_background && LastActive is { } w && w.IsVisible) { w.ShowToast(title, detail, actions: [("Settings", OpenDownloadSettings)]); return; }
        if (Core.ProfileContext.Default.Downloads is { } engine) EnsureTray(engine);
        DlTray?.Balloon(title, detail + " Click to open Settings.", OpenDownloadSettings);
    }

    private static int s_torrentsOffSaid;
    internal static int TorrentsOffSaidForTest => s_torrentsOffSaid;

    // ---- Opening by itself as a download starts (Settings > Downloads: Never, For big files, Always) ----

    private static readonly HashSet<string> s_newDownloads = [];
    internal const long BigDownload = 500L * 1024 * 1024;

    /// <summary>A download started (added, or its size became known): the window opens when Settings says so, once per download.</summary>
    private static void MaybeOpenStudioFor(DownloadItem item, bool added)
    {
        if (item.Parent is not null) return;
        lock (s_newDownloads)
        {
            if (added) s_newDownloads.Add(item.Id);
            else if (!s_newDownloads.Contains(item.Id)) return;
        }
        var mode = SettingsNow?.DownloadsWindowOpen ?? "big";
        if (mode == "never") { lock (s_newDownloads) s_newDownloads.Remove(item.Id); return; }
        var big = item.Torrent is not null || item.Total >= BigDownload;
        var known = item.Torrent is not null || item.Total > 0 || item.State is not (DownloadState.Queued or DownloadState.Downloading);
        if (mode != "always" && !big)
        {
            if (known) lock (s_newDownloads) s_newDownloads.Remove(item.Id); // small: never opens for it
            return;
        }
        lock (s_newDownloads) s_newDownloads.Remove(item.Id);
        Application.Current?.Dispatcher.BeginInvoke(() => { if (s_studio is not { IsVisible: true }) ShowStudio(activate: false); });
    }

    /// <summary>
    /// A magnet link or a .torrent file opened with Vireo (a page's link, a file double-clicked, another program): the Add torrent
    /// sheet in the Downloads window. Answers whether it was one.
    /// </summary>
    internal static bool OpenTorrentFromOutside(string link)
    {
        if (!IsTorrentLink(link)) return false;
        HookStudio();
        if (!TorrentHost.Enabled) { SayTorrentsOff(); return true; }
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
