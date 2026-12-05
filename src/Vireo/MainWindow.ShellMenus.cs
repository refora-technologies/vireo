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
        bool alignRight = false, double? width = null, Action? closed = null)
    {
        var previous = _menuClosed;
        _menuId = id + "#" + ++_menuRun; // a late "closed" from a menu before this one is not this one's
        _menuPick = pick;
        _menuClosed = closed;
        _menuOpen = true;
        previous?.Invoke();
        Shell.Post("menu", new { id = _menuId, x, y, alignRight, width, items = items.ToArray() });
    }

    internal void ShowShellMenu(string id, double x, double y, IEnumerable<MenuEntry> items, Action<string> pick, bool alignRight = false, double? width = null, Action? closed = null) =>
        ShowShellMenu(id, x, y, items, (item, _) => pick(item), alignRight, width, closed);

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
