using System.Text.Json;

namespace Vireo;

// The side panel drawn by the interface: one at a time, in the room beside the page.
public partial class MainWindow
{
    private string? _panelId;
    private string? _panelTitle;
    private int _panelRun;
    private Func<Ui, IEnumerable<UiNode?>>? _panelBody;
    private Ui? _panelUi;
    private bool _panelClosing;

    /// <summary>
    /// Opens a panel the interface draws (or puts new content in the one that is open, if it is this one): its parts come
    /// from <paramref name="body"/>, built again by <see cref="RefreshPanel"/>; each control answers through its own action.
    /// </summary>
    internal void OpenPanel(string title, Func<Ui, IEnumerable<UiNode?>> body)
    {
        HideMenu();
        HideToast();
        var same = _drawerOpen && _panelTitle == title && !_panelClosing;
        _panelTitle = title;
        _panelBody = body;
        _panelClosing = false;
        if (!same) _panelId = "panel#" + ++_panelRun;
        PostPanel(same);
        if (_drawerOpen) return;
        _drawerOpen = true;
        Shell.Post("drawer", new { open = true, width = TargetDrawerWidth });
    }

    /// <summary>Draws the open panel again from its source (its rows changed), keeping where its list is scrolled.</summary>
    internal void RefreshPanel(string title)
    {
        if (_drawerOpen && _panelTitle == title && !_panelClosing) PostPanel(update: true);
    }

    private void PostPanel(bool update)
    {
        var ui = new Ui();
        var body = (_panelBody?.Invoke(ui) ?? []).Where(n => n is not null).ToArray();
        _panelUi = ui;
        Shell.Post("panel", new { id = _panelId, title = _panelTitle, update, body, icons = ui.AllIcons() });
    }

    /// <summary>Draws one slot of the open panel again (its list as the search changes), leaving the rest as it is.</summary>
    internal void RedrawPanel(string title, string slot)
    {
        if (!_drawerOpen || _panelTitle != title || _panelClosing || _panelUi?.Redraw(slot) is not { } again) return;
        Shell.Post("panel-slot", new { id = _panelId, name = slot, node = again.Node, icons = again.Icons });
    }

    /// <summary>Sets figures of the open panel in place, by key (text, colour, a bar's share and tone, shown or not).</summary>
    internal void SetInPanel(string title, IEnumerable<object> set)
    {
        if (!_drawerOpen || _panelTitle != title || _panelClosing) return;
        Shell.Post("panel-set", new { id = _panelId, set = set.ToArray() });
    }

    private void OnShellPanel(string id, string a, JsonElement m)
    {
        if (id != _panelId) return;
        switch (a)
        {
            case "close": CloseDrawer(); break;
            case "shown": DrawerFlowed = (int)Num(m, "flowed"); break;
            case "gone":
                // Slid out: the page takes the room back, once.
                if (!_panelClosing) return;
                _panelClosing = false;
                _panelTitle = null;
                _panelBody = null;
                _panelUi = null;
                if (!_drawerOpen) Shell.Post("drawer", new { open = false });
                break;
            case "use":
                _panelUi?.Answer(Str(m, "n"), m.TryGetProperty("v", out var v) ? v : default);
                break;
        }
    }

    /// <summary>Whether the open side panel is one the interface draws.</summary>
    private bool HtmlPanelOpen => _drawerOpen && _panelTitle is not null && !_panelClosing;

    /// <summary>Closes the interface's panel: it slides out, then the room goes back to the page.</summary>
    private void CloseHtmlPanel()
    {
        _panelClosing = true;
        Shell.Post("panel-close", new { id = _panelId });
    }
}
