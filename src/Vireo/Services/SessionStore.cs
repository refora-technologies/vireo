using System.IO;
using System.Text.Json;

namespace Vireo.Services;

/// <summary>
/// A tab as it is remembered: its page, and where you were in it. <paramref name="Scroll"/> is how far down the page was
/// scrolled (CSS pixels); <paramref name="Video"/> the time the page's main video had reached (seconds) and
/// <paramref name="Playing"/> whether it was playing. They come back only on the same address (see Assets/memory.js).
/// <paramref name="Seen"/> is when the tab was last looked at (UTC), so a tab left alone for days is still known as one after a restart.
/// <paramref name="Back"/> and <paramref name="Forward"/> are the pages before and after it in the tab (nearest first), so Back
/// still works after a restart. <paramref name="Group"/> is the id of the tab group it is in (see <see cref="SessionGroup"/>).
/// </summary>
public sealed record SessionTab(string Url, string Title, bool Pinned, double Scroll = 0, double Video = 0, bool Playing = false, DateTime? Seen = null,
    bool Muted = false, List<NavStep>? Back = null, List<NavStep>? Forward = null, string? Group = null);

/// <summary>A tab group of a window: its name, its colour (#RRGGBB) and whether it was folded to its name.</summary>
public sealed record SessionGroup(string Id, string Name, string Color, bool Folded = false);

/// <summary>
/// Where a window was: its rectangle in screen pixels (for a maximized or full-screen window, the size it goes back to),
/// how it was shown ("normal", "maximized" or "fullscreen"), and the screen it was on (its name, its rectangle and its
/// scaling, so a window comes back on the same screen, and a screen that is gone or rescaled is handled; see WindowMemory).
/// </summary>
public sealed record WindowPlace(int X, int Y, int Width, int Height, string State = "normal", string? Monitor = null, int[]? MonitorRect = null, int Dpi = 96);

/// <summary>What else was on screen in a window: the side panel that was open.</summary>
public sealed record WindowLook(string? Panel = null);

/// <summary>
/// Something closed during the visit, newest first (for "Recently closed" and Ctrl+Shift+T, also after a restart): a tab, or a
/// whole window (<paramref name="Window"/>; then <paramref name="Url"/> and <paramref name="Title"/> are its front tab's), or a
/// tab group (<paramref name="Group"/>, with its tabs in <paramref name="Window"/>; it comes back as a group in the window).
/// </summary>
public sealed record ClosedEntry(string Url, string Title, SessionWindow? Window = null, DateTime? At = null, SessionGroup? Group = null);

/// <summary>One page of a tab's back or forward list.</summary>
public sealed record NavStep(string Url, string Title);

/// <summary>The tabs that were open, so the next start can carry on where this one stopped.</summary>
/// <param name="Mini">Vireo was in mini mode (the browser put away behind the widget).</param>
/// <param name="Closed">Recently closed tabs and windows, newest first.</param>
/// <param name="Tray">Vireo was hidden in the tray (nothing on screen); with <paramref name="Mini"/> it went there from mini mode.</param>
/// <param name="Fresh">"Start fresh" is set: the tabs are kept only in case Vireo does not close properly (then it offers them
/// back); a proper close leaves none.</param>
/// <param name="Saved">When it was written (UTC).</param>
/// <param name="Name">A session kept by hand ("Save this session"): the name it was given.</param>
/// <param name="StartAt">A new tab (the start page) was the one in front: its place among <paramref name="Tabs"/> (0 to their
/// count), so the next start opens on a new tab there, not on another tab. Null: a page was in front (<paramref name="Active"/>).</param>
/// <param name="Groups">The tab groups of the first window (its tabs name theirs).</param>
public sealed record SessionState(List<SessionTab> Tabs, int Active, List<SessionWindow>? More = null, WindowPlace? Place = null, WindowLook? Look = null,
    bool Mini = false, List<ClosedEntry>? Closed = null, bool Tray = false, bool Fresh = false, DateTime? Saved = null, string? Name = null, int? StartAt = null,
    List<SessionGroup>? Groups = null)
{
    /// <summary>Every window's tabs, the first window first.</summary>
    public IEnumerable<SessionWindow> Windows() =>
        (Tabs.Count > 0 ? new[] { new SessionWindow(Tabs, Active, Place, Look, Groups: Groups) } : []).Concat(More ?? []);

    /// <summary>Every tab in every window.</summary>
    public int TabCount => Tabs.Count + (More?.Sum(w => w.Tabs.Count) ?? 0);
    public int WindowCount => (Tabs.Count > 0 ? 1 : 0) + (More?.Count ?? 0);
}

/// <summary>Another window of the same session (the first window's tabs are the session's own). <paramref name="StartAt"/>: as
/// in <see cref="SessionState"/>, a new tab was in front there.</summary>
public sealed record SessionWindow(List<SessionTab> Tabs, int Active, WindowPlace? Place = null, WindowLook? Look = null, int? StartAt = null,
    List<SessionGroup>? Groups = null);

/// <summary>An earlier session kept in the profile's "sessions" folder (see <see cref="SessionStore.Backups"/>).</summary>
public sealed record SessionBackup(string Path, DateTime At, int Windows, int Tabs);

/// <summary>A session kept by hand, with its name (see <see cref="SessionStore.SavedSessions"/>).</summary>
public sealed record SavedSession(string Path, string Name, DateTime At, SessionState State);

/// <summary>
/// Keeps the session safe. Others lose tabs in known ways (an old session read and then saved over the newer one; a damaged
/// file and nothing behind it; a cap on tabs; windows closed one by one at quit). Here:
/// <list type="bullet">
/// <item>No cap that matters: 2,000 tabs a window, 50 windows (they come back asleep, so they cost nothing).</item>
/// <item>Each save goes to a new file, onto the disk itself, then takes the old one's place, the old one kept as
/// "session.json.bak" (one step back).</item>
/// <item>Earlier sessions: the one found at start is kept in "sessions" (the last 5, and one a day for a week), and so is
/// a session about to be replaced by one with far fewer tabs (many tabs closed at once, by mistake or not).</item>
/// <item>A file that cannot be read is kept aside, and the step back or the newest earlier session is used.</item>
/// <item>All of it locked by the profile's <see cref="Vault"/> (where you were is private).</item>
/// </list>
/// </summary>
public static class SessionStore
{
    public const int MaxTabs = 2000;
    public const int MaxWindows = 50;
    public const int MaxClosed = 25;
    /// <summary>Of the recently closed, how many may be whole windows.</summary>
    public const int MaxClosedWindows = 10;
    public const int MaxSteps = 25;
    private const int KeepLast = 5, KeepDays = 7;

    /// <summary>Only real pages are brought back; the start page, blank tabs and browser-internal addresses are not.</summary>
    public static bool Restorable(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "file";

    /// <summary>What to save for these tabs. <paramref name="active"/> is the position of the tab being looked at (or -1).</summary>
    public static SessionState Snapshot(IEnumerable<(string Url, string Title, bool Pinned)> tabs, int active) =>
        Snapshot(tabs.Select(t => new SessionTab(t.Url, t.Title, t.Pinned)), active);

    /// <summary>
    /// The same, with where each page was (scroll and video). <paramref name="activeIsStart"/>: the tab in front is a new tab
    /// (the start page, which is not kept as a page): its place is kept instead (<see cref="SessionState.StartAt"/>).
    /// </summary>
    public static SessionState Snapshot(IEnumerable<SessionTab> tabs, int active, bool activeIsStart = false, IEnumerable<SessionGroup>? groups = null)
    {
        var kept = new List<SessionTab>();
        var keptActive = 0;
        int? startAt = null;
        var i = 0;
        foreach (var tab in tabs)
        {
            if (i == active && activeIsStart) startAt = kept.Count;
            else if (Restorable(tab.Url) && kept.Count < MaxTabs)
            {
                if (i == active) keptActive = kept.Count;
                kept.Add(Clean(tab));
            }
            i++;
        }
        // Only beside pages that come back (a new tab alone is what a start opens anyway).
        if (startAt is { } at)
        {
            if (kept.Count == 0) startAt = null;
            else keptActive = Math.Min(at, kept.Count - 1);
        }
        var (keptTabs, keptGroups) = KeepGroups(kept, groups);
        return new SessionState(keptTabs, keptActive, StartAt: startAt, Groups: keptGroups);
    }

    public const int MaxGroupName = 40;

    /// <summary>
    /// The groups that still have a tab, each made sound (an id, a name of at most <see cref="MaxGroupName"/>, a #RRGGBB
    /// colour); a tab naming a group that is not there is in none.
    /// </summary>
    /// <summary>A group made sound (null: it has no usable id).</summary>
    public static SessionGroup? CleanGroup(SessionGroup? g)
    {
        if (g is null || string.IsNullOrWhiteSpace(g.Id) || g.Id.Length > 40) return null;
        var name = string.Join(' ', (g.Name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxGroupName) name = name[..MaxGroupName].TrimEnd();
        var color = g.Color is { Length: 7 } c && c[0] == '#' && c.Skip(1).All(Uri.IsHexDigit) ? c : "#7AA7FF";
        return g with { Name = name.Length > 0 ? name : "Group", Color = color };
    }

    public static (List<SessionTab> Tabs, List<SessionGroup>? Groups) KeepGroups(List<SessionTab> tabs, IEnumerable<SessionGroup>? groups)
    {
        var known = new Dictionary<string, SessionGroup>();
        foreach (var g in groups ?? [])
            if (CleanGroup(g) is { } clean && !known.ContainsKey(clean.Id)) known[clean.Id] = clean;
        var used = new List<SessionGroup>();
        var result = tabs.Select(t =>
        {
            if (t.Group is null) return t;
            if (t.Pinned || !known.TryGetValue(t.Group, out var g)) return t with { Group = null };
            if (!used.Contains(g)) used.Add(g);
            return t;
        }).ToList();
        return (result, used.Count > 0 ? used : null);
    }

    /// <summary>A kept start-page place that fits these tabs (0 to their count), else null.</summary>
    public static int? StartPlace(int? at, int tabs) => at is { } n && tabs > 0 && n >= 0 && n <= tabs ? n : null;

    /// <summary>Numbers a page reported are only kept when they make sense (a page can send anything).</summary>
    private static SessionTab Clean(SessionTab t) => t with
    {
        Title = t.Title ?? "",
        Scroll = double.IsFinite(t.Scroll) ? Math.Clamp(Math.Round(t.Scroll), 0, 5_000_000) : 0,
        Video = double.IsFinite(t.Video) ? Math.Clamp(Math.Round(t.Video, 1), 0, 7 * 24 * 3600) : 0,
        Back = Steps(t.Back),
        Forward = Steps(t.Forward),
    };

    private static List<NavStep>? Steps(List<NavStep>? steps)
    {
        var kept = steps?.Where(s => s is not null && Restorable(s.Url)).Take(MaxSteps).Select(s => s with { Title = s.Title ?? "" }).ToList();
        return kept is { Count: > 0 } ? kept : null;
    }

    public static string ToJson(SessionState state) => JsonSerializer.Serialize(state);

    /// <summary>
    /// Writes the session. Throws nothing: the session must never stop the browser. A session that would replace one with
    /// far more tabs keeps that one among the earlier sessions first.
    /// </summary>
    public static void Save(string path, SessionState state, Vault? vault = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var text = ToJson(state with { Saved = state.Saved ?? DateTime.UtcNow });
            var bytes = vault is null ? System.Text.Encoding.UTF8.GetBytes(text) : vault.Lock(text);
            // What is there now: known from the last save, read from the file only for the first save of a run.
            var old = s_written.TryGetValue(path, out var known) ? known : File.Exists(path) ? TryRead(path, vault) : null;
            if (old is not null && Shrinks(old.TabCount, state.TabCount)) KeepEarlier(path, old, vault);
            var tmp = path + ".tmp";
            using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                f.Write(bytes);
                f.Flush(true);
            }
            // In place in one step, the one before kept as the step back.
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, path + ".bak", ignoreMetadataErrors: true); return; }
                catch (IOException) { /* some disks cannot: the plain way below */ }
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch { /* the session is a convenience; never stop the browser over it */ }
        finally { s_written[path] = state; }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SessionState> s_written = new(StringComparer.OrdinalIgnoreCase);

    private static SessionState? TryRead(string path, Vault? vault)
    {
        try { return ReadOne(path, vault); } catch { return null; }
    }

    /// <summary>Closing many tabs at once (from 3 or more to under half) is worth keeping what was there.</summary>
    public static bool Shrinks(int before, int after) => before >= 3 && after * 2 < before;

    /// <summary>
    /// The saved session, or null when there is none. A damaged file is kept aside and the step back is used, then the
    /// newest earlier session.
    /// </summary>
    public static SessionState? Load(string path, Vault? vault = null)
    {
        if (vault is not null && !File.Exists(path + ".bak") && Vault.PlainStandIn(path) is { } plain) path = plain; // not moved yet
        if (!File.Exists(path) && !File.Exists(path + ".bak")) return null;
        try { if (ReadOne(path, vault) is { } state) return state; }
        catch { SafeFile.KeepDamaged(path); }
        try { if (ReadOne(path + ".bak", vault) is { } back) return back; }
        catch { /* and the earlier sessions */ }
        foreach (var b in Backups(path))
            try { if (ReadOne(b.Path, vault) is { } earlier) return earlier; }
            catch { /* the next one */ }
        return null;
    }

    /// <summary>One file: null when missing or empty. Throws when it cannot be read.</summary>
    private static SessionState? ReadOne(string path, Vault? vault)
    {
        var text = vault is null ? SafeFile.ReadText(path) : vault.ReadText(path);
        if (text is null) return null;
        var state = JsonSerializer.Deserialize<SessionState>(text) ?? throw new JsonException("empty");
        if (state.Tabs is null) throw new JsonException("no tabs");
        var (tabs, groups) = KeepGroups(Keep(state.Tabs), state.Groups);
        var more = state.More?.Where(w => w is not null).Select(Window).OfType<SessionWindow>().Take(MaxWindows - 1).ToList();
        var closed = state.Closed?.Where(c => c is not null && Restorable(c.Url))
            .Select(c => c with { Title = c.Title ?? "", Window = c.Window is null ? null : Window(c.Window), Group = c.Group is null ? null : CleanGroup(c.Group) })
            .Where(c => c.Group is null || c.Window is not null).Take(MaxClosed).ToList();
        var name = state.Name is { } n ? (n.Length > MaxName ? n[..MaxName] : n).Trim() : null;
        return new SessionState(tabs, Math.Clamp(state.Active, 0, Math.Max(0, tabs.Count - 1)), more is { Count: > 0 } ? more : null,
            Valid(state.Place), state.Look, state.Mini, closed is { Count: > 0 } ? closed : null, state.Tray, state.Fresh, state.Saved, name is { Length: > 0 } ? name : null,
            StartPlace(state.StartAt, tabs.Count), groups);

        static List<SessionTab> Keep(List<SessionTab>? tabs) => (tabs ?? []).Where(t => t is not null && Restorable(t.Url)).Take(MaxTabs).Select(Clean).ToList();
        static SessionWindow? Window(SessionWindow w)
        {
            var (t, g) = KeepGroups(Keep(w.Tabs), w.Groups);
            return t.Count == 0 ? null : new SessionWindow(t, Math.Clamp(w.Active, 0, t.Count - 1), Valid(w.Place), w.Look, StartPlace(w.StartAt, t.Count), g);
        }
    }

    // ---- Earlier sessions ----

    /// <summary>The folder of earlier sessions, beside session.json.</summary>
    public static string BackupFolder(string path) => Path.Combine(Path.GetDirectoryName(path)!, "sessions");

    /// <summary>
    /// Once a start: the session found is kept among the earlier sessions (when it has tabs), before anything can be saved
    /// over it. An old session read and then saved over a newer one (a known way others lost everything) leaves both.
    /// </summary>
    public static void KeepAtStart(string path, SessionState? found, Vault? vault = null)
    {
        if (found is null || found.TabCount == 0) return;
        KeepEarlier(path, found, vault);
    }

    private static void KeepEarlier(string path, SessionState state, Vault? vault)
    {
        if (state.TabCount == 0) return;
        try
        {
            var folder = BackupFolder(path);
            Directory.CreateDirectory(folder);
            var at = state.Saved ?? DateTime.UtcNow;
            var name = Path.Combine(folder, $"{at:yyyyMMdd-HHmmss}.json");
            if (File.Exists(name)) return; // the same session, kept already
            var text = ToJson(state with { Saved = at });
            SafeFile.Write(name, text, vault);
            Prune(folder);
        }
        catch { /* never in the way */ }
    }

    /// <summary>The earlier sessions, newest first (what a file says inside is read only by <see cref="LoadBackup"/>).</summary>
    public static List<SessionBackup> Backups(string path, Vault? vault = null, bool count = false)
    {
        var list = new List<SessionBackup>();
        try
        {
            var folder = BackupFolder(path);
            if (!Directory.Exists(folder)) return list;
            foreach (var file in Directory.GetFiles(folder, "*.json"))
            {
                if (!TimeOf(file, out var at)) continue;
                int windows = 0, tabs = 0;
                if (count)
                    try { if (ReadOne(file, vault) is { } s) { windows = s.WindowCount; tabs = s.TabCount; } }
                    catch { continue; }
                list.Add(new SessionBackup(file, at, windows, tabs));
            }
        }
        catch { /* none */ }
        return [.. list.OrderByDescending(b => b.At)];
    }

    public static SessionState? LoadBackup(string file, Vault? vault = null) => TryRead(file, vault);

    private static bool TimeOf(string file, out DateTime at) =>
        DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out at);

    /// <summary>Which earlier sessions stay: the last 5, and the newest of each of the last 7 days.</summary>
    public static HashSet<DateTime> Keep(IEnumerable<DateTime> times, DateTime now)
    {
        var sorted = times.OrderByDescending(t => t).ToList();
        var keep = sorted.Take(KeepLast).ToHashSet();
        foreach (var day in sorted.Where(t => t > now.AddDays(-KeepDays)).GroupBy(t => t.ToLocalTime().Date)) keep.Add(day.First());
        return keep;
    }

    private static void Prune(string folder)
    {
        var files = Directory.GetFiles(folder, "*.json").Select(f => (f, ok: TimeOf(f, out var at), at)).Where(x => x.ok).ToList();
        var keep = Keep(files.Select(x => x.at), DateTime.UtcNow);
        foreach (var x in files.Where(x => !keep.Contains(x.at)))
            try { File.Delete(x.f); } catch { /* next time */ }
    }

    // ---- Sessions kept by hand ----

    /// <summary>The longest name a kept session can have.</summary>
    public const int MaxName = 60;
    /// <summary>How many sessions can be kept by hand.</summary>
    public const int MaxSaved = 50;

    /// <summary>
    /// The folder of sessions kept by hand ("Save this session"), beside session.json. Apart from the earlier sessions: those
    /// come and go by themselves, these stay until the person removes them (clearing history leaves them too).
    /// </summary>
    public static string SavedFolder(string path) => Path.Combine(Path.GetDirectoryName(path)!, "saved-sessions");

    /// <summary>Keeps a session by hand under a name (without what was recently closed, the window's place or mini mode).</summary>
    public static SavedSession? SaveNamed(string path, SessionState state, string name, Vault? vault = null)
    {
        if (state.TabCount == 0) return null;
        try
        {
            var folder = SavedFolder(path);
            Directory.CreateDirectory(folder);
            if (Directory.GetFiles(folder, "*.json").Length >= MaxSaved) return null;
            var at = DateTime.UtcNow;
            var file = Path.Combine(folder, $"{at:yyyyMMdd-HHmmss-fff}.json");
            name = name.Trim();
            if (name.Length > MaxName) name = name[..MaxName];
            var kept = new SessionState(state.Tabs, state.Active, state.More?.Select(w => w with { Place = null }).ToList(), Look: state.Look, Saved: at, Name: name.Length > 0 ? name : "Session", Groups: state.Groups);
            SafeFile.Write(file, ToJson(kept), vault);
            return new SavedSession(file, kept.Name!, at, kept);
        }
        catch { return null; }
    }

    /// <summary>The sessions kept by hand, newest first (one that cannot be read is left out, not deleted).</summary>
    public static List<SavedSession> SavedSessions(string path, Vault? vault = null)
    {
        var list = new List<SavedSession>();
        try
        {
            var folder = SavedFolder(path);
            if (!Directory.Exists(folder)) return list;
            foreach (var file in Directory.GetFiles(folder, "*.json"))
                if (TryRead(file, vault) is { TabCount: > 0 } s)
                    list.Add(new SavedSession(file, s.Name ?? "Session", s.Saved ?? File.GetLastWriteTimeUtc(file), s));
        }
        catch { /* none */ }
        return [.. list.OrderByDescending(x => x.At)];
    }

    /// <summary>Gives a kept session a new name. False when it is gone or cannot be written.</summary>
    public static bool RenameSaved(string file, string name, Vault? vault = null)
    {
        name = name.Trim();
        if (name.Length == 0) return false;
        if (name.Length > MaxName) name = name[..MaxName];
        if (TryRead(file, vault) is not { } s) return false;
        try { SafeFile.Write(file, ToJson(s with { Name = name }), vault); return true; }
        catch { return false; }
    }

    /// <summary>Removes a kept session or an earlier one (only files in the session folders: never anything else).</summary>
    public static bool DeleteSession(string path, string file)
    {
        var full = Path.GetFullPath(file);
        var dir = Path.GetDirectoryName(full) ?? "";
        if (!string.Equals(dir, Path.GetFullPath(SavedFolder(path)), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(dir, Path.GetFullPath(BackupFolder(path)), StringComparison.OrdinalIgnoreCase)) return false;
        try { File.Delete(full); return true; } catch { return false; }
    }

    /// <summary>A place that cannot be a window (no size, absurd numbers) is forgotten rather than used.</summary>
    public static WindowPlace? Valid(WindowPlace? p) =>
        p is null || p.Width < 200 || p.Height < 150 || p.Width > 40000 || p.Height > 40000 || Math.Abs((long)p.X) > 100000 || Math.Abs((long)p.Y) > 100000 ? null
        : p with { State = p.State is "maximized" or "fullscreen" ? p.State : "normal", Dpi = p.Dpi is >= 48 and <= 960 ? p.Dpi : 96, MonitorRect = p.MonitorRect is { Length: 4 } ? p.MonitorRect : null };

    /// <summary>The session and everything kept of it (the step back, earlier sessions): "Clear when Vireo closes".</summary>
    public static void Delete(string path)
    {
        s_written.TryRemove(path, out _);
        foreach (var f in new[] { path, path + ".bak", path + ".tmp" })
            try { File.Delete(f); } catch { /* not there */ }
        try { if (Directory.Exists(BackupFolder(path))) Directory.Delete(BackupFolder(path), recursive: true); } catch { /* next time */ }
    }

    /// <summary>History cleared from <paramref name="since"/> (UTC; null: all of it): the earlier sessions kept from then go too.</summary>
    public static void ForgetBackupsSince(string path, DateTime? since)
    {
        foreach (var b in Backups(path))
            if (since is null || b.At >= since.Value)
                try { File.Delete(b.Path); } catch { /* next time */ }
    }

    /// <summary>Only the session itself (and its step back): "Start fresh" chosen; earlier sessions stay to be brought back by hand.</summary>
    public static void DeleteCurrent(string path)
    {
        s_written.TryRemove(path, out _);
        foreach (var f in new[] { path, path + ".bak" })
            try { File.Delete(f); } catch { /* not there */ }
    }
}
