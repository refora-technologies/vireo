using System.Diagnostics;
using System.IO;
using Vireo.Downloads;
using Vireo.Media;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The Media panel, drawn by the interface: everything the page is playing, with a download for each (a quality, all of
// them, or what is running with its progress), and the switches for the buttons on videos.
public partial class MainWindow
{
    private BrowserTab? _mediaTab;
    private readonly HashSet<string> _mediaOpen = [];
    private readonly Dictionary<DownloadItem, (string Media, DownloadState State)> _mediaProgress = [];
    private bool _mediaRedrawQueued;

    internal void ShowMedia()
    {
        _mediaOpen.Clear();
        WatchMedia(Active);
        OpenPanel("Media", MediaPanelBody);
    }

    private void OnMedia(object sender, System.Windows.RoutedEventArgs e) => ToggleDrawer("Media", ShowMedia);

    private void WatchMedia(BrowserTab? tab)
    {
        if (_mediaTab is not null) _mediaTab.MediaChanged -= OnMediaListChanged;
        Downloads.ItemChanged -= OnMediaDownloadChanged;
        Downloads.ItemRemoved -= OnMediaDownloadChanged;
        _mediaTab = tab;
        if (tab is not null) tab.MediaChanged += OnMediaListChanged;
        Downloads.ItemChanged += OnMediaDownloadChanged;
        Downloads.ItemRemoved += OnMediaDownloadChanged;
    }

    private void OnMediaListChanged() => QueueMediaRedraw();

    private void QueueMediaRedraw()
    {
        if (_mediaRedrawQueued) return;
        _mediaRedrawQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _mediaRedrawQueued = false;
            if (!IsDrawerShowing("Media")) { WatchMediaOff(); return; }
            RedrawPanel("Media", "list");
            RedrawPanel("Media", "head");
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void WatchMediaOff()
    {
        if (_mediaTab is not null) _mediaTab.MediaChanged -= OnMediaListChanged;
        _mediaTab = null;
        if (_downloads is { } engine) { engine.ItemChanged -= OnMediaDownloadChanged; engine.ItemRemoved -= OnMediaDownloadChanged; }
    }

    /// <summary>A download of something on the page moved: its line and bar are set in place; a new state draws the list again.</summary>
    private void OnMediaDownloadChanged(DownloadItem item) => Dispatcher.BeginInvoke(() =>
    {
        if (!IsDrawerShowing("Media")) { WatchMediaOff(); return; }
        if (_mediaProgress.TryGetValue(item, out var shown))
        {
            if (shown.State != item.State || !Downloads.Items.Contains(item)) { QueueMediaRedraw(); return; }
            var (status, color, pct, pctColor) = MediaStatusOf(item);
            SetInPanel("Media",
            [
                new { key = $"ms:{shown.Media}", text = status, color },
                new { key = $"mp:{shown.Media}", text = pct, color = pctColor },
                new { key = $"mb:{shown.Media}", share = MediaShare(item) },
            ]);
        }
        else if (_mediaTab?.Media.Any(m => m.Download == item || m.Url == item.Url) == true) QueueMediaRedraw();
    }, System.Windows.Threading.DispatcherPriority.Background);

    private IEnumerable<UiNode?> MediaPanelBody(Ui ui)
    {
        yield return ui.Slot("head", MediaHead);
        yield return ui.Slot("list", MediaList);
        // The switch for the buttons on the page lives here, where you find out about them.
        var host = Active is { } t && Uri.TryCreate(t.Url, UriKind.Absolute, out var u) ? u.Host : "";
        yield return ui.Card(
            ui.Row("Buttons on videos and audio", "A Download button appears on a video or audio when you move over it.", ui.Switch(Settings.PageDownloadButtons, on => { Settings.PageDownloadButtons = on; Settings.Commit(); })),
            host.Length > 0 ? ui.Row($"Hide them on {host}", null, ui.Switch(Settings.NoButtonSites.Contains(host), on =>
            {
                Settings.NoButtonSites.RemoveAll(h => string.Equals(h, host, StringComparison.OrdinalIgnoreCase));
                if (on) Settings.NoButtonSites.Add(host);
                Settings.Commit();
            })) : null).Margin(20, 8, 20, 18).With("self", "stretch");
    }

    private List<DetectedMedia> MediaShown() => _mediaTab?.Media.Where(m => !(m.Quiet && m.Status == MediaStatus.Probing)).ToList() ?? [];

    /// <summary>The head: how many were found (12 semibold), Download all (more than one), Save all from page.</summary>
    private UiNode MediaHead(Ui ui)
    {
        var items = MediaShown();
        var usable = items.Count(m => m.Showable);
        return ui.Columns("minmax(0, 1fr) auto",
            ui.Text(items.Count == 0 ? "" : usable == 1 ? "1 found on this page" : $"{usable} found on this page", 12, 600, "Text2", wrap: false),
            ui.Across(
                usable > 1 ? ui.Button("Download all", () =>
                {
                    foreach (var m in MediaShown().Where(m => m.Status == MediaStatus.Ready))
                        if ((m.Choices.FirstOrDefault(c => !c.AudioOnly) ?? m.Choices.FirstOrDefault()) is { } best) StartMedia(m, best);
                }).Padding(10, 4, 10, 4).With("fs", 11.5) : null,
                ui.Button("Save all from page", () => _ = ShowBatchGrabberAsync(), "ghost", hint: Shortcuts.Tip("Pictures, videos and files linked from this page", "grabber"))
                    .Padding(8, 4, 8, 4).With("fs", 11.5).Margin(4, 0, 0, 0))).Margin(20, 0, 14, 8);
    }

    private UiNode MediaList(Ui ui)
    {
        _mediaProgress.Clear();
        var items = MediaShown();
        if (items.Count == 0)
            return ui.List(ui.Empty(0xE714, "Nothing to save on this page yet", "Open a page with a video or song. Vireo notices what a page plays (often before you press play) and offers every quality it finds.")).Padding(10, 0, 10, 20);
        var rows = new List<UiNode>();
        foreach (var m in items)
        {
            if (rows.Count > 0) rows.Add(ui.Rule());
            rows.Add(MediaCard(ui, m));
        }
        return ui.List(rows).Padding(10, 0, 10, 20);
    }

    /// <summary>
    /// One thing the page plays: its picture (104 x 58), its title (13 medium, two lines at most) and a line of figures
    /// (kind, length, height, size; a red LIVE first), then what can be done: download, a list of qualities, its progress.
    /// </summary>
    private UiNode MediaCard(Ui ui, DetectedMedia m)
    {
        var facts = new List<string> { m.KindLabel };
        if (m.DurationSec is { } d && d > 0) facts.Add(TimeSpan.FromSeconds(d).ToString(d >= 3600 ? "h\\:mm\\:ss" : "m\\:ss"));
        if (m.Height is { } h) facts.Add($"{h}p");
        if (m.Choices.FirstOrDefault(c => !c.AudioOnly && c.SizeBytes is not null) is { } big) facts.Add((m.Kind == MediaKind.File ? "" : "~") + Format.Bytes(big.SizeBytes!.Value));
        var picture = !string.IsNullOrEmpty(m.Poster) ? m.Poster : _mediaTab?.PageImage;
        if (picture is not null && !(Uri.TryCreate(picture, UriKind.Absolute, out var pu) && pu.Scheme is "http" or "https")) picture = null;
        var top = ui.Columns("auto minmax(0, 1fr)",
            ui.Thumb(m.Kind == MediaKind.Torrent ? null : picture, m.Kind == MediaKind.Torrent ? 0xE896 : m.IsAudio ? 0xE8D6 : 0xE714, 104, 58).Margin(0, 0, 12, 0).With("self", "start"),
            ui.Stack(
                ui.Text(string.IsNullOrWhiteSpace(m.Title) ? m.Url : m.Title, 13, 500, lineHeight: 18).With("maxh", 36).With("clamp", 2),
                ui.Runs(11.5, true, [.. (m.Live ? new[] { ("● LIVE  ", (string?)"Danger") } : []), (string.Join(" · ", facts), "Text3")]).Margin(0, 5, 0, 0))
            .With("self", "start")).With("align", "start");

        UiNode? below;
        switch (m.Status)
        {
            case MediaStatus.Probing:
                below = ui.Muted("Reading the stream…", 11.5);
                break;
            case MediaStatus.Protected:
                below = ui.Text("Protected by DRM. Vireo does not download protected content.", 11.5, color: "Danger").Margin(0, 8, 0, 0);
                break;
            case MediaStatus.Failed:
                below = ui.Stack(
                    ui.Text(m.Error ?? "Could not read this.", 11.5, color: "Danger").Margin(0, 8, 0, 0),
                    ui.Button("Try again", () => { if (_mediaTab is { } tab) RetryProbe(tab, m); }).With("self", "flex-start").Margin(0, 8, 0, 0));
                break;
            default:
                if (MediaDownloadOf(m) is { } dl && dl.State is not DownloadState.Cancelled)
                    below = ui.Stack(MediaProgress(ui, m, dl), _mediaOpen.Contains(m.Id) ? MediaChoices(ui, m) : null);
                else below = MediaActions(ui, m);
                break;
        }
        return ui.Stack(top, below).Padding(10, 14, 10, 14);
    }

    private DownloadItem? MediaDownloadOf(DetectedMedia m)
    {
        var items = Downloads.Items;
        if (m.Download is { } d && items.Contains(d)) return d;
        var match = items.FirstOrDefault(i =>
            i.Url == m.Url ||
            (i.Stream != null && (i.Stream.PlaylistUrl == m.Url || m.Choices.Any(c => c.Url == i.Stream.PlaylistUrl))) ||
            m.Choices.Any(c => c.Url == i.Url || (c.AudioUrl != null && c.AudioUrl == i.Url)));
        if (match != null) m.Download = match;
        return match;
    }

    private void StartMedia(DetectedMedia m, MediaChoice c)
    {
        if (_mediaTab is { } tab) _ = StartChoiceAsync(tab, m, c);
    }

    private void ToggleMediaChoices(DetectedMedia m)
    {
        if (!_mediaOpen.Remove(m.Id)) _mediaOpen.Add(m.Id);
        RedrawPanel("Media", "list");
    }

    /// <summary>Download the best (Record for a live stream), and All N qualities when there are more.</summary>
    private UiNode MediaActions(Ui ui, DetectedMedia m)
    {
        var best = m.Choices.FirstOrDefault(c => !c.AudioOnly) ?? m.Choices.FirstOrDefault();
        return ui.Stack(
            ui.Across(
                best is not null ? ui.Button(m.Live ? "Record" : best.AudioOnly || m.IsAudio ? "Download audio" : $"Download {best.Label}", () => StartMedia(m, best), "primary") : null,
                m.Choices.Count > 1 ? ui.Button(_mediaOpen.Contains(m.Id) ? "Hide qualities" : $"All {m.Choices.Count} qualities", () => ToggleMediaChoices(m), "ghost").Margin(6, 0, 0, 0) : null),
            _mediaOpen.Contains(m.Id) ? MediaChoices(ui, m) : null).Margin(0, 10, 0, 0);
    }

    /// <summary>Every quality in a small table: its name (12 mono, 82 wide), details and size, a download button; lit on hover.</summary>
    private UiNode MediaChoices(Ui ui, DetectedMedia m) => ui.Frame(ui.Stack([.. m.Choices.Select(c =>
        ui.Columns("82px minmax(0, 1fr) auto",
            ui.Text(c.Label, 12, 500, c.AudioOnly ? "Text2" : "Text", mono: true, wrap: false),
            ui.Text(c.Detail + (c.SizeBytes is { } b ? (c.Detail.Length > 0 ? " · " : "") + (m.Kind == MediaKind.File ? "" : "~") + Format.Bytes(b) : ""), 11.5, color: "Text3", trim: true),
            ui.IconButton(0xE896, () => StartMedia(m, c), "Download this", 28, 12))
        .Padding(8, 1, 2, 1).With("radius", 5).With("class", "k-hover"))]), "Line", 8).Padding(4, 4, 4, 4).Margin(0, 10, 0, 0);

    private static double MediaShare(DownloadItem i)
    {
        if (i.State == DownloadState.Completed) return 1;
        if (i.Total <= 0) return 0;
        long done;
        lock (i.Lock) done = i.Segments.Count > 0 ? i.Segments.Sum(s => Math.Max(0, s.Done - s.Start)) : Interlocked.Read(ref i.StreamBytes);
        return Math.Clamp((double)done / i.Total, 0, 1);
    }

    private static (string Status, string Color, string Pct, string PctColor) MediaStatusOf(DownloadItem i)
    {
        var size = i.Total > 0 ? Format.Bytes(i.Total) : "";
        var fraction = i.State == DownloadState.Completed ? 1 : i.Total > 0 ? Math.Clamp((double)i.Downloaded / i.Total, 0, 1) : 0;
        switch (i.State)
        {
            case DownloadState.Completed: return ($"Saved · {size}", "Info", "", "Text3");
            case DownloadState.Failed: return (i.Error ?? "Download failed", "Danger", "", "Text3");
            case DownloadState.Cancelled: return ("Cancelled", "Text3", "", "Text3");
            case DownloadState.Paused: return ($"Paused · {Format.Bytes(i.Downloaded)}{(i.Total > 0 ? " of " + size : "")}", "Text3", i.Total > 0 ? $"{(int)(fraction * 100)}%" : "", "Text3");
            case DownloadState.Queued: return ("Waiting for a free slot…", "Text3", "", "Text3");
            default:
            {
                var eta = i.Speed > 1 && i.Total > 0 ? TimeSpan.FromSeconds(Math.Max(0, (i.Total - i.Downloaded) / i.Speed)) : (TimeSpan?)null;
                var parts = new List<string> { $"{Format.Bytes(i.Downloaded)}{(i.Total > 0 ? " of " + size : "")}" };
                if (i.Speed > 1) parts.Add(Format.Speed(i.Speed));
                var etaText = Format.Eta(eta);
                if (etaText.Length > 0) parts.Add(etaText);
                return (string.Join(" · ", parts), "Text2", i.Total > 0 ? $"{(int)(fraction * 100)}%" : "", "Accent");
            }
        }
    }

    /// <summary>What is running or done: the bar, the line of figures with its percentage, and the buttons for its state.</summary>
    private UiNode MediaProgress(Ui ui, DetectedMedia m, DownloadItem i)
    {
        _mediaProgress[i] = (m.Id, i.State);
        var (status, color, pct, pctColor) = MediaStatusOf(i);
        var tone = i.State switch { DownloadState.Paused => "Text3", DownloadState.Failed => "Danger", _ => "Accent" };
        UiNode Icon(int glyph, string tip, Action click) => ui.IconButton(glyph, click, tip, 30, 12.5).Margin(0, 0, 4, 0);
        var engine = Downloads;
        var buttons = new List<UiNode?>();
        switch (i.State)
        {
            case DownloadState.Downloading or DownloadState.Queued:
                buttons.Add(Icon(0xE769, "Pause", () => engine.Pause(i)));
                buttons.Add(Icon(0xE711, "Cancel", () => { engine.Cancel(i); m.Download = null; RedrawPanel("Media", "list"); }));
                break;
            case DownloadState.Paused:
                buttons.Add(Icon(0xE768, "Resume", () => engine.Resume(i)));
                buttons.Add(Icon(0xE711, "Cancel", () => { engine.Cancel(i); m.Download = null; RedrawPanel("Media", "list"); }));
                break;
            case DownloadState.Completed:
                buttons.Add(ui.Button("Open", () =>
                {
                    try
                    {
                        if (File.Exists(i.FinalPath)) Process.Start(new ProcessStartInfo(i.FinalPath) { UseShellExecute = true });
                        else if (Directory.Exists(i.Folder)) Process.Start(new ProcessStartInfo("explorer.exe", i.Folder) { UseShellExecute = true });
                    }
                    catch { /* no program for this type */ }
                }).Margin(0, 0, 4, 0));
                buttons.Add(Icon(0xE838, "Show in folder", () => Format.ShowInFolder(i.FinalPath)));
                break;
            case DownloadState.Failed:
                buttons.Add(ui.Button("Try again", () => engine.Resume(i)).Margin(0, 0, 4, 0));
                buttons.Add(Icon(0xE711, "Dismiss", () => { m.Download = null; RedrawPanel("Media", "list"); }));
                break;
        }
        if (m.Choices.Count > 1)
            buttons.Add(ui.Button("Other qualities", () => ToggleMediaChoices(m), "ghost", hint: "Download another quality or audio").Margin(4, 0, 0, 0));
        return ui.Stack(
            i.State is DownloadState.Cancelled ? null : ui.Bar(MediaShare(i), tone, $"mb:{m.Id}").Margin(0, 2, 0, 6),
            ui.Columns("minmax(0, 1fr) auto",
                ui.Text(status, 11.5, color: color, mono: true, trim: true).With("key", $"ms:{m.Id}"),
                ui.Text(pct, 11.5, color: pctColor, mono: true, wrap: false).With("key", $"mp:{m.Id}").Margin(6, 0, 0, 0)).Margin(0, 0, 0, 6),
            ui.Across([.. buttons]).With("align", "center")).Margin(0, 8, 0, 0);
    }
}
