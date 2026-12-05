using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Ctrl+K: one box for everything (the Classic layout's): open tabs, bookmarks, history and Vireo's own commands in one
/// list, a few letters narrow it, Enter goes. The searching runs off the window's thread, so typing never waits on it.
/// </summary>
public partial class MainWindow
{
    private bool _paletteOpen;
    private int _paletteVersion;
    private List<PaletteItem> _paletteShown = [];
    private Func<string, List<PaletteItem>>? _paletteSearch;

    internal bool PaletteShowing => _paletteOpen;
    internal int PaletteResults { get; private set; }
    internal void PaletteTypeForTest(string text) { if (_paletteOpen) Shell.Post("palette-type", new { text }); }

    private sealed record PaletteItem(string Group, string Title, string Note, string Glyph, ImageSource? Icon, Func<Task> Go);

    private List<(string Title, string Keys, string Glyph, Func<Task> Go)> PaletteCommands() =>
    [
        ("New tab", Shortcuts.Label("newtab"), "", async () => await OpenTabAsync(null)),
        ("New private window", Shortcuts.Label("private"), "", () => { OpenPrivateWindow(); return Task.CompletedTask; }),
        ("New window", Shortcuts.Label("newwindow"), "", () => { OpenWindow(); return Task.CompletedTask; }),
        ("Reopen closed tab", Shortcuts.Label("reopen"), "", ReopenClosedAsync),
        ("All tabs", Shortcuts.Label("alltabs"), "", ToggleOverviewAsync),
        ("Open Settings", Shortcuts.Label("settings"), "", ShowSettingsAsync),
        ("Downloads", Shortcuts.Label("downloads"), "", () => { ShowDownloads(); return Task.CompletedTask; }),
        ("History", Shortcuts.Label("history"), "", () => { ShowHistory(); return Task.CompletedTask; }),
        ("Bookmarks", Shortcuts.Label("bookmarks"), "", () => { ShowBookmarks(); return Task.CompletedTask; }),
        ("Page Grabber", Shortcuts.Label("grabber"), "", ShowBatchGrabberAsync),
        ("Find on page", Shortcuts.Label("find"), "", () => { OnMenuFind(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Save as PDF", "", "", async () => await SaveAsPdfAsync()),
        ("Screenshot of the page", Shortcuts.Label("screenshot"), "", async () => await ScreenshotAsync()),
        ("Print", Shortcuts.Label("print"), "", () => { OnMenuPrint(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Save page as", Shortcuts.Label("save"), "", SavePageAsync),
        ("View page source", Shortcuts.Label("source"), "", () => { ViewSource(); return Task.CompletedTask; }),
        ("Hard reload", Shortcuts.Label("hardreload"), "", () => { HardReload(); return Task.CompletedTask; }),
        ("Picture in picture", "", "", TogglePictureInPictureAsync),
        ("Copy link", "", "", () => { OnMenuShare(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Show bookmarks bar", Shortcuts.Label("bookmarksbar"), "", () => { ToggleBookmarksBar(); return Task.CompletedTask; }),
        ("Clear browsing data", Shortcuts.Label("clear"), "", ShowClearDataAsync),
        ("Translate page", "", "", () => { OnMenuTranslate(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Reader view", Shortcuts.Label("reader"), "", ToggleReaderAsync),
        ("Sleep other tabs", "", "", FreeNowAsync),
        ("Developer tools", Shortcuts.Label("devtools"), "", () => { OnMenuDevTools(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Extensions", Shortcuts.Label("extensions"), "", () => { ShowExtensions(); return Task.CompletedTask; }),
        ("Profiles", "", "", () => { ShowProfiles(); return Task.CompletedTask; }),
    ];

    internal void TogglePalette()
    {
        HidePaletteHint();
        if (_paletteOpen) { ClosePalette(); return; }
        HideMenu();
        ShowPalette();
    }

    // ---- The one-time note: "Press Ctrl+K" ----

    private bool _paletteHintShown;
    private DispatcherTimer? _paletteHintTimer;
    internal bool PaletteHintShowing => _paletteHintShown;

    /// <summary>
    /// The first time a page has loaded in a normal window (and after the welcome), a small note under the address says
    /// Ctrl+K is there, once. It goes on a click, on Ctrl+K, after ten seconds, or when another program comes in front.
    /// </summary>
    private void MaybeShowPaletteHint()
    {
        if (_settings.PaletteHintShown || _private || SelfTesting || WelcomeIsDue || Shortcuts.Label("palette").Length == 0) return; // no key to tell of
        _settings.PaletteHintShown = true;
        _settings.Commit();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        wait.Tick += (_, _) => { wait.Stop(); if (IsForeground && Active is { IsStartPage: false } && !OverviewShowing && !SettingsShowing) ShowPaletteHint(); };
        wait.Start();
    }

    internal void ShowPaletteHintForTest() => ShowPaletteHint();

    private void ShowPaletteHint()
    {
        var key = Shortcuts.Label("palette") is { Length: > 0 } k ? k : "Ctrl+K";
        HidePaletteHint();
        _paletteHintShown = true;
        Shell.Post("palette-hint", new { key });
        _paletteHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _paletteHintTimer.Tick += (_, _) => HidePaletteHint();
        _paletteHintTimer.Start();
    }

    private void HidePaletteHint()
    {
        _paletteHintTimer?.Stop();
        if (!_paletteHintShown) return;
        _paletteHintShown = false;
        Shell.Post("palette-hint", new { hide = true });
    }

    private void ShowPalette()
    {
        // What can be found: taken once as the box opens (the lists are copies, so searching them off-thread is safe).
        var tabs = _tabs.Where(t => !t.IsStartPage && !string.IsNullOrEmpty(t.Url)).Select(t => (Tab: t, t.DisplayTitle, t.Url)).ToList();
        var bookmarks = _library.Bookmarks;
        var history = _private ? [] : _library.History;
        var commands = PaletteCommands();
        _paletteSearch = q => Search(q, tabs, bookmarks, history, commands);
        _paletteShown = [];
        PaletteResults = 0;
        _paletteOpen = true;
        Shell.Post("palette", new { open = true });
        Shell.Focus();
    }

    private void ClosePalette()
    {
        if (!_paletteOpen) return;
        _paletteOpen = false;
        Shell.Post("palette", new { open = false });
        FocusPage(Active?.View);
    }

    /// <summary>The box's words changed, a line was chosen, or it closed.</summary>
    private async void OnShellPalette(string action, System.Text.Json.JsonElement m)
    {
        switch (action)
        {
            case "type":
                if (!_paletteOpen || _paletteSearch is not { } search) return;
                var q = Str(m, "text").Trim();
                var mine = ++_paletteVersion;
                var found = await Task.Run(() => search(q));
                if (mine != _paletteVersion || !_paletteOpen) return; // something newer was typed meanwhile
                _paletteShown = found;
                PaletteResults = found.Count;
                Shell.Post("palette-list", new
                {
                    q,
                    items = found.Select(f => new { group = f.Group, title = f.Title, note = f.Note, glyph = f.Glyph, icon = IconUrl(f.Icon) }).ToArray(),
                });
                break;
            case "go":
                _paletteOpen = false;
                var i = Index(m, "index") ?? -1;
                var text = Str(m, "text").Trim();
                if (i >= 0 && i < _paletteShown.Count) await _paletteShown[i].Go();
                else if (text.Length > 0) await NavigateTypedAsync(text);
                else FocusPage(Active?.View);
                break;
            case "closed":
                _paletteOpen = false;
                FocusPage(Active?.View);
                break;
            case "hint-gone":
                _paletteHintTimer?.Stop();
                _paletteHintShown = false;
                break;
        }
    }

    /// <summary>
    /// The list for what was typed (off the window's thread): commands and tabs first, then bookmarks, then history;
    /// a few of each, the best match first. Nothing typed: the commands.
    /// </summary>
    private List<PaletteItem> Search(string q, List<(BrowserTab Tab, string Title, string Url)> tabs, IReadOnlyList<Bookmark> bookmarks, IReadOnlyList<HistoryEntry> history,
        List<(string Title, string Keys, string Glyph, Func<Task> Go)> commands)
    {
        static int Score(string text, string q)
        {
            if (q.Length == 0) return 1;
            var at = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            return at == 0 ? 3 : char.IsLetterOrDigit(text[at - 1]) ? 1 : 2; // the start of the text, then the start of a word
        }
        static string Site(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : url;
        var result = new List<PaletteItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (q.Length == 0)
        {
            foreach (var c in commands.Take(8)) result.Add(new("Commands", c.Title, c.Keys, c.Glyph, null, c.Go));
            return result;
        }
        foreach (var t in tabs.Select(t => (t, s: Math.Max(Score(t.Title, q), Score(t.Url, q)))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(4))
        {
            seen.Add(t.t.Url);
            var tab = t.t.Tab;
            result.Add(new("Tabs", t.t.Title, "Switch", "", tab.Favicon is { } f && f.IsFrozen ? f : null, async () => await ActivateAsync(tab)));
        }
        foreach (var c in commands.Select(c => (c, s: Score(c.Title, q))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(4))
            result.Add(new("Commands", c.c.Title, c.c.Keys, c.c.Glyph, null, c.c.Go));
        foreach (var b in bookmarks.Select(b => (b, s: Math.Max(Score(b.Title, q), Score(b.Url, q)))).Where(x => x.s > 0 && !seen.Contains(x.b.Url)).OrderByDescending(x => x.s).Take(3))
        {
            seen.Add(b.b.Url);
            var url = b.b.Url;
            result.Add(new("Bookmarks", b.b.Title.Length > 0 ? b.b.Title : url, Site(url), "", null, async () => await OpenTabAsync(url)));
        }
        foreach (var h in history.Select(h => (h, s: Math.Max(Score(h.Title, q), Score(h.Url, q)))).Where(x => x.s > 0 && !seen.Contains(x.h.Url)).OrderByDescending(x => x.s).ThenByDescending(x => x.h.Visits).Take(4))
        {
            var url = h.h.Url;
            result.Add(new("History", h.h.Title.Length > 0 ? h.h.Title : url, Format.When(h.h.LastVisit), "", null, async () => await OpenTabAsync(url)));
        }
        return result;
    }

    /// <summary>What was typed, opened as the address bar would (an address, or a search).</summary>
    private async Task NavigateTypedAsync(string text)
    {
        if (TypedTarget(text) is not { } target) return;
        if (Active is { } tab && tab.IsStartPage) Navigate(tab, target); else await OpenTabAsync(target);
    }
}
