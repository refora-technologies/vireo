using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// Download settings inside the Downloads window itself (his ask, 2026-12-16: "download settings are a window in the same
/// app that not make browser settings opens"): where files go, speed, the downloader by the clock, the window, torrents and
/// the buttons on pages. The same settings as Settings > Downloads in the browser (one settings file: a change here is a
/// change there, and every download follows it at once).
/// </summary>
public sealed class DownloadSettingsView : Border
{
    /// <summary>The settings shared by every profile's downloads (the host sets it).</summary>
    public static Func<Settings>? Source { get; set; }
    /// <summary>"Use Vireo as your download manager" and "Offer links you copy" take effect (the icon by the clock, the clipboard).</summary>
    public static Action? ApplyManager { get; set; }
    /// <summary>Start with Windows: whether it is on, and turning it on or off.</summary>
    public static Func<bool>? StartsWithWindows { get; set; }
    public static Func<bool, bool>? SetStartsWithWindows { get; set; }
    /// <summary>Windows' own page for choosing the app that opens magnet links.</summary>
    public static Action? ChooseMagnetApp { get; set; }
    /// <summary>The rest of Vireo's settings, in the browser.</summary>
    public static Action? MoreSettings { get; set; }

    private readonly Window _owner;
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

    public DownloadSettingsView(Window owner)
    {
        _owner = owner;
        Child = _scroll;
        Build();
    }

    /// <summary>Drawn again from the settings (when shown, and after a choice that adds or removes rows).</summary>
    public void Build()
    {
        var offset = _scroll.VerticalOffset;
        _scroll.Content = Content();
        _scroll.ScrollToVerticalOffset(offset);
    }

    private UIElement Content()
    {
        var stack = new StackPanel { Margin = new Thickness(28, 6, 28, 32), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (Source?.Invoke() is not { } s)
        {
            stack.Children.Add(UiKit.Muted("Settings are not available right now.", 13));
            return stack;
        }
        void Save() => s.Commit();
        stack.Children.Add(new TextBlock { Text = "Download settings", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 18, 0, 2) });
        stack.Children.Add(new TextBlock { Text = "The same as Downloads in Vireo's settings: a change here is a change there.", FontSize = 12.5, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(4, 0, 0, 0), TextWrapping = TextWrapping.Wrap });
        static string Speed(int kb) => kb == 0 ? "No limit" : kb < 1024 ? $"{kb} KB/s" : $"{kb / 1024.0:0.#} MB/s";

        stack.Children.Add(Section("Downloading"));
        stack.Children.Add(UiKit.Card(
            UiKit.Block("Save to", null, Folder(s.DownloadFolder, () =>
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = s.DownloadFolder, Title = "Where should downloads go?" };
                if (dialog.ShowDialog(_owner) != true) return;
                s.DownloadFolder = dialog.FolderName;
                Save();
                Build();
            })),
            UiKit.Row("Sort downloads into folders", "Video, Music, Pictures, Documents, Programs and Compressed, inside the download folder.",
                UiKit.Switch(s.SortByType, on => { s.SortByType = on; Save(); })),
            UiKit.Row("Connections per download", "Automatic adds connections only while that makes a download faster (up to 16).",
                UiKit.Stepper(s.DownloadConnections, 0, 16, 1, v => v == 0 ? "Automatic" : v.ToString(), v => { s.DownloadConnections = v; Save(); })),
            UiKit.Row("Downloads at once", null, UiKit.Stepper(s.MaxActiveDownloads, 1, 8, 1, v => v.ToString(), v => { s.MaxActiveDownloads = v; Save(); })),
            UiKit.Row("Speed limit", "Shared by all downloads, so the rest of your connection stays free.",
                UiKit.Stepper(s.SpeedLimitKBps, 0, 102400, 256, Speed, v => { s.SpeedLimitKBps = v; Save(); }))));

        stack.Children.Add(Section("This window"));
        stack.Children.Add(UiKit.Card(
            UiKit.Block("Open this window when a download starts", "Big files are 500 MB and up, and every torrent.",
                UiKit.Segmented<string>([("Never", "never"), ("For big files", "big"), ("Always", "always")], s.DownloadsWindowOpen, v => { s.DownloadsWindowOpen = v; Save(); })),
            UiKit.Block("Closing Vireo while downloads run", "Keep downloading leaves only the downloader, by the clock.",
                UiKit.Segmented<string>([("Ask", "ask"), ("Keep downloading", "background"), ("Stop them", "stop")], s.CloseWithDownloads, v => { s.CloseWithDownloads = v; Save(); }))));

        stack.Children.Add(Section("Download manager"));
        var manager = new List<UIElement>
        {
            UiKit.Row("Use Vireo as your download manager", "The downloader keeps its icon by the clock, also when the browser is closed, and tells you when each download is finished.",
                UiKit.Switch(s.DownloadManager, on => { s.DownloadManager = on; Save(); ApplyManager?.Invoke(); })),
            UiKit.Row("Offer links you copy", "A link to a file copied in another program brings a \"Download this?\" notice. What you copy is looked at on this computer only.",
                UiKit.Switch(s.WatchClipboard, on => { s.WatchClipboard = on; Save(); ApplyManager?.Invoke(); })),
        };
        if (StartsWithWindows is { } isOn && SetStartsWithWindows is { } set)
            manager.Insert(1, UiKit.Row("Start Vireo with Windows", "At sign-in only the small icon by the clock starts, ready for downloads.",
                UiKit.Switch(isOn(), on => set(on))));
        stack.Children.Add(UiKit.Card([.. manager]));

        stack.Children.Add(Section("Torrents"));
        var torrents = new List<UIElement>
        {
            UiKit.Row("Torrents", s.Torrents ? "On: magnet links and .torrent files open here, also when clicked on a page." : "Off: magnet links and .torrent files are left to other apps.",
                UiKit.Switch(s.Torrents, on => { s.Torrents = on; Save(); Build(); })),
        };
        if (s.Torrents)
        {
            torrents.Add(UiKit.Block("After a torrent finishes, share", "Until you have shared as much as you took is fair, and keeps torrents fast for everyone.",
                UiKit.Segmented<string>([("Until 1.0", "even"), ("Until 2.0", "two"), ("For 2 hours", "hours"), ("Don't share", "none")], s.TorrentShare == "hour" ? "hours" : s.TorrentShare, v => { s.TorrentShare = v; Save(); })));
            torrents.Add(UiKit.Block("Upload speed limit", "What torrents send to others.",
                UiKit.Segmented<int>([("None", 0), ("1 MB/s", 1024), ("256 KB/s", 256)], s.TorrentUploadKBps, v => { s.TorrentUploadKBps = v; Save(); })));
            torrents.Add(UiKit.Row("Don't share on metered connections", "Phone hotspots and capped Wi-Fi.",
                UiKit.Switch(s.TorrentNotOnMetered, on => { s.TorrentNotOnMetered = on; Save(); })));
            torrents.Add(UiKit.Row("Torrent port", "Automatic picks a free one each time; set one if your router lets it through.",
                UiKit.Stepper(s.TorrentPort, 0, 65535, 1, v => v == 0 ? "Automatic" : v.ToString(System.Globalization.CultureInfo.InvariantCulture), v => { s.TorrentPort = v; Save(); })));
            if (ChooseMagnetApp is { } choose)
                torrents.Add(UiKit.Row("Magnet links from other apps", "Windows lets you choose which app opens them. Pick Vireo there.",
                    Button("Choose in Windows", choose)));
        }
        stack.Children.Add(UiKit.Card([.. torrents]));

        stack.Children.Add(Section("On pages"));
        stack.Children.Add(UiKit.Card(
            UiKit.Row("Download buttons on videos and audio", "A button on the video or song a page is playing, with its qualities.",
                UiKit.Switch(s.PageDownloadButtons, on => { s.PageDownloadButtons = on; Save(); })),
            UiKit.Row("When to show them", null,
                UiKit.Segmented<string>([("On hover", "hover"), ("Always", "always")], s.DownloadButtonMode, v => { s.DownloadButtonMode = v; Save(); }))));

        if (MoreSettings is { } more)
        {
            var link = Button("Private window downloads and the rest of Vireo's settings", more, ghost: true);
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.Margin = new Thickness(0, 20, 0, 0);
            stack.Children.Add(link);
        }
        return stack;
    }

    private static TextBlock Section(string text)
    {
        var h = UiKit.Heading(text);
        h.Margin = new Thickness(4, 22, 0, 10);
        return h;
    }

    private static Button Button(string text, Action click, bool ghost = false)
    {
        var b = new Button { Style = (Style)UiKit.Find("GhostButton"), Content = text, Height = 34, Padding = new Thickness(14, 0, 14, 0), Opacity = ghost ? 0.85 : 1 };
        b.Click += (_, _) => click();
        return b;
    }

    private static UIElement Folder(string path, Action change)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new TextBlock { Text = path, FontFamily = UiKit.Mono, FontSize = 12.5, Foreground = UiKit.Brush("Text2"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = path };
        grid.Children.Add(text);
        var b = Button("Change", change);
        b.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(b, 1);
        grid.Children.Add(b);
        return grid;
    }
}
