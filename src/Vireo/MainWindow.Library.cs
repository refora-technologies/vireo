using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Web.WebView2.Core;
using Vireo.Controls;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Bookmarks, history, suggestions under the address bar, and finding text in a page.
public partial class MainWindow
{
    private Library _library = new(null);
    private List<Suggestion> _suggestions = [];
    private int _suggestIndex = -1;
    private bool _suggesting = true;
    private CancellationTokenSource? _suggestCts;
    /// <summary>Lets the self-test stand in for the search engine.</summary>
    internal Func<string, CancellationToken, Task<List<string>>>? SuggestSource;
    private static readonly HttpClient SuggestHttp = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(2), AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(2) };

    public Library Library => _library;

    private void StartLibrary(string folder)
    {
        _library = _private ? new Library(null) : (Profile.Library ??= new Library(Path.Combine(folder, "library"), Profile.Vault));
        if (!_private)
        {
            var lib = _library;
            lib.KeepVisits = TimeSpan.FromDays(_settings.KeepVisitsDays is 30 or 365 ? _settings.KeepVisitsDays : 90);
            _ = Task.Run(lib.TrimVisits); // visits older than that go (a quick look, most times)
        }
        void Changed() => Dispatcher.BeginInvoke(() => { UpdateBookmarkButton(); UpdateBookmarksBar(); });
        _library.Changed += Changed;
        Closed += (_, _) => { _library.Changed -= Changed; if (_private) _library.Dispose(); };
    }

    internal void ShowHistory() => ShowLibrary(history: true);
    internal void ShowBookmarks() => ShowLibrary(history: false);

    private string _libraryQuery = "";
    private bool _libraryWatching;

    /// <summary>
    /// The History and Bookmarks panels: a search box above a list (grouped by day for history); a click opens a page, the
    /// cross on hover removes it, a right-click on a visit offers removing it or its whole site. History has Clear at the top.
    /// </summary>
    private void ShowLibrary(bool history)
    {
        _libraryQuery = "";
        _historyDays = 7;
        _historyPick = null;
        _historyPicked.Clear();
        _historyRenaming = null;
        var title = history ? "History" : "Bookmarks";
        OpenPanel(title, ui => LibraryPanelBody(ui, history));
        if (_libraryWatching) return;
        // The list follows the library while its panel is open (a visit, a bookmark added elsewhere).
        _libraryWatching = true;
        void Changed() => Dispatcher.BeginInvoke(() =>
        {
            if (IsDrawerShowing("History")) RedrawPanel("History", "list");
            else if (IsDrawerShowing("Bookmarks")) RedrawPanel("Bookmarks", "list");
        });
        var lib = _library;
        lib.Changed += Changed;
        Closed += (_, _) => lib.Changed -= Changed;
    }

    private IEnumerable<UiNode?> LibraryPanelBody(Ui ui, bool history)
    {
        var title = history ? "History" : "Bookmarks";
        var search = ui.Search(history ? "Search history" : "Search bookmarks", _libraryQuery, q => { _libraryQuery = q; RedrawPanel(title, "list"); }, focus: true);
        // Clear, always at the top: how far back (the choice in its list is the confirmation; bookmarks stay).
        var clear = history ? ui.MenuButton("Clear",
        [
            ("Clear the last hour", () => ClearHistorySince(DateTime.Now.AddHours(-1))),
            ("Clear today", () => ClearHistorySince(DateTime.Today)),
            ("Clear the last 7 days", () => ClearHistorySince(DateTime.Now.AddDays(-7))),
            ("Clear the last 4 weeks", () => ClearHistorySince(DateTime.Now.AddDays(-28))),
            ("Clear all history", () => { _library.ClearHistory(); BlockDays.Clear(); ForgetClosedSince(null); }),
        ], hint: "Clear history from a time you choose").With("h", 40).Margin(8, 0, 0, 0) : null;
        yield return ui.Columns(history ? "minmax(0, 1fr) auto" : "minmax(0, 1fr)", search, clear).Margin(12, 0, 12, 8);
        yield return ui.Slot("list", u => LibraryList(u, history));
    }

    /// <summary>The group a visit is under: Today, Yesterday, the days of this week by name, then whole months.</summary>
    private static string LibraryDay(DateTime t)
    {
        var today = DateTime.Now.Date;
        if (t.Date == today) return "Today";
        if (t.Date == today.AddDays(-1)) return "Yesterday";
        if (t.Date > today.AddDays(-7)) return t.ToString("dddd, d MMMM");
        return t.ToString("MMMM yyyy");
    }

    private UiNode LibraryList(Ui ui, bool history)
    {
        var lib = _library;
        var query = _libraryQuery.Trim();
        if (history && query.Length == 0) return HistoryHome(ui);
        var visits = new Dictionary<string, int>();
        if (history) foreach (var h in lib.History) visits[h.Url] = h.Visits;
        var rows = new List<(string Url, string Title, DateTime? When)>();
        if (query.Length > 0)
        {
            rows.AddRange(lib.Search(query, 80).Select(h => (h.Url, h.Title, (DateTime?)null)));
            if (!history) rows = rows.Where(r => lib.IsBookmarked(r.Url)).ToList();
        }
        else if (history) rows.AddRange(lib.History.Take(800).Select(h => (h.Url, h.Title, (DateTime?)h.LastVisit)));
        else rows.AddRange(lib.Bookmarks.Select(b => (b.Url, b.Title, (DateTime?)b.AddedAt)));

        if (rows.Count == 0)
            return ui.List(history
                ? ui.Empty(0xE81C, query.Length > 0 ? "No matches" : "No history yet", query.Length > 0 ? "Try different words." : "Pages you visit show up here. Private windows leave nothing.")
                : ui.Empty(0xE734, query.Length > 0 ? "No matches" : "No bookmarks yet", query.Length > 0 ? "Try different words." : "Press the star in the address bar (Ctrl+D) to keep a page.")).Padding(10, 0, 10, 20);

        var list = new List<UiNode>();
        string? day = null;
        foreach (var (url, title, when) in rows)
        {
            if (history && when is { } w && query.Length == 0 && LibraryDay(w) != day)
            {
                day = LibraryDay(w);
                list.Add(ui.Text(day, 13, 600, "Text2").Margin(10, 20, 0, 6));
            }
            var u = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed : null;
            var host = u is not null ? u.Authority + (u.PathAndQuery.Length > 1 ? u.PathAndQuery : "") : url;
            // The site, not the whole address (that is in the row's tip), as in the Classic layout.
            var site = u is not null && u.Host.Length > 0 ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : host;
            var count = history && when is not null && visits.TryGetValue(url, out var v) ? v : 0;
            string? time = history && when is { } t ? (t.Date > DateTime.Now.Date.AddDays(-7) ? t.ToString("HH:mm") : t.ToString("d MMM HH:mm")) : null;
            var target = url;
            List<(string, Action)>? menu = history && u is not null && u.Host.Length > 0
                ? [("Remove from history", () => lib.RemoveHistory(target)), ($"Remove everything from {u.Host.Replace("www.", "")}", () => lib.RemoveHistoryOfSite(u.Host))]
                : null;
            list.Add(ui.Entry(url, string.IsNullOrWhiteSpace(title) ? host : title, site + (count > 1 ? $" \u00b7 {count} visits" : ""),
                () => OpenInActive(target), () => { if (history) lib.RemoveHistory(target); else lib.RemoveBookmark(target); }, time, menu));
        }
        return ui.List(list).Padding(10, 0, 10, 20);
    }

    private void OpenInActive(string url)
    {
        if (Active is { } tab) Navigate(tab, url);
        else _ = OpenTabAsync(url);
    }

    internal void BookmarkActive()
    {
        if (Active is not { IsStartPage: false } tab || string.IsNullOrEmpty(tab.Url) || !tab.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        var added = _library.ToggleBookmark(tab.Url, tab.Title);
        Shell.Post("pop", new { id = "bookmark" }); // a droplet landing
        ShowToast(added ? "Bookmarked" : "Bookmark removed", tab.DisplayTitle, added ? ShowBookmarks : null);
    }

    private void UpdateBookmarkButton()
    {
        var url = Active?.Url ?? "";
        var on = url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && _library.IsBookmarked(url);
        _bar.Bookmarked = on;
        _bar.BookmarkTip = Shortcuts.Tip(on ? "Remove bookmark" : "Bookmark this page", "bookmark");
        QueueToolbar();
    }

    /// <summary>History from a time on goes, with what was closed and the earlier sessions kept since then.</summary>
    private void ClearHistorySince(DateTime since)
    {
        _library.RemoveHistorySince(since);
        ForgetClosedSince(since);
    }

    /// <summary>Remembers a page once it has loaded.</summary>
    private void RecordVisit(BrowserTab tab, CoreWebView2 core)
    {
        if (_private || tab.IsStartPage || IsSettingsUrl(core.Source) || IsReaderUrl(core.Source) || !core.Source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
        using var _crumb = Breadcrumbs.Scope("history");
        _library.Visit(core.Source, core.DocumentTitle);
        _library.LogVisit(core.Source, core.DocumentTitle, tab.How, tab.Id.ToString("N")[..8]);
        LearnHabit(tab, core.Source, core.DocumentTitle);
        MaybeOfferApp(tab, core.Source);
    }

    // ---- Suggestions under the address bar ----

    private string GetEngineName() => SearchEngines.For(_settings.SearchTemplate, _settings)?.Name ?? "Search";

    private async Task<List<string>> FetchEngineSuggestionsAsync(string query, CancellationToken ct)
    {
        var url = SearchEngines.SuggestUrl(_settings.SearchTemplate, query);
        if (url is null) return [];
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130.0.0.0");
            using var res = await SuggestHttp.SendAsync(req, ct);
            return res.IsSuccessStatusCode ? SearchEngines.ParseSuggestions(await res.Content.ReadAsStringAsync(ct)) : [];
        }
        catch { return []; }
    }

    private void UpdateSuggestions()
    {
        if (_inlineFilling) return; // Vireo finishing a site's name is not typing
        _inlineTyped = null;
        if (!_suggesting || (!Address.IsKeyboardFocused && !SelfTesting)) { CloseSuggestions(); return; }
        var text = Address.Text.Trim();
        if (text.Length == 0) { CloseSuggestions(); return; }

        _suggestCts?.Cancel();
        _suggestCts = new CancellationTokenSource();
        var ct = _suggestCts.Token;

        // The list is drawn at once from what is known (what was typed, a sum, a keyword search), again when your own pages
        // are found, and again when the engine's ideas come. Each time it is arranged by the same rules (ArrangeSuggestions).
        List<Suggestion> mine = [];
        List<string> ideas = [];
        void Draw() { ArrangeSuggestions(text, mine, ideas); RenderSuggestions(); }
        Draw();
        // Your own pages: searched off the window's thread (history can hold 20,000 pages), shown as soon as they are found.
        var localTask = Task.Run(() => _library.Search(text, 6).ToList(), ct);
        _ = Task.Run(async () =>
        {
            try
            {
                var found = await localTask;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested || (!Address.IsKeyboardFocused && !SelfTesting) || QueryText() != text) return;
                    mine = found;
                    if (SumSuggestion(text) is null) TryInlineComplete(text, mine); // first: the list leads with the site it finishes
                    Draw();
                });
            }
            catch { /* typed on: a newer search took over */ }
        }, ct);

        if (_settings.SearchSuggestions && !_private && text.Length >= 2 && !text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(90, ct);
                    var engineQueries = await (SuggestSource?.Invoke(text, ct) ?? FetchEngineSuggestionsAsync(text, ct));
                    if (ct.IsCancellationRequested || engineQueries.Count == 0) return;
                    try { await localTask; } catch { return; }
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested || (!Address.IsKeyboardFocused && !SelfTesting) || QueryText() != text) return;
                        ideas = engineQueries;
                        Draw();
                    });
                }
                catch { }
            }, ct);
        }
    }

    private bool _suggestShown;
    /// <summary>The row Enter takes when none was chosen with the arrows or the pointer: lit from the start.</summary>
    private int _suggestEnter = -1;
    /// <summary>Per row: the caption over it (the engine's name, over its searches) and whether a fine line comes before it.</summary>
    private string?[] _suggestCaps = [];
    private bool[] _suggestSeps = [];
    /// <summary>What the box's left mark shows while the list is open: what Enter will do.</summary>
    private object? _suggestMark;

    /// <summary>
    /// The list's order (the address box mockup, 2026-12):
    /// a sum's answer first; a keyword search ("w fjord") first under its engine's name; the site Vireo finished in the box
    /// first, with what was typed as a search right under it; words that read as a search first, with the engine's ideas;
    /// an address or a file typed in full first as "Go". What was typed, as a search, is always in the top two. One row per
    /// page (its best reason on its right: open tab, then bookmark); apps only when their name starts with what was typed;
    /// eight rows at most.
    /// </summary>
    private void ArrangeSuggestions(string text, List<Suggestion> mine, List<string> ideas)
    {
        var rows = new List<Suggestion>();
        var caps = new List<string?>();
        var seps = new List<bool>();
        string? cap = null;
        var sep = false;
        void Cap(string name) => cap = name;
        void Sep() { if (rows.Count > 0) sep = true; }
        void Add(Suggestion s)
        {
            if (rows.Count >= 8 || rows.Any(r => r.IsSearch == s.IsSearch && r.Answer is null && r.Url == s.Url)) return;
            rows.Add(s); caps.Add(cap); seps.Add(sep && cap is null);
            cap = null; sep = false;
        }
        var engine = GetEngineName();
        Suggestion SearchFor(string q) => new(string.Format(_settings.SearchTemplate, Uri.EscapeDataString(q)), q, false, IsSearch: true);
        var pages = MarkOpenTabs([.. mine.Where(s => !s.IsSearch)]);
        var app = AppSuggestion(text);
        // The engine's ideas, as searches (an idea that is a web address is the engine's guess at a site: your own pages say that better).
        var ideaRows = ideas.Where(q => !q.Equals(text, StringComparison.OrdinalIgnoreCase) && !q.Contains("://") && !q.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            .Select(SearchFor).ToList();
        void Pages(int most, Suggestion? skip = null)
        {
            foreach (var p in pages.Where(p => skip is null || TabSense.PageKey(p.Url) != TabSense.PageKey(skip.Url)).Take(most)) Add(p);
            if (app is not null && !pages.Any(p => TabSense.PageKey(p.Url) == TabSense.PageKey(app.Url))) Add(app);
        }
        var enter = 0;
        object mark;

        var resolved = UrlInput.Resolve(text, _settings.SearchTemplate);
        var searchStart = _settings.SearchTemplate[.._settings.SearchTemplate.IndexOf("{0}", StringComparison.Ordinal)];
        var isSearch = resolved is null || resolved.StartsWith(searchStart, StringComparison.OrdinalIgnoreCase);
        var finished = _inlineTyped is { } typedPart && typedPart.Trim() == text && Address.Text.Length > typedPart.Length
            && Address.Text.StartsWith(typedPart, StringComparison.Ordinal) ? Address.Text.Trim() : null;

        if (SumSuggestion(text) is { } sum)
        {
            Add(sum);
            Cap(engine); Add(SearchFor(text));
            mark = new { glyph = "\uE8EF" };
        }
        else if (SearchEngines.KeywordOf(text, _settings) is { } kw)
        {
            var url = SearchEngines.Resolve(text, _settings)!;
            Cap(kw.Engine.Name); Add(new Suggestion(url, kw.Query, false, IsSearch: true, Engine: kw.Engine.Name));
            Sep(); Pages(3);
            mark = MarkFor(url, "\uE721");
        }
        else if (finished is not null)
        {
            // The site Vireo finished in the box: its front page, named as people know it.
            var host = finished.ToLowerInvariant();
            var root = pages.FirstOrDefault(p => Uri.TryCreate(p.Url, UriKind.Absolute, out var u) && u.Authority.Equals(host, StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.Length <= 1 && u.Query.Length == 0);
            var front = root ?? new Suggestion(UrlInput.Resolve(finished, _settings.SearchTemplate) ?? "https://" + host + "/",
                pages.FirstOrDefault(p => Uri.TryCreate(p.Url, UriKind.Absolute, out var u) && u.Authority.Equals(host, StringComparison.OrdinalIgnoreCase)) is { } any
                    ? Habits.ShortName(any.Title, host) : host.Replace("www.", ""), false);
            front = MarkOpenTabs([front])[0];
            Add(front);
            Cap(engine); Add(SearchFor(text));
            Sep(); Pages(3, front);
            Sep(); foreach (var i in ideaRows.Take(2)) Add(i);
            mark = MarkFor(front.Url, "\uE774");
        }
        else if (isSearch)
        {
            Cap(engine); Add(SearchFor(text));
            foreach (var i in ideaRows.Take(3)) Add(i);
            Sep(); Pages(3);
            mark = MarkFor(_settings.SearchTemplate, "\uE721");
        }
        else
        {
            // An address or a file typed in full: Enter goes there.
            var file = resolved!.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            Add(new Suggestion(resolved, file ? "Open file" : text, false, Go: true));
            Pages(3);
            Cap(engine); Add(SearchFor(text));
            mark = new { glyph = file ? "\uE8A5" : "\uE72A" };
        }
        _suggestions = rows;
        _suggestCaps = [.. caps];
        _suggestSeps = [.. seps];
        _suggestEnter = rows.Count > 0 ? enter : -1;
        _suggestMark = mark;
    }

    /// <summary>The box's left mark: the site's (or the engine's) icon when Vireo has it, else a glyph.</summary>
    private static object MarkFor(string url, string glyph) =>
        SiteIcons.For(url.Replace("{0}", "")) is { } icon ? new { img = IconUrl(icon), glyph } : new { img = (string?)null, glyph };

    /// <summary>The list under the address box, drawn by the interface (Shell/toolbar.js) from what is sent here.</summary>
    private void RenderSuggestions()
    {
        if (_suggestions.Count == 0) { HideSuggestions(); return; }
        _suggestIndex = -1;
        var typed = QueryText();
        Shell.Post("suggest", new
        {
            items = _suggestions.Select((s, i) => SuggestionItem(s, i)).ToArray(),
            sel = _suggestEnter, typed, mark = _suggestMark, reduced = Motion.Reduced,
        });
        _suggestShown = true;
    }

    private object SuggestionItem(Suggestion s, int i)
    {
        var cap = i < _suggestCaps.Length ? _suggestCaps[i] : null;
        var sep = i < _suggestSeps.Length && _suggestSeps[i];
        if (s.Answer is not null)
            return new { kind = "sum", title = s.Title, detail = System.Text.RegularExpressions.Regex.Replace(QueryText(), @"\s*([*x×/+^÷-])\s*", m => " " + (m.Groups[1].Value is "*" or "x" ? "×" : m.Groups[1].Value) + " ").Trim(), cap, sep };
        if (s.IsSearch)
            return new { kind = "search", title = s.Title, cap, sep };
        if (s.Go)
        {
            var file = s.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            var path = file && Uri.TryCreate(s.Url, UriKind.Absolute, out var fu) ? fu.LocalPath : null;
            return new { kind = "go", title = s.Title, detail = path ?? "Go to this address", glyph = file ? "\uE8A5" : "\uE72A", cap, sep };
        }
        // A page: its title, then its site (Text2) and the rest of its address (Text3); its best reason on its right.
        var host = ""; var rest = s.Url;
        if (Uri.TryCreate(s.Url, UriKind.Absolute, out var u))
        {
            host = (u.IsDefaultPort ? u.Host : u.Authority);
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            rest = (u.PathAndQuery == "/" ? "" : u.PathAndQuery).TrimEnd('/');
        }
        var tag = s.AppId is not null ? "app" : s.OpenTab ? "tab" : s.IsBookmark ? "star" : null;
        string? img = null;
        if (s.AppId is { } appId && Controls.PrismWidget.CatalogIcon(appId) is { } appIcon)
            img = IconUrl(new System.Windows.Media.Imaging.BitmapImage(new Uri(appIcon)));
        else if (s.AppId is null && SiteIcons.For(s.Url) is { } site) img = IconUrl(site);
        return new { kind = "page", title = s.Title.Length > 0 ? s.Title : host, host, path = rest, tag, img, forget = tag is null, cap, sep };
    }

    private void Highlight(int index)
    {
        _suggestIndex = index;
        Shell.Post("suggest-sel", new { sel = index });
    }

    /// <summary>The interface's row under the pointer (it lights it itself; Enter then picks it).</summary>
    private void OnSuggestionHovered(int index) => _suggestIndex = index >= 0 && index < _suggestions.Count ? index : -1;

    /// <summary>A row clicked.</summary>
    private void OnSuggestionPicked(int index, ModifierKeys mods)
    {
        if (index < 0 || index >= _suggestions.Count) return;
        _suggesting = false;
        PickSuggestion(_suggestions[index]);
        _suggesting = true;
    }

    /// <summary>The small x on a page from history: forget it (as Shift+Delete does on the lit row).</summary>
    private void OnSuggestionForgotten(int index)
    {
        if (index < 0 || index >= _suggestions.Count || _suggestions[index] is not { IsSearch: false, AppId: null, Answer: null, Go: false } s) return;
        _library.RemoveHistory(s.Url);
        UpdateSuggestions();
    }

    /// <summary>Closes the list and stops any request for ideas that is still on its way.</summary>
    private void CloseSuggestions()
    {
        _suggestCts?.Cancel();
        HideSuggestions();
    }

    /// <summary>Closes the list only. (The request for the engine's ideas must survive this: it is what fills the list again.)</summary>
    private void HideSuggestions()
    {
        if (_suggestShown) { _suggestShown = false; Shell.Post("suggest", new { items = Array.Empty<object>() }); }
        _suggestIndex = -1;
    }

    /// <summary>Arrow keys move through suggestions; Enter on a highlighted one opens it. Returns true when the key was used.</summary>
    private bool SuggestionKey(Key key)
    {
        if (!_suggestShown || _suggestions.Count == 0) return false;
        // The arrows start from the lit row (Enter's), so the first Down goes to the row under it.
        var at = _suggestIndex >= 0 ? _suggestIndex : _suggestEnter;
        switch (key)
        {
            case Key.Down: Highlight((at + 1) % _suggestions.Count); return true;
            case Key.Up: Highlight(at <= 0 ? _suggestions.Count - 1 : at - 1); return true;
            case Key.Enter when _suggestIndex >= 0:
                PickSuggestion(_suggestions[_suggestIndex]);
                return true;
            case Key.Enter when _suggestions[0].Answer is not null && QueryText() == Address.Text.Trim():
                // A sum: Enter copies its answer (as the row says), rather than searching for the sum.
                PickSuggestion(_suggestions[0]);
                return true;
            case Key.Delete when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && at >= 0 && _suggestions[at] is { IsSearch: false, AppId: null, Answer: null, Go: false }:
                // Shift+Delete: forget this page, as other browsers do.
                _library.RemoveHistory(_suggestions[at].Url);
                UpdateSuggestions();
                return true;
            case Key.Escape: CloseSuggestions(); return false;
        }
        return false;
    }

    // ---- Find in page: the interface draws the bar (Shell/find.js), the engine finds ----

    private bool _findOpen;
    private string _findText = "";
    private string _findCountText = "";

    internal void ShowFind()
    {
        if (Active?.View?.CoreWebView2 is not { } core) return;
        // Open already: Ctrl+F again only selects what is typed (the interface does that).
        if (!_findOpen)
        {
            _findOpen = true;
            if (!_private && _findText.Length == 0) _findText = _settings.FindText; // the last search, as other browsers keep it
        }
        Shell.Post("find", new { text = _findText });
        Shell.Focus();
        if (_findText.Length > 0) _ = StartFindAsync(core);
    }

    /// <summary>The bar's words changed, or Previous, Next or Close was pressed on it.</summary>
    private void OnShellFind(string action, System.Text.Json.JsonElement m)
    {
        var core = Active?.View?.CoreWebView2;
        switch (action)
        {
            case "type":
                _findText = Str(m, "text");
                if (core is null) return;
                if (_findText.Length == 0) { core.Find.Stop(); ShowFindCount("", false); return; }
                _ = StartFindAsync(core);
                break;
            case "next": core?.Find.FindNext(); break;
            case "prev": core?.Find.FindPrevious(); break;
            case "close": CloseFind(); break;
        }
    }

    private async Task StartFindAsync(CoreWebView2 core)
    {
        var options = _env!.CreateFindOptions();
        options.FindTerm = _findText;
        options.SuppressDefaultFindDialog = true;
        options.ShouldHighlightAllMatches = true;
        await core.Find.StartAsync(options);
        UpdateFindCount(core);
        core.Find.MatchCountChanged -= OnFindChanged;
        core.Find.ActiveMatchIndexChanged -= OnFindChanged;
        core.Find.MatchCountChanged += OnFindChanged;
        core.Find.ActiveMatchIndexChanged += OnFindChanged;
    }

    private void OnFindChanged(object? sender, object e) => Dispatcher.BeginInvoke(() => { if (Active?.View?.CoreWebView2 is { } c) UpdateFindCount(c); });

    private void UpdateFindCount(CoreWebView2 core)
    {
        if (!_findOpen) return;
        var total = core.Find.MatchCount;
        ShowFindCount(_findText.Length == 0 ? "" : total == 0 ? "No matches" : $"{Math.Max(1, core.Find.ActiveMatchIndex)} of {total}", total == 0 && _findText.Length > 0);
    }

    private void ShowFindCount(string text, bool none)
    {
        _findCountText = text;
        Shell.Post("find-count", new { text, none });
    }

    internal void CloseFind()
    {
        if (!_findOpen) return;
        _findOpen = false;
        Shell.Post("find", new { open = false });
        if (!_private && _findText != _settings.FindText && _findText.Length <= 200) { _settings.FindText = _findText; _settings.Commit(); }
        Active?.View?.CoreWebView2?.Find.Stop();
        FocusPage(Active?.View);
    }

    internal bool FindOpen => _findOpen;
    internal string FindCountText => _findCountText;
    internal void TypeInFind(string text) { if (_findOpen) Shell.Post("find-type", new { text }); }
}
