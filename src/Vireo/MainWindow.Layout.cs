using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Vireo.Services;

namespace Vireo;

// Where the tabs live (top, bottom, left, right) and the side panel that docks beside the page. The window's interface lays
// them out (Shell/browser.js); this says where, and keeps the side panel's own window over the room the interface leaves.
public partial class MainWindow
{
    private Settings _settings = new();
    private bool _drawerOpen;

    public Settings Settings => _settings;

    private bool Compact => _settings.VerticalCollapsed && _settings.TabSide is TabSide.Left or TabSide.Right;

    public void SetTabSide(TabSide side)
    {
        if (_settings.TabSide == side) return;
        _settings.TabSide = side;
        _settings.Commit();
        ApplyTabSide(side, animate: true);
    }

    private void ApplyTabSide(TabSide side, bool animate)
    {
        QueueWindow();
        Dispatcher.BeginInvoke(UpdateBookmarksBar);
    }

    private void OnCollapseTabs(object sender, RoutedEventArgs e)
    {
        _settings.VerticalCollapsed = !_settings.VerticalCollapsed;
        _settings.Commit();
        QueueWindow();
        PushTips();
    }

    // ---- The side panel: one at a time, docked beside the page ----

    private Controls.DrawerHost? _drawer;

    internal double TargetDrawerWidth => ActualWidth > 0 ? Math.Min(400, Math.Max(240, ActualWidth - 280)) : 400;

    internal void OpenDrawer(string title, UIElement body)
    {
        HideMenu();
        HideToast(); // it would hang over the panel; the panel says the same
        if (_drawer is null)
        {
            _drawer = new Controls.DrawerHost(this);
            _drawer.CloseRequested += CloseDrawer;
            _drawer.Closed += (_, _) => _drawer = null;
        }
        if (_panelTitle is not null) { Shell.Post("panel-close", new { id = _panelId, quick = true }); _panelTitle = null; _panelBody = null; _panelUi = null; _panelClosing = false; }
        _drawer.Show(title, body);
        FlowDrawerList(body);
        if (_drawerOpen) return;
        _drawerOpen = true;
        // Its room is made once (the page beside it resizes once), then the card slides a little and fades in.
        Shell.Post("drawer", new { open = true, width = TargetDrawerWidth });
        _drawer.SlideIn();
    }

    /// <summary>The interface's room for the side panel moved (opened, the window resized): the panel's window follows it.</summary>
    private void PlaceDrawer()
    {
        if (_drawer is null) return;
        var r = Shell.Layout.Drawer;
        if (r.Width <= 0 || !_drawerOpen) { if (!_drawerOpen) _drawer.Hide(); return; }
        _drawer.Place = r;
        if (!_drawer.IsVisible) _drawer.Show();
    }

    /// <summary>How many rows flowed in when the side panel last opened (for the self-test).</summary>
    internal int DrawerFlowed { get; private set; }

    /// <summary>
    /// Flow: the rows of a panel's list (downloads, history, bookmarks, extensions) follow the card in, 22 ms apart, rising
    /// 7 px. Only the rows that can be seen move (at most 16); the rest are simply there when scrolled to.
    /// </summary>
    private void FlowDrawerList(UIElement body)
    {
        DrawerFlowed = 0;
        if (Motion.Reduced) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_drawer?.Body != body) return;
            var scroll = Descendants<ScrollViewer>(body).FirstOrDefault(s => s.Content is Panel);
            if (scroll?.Content is not Panel list) return;
            var shown = new List<UIElement>();
            foreach (var child in list.Children.OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible) continue;
                double top;
                try { top = child.TranslatePoint(new Point(0, 0), scroll).Y; } catch (InvalidOperationException) { continue; }
                if (top > scroll.ActualHeight) break;
                shown.Add(child);
                if (shown.Count == 16) break;
            }
            DrawerFlowed = Motion.Flow(shown, stepMs: 22, capMs: 220, drift: 7, durMs: 300, delayMs: 60);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    internal void CloseDrawer()
    {
        if (!_drawerOpen) return;
        _drawerOpen = false;
        if (_panelTitle is not null)
        {
            CloseHtmlPanel();
            FocusPage(Active?.View);
            return;
        }
        var drawer = _drawer;
        if (drawer is null) { Shell.Post("drawer", new { open = false }); return; }
        drawer.SlideOut(() =>
        {
            if (_drawerOpen) return; // opened again meanwhile
            Shell.Post("drawer", new { open = false }); // the page takes the room back once, at the end
            drawer.Hide();
            drawer.Body = null;
        });
        FocusPage(Active?.View);
    }

    /// <summary>What the side panel shows (for tests); nothing while it is closed.</summary>
    internal object? DrawerContent => !_drawerOpen ? null : _panelTitle is { } html ? html : _drawer?.Body;

    internal bool IsDrawerShowing(string title) => _drawerOpen && (_panelTitle is { } html ? html == title : _drawer?.Title == title);

    private void ToggleDrawer(string title, Action show)
    {
        if (IsDrawerShowing(title)) CloseDrawer();
        else show();
    }

    private void OnPrism(object sender, RoutedEventArgs e) { HideMenu(); Controls.PrismWidget.Toggle(); }
    private void OnDownloads(object sender, RoutedEventArgs e) => ToggleDrawer("Downloads", ShowDownloads);
    private void OnMenuDownloads(object sender, RoutedEventArgs e) => ShowDownloads();
    private void OnMenuBookmarks(object sender, RoutedEventArgs e) => ShowBookmarks();
    private void OnMenuExtensions(object sender, RoutedEventArgs e) => ShowExtensions();
    private void OnMenuImport(object sender, RoutedEventArgs e) => ShowImport();
    /// <summary>Bring bookmarks and history from another browser on this computer, or from a file browsers export.</summary>
    internal void ShowImport()
    {
        _importChoices.Clear();
        _importBusy.Clear();
        _importResults.Clear();
        OpenPanel("Import", ImportPanelBody);
    }

    private readonly Dictionary<string, (bool Bookmarks, bool History)> _importChoices = [];
    private readonly HashSet<string> _importBusy = [];
    private readonly List<(string What, Vireo.Services.Import.ImportReport Report)> _importResults = [];

    private IEnumerable<UiNode?> ImportPanelBody(Ui ui)
    {
        UiNode Note(string text) => ui.Text(text, 12, color: "Text3", lineHeight: 17).Margin(2, 0, 2, 10);
        void Done(string what, Vireo.Services.Import.ImportReport report)
        {
            _importResults.Insert(0, (what, report));
            RefreshPanel("Import");
            ShowToast("Import finished", report.Summary, null);
        }
        static Vireo.Services.Import.ImportReport Try(Func<Vireo.Services.Import.ImportReport> work)
        {
            try { return work(); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
            {
                var r = new Vireo.Services.Import.ImportReport();
                r.Notes.Add("The file could not be read: " + e.Message);
                return r;
            }
        }

        var page = new List<UiNode?>
        {
            Note("Nothing leaves this computer. Close the other browser first if it is open, or its files may be locked."),
            ui.Heading("Browsers on this computer"),
        };
        var sources = Vireo.Services.Import.OtherBrowsers.Detect();
        if (sources.Count == 0) page.Add(ui.Empty(0xE774, "No other browser found", "Chrome, Edge, Brave, Vivaldi, Opera and Firefox are looked for. You can still import from a file below."));
        foreach (var source in sources)
        {
            // Its first letter on a 32 px tile, its kind (13.5 semibold) and profile (11.5), what to bring, Import.
            var key = source.Kind + "|" + source.Name;
            var (bookmarks, history) = _importChoices.TryGetValue(key, out var c) ? c : (true, true);
            var busy = _importBusy.Contains(key);
            var kind = source.Kind.ToString();
            page.Add(ui.Frame(ui.Stack(
                ui.Across(
                    ui.Frame(ui.Text(kind[..1], 14, 600, "Text2", wrap: false).With("self", "center"), "Line2", 6, "Surface2").With("w", 32).With("h", 32).With("align", "center").With("justify", "center").Margin(0, 0, 12, 0),
                    ui.Stack(ui.Text(kind, 13.5, 600, wrap: false), ui.Text(source.Name, 11.5, color: "Text3", wrap: false)).With("self", "center")),
                ui.Across(
                    ui.Check("Bookmarks", bookmarks, on => _importChoices[key] = (on, _importChoices.GetValueOrDefault(key, (Bookmarks: true, History: true)).History)).Margin(0, 0, 16, 6),
                    ui.Check("History", history, on => _importChoices[key] = (_importChoices.GetValueOrDefault(key, (Bookmarks: true, History: true)).Bookmarks, on)).Margin(0, 0, 16, 6)).With("wrap", true).Margin(0, 12, 0, 0),
                ui.Button(busy ? "Importing\u2026" : "Import", async () =>
                {
                    if (!_importBusy.Add(key)) return;
                    RefreshPanel("Import");
                    var (b, h) = _importChoices.GetValueOrDefault(key, (true, true));
                    var report = await Task.Run(() =>
                    {
                        // Passwords: the report says how to bring them (the engine offers to save each at the next sign-in).
                        try { return Vireo.Services.Import.OtherBrowsers.Import(source, b, h, true, Library); }
                        catch (Vireo.Services.Import.ImportException e) { var r = new Vireo.Services.Import.ImportReport(); r.Notes.Add(e.Message); return r; }
                    });
                    _importBusy.Remove(key);
                    Done(source.Title, report);
                }, "primary", disabled: busy).Padding(18, 6, 18, 6).With("self", "flex-start").Margin(0, 6, 0, 0)), "Line", 8).Padding(14, 14, 14, 14).Margin(0, 0, 0, 8));
        }

        page.Add(ui.Heading("From a file"));
        page.Add(ui.Across(ui.Button("Bookmarks (.html)\u2026", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Bookmark files (*.html;*.htm)|*.html;*.htm" };
            if (dialog.ShowDialog(DialogOwner) != true) return;
            Done("Bookmarks", Try(() =>
            {
                var r = new Vireo.Services.Import.ImportReport();
                r.Bookmarks = Library.Import(Vireo.Services.Import.OtherBrowsers.BookmarksFromHtml(System.IO.File.ReadAllText(dialog.FileName)), []).Bookmarks;
                return r;
            }));
        }).Margin(0, 0, 8, 6)).With("wrap", true).Margin(0, 0, 0, 6));
        page.Add(Note("Saved passwords are not copied: Vireo's engine (the same one Microsoft Edge uses) offers to save each one the first time you sign in to a site."));
        // What each import did, the newest first: a soft card with an Info edge on its left.
        page.Add(ui.Stack([.. _importResults.Select(x => ui.Frame(ui.Stack(
            ui.Text(x.What, 11, color: "Text3"),
            ui.Text(x.Report.Summary, 13.5, 600).Margin(0, 4, 0, 0),
            ui.Stack([.. x.Report.Notes.Select(n => ui.Text(n, 12, color: "Text2").Margin(0, 8, 0, 0))])), "Info", 4, "Surface2", [3, 0, 0, 0]).Padding(14, 12, 14, 12).Margin(0, 0, 0, 8))]).Margin(0, 8, 0, 0));

        yield return ui.Scroll([.. page]).Padding(20, 0, 20, 24);
    }
    private void OnMenuHistory(object sender, RoutedEventArgs e) => ShowHistory();
    private void OnMenuSettings(object sender, RoutedEventArgs e) => ShowSettings();
    private void OnMenuPrivate(object sender, RoutedEventArgs e) { HideMenu(); OpenPrivateWindow(); }
    private void OnBookmark(object sender, RoutedEventArgs e) => BookmarkActive();

    // ---- For the self-test ----

    internal string TabsPlacement => _settings.TabSide.ToString().ToLowerInvariant();

    internal Size PagesSize => PageRect.Size;
    internal double DrawerWidth => _drawerOpen ? Shell.Layout.Drawer.Width / Scale : 0;
    internal string DataFolder => _dataFolder;

    /// <summary>
    /// What Windows makes of the empty tab strip, a tab and "+" (2 = drags the window, 1 = takes the click), and how far "+"
    /// sits off the tabs' centre line (from the interface's own layout).
    /// </summary>
    internal (int Empty, int Tab, int Plus, double PlusOffCentre) TitleBarForTest()
    {
        var l = Shell.Layout;
        int At(Host.Win32.RECT r) => r.Width > 0 ? Shell.HitTest(r.Left + r.Width / 2, r.Top + r.Height / 2) : 0;
        var tab = l.Interactive.FirstOrDefault();
        var plus = l.Interactive.Skip(1).FirstOrDefault(r => r.Top == tab.Top || Math.Abs(r.Top - tab.Top) < 20 * l.Scale);
        // The strip's empty space: past "+" (the test asks in a window with one tab, so there is plenty).
        var empty = plus.Width > 0 ? Shell.HitTest(plus.Right + (int)(60 * l.Scale), plus.Top + plus.Height / 2) : 0;
        var off = (plus.Top + plus.Height / 2.0 - (tab.Top + tab.Height / 2.0)) / l.Scale;
        return (empty, At(tab), At(plus), off);
    }

    internal double OmniBoxHeight => 36;
    internal void ToggleCollapse() => OnCollapseTabs(this, new RoutedEventArgs());
    internal bool DownloadBadgeShown => _bar.DownloadsActive;
    internal string DownloadBadgeText => _bar.DownloadsBadge > 0 ? _bar.DownloadsBadge.ToString() : "";

    internal async Task RunScriptAsync(Models.BrowserTab tab, string script)
    {
        if (tab.View?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(script);
    }
}
