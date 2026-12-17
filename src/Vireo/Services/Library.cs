using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vireo.Services;

/// <summary>A saved page. <see cref="Folder"/> is the id of the folder it is in ("" is the top level, the bookmarks bar).</summary>
public sealed record Bookmark(string Url, string Title, DateTime AddedAt)
{
    /// <summary>Its folder ("" for the top level); files from before folders have none, read as the top level.</summary>
    public string Folder { get; init => field = value ?? ""; } = "";
    /// <summary>While importing: the names of the folders it was in elsewhere (outermost first). Never saved.</summary>
    [JsonIgnore] public string[]? Path { get; init; }
}

/// <summary>A folder of bookmarks; <see cref="Parent"/> "" is the top level.</summary>
public sealed record BookmarkFolder(string Id, string Title, string Parent, DateTime AddedAt);

/// <summary>What a removal took away, so "Undo" can put it back exactly where it was.</summary>
public sealed record LibraryRemoval(List<BookmarkFolder> Folders, List<(int At, Bookmark Bookmark)> Bookmarks);

public sealed record HistoryEntry(string Url, string Title, DateTime LastVisit, int Visits);

/// <summary>
/// One visit, for the history's timeline (History grouped into sittings): when (local time), how it was reached ("you":
/// opened by you, from the address bar, a bookmark or a suggestion; "link"; "back"; "reload"), and in which tab.
/// </summary>
public sealed record VisitEntry(string Url, string Title, DateTime At, string How, string Tab);

/// <summary>
/// A suggestion for the address bar. <see cref="Engine"/> names the engine of a keyword search ("w fjord").
/// <see cref="OpenTab"/>: the page is open in a tab already (picking it goes there). <see cref="AppId"/>: an app to open in
/// its own window. <see cref="Answer"/>: a sum's answer (picking it copies the answer).
/// </summary>
public sealed record Suggestion(string Url, string Title, bool IsBookmark, bool IsSearch = false, string? Engine = null,
    bool OpenTab = false, string? AppId = null, string? Answer = null, bool Go = false);

/// <summary>
/// Bookmarks (in folders) and history, kept in small files in the profile folder. Everything stays on this device: there
/// is no syncing. Bookmarks keep the order they were put in, which is the order they are shown in a folder and on the bar.
/// </summary>
public sealed class Library : IDisposable
{
    internal const int HistoryLimit = 20000;
    private readonly object _lock = new();
    private readonly string? _folder;
    private readonly Vault? _vault;
    private readonly Timer _saver;
    private bool _dirty;
    private List<Bookmark> _bookmarks = [];
    private List<BookmarkFolder> _folders = [];
    private List<HistoryEntry> _history = [];

    public event Action? Changed;

    /// <summary>With no folder nothing is written to disk (a private window).</summary>
    /// <param name="vault">The profile's lock: the history is written locked (it says where you have been). Bookmarks stay
    /// plain, as people copy and keep them.</param>
    public Library(string? folder, Vault? vault = null)
    {
        _folder = folder;
        _vault = vault;
        _saver = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        if (folder is null) return;
        _bookmarks = Read("bookmarks.json", LibraryJson.Default.ListBookmark);
        _folders = Read("bookmark-folders.json", LibraryJson.Default.ListBookmarkFolder);
        _history = Read(HistoryName, LibraryJson.Default.ListHistoryEntry, vault);
        // An older plain history is written locked from now on.
        if (vault is not null && _history.Count > 0 && (Vault.PlainStandIn(System.IO.Path.Combine(folder, HistoryName)) is not null || !Vault.IsLockedFile(System.IO.Path.Combine(folder, HistoryName)))) { _dirty = true; _saver.Change(1000, Timeout.Infinite); }
        // A bookmark whose folder went missing (a damaged file) shows at the top level rather than nowhere.
        var ids = _folders.Select(f => f.Id).ToHashSet();
        _folders = [.. _folders.Select(f => f.Parent.Length > 0 && !ids.Contains(f.Parent) ? f with { Parent = "" } : f)];
        _bookmarks = [.. _bookmarks.Select(b => b.Folder.Length > 0 && !ids.Contains(b.Folder) ? b with { Folder = "" } : b)];
    }

    /// <summary>Every bookmark in every folder, newest first.</summary>
    public IReadOnlyList<Bookmark> Bookmarks { get { lock (_lock) return [.. _bookmarks.OrderByDescending(b => b.AddedAt)]; } }
    public IReadOnlyList<BookmarkFolder> Folders { get { lock (_lock) return [.. _folders]; } }
    public IReadOnlyList<HistoryEntry> History { get { lock (_lock) return [.. _history.OrderByDescending(h => h.LastVisit)]; } }
    public int HistoryCount { get { lock (_lock) return _history.Count; } }

    /// <summary>Two addresses are the same page if they differ only by the part after "#".</summary>
    public static string Key(string url)
    {
        var hash = url.IndexOf('#');
        return (hash < 0 ? url : url[..hash]).TrimEnd('/');
    }

    // ---- Bookmarks ----

    public bool IsBookmarked(string url)
    {
        var key = Key(url);
        lock (_lock) return _bookmarks.Any(b => Key(b.Url) == key);
    }

    public Bookmark? Find(string url)
    {
        var key = Key(url);
        lock (_lock) return _bookmarks.FirstOrDefault(b => Key(b.Url) == key);
    }

    /// <summary>The bookmarks directly in a folder, in their order.</summary>
    public IReadOnlyList<Bookmark> BookmarksIn(string folder) { lock (_lock) return [.. _bookmarks.Where(b => b.Folder == folder)]; }

    /// <summary>The folders directly in a folder, by name.</summary>
    public IReadOnlyList<BookmarkFolder> FoldersIn(string parent)
    {
        lock (_lock) return [.. _folders.Where(f => f.Parent == parent).OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Where a folder is, for showing: "News / Tech" ("" for the top level).</summary>
    public string FolderPath(string id)
    {
        lock (_lock)
        {
            var names = new List<string>();
            for (var f = _folders.Find(x => x.Id == id); f is not null && names.Count < 32; f = _folders.Find(x => x.Id == f.Parent)) names.Insert(0, f.Title);
            return string.Join(" / ", names);
        }
    }

    /// <summary>Adds the bookmark, or removes it when it is already there. Returns true if it is now bookmarked.</summary>
    public bool ToggleBookmark(string url, string title, string folder = "")
    {
        var key = Key(url);
        bool now;
        lock (_lock)
        {
            var existing = _bookmarks.FindIndex(b => Key(b.Url) == key);
            if (existing >= 0) { _bookmarks.RemoveAt(existing); now = false; }
            else { _bookmarks.Add(new Bookmark(url, Clean(title, url), DateTime.Now) { Folder = KnownFolder(folder) }); now = true; }
        }
        Touched();
        return now;
    }

    /// <summary>Saves a page (or moves it, when it is saved already) into a folder.</summary>
    public void AddBookmark(string url, string title, string folder = "")
    {
        var key = Key(url);
        lock (_lock)
        {
            var at = _bookmarks.FindIndex(b => Key(b.Url) == key);
            if (at >= 0) _bookmarks[at] = _bookmarks[at] with { Folder = KnownFolder(folder) };
            else _bookmarks.Add(new Bookmark(url, Clean(title, url), DateTime.Now) { Folder = KnownFolder(folder) });
        }
        Touched();
    }

    /// <summary>Changes a bookmark's name, address and folder. False when it is not there, or the new address is saved already.</summary>
    public bool EditBookmark(string url, string newTitle, string newUrl, string folder)
    {
        var key = Key(url);
        var newKey = Key(newUrl);
        if (!newUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !newUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        lock (_lock)
        {
            var at = _bookmarks.FindIndex(b => Key(b.Url) == key);
            if (at < 0 || (newKey != key && _bookmarks.Any(b => Key(b.Url) == newKey))) return false;
            _bookmarks[at] = _bookmarks[at] with { Url = newUrl, Title = Clean(newTitle, newUrl), Folder = KnownFolder(folder) };
        }
        Touched();
        return true;
    }

    /// <summary>Puts a bookmark in a folder, before the bookmark at <paramref name="index"/> there (or at the end).</summary>
    public void MoveBookmark(string url, string folder, int index = int.MaxValue)
    {
        var key = Key(url);
        lock (_lock)
        {
            var at = _bookmarks.FindIndex(b => Key(b.Url) == key);
            if (at < 0) return;
            var moving = _bookmarks[at] with { Folder = KnownFolder(folder) };
            _bookmarks.RemoveAt(at);
            // The place in the whole list just before the index-th bookmark of that folder.
            var inFolder = 0;
            var to = _bookmarks.Count;
            for (var i = 0; i < _bookmarks.Count; i++)
                if (_bookmarks[i].Folder == moving.Folder && inFolder++ == index) { to = i; break; }
            _bookmarks.Insert(to, moving);
        }
        Touched();
    }

    public LibraryRemoval? RemoveBookmark(string url)
    {
        var key = Key(url);
        LibraryRemoval removal;
        lock (_lock)
        {
            var gone = new List<(int, Bookmark)>();
            for (var i = _bookmarks.Count - 1; i >= 0; i--)
                if (Key(_bookmarks[i].Url) == key) { gone.Insert(0, (i, _bookmarks[i])); _bookmarks.RemoveAt(i); }
            if (gone.Count == 0) return null;
            removal = new([], gone);
        }
        Touched();
        return removal;
    }

    // ---- Folders ----

    public BookmarkFolder AddFolder(string title, string parent = "")
    {
        BookmarkFolder f;
        lock (_lock)
        {
            f = new BookmarkFolder(Guid.NewGuid().ToString("N")[..12], CleanName(title), KnownFolder(parent), DateTime.Now);
            _folders.Add(f);
        }
        Touched();
        return f;
    }

    public void RenameFolder(string id, string title)
    {
        lock (_lock)
        {
            var at = _folders.FindIndex(f => f.Id == id);
            if (at < 0) return;
            _folders[at] = _folders[at] with { Title = CleanName(title) };
        }
        Touched();
    }

    /// <summary>Moves a folder into another. Refused (false) when that would put a folder inside itself.</summary>
    public bool MoveFolder(string id, string parent)
    {
        lock (_lock)
        {
            var at = _folders.FindIndex(f => f.Id == id);
            if (at < 0) return false;
            parent = KnownFolder(parent);
            for (var p = parent; p.Length > 0; p = _folders.Find(f => f.Id == p)?.Parent ?? "")
                if (p == id) return false;
            _folders[at] = _folders[at] with { Parent = parent };
        }
        Touched();
        return true;
    }

    /// <summary>Removes a folder with everything in it (its folders too). What went is returned, for "Undo".</summary>
    public LibraryRemoval? RemoveFolder(string id)
    {
        LibraryRemoval removal;
        lock (_lock)
        {
            if (!_folders.Any(f => f.Id == id)) return null;
            var ids = new HashSet<string> { id };
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var f in _folders) if (ids.Contains(f.Parent) && ids.Add(f.Id)) grew = true;
            }
            var folders = _folders.Where(f => ids.Contains(f.Id)).ToList();
            var marks = new List<(int, Bookmark)>();
            for (var i = 0; i < _bookmarks.Count; i++) if (ids.Contains(_bookmarks[i].Folder)) marks.Add((i, _bookmarks[i]));
            _folders.RemoveAll(f => ids.Contains(f.Id));
            _bookmarks.RemoveAll(b => ids.Contains(b.Folder));
            removal = new(folders, marks);
        }
        Touched();
        return removal;
    }

    /// <summary>Puts back what a removal took, in the places it had (bookmarks saved again since are not doubled).</summary>
    public void Restore(LibraryRemoval removal)
    {
        lock (_lock)
        {
            foreach (var f in removal.Folders) if (!_folders.Any(x => x.Id == f.Id)) _folders.Add(f);
            var known = _bookmarks.Select(b => Key(b.Url)).ToHashSet();
            foreach (var (at, b) in removal.Bookmarks.OrderBy(x => x.At))
                if (known.Add(Key(b.Url))) _bookmarks.Insert(Math.Min(at, _bookmarks.Count), b);
        }
        Touched();
    }

    private string KnownFolder(string id) => id.Length == 0 || _folders.Any(f => f.Id == id) ? id : "";
    private static string Clean(string title, string url) => string.IsNullOrWhiteSpace(title) ? url : title.Trim();
    private static string CleanName(string title)
    {
        var t = (title ?? "").Trim();
        if (t.Length == 0) t = "New folder";
        return t.Length > 80 ? t[..80] : t;
    }

    // ---- Bringing in what another browser had, and handing it out ----

    /// <summary>
    /// Adds bookmarks and history from elsewhere. Bookmarks keep their folders (made here when missing, joined when one of
    /// the same name is already in the same place). What is already here is kept (history takes the larger count and the
    /// later date).
    /// </summary>
    public (int Bookmarks, int History) Import(IEnumerable<Bookmark> bookmarks, IEnumerable<HistoryEntry> history)
    {
        int addedBookmarks = 0, addedHistory = 0;
        lock (_lock)
        {
            var known = _bookmarks.Select(b => Key(b.Url)).ToHashSet();
            foreach (var b in bookmarks)
            {
                if (!known.Add(Key(b.Url))) continue;
                var folder = KnownFolder(b.Folder);
                foreach (var name in b.Path ?? [])
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var clean = CleanName(name);
                    var existing = _folders.Find(f => f.Parent == folder && string.Equals(f.Title, clean, StringComparison.CurrentCultureIgnoreCase));
                    if (existing is null) { existing = new BookmarkFolder(Guid.NewGuid().ToString("N")[..12], clean, folder, DateTime.Now); _folders.Add(existing); }
                    folder = existing.Id;
                }
                _bookmarks.Add(b with { Folder = folder, Path = null, Title = Clean(b.Title, b.Url) });
                addedBookmarks++;
            }

            var index = new Dictionary<string, int>();
            for (var i = 0; i < _history.Count; i++) index[Key(_history[i].Url)] = i;
            foreach (var h in history)
            {
                var key = Key(h.Url);
                if (index.TryGetValue(key, out var at))
                    _history[at] = _history[at] with { Visits = Math.Max(_history[at].Visits, h.Visits), LastVisit = h.LastVisit > _history[at].LastVisit ? h.LastVisit : _history[at].LastVisit };
                else { index[key] = _history.Count; _history.Add(h); addedHistory++; }
            }
            if (_history.Count > HistoryLimit) _history = [.. _history.OrderByDescending(h => h.LastVisit).Take(HistoryLimit)];
        }
        if (addedBookmarks + addedHistory > 0) Touched();
        return (addedBookmarks, addedHistory);
    }

    /// <summary>All bookmarks as a bookmarks.html file, which every browser can import.</summary>
    public string ExportBookmarks()
    {
        lock (_lock) return BookmarksFile.Write(_folders, _bookmarks);
    }

    // ---- History ----

    public void Visit(string url, string title, DateTime? at = null)
    {
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var key = Key(url);
        lock (_lock)
        {
            var i = _history.FindIndex(h => Key(h.Url) == key);
            if (i >= 0) _history[i] = _history[i] with { Title = string.IsNullOrWhiteSpace(title) ? _history[i].Title : title, LastVisit = at is { } when && when < _history[i].LastVisit ? _history[i].LastVisit : at ?? DateTime.Now, Visits = _history[i].Visits + 1 };
            else _history.Add(new HistoryEntry(url, string.IsNullOrWhiteSpace(title) ? url : title, at ?? DateTime.Now, 1));
            if (_history.Count > HistoryLimit) { var oldest = 0; for (var j = 1; j < _history.Count; j++) if (_history[j].LastVisit < _history[oldest].LastVisit) oldest = j; _history.RemoveAt(oldest); } // one visit adds at most one entry: drop the oldest, no sorting on every page
        }
        Touched();
    }

    /// <summary>A page's title often arrives after the page itself.</summary>
    public void UpdateTitle(string url, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        var key = Key(url);
        lock (_lock)
        {
            var i = _history.FindIndex(h => Key(h.Url) == key);
            if (i < 0) return;
            _history[i] = _history[i] with { Title = title };
        }
        Touched();
    }

    public void RemoveHistory(string url)
    {
        var key = Key(url);
        lock (_lock) _history.RemoveAll(h => Key(h.Url) == key);
        RewriteVisits(v => Key(v.Url) != key);
        Touched();
    }

    /// <summary>Forgets the pages visited since a moment ("the last hour", "today"). Returns how many went.</summary>
    public int RemoveHistorySince(DateTime since)
    {
        int n;
        lock (_lock) n = _history.RemoveAll(h => h.LastVisit >= since);
        RewriteVisits(v => v.At < since);
        if (n > 0) Touched();
        return n;
    }

    /// <summary>Forgets every page of one site (its subdomains too: "example.com" takes "www.example.com"). Returns how many went.</summary>
    public int RemoveHistoryOfSite(string host)
    {
        host = host.Trim().ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        if (host.Length == 0) return 0;
        bool Of(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
        int n;
        lock (_lock) n = _history.RemoveAll(h => Of(h.Url));
        RewriteVisits(v => !Of(v.Url));
        if (n > 0) Touched();
        return n;
    }

    /// <summary>
    /// Forgets some visits of the timeline (a sitting: <paramref name="which"/> picks them). A page with no visit left in the
    /// timeline leaves the list of pages too. Returns the visits that went (to put back with <see cref="PutBackVisits"/>).
    /// </summary>
    public List<VisitEntry> RemoveVisits(Func<VisitEntry, bool> which)
    {
        if (VisitsPath is null) return [];
        List<VisitEntry> gone, left;
        lock (_visitLock)
        {
            var all = ReadVisits().ToList();
            gone = all.Where(which).ToList();
            left = all.Where(v => !which(v)).ToList();
        }
        if (gone.Count == 0) return gone;
        RewriteVisits(v => !which(v));
        var still = left.Select(v => Key(v.Url)).ToHashSet();
        var keys = gone.Select(v => Key(v.Url)).Where(k => !still.Contains(k)).ToHashSet();
        lock (_lock) _history.RemoveAll(h => keys.Contains(Key(h.Url)));
        Touched();
        return gone;
    }

    /// <summary>Undoes <see cref="RemoveVisits"/>: the visits come back to the timeline, and their pages to the list.</summary>
    public void PutBackVisits(IEnumerable<VisitEntry> visits)
    {
        foreach (var v in visits.OrderBy(v => v.At))
        {
            Visit(v.Url, v.Title, v.At);
            LogVisit(v.Url, v.Title, v.How, v.Tab, v.At);
        }
    }

    public void ClearHistory()
    {
        lock (_lock) _history.Clear();
        RewriteVisits(_ => false);
        Touched();
    }

    // ---- The timeline: every visit, kept 90 days ----

    /// <summary>How long single visits are kept by default (the list of pages above keeps each page for longer).</summary>
    public static readonly TimeSpan VisitsKept = TimeSpan.FromDays(90);
    /// <summary>How long single visits are kept here (Settings, "Keep visits for": 30 days, 90 days or a year).</summary>
    public TimeSpan KeepVisits { get; set; } = VisitsKept;
    private readonly object _visitLock = new();
    private string? VisitsPath => _folder is null ? null : System.IO.Path.Combine(_folder, Vault.NameFor("visits.log", _vault));
    private string HistoryName => Vault.NameFor("history.json", _vault);

    /// <summary>
    /// Adds a visit to the timeline: one line at the end of visits.log, each line locked on its own by the profile's vault
    /// (adding never rewrites the file). Written off the caller's thread.
    /// </summary>
    public void LogVisit(string url, string title, string how, string tab, DateTime? at = null)
    {
        if (VisitsPath is not { } path || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var entry = new VisitEntry(url, title.Length > 300 ? title[..300] : title, at ?? DateTime.Now, how, tab);
        _ = Task.Run(() =>
        {
            lock (_visitLock)
            {
                try
                {
                    Directory.CreateDirectory(_folder!);
                    File.AppendAllText(path, Line(entry) + "\n");
                }
                catch { /* the timeline is a convenience: the page list above still has it */ }
            }
        });
    }

    /// <summary>The visits from <paramref name="since"/> on, oldest first (a line that cannot be read is left out).</summary>
    public List<VisitEntry> Visits(DateTime since)
    {
        lock (_visitLock) return [.. ReadVisits().Where(v => v.At >= since).OrderBy(v => v.At)];
    }

    /// <summary>Keeps only the visits <paramref name="keep"/> says, and those of the last 90 days (the file written again, whole).</summary>
    private void RewriteVisits(Func<VisitEntry, bool> keep)
    {
        if (VisitsPath is not { } path) return;
        lock (_visitLock)
        {
            try
            {
                if (!File.Exists(path)) return;
                var cut = DateTime.Now - KeepVisits;
                var kept = ReadVisits().Where(v => v.At >= cut && keep(v)).ToList();
                if (kept.Count == 0) { File.Delete(path); return; }
                Vault.WriteBytes(path, System.Text.Encoding.UTF8.GetBytes(string.Concat(kept.Select(v => Line(v) + "\n"))));
            }
            catch { /* next time */ }
        }
    }

    /// <summary>Once in a while (at start): visits older than <see cref="KeepVisits"/> go.</summary>
    public void TrimVisits() => TrimVisits(force: false);

    /// <summary>The same, now (<paramref name="force"/>: "Keep visits for" was made shorter).</summary>
    public void TrimVisits(bool force)
    {
        if (VisitsPath is not { } path) return;
        try { if (!File.Exists(path) || !force && File.GetCreationTime(path) > DateTime.Now.AddDays(-30) && new FileInfo(path).Length < 8_000_000) return; } catch { return; }
        RewriteVisits(_ => true);
        try { File.SetCreationTime(path, DateTime.Now); } catch { /* next start tries again */ }
    }

    private string Line(VisitEntry v)
    {
        var json = JsonSerializer.Serialize(v, LibraryJson.Default.VisitEntry);
        return _vault is null ? json : Convert.ToBase64String(_vault.Lock(json));
    }

    private IEnumerable<VisitEntry> ReadVisits()
    {
        if (VisitsPath is not { } path) yield break;
        if (Vault.PlainStandIn(path) is { } plain) path = plain; // not moved to its vault name yet
        if (!File.Exists(path)) yield break;
        string[] lines;
        try { lines = File.ReadAllLines(path); } catch { yield break; }
        foreach (var line in lines)
        {
            if (line.Length == 0) continue;
            VisitEntry? v = null;
            try
            {
                var json = line[0] == '{' ? line : _vault?.Unlock(Convert.FromBase64String(line));
                if (json is not null) v = JsonSerializer.Deserialize(json, LibraryJson.Default.VisitEntry);
            }
            catch { /* a damaged line (a power cut mid-write): the others still count */ }
            if (v is not null) yield return v;
        }
    }

    /// <summary>The start of a range people pick when clearing ("last hour", "today", ...); null is everything.</summary>
    public static DateTime? RangeStart(string range, DateTime now) => range switch
    {
        "hour" => now.AddHours(-1),
        "today" => now.Date,
        "day" => now.AddDays(-1),
        "week" => now.AddDays(-7),
        "month" => now.AddDays(-28),
        _ => null,
    };

    // ---- Finding things ----

    /// <summary>Bookmarks and visited pages that contain every word typed, best first.</summary>
    public IReadOnlyList<Suggestion> Search(string query, int limit = 6)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(w => w.ToLowerInvariant()).ToArray();
        if (words.Length == 0) return [];
        lock (_lock)
        {
            // A word of one or two letters counts only at the start of a word ("da" finds datanodes.to and "Daily news", not a
            // video whose address or title merely has "da" inside it); longer words count anywhere.
            bool Hits(string url, string title) => words.All(w => w.Length >= 3
                ? url.Contains(w, StringComparison.OrdinalIgnoreCase) || title.Contains(w, StringComparison.OrdinalIgnoreCase)
                : StartsAWord(url, w) || StartsAWord(title, w));
            var now = DateTime.Now;
            double Rank(string url, string title, int visits, DateTime when, bool bookmark)
            {
                var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;
                // Frecency (how often, weighted by how lately), then what was typed: the start of a site's name counts most.
                var score = Frecency.Score(visits, when, now) + (bookmark ? 200 : 0); // a bookmark counts like a few more visits
                if (host.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) || host.StartsWith("www." + words[0], StringComparison.OrdinalIgnoreCase))
                {
                    score += 150;
                    if (u is not null && u.AbsolutePath.Length <= 1 && u.Query.Length == 0) score += 40; // the site itself before its pages
                }
                if (title.StartsWith(words[0], StringComparison.OrdinalIgnoreCase)) score += 40;
                return score;
            }
            var found = new Dictionary<string, (Suggestion S, double Score)>();
            foreach (var b in _bookmarks.Where(b => Hits(b.Url, b.Title)))
                found[Key(b.Url)] = (new Suggestion(b.Url, b.Title, true), Rank(b.Url, b.Title, 0, b.AddedAt, true));
            foreach (var h in _history.Where(h => Hits(h.Url, h.Title)))
            {
                var k = Key(h.Url);
                var score = Rank(h.Url, h.Title, h.Visits, h.LastVisit, found.ContainsKey(k));
                if (!found.TryGetValue(k, out var old) || score > old.Score)
                    found[k] = (new Suggestion(h.Url, h.Title, found.ContainsKey(k) || old.S?.IsBookmark == true), score);
            }
            return [.. found.Values.OrderByDescending(v => v.Score).Take(limit).Select(v => v.S)];
        }
    }

    /// <summary>Whether <paramref name="word"/> appears in <paramref name="text"/> at the start of a word (not after a letter or digit).</summary>
    internal static bool StartsAWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
            if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        return false;
    }

    /// <summary>
    /// Each site's use from history, all its pages together: total visits and frecency ("www." does not count). One pass
    /// over history; callers keep the answer for a while.
    /// </summary>
    public Dictionary<string, (int Visits, double Score)> SiteUse(DateTime now)
    {
        var sites = new Dictionary<string, (int Visits, double Score)>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
            foreach (var h in _history)
            {
                if (Frecency.SiteOf(h.Url) is not { Length: > 0 } site) continue;
                var (v, sc) = sites.GetValueOrDefault(site);
                sites[site] = (v + h.Visits, sc + Frecency.Score(h.Visits, h.LastVisit, now));
            }
        return sites;
    }

    // ---- Saving ----

    private void Touched()
    {
        _dirty = true;
        _saver.Change(1000, Timeout.Infinite); // save a second after the last change
        Changed?.Invoke();
    }

    private List<T> Read<T>(string name, System.Text.Json.Serialization.Metadata.JsonTypeInfo<List<T>> info, Vault? vault = null)
    {
        // A damaged file starts empty rather than stopping the browser, but is kept aside first (SafeFile): the empty list
        // saved at the next change must not be the end of the bookmarks.
        return SafeFile.Read(System.IO.Path.Combine(_folder!, name), t => JsonSerializer.Deserialize(t, info), () => [], vault);
    }

    public void Flush()
    {
        if (_folder is null || !_dirty) return;
        // Copies under the lock (quick: the entries are records, never changed in place), the writing out outside it, so
        // the window (which asks the library things all the time) never waits for a long history to be saved.
        List<Bookmark> bookmarks; List<BookmarkFolder> folders; List<HistoryEntry> history;
        lock (_lock)
        {
            _dirty = false;
            bookmarks = [.. _bookmarks];
            folders = [.. _folders];
            history = [.. _history];
        }
        var b = JsonSerializer.Serialize(bookmarks, LibraryJson.Default.ListBookmark);
        var f = JsonSerializer.Serialize(folders, LibraryJson.Default.ListBookmarkFolder);
        var h = JsonSerializer.Serialize(history, LibraryJson.Default.ListHistoryEntry);
        try
        {
            Directory.CreateDirectory(_folder);
            Write("bookmarks.json", b);
            Write("bookmark-folders.json", f);
            Write(HistoryName, h, _vault);
        }
        catch { /* try again on the next change */ _dirty = true; }
    }

    private void Write(string name, string text, Vault? vault = null) => SafeFile.Write(System.IO.Path.Combine(_folder!, name), text, vault);

    public void Dispose()
    {
        _saver.Dispose();
        Flush();
    }
}

/// <summary>The library's files read and written with code made when Vireo is built (fast to open, no reflection).</summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(List<Bookmark>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<BookmarkFolder>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<HistoryEntry>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(VisitEntry))]
internal sealed partial class LibraryJson : System.Text.Json.Serialization.JsonSerializerContext;
