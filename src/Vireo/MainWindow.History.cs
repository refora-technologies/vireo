using System.IO;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The History panel (design round of 2026-12-15): Recently closed (whole windows too), Earlier sessions and the sessions
// kept by hand (all of one, one window of it, or chosen tabs), then the visits of the last days grouped into sittings,
// and the older pages under them. Searching shows the matching pages instead (MainWindow.Library.cs).
public partial class MainWindow
{
    /// <summary>How many days of sittings the panel shows ("Show earlier days" adds a week).</summary>
    private int _historyDays = 7;
    /// <summary>"Choose tabs…": the session whose tabs are being picked, and which are ticked (window, tab).</summary>
    private (string Label, SessionState State)? _historyPick;
    private readonly HashSet<(int W, int T)> _historyPicked = [];
    /// <summary>The kept session being renamed (its file), if any.</summary>
    private string? _historyRenaming;
    /// <summary>Session files read once (they are locked; reading them on every redraw would be wasted work).</summary>
    private readonly Dictionary<string, (DateTime Stamp, SessionState? State)> _sessionFiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A visit more than this long after the one before starts a new sitting.</summary>
    private static readonly TimeSpan SittingGap = TimeSpan.FromMinutes(25);
    /// <summary>The height of four visits in a sitting (the rest fold away, the fold ending on a whole row).</summary>
    private const double FourEntries = 4 * 49;

    private void RedrawHistory()
    {
        if (IsDrawerShowing("History")) RedrawPanel("History", "list");
    }

    /// <summary>The History panel with nothing searched: what was closed, the sessions, the sittings.</summary>
    private UiNode HistoryHome(Ui ui)
    {
        if (_historyPick is { } pick) return PickTabsList(ui, pick.Label, pick.State);
        var list = new List<UiNode>();
        list.AddRange(ClosedSection(ui));
        list.AddRange(SessionsSection(ui));
        list.AddRange(Timeline(ui));
        return ui.List(list).Padding(10, 0, 10, 24);
    }

    private static UiNode SectionHead(Ui ui, string text, UiNode? right = null) =>
        ui.Columns("minmax(0, 1fr) auto", ui.Text(text, 12, 600, "Text2").With("self", "center"), right).Padding(10, 14, 10, 6);

    private static DateTime Utc(DateTime t) => t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    /// <summary>"just now", "3 min ago", "2 h ago", "yesterday", "4 days ago".</summary>
    internal static string Ago(DateTime? at, DateTime? now = null)
    {
        if (at is not { } t) return "earlier";
        var m = ((now ?? DateTime.UtcNow) - Utc(t)).TotalMinutes;
        return m < 1 ? "just now" : m < 60 ? $"{(int)m} min ago" : m < 24 * 60 ? $"{(int)(m / 60)} h ago" : m < 48 * 60 ? "yesterday" : $"{(int)(m / 1440)} days ago";
    }

    /// <summary>A day's name: Today, Yesterday, the day of this week, then the date.</summary>
    internal static string DayName(DateTime local, DateTime? today = null)
    {
        var d = (today ?? DateTime.Today).Date;
        if (local.Date == d) return "Today";
        if (local.Date == d.AddDays(-1)) return "Yesterday";
        return local.Date > d.AddDays(-7) ? local.ToString("dddd") : local.ToString("dddd, d MMMM");
    }

    /// <summary>The first four sites of a window or a sitting in a small 2 x 2 tile (reads as "a window of tabs").</summary>
    private static UiNode WindowTile(Ui ui, IEnumerable<string> urls)
    {
        var sites = urls.Where(u => Habits.HostOf(u).Length > 0 || u.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            .GroupBy(u => Habits.HostOf(u)).Select(g => g.First()).Take(4).ToList();
        // One site only: its icon alone, in the middle of the same tile (four cells with one icon would look empty).
        if (sites.Count == 1)
            return ui.Frame(SiteIcons.DataUri(sites[0]) is { } one ? ui.Image(one, 20, 5).With("self", "center") : ui.Icon(0xE774, 16, "Text3").With("self", "center"),
                radius: 8, fill: "Surface3").With("w", 38).With("h", 38).With("align", "center").With("justify", "center");
        UiNode Cell(int i) => i >= sites.Count ? ui.Stack().With("w", 14).With("h", 14)
            : SiteIcons.DataUri(sites[i]) is { } src ? ui.Image(src, 14, 3)
            : ui.Frame(ui.Icon(0xE774, 10, "Text3").With("self", "center"), radius: 3).With("w", 14).With("h", 14).With("align", "center").With("justify", "center");
        return ui.Frame(ui.Stack(
                ui.Across(Cell(0), Cell(1)).With("gap", 2),
                ui.Across(Cell(2), Cell(3)).With("gap", 2)).With("gap", 2), radius: 8, fill: "Surface3").Padding(4, 4, 4, 4);
    }

    // ---- Recently closed ----

    /// <summary>A file or picture opened straight (its address ends in a file's name): "pdf", "img", "doc" or null.</summary>
    internal static string? FileKind(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        var ext = Path.GetExtension(Uri.UnescapeDataString(u.AbsolutePath)).TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "pdf" => "pdf",
            "jpg" or "jpeg" or "png" or "gif" or "webp" or "avif" or "bmp" or "svg" => "img",
            "txt" or "csv" or "json" or "xml" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "md" => "doc",
            _ => null,
        };
    }

    /// <summary>A mark of a file's kind (a red PDF, a blue picture, a grey page), for a closed file's row.</summary>
    private static string FileIcon(string kind)
    {
        var fill = kind == "pdf" ? "#E5484D" : kind == "img" ? "#3E9BFF" : "#8B949E";
        var mark = kind == "img" ? "<path d=\"M9 21l4.5-5 3 3.2L19 16l4 5z\" fill=\"#fff\"/><circle cx=\"12.5\" cy=\"12.5\" r=\"1.8\" fill=\"#fff\"/>"
            : kind == "pdf" ? "<text x=\"16\" y=\"20.5\" font-family=\"Segoe UI,sans-serif\" font-size=\"7.5\" font-weight=\"700\" fill=\"#fff\" text-anchor=\"middle\">PDF</text>"
            : "<path d=\"M11 12h10M11 16h10M11 20h6\" stroke=\"#fff\" stroke-width=\"1.6\"/>";
        return "data:image/svg+xml," + Uri.EscapeDataString($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 32 32\"><rect x=\"4\" y=\"4\" width=\"24\" height=\"24\" rx=\"6\" fill=\"{fill}\"/>{mark}</svg>");
    }

    private IEnumerable<UiNode> ClosedSection(Ui ui)
    {
        var list = _recentlyClosed.ToList();
        if (list.Count == 0) yield break;
        yield return SectionHead(ui, "Recently closed", ui.Number(list.Count.ToString()));
        foreach (var c in list)
        {
            var closed = c;
            if (c.Window is { } w)
            {
                var sites = w.Tabs.Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0).Distinct().Count();
                yield return ui.Frame(ui.Columns("auto minmax(0, 1fr) auto",
                    WindowTile(ui, w.Tabs.Select(t => t.Url)).Margin(0, 0, 12, 0).With("self", "center"),
                    ui.Stack(ui.Text(c.Group is { } cg ? $"{cg.Name} · {w.Tabs.Count} tabs" : $"Window · {w.Tabs.Count} tabs", 13, 600, wrap: false, trim: true),
                        ui.Text($"{(c.Group is null ? "" : "Tab group · ")}{(sites == 1 ? "1 site" : $"{sites} sites")} · closed {Ago(c.At)}", 12, color: "Text3", wrap: false, trim: true)).With("self", "center"),
                    ui.Button("Restore", () =>
                    {
                        _ = ReopenAsync(closed);
                        RedrawHistory();
                        if (closed.Group is { } g) ShowToast($"\"{g.Name}\" is back · {w.Tabs.Count} tabs", "In this window, with its tabs asleep until you open them.");
                        else ShowToast($"Window restored · {w.Tabs.Count} tabs", "Where it was, with its tabs asleep until you open them.");
                    }, hint: c.Group is null ? "Opens the window again where it was, with its tabs asleep" : "Brings the group back into this window, with its tabs asleep").With("self", "center")).Padding(12, 10, 10, 10),
                    radius: 10, fill: "Surface2").Margin(0, 2, 0, 6);
                continue;
            }
            var host = Uri.TryCreate(c.Url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : "";
            var entry = ui.Entry(c.Url, ReadableTitle(c.Url, c.Title), (host.Length > 0 ? host + " · " : "") + $"closed {Ago(c.At)}",
                () => { _ = ReopenAsync(closed); RedrawHistory(); },
                () => { _recentlyClosed.Remove(closed); FirstWindowOf(Profile)?.SaveSession(); RedrawHistory(); }, removeHint: "Remove from Recently closed");
            if (FileKind(c.Url) is { } kind) { ui.Icons["file-" + kind] = FileIcon(kind); entry.With("icon", "file-" + kind); }
            yield return entry;
        }
    }

    // ---- Earlier sessions, and the ones kept by hand ----

    /// <summary>A session file, read once until it changes (null: it cannot be read).</summary>
    private SessionState? SessionFile(string file)
    {
        DateTime stamp;
        try { stamp = File.GetLastWriteTimeUtc(file); } catch { return null; }
        if (_sessionFiles.TryGetValue(file, out var known) && known.Stamp == stamp) return known.State;
        var state = SessionStore.LoadBackup(file, Profile.Vault);
        _sessionFiles[file] = (stamp, state);
        return state;
    }

    /// <summary>The sessions kept by hand, newest first.</summary>
    private List<(string File, SessionState State)> KeptSessions()
    {
        var folder = SessionStore.SavedFolder(SessionPath);
        if (!Directory.Exists(folder)) return [];
        var list = new List<(string, SessionState)>();
        foreach (var f in Directory.GetFiles(folder, "*.json"))
            if (SessionFile(f) is { TabCount: > 0 } s) list.Add((f, s));
        return [.. list.OrderByDescending(x => x.Item2.Saved ?? DateTime.MinValue)];
    }

    /// <summary>The earlier sessions worth offering: not one whose every tab is open now (the session this start came from).</summary>
    private List<(SessionBackup Backup, SessionState State)> EarlierSessions()
    {
        var open = s_windows.Where(w => w.Profile == Profile).SelectMany(w => w._tabs).Select(t => t.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. SessionStore.Backups(SessionPath)
            .Select(b => (b, s: SessionFile(b.Path)))
            .Where(x => x.s is { TabCount: > 0 } && !x.s.Windows().SelectMany(w => w.Tabs).All(t => open.Contains(t.Url)))
            .Select(x => (x.b, x.s!)).Take(8)];
    }

    /// <summary>A window named by its sites: "Northwind, Kite".</summary>
    private static string WindowSites(SessionWindow w) =>
        string.Join(", ", w.Tabs.Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0).Distinct().Take(2));

    private IEnumerable<UiNode> SessionsSection(Ui ui)
    {
        if (_private) yield break;
        var kept = KeptSessions();
        var earlier = EarlierSessions();
        yield return SectionHead(ui, "Earlier sessions", _tabs.Any(t => SessionStore.Restorable(t.Url))
            ? ui.Button("Save this session", SaveThisSession, "ghost", hint: "Keeps every window and tab here under a name, until you remove it") : null);
        foreach (var (file, s) in kept)
        {
            var when = (s.Saved ?? DateTime.UtcNow).ToLocalTime();
            var day = DayName(when);
            yield return SessionRow(ui, s.Name ?? "Session", $"{Count(s.WindowCount, "window")} · {Count(s.TabCount, "tab")} · saved {(day is "Today" or "Yesterday" ? day.ToLowerInvariant() : when.ToString("d MMM"))}", s, file, kept: true);
        }
        foreach (var (b, s) in earlier)
        {
            var when = b.At.ToLocalTime();
            yield return SessionRow(ui, $"{DayName(when)}, {when:HH:mm}", $"{Count(s.WindowCount, "window")} · {Count(s.TabCount, "tab")}", s, b.Path, kept: false);
        }
        yield return ui.Text(kept.Count == 0 && earlier.Count == 0
                ? "Each time Vireo starts, the session it came back with is kept here to bring back whole: the last 5, and one a day for a week, on this computer only."
                : "Vireo keeps your last 5 sessions and one a day for a week, on this computer only.", 12, color: "Text3", lineHeight: 17).Margin(10, 2, 10, 0);
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n:N0} {what}s";

    private UiNode SessionRow(Ui ui, string title, string sub, SessionState s, string file, bool kept)
    {
        var wins = s.Windows().ToList();
        var menu = new List<(string, Action)>();
        if (wins.Count > 1)
            for (var i = 0; i < Math.Min(6, wins.Count); i++)
            {
                var only = i;
                var names = WindowSites(wins[i]);
                menu.Add(($"Only the window with {(names.Length > 0 ? names : "its tabs")} ({wins[i].Tabs.Count})", () => RestoreSession(s, [only])));
            }
        menu.Add(("Choose tabs…", () => { _historyPick = (title, s); _historyPicked.Clear(); RedrawHistory(); }));
        if (kept) menu.Add(("Rename…", () => { _historyRenaming = file; RedrawHistory(); }));
        else menu.Add(("Keep it (save with a name)…", () =>
        {
            var k = SessionStore.SaveNamed(SessionPath, s, "Session of " + (s.Saved ?? DateTime.UtcNow).ToLocalTime().ToString("dddd d MMM"), Profile.Vault);
            if (k is null) { ShowToast("Could not keep it", $"Up to {SessionStore.MaxSaved} sessions can be kept. Remove one first.", isError: true); return; }
            _historyRenaming = k.Path;
            RedrawHistory();
        }));
        menu.Add(("Remove", () =>
        {
            SessionStore.DeleteSession(SessionPath, file);
            _sessionFiles.Remove(file);
            RedrawHistory();
        }));
        UiNode words = _historyRenaming is { } renaming && string.Equals(renaming, file, StringComparison.OrdinalIgnoreCase)
            ? ui.Input(title, name =>
            {
                if (_historyRenaming is null) return;
                _historyRenaming = null;
                if (name.Trim().Length > 0 && name.Trim() != title) SessionStore.RenameSaved(file, name, Profile.Vault);
                RedrawHistory();
            }, SessionStore.MaxName, "Name").With("focus", true)
            : ui.Stack(ui.Text(title, 13, 500, wrap: false, trim: true), ui.Text(sub, 12, color: "Text3", wrap: false, trim: true));
        return ui.Columns("auto minmax(0, 1fr) auto auto",
            WindowTile(ui, wins.SelectMany(w => w.Tabs).Select(t => t.Url)).Margin(0, 0, 12, 0).With("self", "center"),
            words.With("self", "center"),
            ui.Button("Restore", () => RestoreSession(s, null), "ghost", hint: "Opens it next to what is open, tabs asleep").Margin(8, 0, 0, 0).With("self", "center"),
            ui.IconMenu(0xE712, menu, wins.Count > 1 ? "Open one window, or choose tabs" : "More").With("self", "center")).Padding(10, 6, 4, 6);
    }

    /// <summary>"Save this session": every window of this profile, kept under a name (renamed from its menu).</summary>
    private void SaveThisSession()
    {
        var mine = CurrentSession();
        var others = OtherWindowsOfProfile.Select(w => w.CurrentSession()).Where(x => x.Tabs.Count > 0).Select(x => new SessionWindow(x.Tabs, x.Active, null, x.Look, Groups: x.Groups)).ToList();
        var state = mine with { More = others.Count > 0 ? others : null, Closed = null, Place = null };
        if (state.TabCount == 0) return;
        var kept = SessionStore.SaveNamed(SessionPath, state, "Saved " + DateTime.Now.ToString("d MMM, HH:mm"), Profile.Vault);
        if (kept is null) { ShowToast("Could not save it", $"Up to {SessionStore.MaxSaved} sessions can be kept. Remove one first.", isError: true); return; }
        _historyRenaming = kept.Path; // named at once: the name is selected to type over
        RedrawHistory();
        ShowToast("Session saved", $"{Count(state.WindowCount, "window")} · {Count(state.TabCount, "tab")}. Type a name for it, or keep this one.");
    }

    /// <summary>
    /// Brings back an earlier or kept session next to what is open: each of its windows (or only <paramref name="only"/>) as
    /// a new window, its tabs asleep but the one that was in front.
    /// </summary>
    private void RestoreSession(SessionState s, IReadOnlyCollection<int>? only)
    {
        var wins = s.Windows().ToList();
        var tabs = 0;
        for (var i = 0; i < wins.Count; i++)
        {
            if (only is not null && !only.Contains(i)) continue;
            var w = wins[i];
            tabs += w.Tabs.Count;
            OpenWindow(x => x.RestoreSessionAsync(new SessionState(w.Tabs, w.Active, Look: w.Look, Groups: w.Groups)));
        }
        var count = only?.Count ?? wins.Count;
        ShowToast(count == 1 ? $"Window restored · {Count(tabs, "tab")}" : $"Restored {Count(tabs, "tab")}",
            count == 1 ? "Its tabs are asleep until you open them." : $"{count} windows next to what is open, tabs asleep until you open them.");
    }

    /// <summary>"Choose tabs…": a session's tabs, window by window, with boxes to tick; they open here, asleep.</summary>
    private UiNode PickTabsList(Ui ui, string label, SessionState s)
    {
        var list = new List<UiNode>
        {
            ui.Columns("auto minmax(0, 1fr)",
                ui.IconButton(0xE72B, () => { _historyPick = null; _historyPicked.Clear(); RedrawHistory(); }, "Back to History", 32, 16).Margin(0, 0, 8, 0),
                ui.Stack(ui.Text("Choose tabs", 13, 600), ui.Text(label, 12, color: "Text3", wrap: false, trim: true)).With("self", "center")).Padding(4, 8, 4, 8),
        };
        var wins = s.Windows().ToList();
        for (var wi = 0; wi < wins.Count; wi++)
        {
            var w = wins[wi];
            var at = wi;
            var all = Enumerable.Range(0, w.Tabs.Count).All(t => _historyPicked.Contains((at, t)));
            list.Add(SectionHead(ui, wins.Count > 1 ? $"Window {wi + 1} · {WindowSites(w)}" : WindowSites(w),
                ui.Button(all ? "Untick all" : "Tick all", () =>
                {
                    for (var t = 0; t < w.Tabs.Count; t++) { if (all) _historyPicked.Remove((at, t)); else _historyPicked.Add((at, t)); }
                    RedrawHistory();
                }, "ghost")));
            for (var ti = 0; ti < w.Tabs.Count; ti++)
            {
                var key = (at, ti);
                var tab = w.Tabs[ti];
                list.Add(ui.Check($"{ReadableTitle(tab.Url, tab.Title)}  ·  {Habits.HostOf(tab.Url)}", _historyPicked.Contains(key), on =>
                {
                    if (on) _historyPicked.Add(key); else _historyPicked.Remove(key);
                    RedrawPanel("History", "pick-go");
                }).Padding(10, 7, 10, 7));
            }
        }
        list.Add(ui.Slot("pick-go", u =>
        {
            var n = _historyPicked.Count;
            return u.Button(n == 0 ? "Tick the tabs to open" : n == 1 ? "Open 1 tab" : $"Open {n} tabs", () => _ = OpenPickedAsync(s), "primary", disabled: n == 0).Margin(10, 14, 10, 0);
        }));
        return ui.List(list).Padding(10, 0, 10, 24);
    }

    private async Task OpenPickedAsync(SessionState s)
    {
        var wins = s.Windows().ToList();
        var picked = _historyPicked.OrderBy(p => p.W).ThenBy(p => p.T).Where(p => p.W < wins.Count && p.T < wins[p.W].Tabs.Count).Select(p => wins[p.W].Tabs[p.T]).ToList();
        _historyPick = null;
        _historyPicked.Clear();
        RedrawHistory();
        foreach (var t in picked)
        {
            var tab = t;
            await OpenTabAsync(tab.Url, activate: false, lazy: true, title: tab.Title, prepare: x => PrepareMemory(x, tab));
        }
        ShowToast(picked.Count == 1 ? "Opened 1 tab" : $"Opened {picked.Count} tabs", "Asleep beside the others until you open them.");
    }

    // ---- The timeline: the days' visits as sittings ----

    /// <summary>Visits close together in time, one after another (whatever the tab): what you did in one go.</summary>
    internal sealed class Sitting
    {
        public DateTime Start { get; init; }
        public DateTime End { get; set; }
        public List<VisitEntry> Visits { get; } = [];
    }

    /// <summary>Visits as sittings, newest first; a page loaded again straight after itself is one visit.</summary>
    internal static List<Sitting> Sittings(IEnumerable<VisitEntry> visits)
    {
        var groups = new List<Sitting>();
        Sitting? cur = null;
        foreach (var v in visits.OrderBy(v => v.At))
        {
            if (cur is null || v.At - cur.End > SittingGap || v.At.Date != cur.End.Date)
                groups.Add(cur = new Sitting { Start = v.At, End = v.At });
            if (cur.Visits.Count > 0 && string.Equals(cur.Visits[^1].Url, v.Url, StringComparison.OrdinalIgnoreCase)) cur.Visits[^1] = v;
            else cur.Visits.Add(v);
            cur.End = v.At;
        }
        groups.Reverse();
        return groups;
    }

    private IEnumerable<UiNode> Timeline(Ui ui)
    {
        var lib = _library;
        var since = DateTime.Today.AddDays(-(_historyDays - 1));
        var sittings = Sittings(lib.Visits(since));
        string? day = null;
        var n = 0;
        foreach (var g in sittings)
        {
            var name = DayName(g.Start);
            if (name != day) { day = name; yield return SectionHead(ui, name); }
            yield return SittingCard(ui, g, n++);
        }
        // The pages from before the timeline (older visits, or imported from another browser): as the list was.
        var oldest = sittings.Count > 0 ? sittings[^1].Start : DateTime.MaxValue;
        var older = lib.History.Where(h => h.LastVisit < since && h.LastVisit < oldest).Take(300).ToList();
        var keptDays = (int)lib.KeepVisits.TotalDays;
        if (_historyDays < keptDays && lib.Visits(DateTime.Today.AddDays(-keptDays)).Any(v => v.At < since))
            yield return ui.Button("Show earlier days", () => { _historyDays = Math.Min(keptDays, _historyDays + 7); RedrawHistory(); }, "ghost").Margin(4, 10, 0, 0);
        else if (older.Count > 0)
        {
            string? group = null;
            foreach (var h in older)
            {
                var gname = LibraryDay(h.LastVisit);
                if (gname != group) { group = gname; yield return SectionHead(ui, gname); }
                yield return HistoryEntry(ui, h.Url, h.Title, h.LastVisit, h.Visits);
            }
        }
        if (sittings.Count == 0 && older.Count == 0)
            yield return ui.Empty(0xE81C, "No history yet", "Pages you open are listed here, grouped by when you used them. Private windows leave nothing.");
    }

    private UiNode HistoryEntry(Ui ui, string url, string title, DateTime when, int visits = 0)
    {
        var lib = _library;
        var u = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed : null;
        var site = u is not null && u.Host.Length > 0 ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : url;
        List<(string, Action)>? menu = u is not null && u.Host.Length > 0
            ? [("Remove from history", () => lib.RemoveHistory(url)), ($"Remove everything from {site}", () => lib.RemoveHistoryOfSite(u.Host))]
            : null;
        var time = when.Date > DateTime.Now.Date.AddDays(-7) ? when.ToString("HH:mm") : when.ToString("d MMM HH:mm");
        var entry = ui.Entry(url, ReadableTitle(url, title ?? ""),
            site + (visits > 1 ? $" · {visits} visits" : ""), () => OpenInActive(url), () => lib.RemoveHistory(url), time, menu, "Remove from history");
        if (FileKind(url) is { } kind) { ui.Icons["file-" + kind] = FileIcon(kind); entry.With("icon", "file-" + kind); }
        return entry;
    }

    private UiNode SittingCard(Ui ui, Sitting g, int index)
    {
        var pages = Enumerable.Reverse(g.Visits).ToList(); // newest first
        var sites = pages.Select(v => Habits.HostOf(v.Url)).Where(h => h.Length > 0).Distinct().ToList();
        var span = g.Start.ToString("HH:mm") == g.End.ToString("HH:mm") ? g.Start.ToString("HH:mm") : $"{g.Start:HH:mm} – {g.End:HH:mm}";
        var lib = _library;
        var entries = pages.Select(v => HistoryEntry(ui, v.Url, v.Title, v.At)).ToArray();
        var distinct = pages.Select(v => v.Url).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var head = ui.Columns("auto minmax(0, 1fr) auto auto",
            (sites.Count > 1 ? WindowTile(ui, pages.Select(v => v.Url)) : SiteIcons.DataUri(pages[0].Url) is { } icon ? ui.Image(icon, 24, 6) : ui.Icon(0xE774, 18, "Text3")).Margin(0, 0, 10, 0).With("self", "center"),
            ui.Stack(ui.Text(span, 13, 600, wrap: false), ui.Text($"{Count(pages.Count, "page")} · {Count(Math.Max(1, sites.Count), "site")}", 12, color: "Text3", wrap: false)).With("self", "center"),
            ui.IconButton(0xE8A7, () => OpenInNewWindow(distinct), distinct.Count == 1 ? "Open it in a new window" : $"Open all {Math.Min(distinct.Count, 30)} in a new window", 32, 16).With("self", "center"),
            ui.IconButton(0xE74D, () =>
            {
                var gone = lib.RemoveVisits(v => v.At >= g.Start && v.At <= g.End);
                ShowToast(gone.Count == 1 ? "Removed 1 page" : $"Removed {gone.Count} pages", "From history.", null, actions: [("Undo", () => lib.PutBackVisits(gone))]);
            }, "Remove this sitting from history", 32, 16).With("self", "center")).Padding(6, 2, 4, 4);
        var body = pages.Count > 4 ? ui.Fold(FourEntries, $"Show {pages.Count - 4} more", "Show fewer", entries) : ui.Stack(entries);
        return ui.Frame(ui.Stack(head, body), line: "Line", radius: 10).Padding(6, 8, 6, 6).Margin(0, 2, 0, 8);
    }

    /// <summary>Pages in a new window (the first one loaded, the rest asleep), at most 30.</summary>
    private void OpenInNewWindow(IReadOnlyList<string> urls)
    {
        var list = urls.Where(SessionStore.Restorable).Take(30).ToList();
        if (list.Count == 0) return;
        OpenWindow(async w =>
        {
            for (var i = 0; i < list.Count; i++) await w.OpenTabAsync(list[i], activate: i == 0, lazy: i > 0);
        });
    }

    // ---- Settings: History and suggestions ----

    /// <summary>The learned sites in Settings: all of them shown (else the first five).</summary>
    private bool _learnedAll;
    private bool _neverShown;

    /// <summary>Every window of this profile works its start page's row out again (something about suggestions changed).</summary>
    private void SuggestionsChanged()
    {
        foreach (var w in s_windows.Where(w => w.Profile == Profile)) { w.ForgetShownSuggestions(); w.SendHome(); }
    }

    private UiNode[] HistorySettingsCards(Ui ui)
    {
        var s = _settings;
        void Save() => _settings.Commit();
        var suggestions = ui.Card(
            ui.Row("Suggested for now", "On the start page: sites you usually open at this time, with why.",
                ui.Switch(s.SuggestSites, on => { s.SuggestSites = on; Save(); SuggestionsChanged(); })),
            ui.Row("Learn from what I open", "Off: nothing new is learned. What Vireo knows stays until you forget it.",
                ui.Switch(s.LearnHabits, on => { s.LearnHabits = on; Save(); if (!on) _habitPending = null; })),
            ui.Block("What Vireo has learned", "Sites only, never pages. Banking, health, dating and adult sites are never learned.", ui.Slot("learned", LearnedList)),
            ui.Slot("never", NeverRow),
            ui.Row("Forget what Vireo learned", "Suggestions start again from nothing. History stays.",
                ui.Button("Forget everything", () =>
                {
                    if (!Controls.AskDialog.Ask(DialogOwner, "Forget what Vireo learned?", "Which sites you open at which times, and what usually comes next, is forgotten, and suggestions start again from nothing. History and the sites you turned away stay.", "Forget everything")) return;
                    HabitsNow.Clear();
                    foreach (var w in s_windows.Where(w => w.Profile == Profile)) w._habitPending = null;
                    SuggestionsChanged();
                    RedrawSettings("learned");
                    ShowToast("Forgotten", "What Vireo learned about the sites you open");
                }, "danger")));
        var keep = s.KeepVisitsDays is 30 or 365 ? s.KeepVisitsDays : 90;
        var sessions = ui.Card(
            ui.Row("Earlier sessions", "Your last 5 sessions and one a day for a week, to bring back whole.",
                ui.Button("Show in History", () => { if (!IsDrawerShowing("History")) ShowHistory(); })),
            ui.Row("Keep visits for", "The timeline in History. Pages you opened stay listed longer.",
                ui.Choice<int>([("30 days", 30), ("90 days", 90), ("1 year", 365)], keep, v =>
                {
                    var shorter = v < (s.KeepVisitsDays is 30 or 365 ? s.KeepVisitsDays : 90);
                    s.KeepVisitsDays = v;
                    Save();
                    if (_private) return;
                    var lib = _library;
                    lib.KeepVisits = TimeSpan.FromDays(v);
                    if (shorter) _ = Task.Run(() => lib.TrimVisits(force: true));
                })));
        var note = ui.Frame(ui.Columns("auto minmax(0, 1fr)",
                ui.Icon(0xE72E, 18, "Accent").Margin(0, 0, 12, 0).With("self", "center"),
                ui.Text("Your history, what Vireo learned and your open tabs stay on this computer, encrypted for your Windows account.", 12, color: "Text2", lineHeight: 17).With("self", "center")),
            radius: 12, fill: "Surface2").Padding(14, 12, 14, 12).Margin(0, 4, 0, 0);
        return [suggestions, sessions, note];
    }

    private UiNode LearnedList(Ui ui)
    {
        var learned = HabitsNow.Learned();
        if (learned.Count == 0)
            return ui.Muted("Nothing yet. A site you keep coming back to is learned after a few visits.").Margin(0, 6, 0, 0);
        var shown = _learnedAll ? learned.Take(100).ToList() : learned.Take(5).ToList();
        var rows = new List<UiNode?>();
        foreach (var (host, site) in shown)
        {
            var h = host;
            var name = site.Title.Length > 0 ? site.Title : host;
            var visits = (int)Math.Round(site.Total);
            var url = site.Url.Length > 0 ? site.Url : $"https://{host}/";
            rows.Add(ui.Columns("auto minmax(0, 1fr) auto",
                (SiteIcons.DataUri(url) is { } icon ? ui.Image(icon, 20, 5) : ui.Icon(0xE774, 16, "Text3")).Margin(0, 0, 10, 0).With("self", "center"),
                ui.Stack(ui.Text(name, 13, 500, wrap: false, trim: true),
                    ui.Text($"{host} · {Habits.Describe(site)} · {(visits == 1 ? "1 visit" : $"{visits} visits")}", 12, color: "Text3", wrap: false, trim: true)).With("self", "center"),
                ui.Button("Forget", () =>
                {
                    HabitsNow.Forget(h);
                    HabitsNow.Save();
                    SuggestionsChanged();
                    RedrawSettings("learned");
                }, "ghost", hint: $"Forget {host}: it may be learned again").With("self", "center")).Padding(0, 6, 0, 6));
        }
        if (learned.Count > 5)
            rows.Add(ui.Button(_learnedAll ? "Show fewer" : $"Show all {learned.Count}", () => { _learnedAll = !_learnedAll; RedrawSettings("learned"); }, "ghost").Margin(0, 4, 0, 0));
        return ui.Stack(rows.ToArray()).Margin(0, 6, 0, 0);
    }

    private UiNode NeverRow(Ui ui)
    {
        var never = HabitsNow.Never.OrderBy(h => h).ToList();
        if (never.Count == 0)
            return ui.Row("Never suggested", "Sites you turn away from the start page are listed here.", ui.Muted(""));
        if (!_neverShown)
            return ui.Row("Never suggested", never.Count == 1 ? "1 site you turned away" : $"{never.Count} sites you turned away",
                ui.Button("Show", () => { _neverShown = true; RedrawSettings("never"); }));
        var rows = never.Select(host => (UiNode?)ui.Columns("minmax(0, 1fr) auto",
            ui.Text(host, 13, wrap: false, trim: true).With("self", "center"),
            ui.Button("Suggest again", () => { HabitsNow.Allow(host); HabitsNow.Save(); SuggestionsChanged(); RedrawSettings("never"); }, "ghost")).Padding(0, 4, 0, 4)).ToList();
        rows.Add(ui.Button("Hide", () => { _neverShown = false; RedrawSettings("never"); }, "ghost").Margin(0, 4, 0, 0));
        return ui.Block("Never suggested", "Not suggested and not learned. Suggest one again to let Vireo learn it.", ui.Stack(rows.ToArray()).Margin(0, 6, 0, 0));
    }
}
