using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo;

// The Downloads panel, drawn by the interface (Shell/downloads.js) in the side panel: the window keeps it up to date (the
// whole list when its order changes, only the figures that moved otherwise, the speed every second).
public partial class MainWindow
{
    private System.Windows.Threading.DispatcherTimer? _dlTimer;
    private readonly List<double> _dlSpeeds = [];
    private readonly Dictionary<DownloadItem, (string Group, DownloadState State)> _dlShown = [];
    private readonly HashSet<string> _dlChanged = [];
    private bool _dlQueued;
    private CancellationTokenSource? _dlCheck;

    internal void ShowDownloads()
    {
        OpenPanel("Downloads", _ => [new UiNode("downloads")]);
        StartDownloadsPanel();
    }

    private bool DownloadsPanelOpen => IsDrawerShowing("Downloads");

    private void StartDownloadsPanel()
    {
        _dlSpeeds.Clear();
        _dlShown.Clear();
        var engine = Downloads;
        engine.ItemAdded -= OnDlAdded;
        engine.ItemRemoved -= OnDlRemoved;
        engine.ItemChanged -= OnDlChanged;
        engine.ItemAdded += OnDlAdded;
        engine.ItemRemoved += OnDlRemoved;
        engine.ItemChanged += OnDlChanged;
        WhenDone.Changed -= OnDlWhen;
        WhenDone.Changed += OnDlWhen;
        Schedule.Changed -= OnDlWhen;
        Schedule.Changed += OnDlWhen;
        if (_dlTimer is null)
        {
            _dlTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _dlTimer.Tick += (_, _) => { if (DownloadsPanelOpen) PostDlSpeed(); else StopDownloadsPanel(); };
            Closed += (_, _) => StopDownloadsPanel();
        }
        _dlTimer.Start();
        // The panel's parts are made by the interface as it draws them: the list goes once they are there.
        Dispatcher.BeginInvoke(() =>
        {
            PostDlList();
            PostDlSpeed();
            Shell.Post("dl", new { when = WhenText() });
            // A link already on the clipboard is probably what you want to download.
            try
            {
                if (System.Windows.Clipboard.ContainsText() && Uri.TryCreate(System.Windows.Clipboard.GetText().Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                    Shell.Post("dl", new { link = u.ToString() });
            }
            catch { /* the clipboard can be busy */ }
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void StopDownloadsPanel()
    {
        _dlTimer?.Stop();
        if (_downloads is { } engine)
        {
            engine.ItemAdded -= OnDlAdded;
            engine.ItemRemoved -= OnDlRemoved;
            engine.ItemChanged -= OnDlChanged;
        }
        WhenDone.Changed -= OnDlWhen;
        Schedule.Changed -= OnDlWhen;
        _dlCheck?.Cancel();
    }

    private void OnDlAdded(DownloadItem item) => Dispatcher.BeginInvoke(() => { if (DownloadsPanelOpen) PostDlList(added: DlKey(item)); });
    private void OnDlRemoved(DownloadItem item) => Dispatcher.BeginInvoke(() => { if (DownloadsPanelOpen) PostDlList(); });
    private void OnDlWhen() => Dispatcher.BeginInvoke(() => { if (DownloadsPanelOpen) Shell.Post("dl", new { when = WhenText() }); });

    private void OnDlChanged(DownloadItem item)
    {
        // Figures move many times a second: they are gathered and sent together, at most every 100 ms.
        lock (_dlChanged) _dlChanged.Add(DlKey(item));
        if (_dlQueued) return;
        _dlQueued = true;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(100);
            _dlQueued = false;
            if (!DownloadsPanelOpen) return;
            string[] keys;
            lock (_dlChanged) { keys = [.. _dlChanged]; _dlChanged.Clear(); }
            var items = Downloads.Items;
            // One that moved between groups (it finished, or was resumed) takes its new place: the list is sent again.
            if (items.Any(i => _dlShown.TryGetValue(i, out var was) && (was.Group != GroupOf(i) || was.State != i.State))) { PostDlList(); return; }
            Shell.Post("dl", new { changed = items.Where(i => keys.Contains(DlKey(i))).Select(DlRow).ToArray() });
            PostDlSpeed(sample: false);
        });
    }

    private static string DlKey(DownloadItem i) => i.Id;

    /// <summary>Which group a download is in: Now while it runs, waits or is paused; then the day it finished.</summary>
    private static string GroupOf(DownloadItem i)
    {
        if (i.State is DownloadState.Downloading or DownloadState.Queued or DownloadState.Paused) return "Now";
        var day = (i.CompletedAt ?? i.CreatedAt).Date;
        return day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Year == DateTime.Today.Year ? day.ToString("dddd, d MMMM") : day.ToString("d MMMM yyyy");
    }

    /// <summary>The downloads in the order the list shows them, top first (Now first, newest first in each group).</summary>
    internal IReadOnlyList<DownloadItem> DownloadsInOrder() => Downloads.Items
        .OrderBy(i => GroupOf(i) == "Now" ? 0 : 1)
        .ThenByDescending(i => i.State is DownloadState.Downloading or DownloadState.Queued or DownloadState.Paused ? i.CreatedAt : i.CompletedAt ?? i.CreatedAt)
        .ToList();

    private void PostDlList(string? added = null)
    {
        var ordered = DownloadsInOrder();
        _dlShown.Clear();
        foreach (var i in ordered) _dlShown[i] = (GroupOf(i), i.State);
        var finished = ordered.Any(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed);
        Shell.Post("dl", new { items = ordered.Select(DlRow).ToArray(), clear = finished, added = added is null ? null : new[] { added } });
    }

    /// <summary>One row as the interface draws it: the type badge and its tone, name, percentage, bar, status, buttons.</summary>
    private static object DlRow(DownloadItem i)
    {
        var state = i.State switch
        {
            DownloadState.Downloading => "downloading", DownloadState.Queued => "queued", DownloadState.Paused => "paused",
            DownloadState.Completed => "completed", DownloadState.Failed => "failed", _ => "cancelled",
        };
        var ext = Path.GetExtension(i.FileName).TrimStart('.').ToUpperInvariant();
        if (ext.Length is 0 or > 4) ext = "FILE";
        // The badge's letters turn green (Info) when done and red when it failed.
        var tone = i.State switch { DownloadState.Completed => "Info", DownloadState.Failed => "Danger", DownloadState.Cancelled => "Text3", _ => "Text2" };
        var fraction = i.State == DownloadState.Completed ? 1 : i.Total > 0 ? Math.Clamp((double)i.Downloaded / i.Total, 0, 1) : -1;
        double share = -1;
        if (i.State == DownloadState.Completed) share = 1;
        else if (i.Total > 0)
        {
            long done;
            lock (i.Lock) done = i.Segments.Count > 0 ? i.Segments.Sum(s => Math.Max(0, s.Done - s.Start)) : Interlocked.Read(ref i.StreamBytes);
            share = Math.Clamp((double)done / i.Total, 0, 1);
        }
        object[] buttons = i.State switch
        {
            DownloadState.Downloading or DownloadState.Queued => [B("", "Pause", "pause"), B("", "Cancel", "cancel")],
            DownloadState.Paused => [B("", "Resume", "resume"), B("", "Cancel", "cancel")],
            DownloadState.Completed => [B("", "Check the file against the checksum its site publishes", "checksum"), B("", "Show in folder", "folder"), B("", "Remove from the list (the file stays)", "remove")],
            DownloadState.Failed => [B("", "Try again", "resume"), B("", "Remove from the list", "remove")],
            _ => [B("", "Remove from the list", "remove")],
        };
        return new
        {
            key = DlKey(i), state, badge = ext, tone, group = GroupOf(i),
            name = string.IsNullOrEmpty(i.FileName) ? i.Url : i.FileName,
            tip = i.State == DownloadState.Completed ? i.FinalPath : i.Url,
            pct = i.State is DownloadState.Downloading or DownloadState.Paused && fraction >= 0 ? $"{fraction * 100:0}%" : "",
            status = DlStatus(i), share, buttons,
        };
        static object B(string glyph, string tip, string a) => new { glyph, tip, a };
    }

    private static string DlStatus(DownloadItem i)
    {
        var size = i.Total > 0 ? Format.Bytes(i.Total) : "";
        switch (i.State)
        {
            case DownloadState.Completed: return $"{size}{(size.Length > 0 ? " · " : "")}{Format.When(i.CompletedAt ?? i.CreatedAt)}";
            case DownloadState.Failed: return i.Error ?? "Failed";
            case DownloadState.Cancelled: return "Cancelled";
            case DownloadState.Paused: return $"Paused · {Format.Bytes(i.Downloaded)}{(i.Total > 0 ? " / " + size : "")}{(i.CanResume || i.Total < 0 ? "" : " · restarts from the beginning")}";
            case DownloadState.Queued: return "Waiting for a free slot";
            default:
            {
                var parts = new List<string> { $"{Format.Bytes(i.Downloaded)}{(i.Total > 0 ? " / " + size : "")}" };
                if (i.Speed > 1) parts.Add(Format.Speed(i.Speed));
                var eta = Format.Eta(i.Eta);
                if (eta.Length > 0) parts.Add(eta);
                if (i.ActiveConnections > 1) parts.Add($"×{i.ActiveConnections}");
                return string.Join(" · ", parts);
            }
        }
    }

    /// <summary>The speed of everything running, what runs and waits, and the last minute (once something has moved).</summary>
    private void PostDlSpeed(bool sample = true)
    {
        var items = Downloads.Items;
        var active = items.Where(i => i.State == DownloadState.Downloading).ToList();
        var speed = active.Sum(i => i.Speed);
        // The graph takes one reading a second; the figure follows the downloads as they report.
        if (sample)
        {
            _dlSpeeds.Add(speed);
            if (_dlSpeeds.Count > 60) _dlSpeeds.RemoveAt(0);
        }
        var text = Format.Speed(speed);
        var space = text.IndexOf(' ');
        var (num, unit) = space > 0 ? (text[..space], text[(space + 1)..]) : ("0", "KB/s");
        var connections = active.Sum(i => i.ActiveConnections);
        var waiting = items.Count(i => i.State == DownloadState.Queued);
        var note = active.Count == 0 ? (waiting > 0 ? $"{waiting} waiting" : "Idle")
            : $"{active.Count} downloading{(waiting > 0 ? $", {waiting} waiting" : "")} · {connections} connection{(connections == 1 ? "" : "s")}";
        Shell.Post("dl", new { speed = new { num, unit, active = active.Count > 0, note, history = _dlSpeeds.ToArray() } });
    }

    /// <summary>What the Schedule button says: when paused downloads start, and what happens once all are done.</summary>
    private static string WhenText()
    {
        var start = Schedule.At is { } at ? (at.Date == DateTime.Today ? $"Starts {at:HH:mm}" : $"Starts {at:ddd HH:mm}") : null;
        var then = WhenDone.Choice switch { AfterDownloads.Sleep => "sleep", AfterDownloads.ShutDown => "shut down", _ => null };
        return (start, then) switch
        {
            (null, null) => "Schedule…",
            (_, null) => start!,
            (null, _) => $"When done: {then}",
            _ => $"{start}, then {then}",
        };
    }

    private void OnShellDownloads(JsonElement m)
    {
        var engine = Downloads;
        var item = engine.Items.FirstOrDefault(i => DlKey(i) == Str(m, "key"));
        switch (Str(m, "a"))
        {
            case "add":
                if (Uri.TryCreate(Str(m, "url"), UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                    engine.Add(new DownloadRequest(FileHosts.DirectAddress(u) ?? u.ToString())); // a file host's share page: its direct address
                break;
            case "clear":
                foreach (var done in engine.Items.Where(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed).ToList()) engine.Remove(done);
                break;
            case "when": ShowWhenMenu(Num(m, "x"), Num(m, "y")); break;
            case "pause" when item is not null: engine.Pause(item); break;
            case "resume" when item is not null: engine.Resume(item); break;
            case "cancel" when item is not null: engine.Cancel(item); break;
            case "remove" when item is not null: engine.Remove(item); break;
            case "folder" when item is not null: Format.ShowInFolder(item.FinalPath); break;
            case "checksum" when item is not null: Shell.Post("dl-check", new { key = DlKey(item), toggle = true }); break;
            case "check" when item is not null: _ = CheckDownloadAsync(item, Str(m, "text")); break;
            case "open" when item is not null:
                try
                {
                    if (File.Exists(item.FinalPath)) Process.Start(new ProcessStartInfo(item.FinalPath) { UseShellExecute = true });
                    else if (Directory.Exists(item.Folder)) Process.Start(new ProcessStartInfo("explorer.exe", item.Folder) { UseShellExecute = true });
                }
                catch { /* no program for this type */ }
                break;
        }
    }

    /// <summary>
    /// One small menu for time: when paused downloads start by themselves (Schedule), and what the computer does once
    /// everything has finished (WhenDone, this time only).
    /// </summary>
    private void ShowWhenMenu(double x, double y)
    {
        var starts = new (string Id, string Label, Func<DateTime?> When)[]
        {
            ("start:none", Schedule.At is { } at ? $"Not scheduled (now: {at:ddd HH:mm})" : "Not scheduled", () => null),
            ("start:hour", "In an hour", () => DateTime.Now.AddHours(1)),
            ("start:night", "Tonight at 1:00", () => Schedule.Next(1)),
            ("start:morning", "Tomorrow at 8:00", () => DateTime.Today.AddDays(1).AddHours(8)),
        };
        var dones = new (string Id, string Label, AfterDownloads Choice)[] { ("done:nothing", "Do nothing", AfterDownloads.Nothing), ("done:sleep", "Sleep", AfterDownloads.Sleep), ("done:off", "Shut down", AfterDownloads.ShutDown) };
        var items = new List<MenuEntry> { new("h1", "Start paused downloads", Disabled: true, Kind: "quiet-disabled") };
        items.AddRange(starts.Select((s, n) => new MenuEntry(s.Id, s.Label, Checked: n == 0 ? Schedule.At is null : false)));
        items.Add(MenuEntry.Line);
        items.Add(new MenuEntry("h2", "When everything is done (this time only)", Disabled: true, Kind: "quiet-disabled"));
        items.AddRange(dones.Select(d => new MenuEntry(d.Id, d.Label, Checked: WhenDone.Choice == d.Choice)));
        ShowShellMenu("when", x, y, items, id =>
        {
            if (starts.FirstOrDefault(s => s.Id == id) is { Id: not null } s) Schedule.Set(s.When());
            else if (dones.FirstOrDefault(d => d.Id == id) is { Id: not null } d) WhenDone.Choose(d.Choice, Downloads);
        }, context: true);
    }

    /// <summary>Checks a finished file against the checksum pasted (or shows its SHA-256 when nothing was pasted).</summary>
    private async Task CheckDownloadAsync(DownloadItem item, string pasted)
    {
        var key = DlKey(item);
        void Say(string text, string tone, bool busy = false) => Shell.Post("dl-check", new { key, text, tone, busy });
        var kind = pasted.Trim().Length == 0 ? System.Security.Cryptography.HashAlgorithmName.SHA256 : Checksum.KindOf(pasted);
        if (kind is null) { Say("That is not a checksum. Sites list it as 64 letters and digits (SHA-256), or 40 (SHA-1), or 32 (MD5).", "Danger"); return; }
        if (!File.Exists(item.FinalPath)) { Say("The file is no longer where it was saved.", "Danger"); return; }
        _dlCheck?.Cancel();
        var cts = _dlCheck = new CancellationTokenSource();
        Say("Reading the file…", "Text3", busy: true);
        try
        {
            var finished = false;
            var progress = new Progress<double>(f => { if (!finished) Say($"Reading the file… {f * 100:0}%", "Text3", busy: true); });
            var computed = await Task.Run(() => Checksum.OfFileAsync(item.FinalPath, kind.Value, progress, cts.Token), cts.Token);
            finished = true;
            if (pasted.Trim().Length == 0) Say($"SHA-256: {computed}", "Text2");
            else if (Checksum.Matches(computed, pasted)) Say($"It matches. This is the file the site published ({kind.Value.Name}).", "Info");
            else Say($"It does not match. The file may be damaged or not the one the site meant: better not open it. Its {kind.Value.Name} is {computed}.", "Danger");
        }
        catch (OperationCanceledException) { /* closed */ }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("The file could not be read: " + e.Message, "Danger"); }
    }
}
