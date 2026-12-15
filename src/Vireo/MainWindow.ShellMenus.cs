using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// One line of a menu the window's interface draws (Shell/menu.js): a choice, a line between groups, a submenu, or one of
/// the special rows (zoom, a footer with a button).
/// </summary>
internal sealed record MenuEntry(string? Id, string? Label = null, string? Icon = null, string? Key = null, string? Hint = null,
    bool? Checked = null, bool Disabled = false, bool Accent = false, bool Sep = false, string? Img = null,
    IReadOnlyList<MenuEntry>? Sub = null, string? Kind = null, string? Value = null, string? Button = null)
{
    public static MenuEntry Line => new(null, Sep: true);
}

// Menus: the interface draws them over the page and says what was picked. One is open at a time.
public partial class MainWindow
{
    private string? _menuId;
    private Action<string, bool>? _menuPick;
    private Action? _menuClosed;
    private bool _menuOpen;
    private int _menuRun;

    /// <summary>
    /// Opens a menu at a point of the interface (its CSS pixels). <paramref name="pick"/> gets the id picked and whether the
    /// menu stays open (the zoom buttons); <paramref name="closed"/> runs when it closes, picked or not.
    /// </summary>
    internal void ShowShellMenu(string id, double x, double y, IEnumerable<MenuEntry> items, Action<string, bool> pick,
        bool alignRight = false, double? width = null, Action? closed = null, bool context = false, string? at = null, int? select = null)
    {
        var previous = _menuClosed;
        _menuId = id + "#" + ++_menuRun; // a late "closed" from a menu before this one is not this one's
        _menuPick = pick;
        _menuClosed = closed;
        _menuOpen = true;
        previous?.Invoke();
        Shell.Post("menu", new { id = _menuId, x, y, at, alignRight, width, context, select, items = items.ToArray() });
    }

    internal void ShowShellMenu(string id, double x, double y, IEnumerable<MenuEntry> items, Action<string> pick, bool alignRight = false, double? width = null, Action? closed = null, bool context = false) =>
        ShowShellMenu(id, x, y, items, (item, _) => pick(item), alignRight, width, closed, context);

    /// <summary>
    /// A tab's own menu (a right-click on it), as the old tab menu had it: reload, duplicate, move to a new window, open as
    /// an app window, pin, mute the tab or the site, then the ways to close.
    /// </summary>
    private void ShowTabMenu(BrowserTab tab, double x, double y, IReadOnlyList<BrowserTab>? chosen = null)
    {
        var grouping = GroupMenuEntries(tab, chosen ?? []);
        var siteMuted = IsSiteMuted(tab);
        var web = IsWebTab(tab);
        var asleep = tab != Active && tab.Life is TabLife.Discarded or TabLife.Suspended;
        MenuEntry[] items =
        [
            .. grouping.Select(g => g.Entry),
            .. (grouping.Count > 0 ? new[] { MenuEntry.Line } : []),
            new("reload", "Reload", Key: Shortcuts.Label("reload")),
            new("duplicate", "Duplicate tab"),
            new("to-window", "Move to new window", Disabled: _private || _tabs.Count <= 1),
            new("as-app", "Open as app window", Disabled: _private || IsApp || !web),
            new("pin", tab.IsPinned ? "Unpin tab" : "Pin tab"),
            new("mute", tab.IsMuted ? "Unmute tab" : "Mute tab"),
            new("mute-site", siteMuted ? "Unmute site" : "Mute site", Disabled: _private || !web),
            MenuEntry.Line,
            // Sleeping by hand: not the tab on screen, nor one playing sound (it would stop); a start page has nothing to free.
            asleep ? new("wake", "Wake it up") : new("sleep", "Put to sleep", Disabled: !CanSleepByHand(tab)),
            MenuEntry.Line,
            new("close", "Close", Key: Shortcuts.Label("closetab")),
            new("close-others", "Close other tabs"),
            new("close-right", "Close tabs to the right"),
        ];
        ShowShellMenu("tab", x, y, items, item =>
        {
            if (!_tabs.Contains(tab)) return;
            if (grouping.FirstOrDefault(g => g.Entry.Id == item).Do is { } group) { group(); return; }
            switch (item)
            {
                case "reload": try { tab.View?.CoreWebView2?.Reload(); } catch (InvalidOperationException) { } break;
                case "duplicate": _ = OpenTabAsync(tab.Url); break;
                case "to-window": _ = MoveToNewWindowAsync(tab); break;
                case "as-app": _ = OpenTabAsAppAsync(tab); break;
                case "pin": TogglePin(tab); break;
                case "mute": ToggleMute(tab); break;
                case "mute-site": MuteSite(tab, !siteMuted); break;
                case "sleep": _ = SleepByHandAsync(tab); break;
                case "wake": _ = WakeAsync(tab); break;
                case "close": _ = CloseTabAsync(tab); break;
                case "close-others": _ = CloseOthersAsync(tab); break;
                case "close-right": _ = CloseRightAsync(tab); break;
            }
        }, context: true);
    }

    /// <summary>Puts new lines into the open menu (the zoom value as it changes) without closing it.</summary>
    internal void UpdateShellMenuZoom(string value)
    {
        if (_menuOpen) Shell.Post("menu-zoom", new { value });
    }

    private void OnShellMenu(string menu, string item, bool closed, bool keep)
    {
        if (menu != _menuId) return;
        if (closed)
        {
            _menuOpen = false;
            var done = _menuClosed;
            _menuClosed = null;
            _menuClosedAt = Environment.TickCount64;
            done?.Invoke();
            return;
        }
        if (item.Length > 0) _menuPick?.Invoke(item, keep);
        if (!keep)
        {
            _menuOpen = false;
            var done = _menuClosed;
            _menuClosed = null;
            done?.Invoke();
        }
    }

    /// <summary>Closes the open menu, if any.</summary>
    internal void HideMenu()
    {
        if (!_menuOpen) return;
        _menuOpen = false;
        Shell.Post("menu-close");
        var done = _menuClosed;
        _menuClosed = null;
        done?.Invoke();
    }

    internal bool MenuOpen => _menuOpen;

    /// <summary>When a menu last closed (a click on its own button closing it does not open it again at once).</summary>
    private long _menuClosedAt;
}
