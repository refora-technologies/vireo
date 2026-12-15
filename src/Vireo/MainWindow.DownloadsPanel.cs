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
    private readonly Dictionary<DownloadItem, (string Group, DownloadState State, bool Restart)> _dlShown = [];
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
        _dlShown.Clear();
        _dlIconsSent.Clear();
        var engine = Downloads;
        engine.ItemAdded -= OnDlAdded;
        engine.ItemRemoved -= OnDlRemoved;
        engine.ItemChanged -= OnDlChanged;
        engine.ItemAdded += OnDlAdded;
        engine.ItemRemoved += OnDlRemoved;
        engine.ItemChanged += OnDlChanged;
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
            // A link already on the clipboard is probably what you want to download.
            if (DownloadActions.LinkOnClipboard() is { } link) Shell.Post("dl", new { link });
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
        _dlCheck?.Cancel();
    }

    private void OnDlAdded(DownloadItem item) => Dispatcher.BeginInvoke(() => { if (DownloadsPanelOpen) PostDlList(added: DlKey(item)); });
    private void OnDlRemoved(DownloadItem item) => Dispatcher.BeginInvoke(() => { if (DownloadsPanelOpen) PostDlList(); });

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
            var now = DateTime.Now;
            // One that moved between groups or changed what it is (it finished, failed, was resumed) takes its new place.
            if (items.Any(i => _dlShown.TryGetValue(i, out var was) && (was.Group != DownloadView.GroupOf(i, now) || was.State != i.State || was.Restart != i.StoppedByClose))) { PostDlList(); return; }
            Shell.Post("dl", new { changed = items.Where(i => keys.Contains(DlKey(i))).Select(i => DlRow(i, now)).ToArray() });
            PostDlSpeed(sample: false);
        });
    }

    private static string DlKey(DownloadItem i) => i.Id;

    /// <summary>The downloads in the order the list shows them, top first (Now first, newest first in each group).</summary>
    internal IReadOnlyList<DownloadItem> DownloadsInOrder() => DownloadView.Order(Downloads.Items.Select(i => (i, (ProfileTag?)null)), DateTime.Now).Select(x => x.Item).ToList();

    private readonly HashSet<string> _dlIconsSent = [];

    private void PostDlList(string? added = null)
    {
        var now = DateTime.Now;
        var ordered = DownloadsInOrder();
        _dlShown.Clear();
        foreach (var i in ordered) _dlShown[i] = (DownloadView.GroupOf(i, now), i.State, i.StoppedByClose);
        // Each type's icon goes once; rows name it by its key.
        var icons = new Dictionary<string, string>();
        foreach (var i in ordered)
        {
            var key = FileIcons.KeyOf(i.FinalPath);
            if (_dlIconsSent.Add(key)) icons[key] = FileIcons.DataUrl(key);
        }
        var note = DownloadView.Restarted(ordered.Select(i => (i, (ProfileTag?)null)));
        Shell.Post("dl", new { items = ordered.Select(i => DlRow(i, now)).ToArray(), icons, note = note is null ? null : new { note.Title, note.Detail }, added = added is null ? null : new[] { added } });
    }

    /// <summary>One row as the interface draws it (the words and figures are Downloads/DownloadView's, the same as the tray's).</summary>
    private static object DlRow(DownloadItem i, DateTime now)
    {
        var r = DownloadView.Row(i, null, now);
        return new { key = r.Key, kind = r.Kind, name = r.Name, group = r.Group, share = r.Share, word = r.Word, figures = r.Figures, note = r.Note, right = r.Right, reason = r.Reason, detail = r.Detail, icon = FileIcons.KeyOf(i.FinalPath) };
    }

    /// <summary>The speed of everything running, how many, when all will be done, and the last minute's speeds.</summary>
    private void PostDlSpeed(bool sample = true)
    {
        var items = Downloads.Items;
        var s = DownloadView.Summary(items);
        // The last minute comes from the engine, which keeps it while anything downloads: full from the moment the panel opens.
        Shell.Post("dl", new { summary = new { s.Active, s.Num, s.Unit, s.Count, s.Done, history = Downloads.SpeedHistory() } });
    }

    private void OnShellDownloads(JsonElement m)
    {
        var engine = Downloads;
        var item = engine.Items.FirstOrDefault(i => DlKey(i) == Str(m, "key"));
        switch (Str(m, "a"))
        {
            case "add": if (!OpenTorrentFromOutside(Str(m, "url"))) DownloadActions.AddLink(engine, Str(m, "url")); break;
            case "window": ShowStudio(); break;
            case "more": ShowDownloadsMenu(Num(m, "x"), Num(m, "y")); break;
            case "context" when item is not null: ShowDownloadMenu(item, Num(m, "x"), Num(m, "y"), Flag(m, "right")); break;
            case "resumeAll": DownloadActions.ResumeAll([engine]); break;
            case "pause" when item is not null: engine.Pause(item); break;
            case "resume" when item is not null: engine.Resume(item); break;
            case "retry" when item is not null: DownloadActions.Retry(engine, item); break;
            case "cancel" when item is not null: engine.Cancel(item); break;
            case "remove" when item is not null: engine.Remove(item); break;
            case "folder" when item is not null: DownloadActions.ShowInFolder(item); break;
            case "check" when item is not null: _ = CheckDownloadAsync(item, Str(m, "text")); break;
            case "open" when item is not null: DownloadActions.Open(item); break;
        }
    }

    /// <summary>A row's own menu (right-click, its More button, or the menu key): Downloads/DownloadMenus, as in the tray.</summary>
    private void ShowDownloadMenu(DownloadItem item, double x, double y, bool alignRight = false)
    {
        var engine = Downloads;
        ShowShellMenu("download", x, y, DownloadMenus.ForRow(DownloadView.KindOf(item)).Select(ToEntry), id =>
            DownloadMenus.Do(id, engine, item, DialogOwner, () => Shell.Post("dl-check", new { key = DlKey(item), toggle = true })),
            alignRight: alignRight, context: !alignRight);
    }

    private static MenuEntry ToEntry(DownloadMenuItem m) =>
        m.IsLine ? MenuEntry.Line : new MenuEntry(m.Id, m.Label, Icon: m.Glyph, Key: m.Key, Disabled: m.Disabled, Kind: m.Danger ? "danger" : null);

    /// <summary>The list's ⋯ menu (Downloads/DownloadMenus, as in the tray, less Vireo's own lines).</summary>
    private void ShowDownloadsMenu(double x, double y)
    {
        var engine = Downloads;
        var finished = engine.Items.Any(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed);
        var items = DownloadMenus.ForList(finished).Select(m => m.Id switch
        {
            "start" => ToEntry(m) with { Key = DownloadMenus.StartValue(), Sub = DownloadMenus.StartChoices().Select(c => new MenuEntry(c.Id, c.Label, Checked: c.On ? true : null)).ToList() },
            "then" => ToEntry(m) with { Key = DownloadMenus.DoneValue(), Sub = DownloadMenus.DoneChoices().Select(c => new MenuEntry(c.Id, c.Label, Checked: c.On)).ToList() },
            _ => ToEntry(m),
        });
        ShowShellMenu("downloads", x, y, items, id =>
        {
            if (DownloadMenus.PickWhen(id, engine)) return;
            switch (id)
            {
                case "folder": try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", engine.Options.Folder) { UseShellExecute = true }); } catch { } break;
                case "clear": DownloadActions.ClearFinished(engine); break;
                case "settings": _settings.SettingsSection = "Downloads"; ShowSettings(); break;
            }
        }, alignRight: true);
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
