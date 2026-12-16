using System;
using System.IO;
using Vireo.Media;
using Xunit;

namespace Vireo.Tests;

// The Downloads window (2026-12-16): its own Download settings page, a details panel that can be closed, and magnet links
// from pages offered like the page's videos.
public class DownloadsWindowTests
{
    private static string Src(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Vireo"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine([dir!, "src", "Vireo", .. parts]));
    }

    [Fact]
    public void Download_settings_open_in_the_downloads_window_not_the_browser()
    {
        var studio = Src("MainWindow.Studio.cs");
        var start = studio.IndexOf("internal static void OpenDownloadSettings()", StringComparison.Ordinal);
        var body = studio[start..studio.IndexOf("}", start, StringComparison.Ordinal)];
        Assert.Contains("ShowSettingsPage()", body);
        Assert.DoesNotContain("ShowSettings()", body);
        Assert.Contains("DownloadSettingsView.Source = () => SettingsNow", studio);
    }

    [Fact]
    public void The_details_panel_can_be_closed_and_brought_back()
    {
        var w = Src("Controls", "DownloadsStudio.cs");
        Assert.Contains("closeDetails.Click += (_, _) => SetDetails(false);", w);
        Assert.Contains("Ghost(\"Details\"", w);
        Assert.Contains("if (Motion.Reduced)", w);
    }

    [Fact]
    public void A_magnet_link_in_a_page_is_offered_like_a_video_and_opens_the_torrent_sheet()
    {
        Assert.Equal("Torrent", new DetectedMedia { Kind = MediaKind.Torrent }.KindLabel);
        var media = Src("MainWindow.Media.cs");
        Assert.Contains("core.NavigationCompleted += (_, _) => O().ScanMagnets(tab, core);", media);
        Assert.Contains("if (item.Kind == MediaKind.Torrent) { OpenTorrentFromOutside(item.Url); return; }", media);
        var opened = Src("MainWindow.xaml.cs");
        Assert.Contains("e.Uri.StartsWith(\"magnet:?\", StringComparison.OrdinalIgnoreCase) && TorrentHost.Enabled", opened);
    }

    [Fact]
    public void The_save_button_lands_once_for_a_find_not_on_every_toolbar_update()
    {
        var shell = Src("MainWindow.Shell.cs");
        var sent = shell.IndexOf("found = b.MediaFound", StringComparison.Ordinal);
        var cleared = shell.IndexOf("b.MediaFound = false;", StringComparison.Ordinal);
        Assert.True(sent > 0 && cleared > sent); // said, then taken back
    }
}
