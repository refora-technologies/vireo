using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// The Downloads window, "Studio" (his pick, 2026-12-14): Vireo's download manager as an app of its own, with no page
/// engine. Its own taskbar button ("Vireo Downloads", with the total progress on it), a rail of places on the left (Add, the
/// states, the kinds, the speed limit), the list in the middle under the speed of everything at once, and the chosen
/// download on the right: how far it is, its connections (or a torrent's pieces, peers and files), where it came from and
/// where it is saved. The same words, figures and menus as the tray flyout and the browser's panel (Downloads/DownloadView).
/// </summary>
public sealed class DownloadsStudio : Window
{
    internal const string AppId = "Vireo.Downloads";

    /// <summary>The window's place changed (kept in the settings as "x,y,w,h,max").</summary>
    public event Action<string>? PlaceChanged;

    private readonly Func<IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)>> _sources;
    private readonly Func<int> _limit;
    private readonly Action<int> _setLimit;
    private readonly HashSet<DownloadEngine> _hooked = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly Dictionary<string, StudioRow> _rows = [];
    private string _nav = "all";
    private string _sort = "new";
    private string? _selected;
    /// <summary>The person picked the download on the right (else Vireo shows the first running one).</summary>
    private bool _picked;
    private string _listKey = "";
    private bool _rebuild = true;

    // The parts that change.
    private readonly StackPanel _rail = new();
    private readonly StackPanel _list = new() { Margin = new Thickness(14, 0, 16, 24) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly TextBlock _num = new() { FontSize = 34, FontWeight = FontWeights.SemiBold, LineHeight = 38 };
    private readonly TextBlock _unit = new() { FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(6, 0, 0, 6), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _count = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _done = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly SpeedGraph _graph = new(44);
    private readonly TextBlock _title = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _sortButton;
    private readonly TextBox _search = new();
    private readonly Border _details = new() { Padding = new Thickness(24, 4, 24, 24) };
    private DetailsPane? _pane;
    private readonly Border _limitTrack = new();
    // The page and the panels that come and go: the list (or Download settings in its place) and the details on the right.
    private Grid? _body;
    private Grid? _mainGrid;
    private Border? _rightPane;
    private DownloadSettingsView? _settingsView;
    private bool _settingsShown;
    private Button? _settingsButton;
    private bool _detailsOpen = true;
    private Button? _detailsToggle;
    private const double DetailsWidth = 348;
    private readonly List<double> _speeds = [];

    public DownloadsStudio(Func<IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)>> sources, Func<int> speedLimitKBps, Action<int> setSpeedLimitKBps, string place)
    {
        _sources = sources;
        _limit = speedLimitKBps;
        _setLimit = setSpeedLimitKBps;
        Title = "Vireo Downloads";
        Width = 1180;
        Height = 760;
        MinWidth = 860;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.CanResize;
        Background = UiKit.Brush("Bg");
        Foreground = UiKit.Brush("Text");
        FontFamily = (FontFamily)UiKit.Find("UiFont");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        TaskbarItemInfo = new TaskbarItemInfo();
        // The taskbar button's icon: the tray's Downloads mark, in the taskbar's colours (white, or near-black on a light one).
        Icon = TrayMarks.Picture(downloads: true);
        Place(place);

        _sortButton = Ghost("Newest first", null, () => OpenSortMenu());
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(TitleBar());
        var body = new Grid();
        Grid.SetRow(body, 1);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(224) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 380 });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(Rail());
        var main = Main();
        Grid.SetColumn(main, 1);
        body.Children.Add(main);
        // The details: a slim bar with a way to close them (the list then has the room), and the chosen download under it.
        var paneBar = new DockPanel { Height = 40, Margin = new Thickness(24, 6, 10, 0) };
        var closeDetails = new Button { Style = (Style)UiKit.Find("IconButton"), Content = "\uE711", Width = 30, Height = 30, FontSize = 12, ToolTip = "Close the details (Details above the list brings them back)" };
        System.Windows.Automation.AutomationProperties.SetName(closeDetails, "Close the details");
        closeDetails.Click += (_, _) => SetDetails(false);
        DockPanel.SetDock(closeDetails, Dock.Right);
        paneBar.Children.Add(closeDetails);
        paneBar.Children.Add(new TextBlock { Text = "Details", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center });
        var paneStack = new DockPanel();
        DockPanel.SetDock(paneBar, Dock.Top);
        paneStack.Children.Add(paneBar);
        paneStack.Children.Add(new ScrollViewer { Content = _details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var right = new Border { Width = DetailsWidth, ClipToBounds = true, Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line"), BorderThickness = new Thickness(1, 0, 0, 0), Child = new Border { Width = DetailsWidth, HorizontalAlignment = HorizontalAlignment.Left, Child = paneStack } };
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        _body = body;
        _mainGrid = main;
        _rightPane = right;
        root.Children.Add(body);
        Content = root;

        StateChanged += (_, _) => root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        SourceInitialized += (_, _) =>
        {
            Native.StyleWindow(this);
            var hwnd = new WindowInteropHelper(this).Handle;
            var exe = Environment.ProcessPath ?? "Vireo.exe";
            Services.Shell.SetWindowIdentity(hwnd, AppId, $"\"{exe}\" --downloads", "Vireo Downloads", IconFile() is { } i ? i + ",0" : null);
        };
        Loaded += (_, _) => Start();
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else Stop(); };
        Closed += (_, _) => Stop();
        LocationChanged += (_, _) => KeepPlace();
        SizeChanged += (_, _) => KeepPlace();
        PreviewKeyDown += OnKey;
        _timer.Tick += (_, _) => Tick();
        // Links, magnet links and .torrent files dropped on the window are added (as Add links would).
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = LinksIn(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { e.Handled = true; AcceptDrop(e.Data); };
    }

    /// <summary>Magnet links and .torrent files open in Vireo (Settings > Downloads > Torrents); when off, the host says so.</summary>
    public static Func<bool> TorrentsOn { get; set; } = () => true;
    /// <summary>A torrent was offered while torrents are off: the host tells the person where to turn them on.</summary>
    public static event Action? TorrentsOff;
    internal static void SayTorrentsOff() => TorrentsOff?.Invoke();

    /// <summary>The links and .torrent files in something dragged here (files, a link dragged from a page, or text).</summary>
    internal static List<string> LinksIn(IDataObject data)
    {
        var found = new List<string>();
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
                found.AddRange(files.Where(f => f.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase)));
            else if ((data.GetData("UniformResourceLocatorW") ?? data.GetData(DataFormats.UnicodeText) ?? data.GetData(DataFormats.Text)) is { } text)
            {
                var words = text is MemoryStream ms ? System.Text.Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0') : text.ToString() ?? "";
                foreach (var line in words.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (line.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) || (Uri.TryCreate(line, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")) found.Add(line);
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { /* nothing readable */ }
        return found;
    }

    /// <summary>Adds what was dropped: one torrent opens its sheet; anything else goes through Add links (shown, to confirm).</summary>
    internal void AcceptDrop(IDataObject data)
    {
        var links = LinksIn(data);
        if (links.Count == 0) return;
        if (links.Count == 1 && IsTorrent(links[0]))
        {
            if (!TorrentsOn()) { SayTorrentsOff(); return; }
            if (_sources().FirstOrDefault().Engine is { } engine) OpenTorrent(engine, links[0]);
            return;
        }
        OpenAddLinks(string.Join("\n", links));
    }

    /// <summary>The window's own icon (the Downloads mark on Vireo's badge), beside Vireo.exe.</summary>
    internal static string? IconFile()
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "downloads.ico");
        return File.Exists(path) ? path : null;
    }

    // ---- Keeping up ----

    private void Start()
    {
        foreach (var (engine, _) in _sources())
        {
            if (!_hooked.Add(engine)) continue;
            engine.ItemAdded += OnListChanged;
            engine.ItemRemoved += OnListChanged;
        }
        _rebuild = true;
        Tick();
        _timer.Start();
    }

    private void Stop()
    {
        _timer.Stop();
        foreach (var engine in _hooked) { engine.ItemAdded -= OnListChanged; engine.ItemRemoved -= OnListChanged; }
        _hooked.Clear();
    }

    private void OnListChanged(DownloadItem _) => Dispatcher.BeginInvoke(() => { _rebuild = true; Tick(); });

    private List<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> All() =>
        _sources().SelectMany(s => s.Engine.Items.Where(i => i.Parent is null).Select(i => (i, s.Engine, s.Tag))).ToList();

    /// <summary>Every half second: the figures, the speed line, the taskbar, and the list when what is in it changed.</summary>
    private void Tick()
    {
        // New engines (a profile that started downloading) are followed too.
        foreach (var (engine, _) in _sources())
            if (_hooked.Add(engine)) { engine.ItemAdded += OnListChanged; engine.ItemRemoved += OnListChanged; _rebuild = true; }
        var now = DateTime.Now;
        var all = All();
        Summary(all.Select(x => x.Item).ToList());
        var shown = Filter(all).ToList();
        var key = string.Join("|", shown.Select(x => x.Item.Id + ":" + DownloadView.GroupOf(x.Item, now) + ":" + DownloadView.KindOf(x.Item)));
        if (_rebuild || key != _listKey) { _rebuild = false; _listKey = key; Rebuild(shown, now); }
        else foreach (var (item, _, tag) in shown) if (_rows.TryGetValue(item.Id, out var r)) r.Show(DownloadView.Row(item, tag, now), item);
        RailCounts(all);
        var sel = all.FirstOrDefault(x => x.Item.Id == _selected);
        if (!_picked && sel.Item is not null && sel.Item.State != DownloadState.Downloading && shown.Any(x => x.Item.State == DownloadState.Downloading)) sel = default;
        if (sel.Item is null && shown.Count > 0)
        {
            // Nothing chosen yet: the first running download, else the first in the list.
            var first = shown.FirstOrDefault(x => x.Item.State == DownloadState.Downloading);
            sel = first.Item is not null ? first : shown[0];
            Select(sel.Item.Id, picked: false);
        }
        if (sel.Item is null) { if (_pane is not null || _details.Child is null) { _pane = null; _details.Child = EmptyDetails(); } }
        else if (_pane is null || _pane.Item != sel.Item) { var first = _pane is null; _pane = new DetailsPane(this, sel.Item, sel.Engine, sel.Tag); _details.Child = _pane; if (!first) Rise(_pane, 4, 160); }
        else _pane.Update();
    }

    private IEnumerable<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> Filter(List<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> all)
    {
        var words = _search.Text.Trim();
        var now = DateTime.Now;
        var list = all.Where(x => Matches(_nav, x.Item) && (words.Length == 0 || NameOf(x.Item).Contains(words, StringComparison.OrdinalIgnoreCase) || x.Item.Url.Contains(words, StringComparison.OrdinalIgnoreCase)));
        var ordered = DownloadView.Order(list.Select(x => (x.Item, x.Tag)), now);
        var engines = all.ToDictionary(x => x.Item, x => x.Engine);
        IEnumerable<(DownloadItem Item, ProfileTag? Tag)> sorted = _sort switch
        {
            "name" => ordered.OrderBy(x => NameOf(x.Item), StringComparer.CurrentCultureIgnoreCase),
            "size" => ordered.OrderByDescending(x => x.Item.Total),
            _ => ordered,
        };
        return sorted.Select(x => (x.Item, engines[x.Item], x.Tag));
    }

    private static string NameOf(DownloadItem i) => string.IsNullOrEmpty(i.FileName) ? i.Url : i.FileName;

    /// <summary>The places on the rail: the states, then the kinds.</summary>
    private static readonly (string Id, string Label, char Glyph)[] States =
    [
        ("all", "All downloads", ''), ("live", "Downloading", ''), ("waiting", "Waiting", ''),
        ("paused", "Paused", ''), ("done", "Finished", ''), ("failed", "Need a look", ''),
    ];

    private static readonly (string Id, string Label, char Glyph)[] Kinds =
    [
        ("k:" + FileTypes.Video, "Videos", ''), ("k:" + FileTypes.Music, "Music", ''), ("k:" + FileTypes.Programs, "Programs", ''),
        ("k:" + FileTypes.Compressed, "Archives", ''), ("k:" + FileTypes.Documents, "Documents", ''), ("k:" + FileTypes.Pictures, "Pictures", ''),
        ("k:torrent", "Torrents", TorrentGlyph),
    ];

    /// <summary>A torrent's mark: sharing (Windows' share glyph), as torrents are made by people sharing pieces.</summary>
    internal const char TorrentGlyph = '\uE72D';

    internal static bool Matches(string nav, DownloadItem i)
    {
        var kind = DownloadView.KindOf(i);
        return nav switch
        {
            "all" => true,
            "live" or "waiting" or "paused" or "done" => kind == nav,
            "failed" => kind is "failed" or "missing",
            "k:torrent" => i.Torrent is not null,
            _ when nav.StartsWith("k:", StringComparison.Ordinal) => i.Torrent is null && FileTypes.KindOf(NameOf(i)) == nav[2..],
            _ => true,
        };
    }

    // ---- The title bar ----

    private Grid TitleBar()
    {
        var bar = new Grid { Background = UiKit.Brush("Bg") };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var mark = new Image { Width = 16, Height = 16, Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Source = TrayMarks.Picture(downloads: true, px: 32) };
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(mark);
        name.Children.Add(new TextBlock { Text = "Vireo Downloads", FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Foreground = UiKit.Brush("Text2") });
        bar.Children.Add(name);

        // Search: Ctrl+F; what is typed narrows the list at once.
        var glyph = Glyph('', 14, "Text3");
        glyph.Margin = new Thickness(10, 0, 8, 0);
        _search.Background = Brushes.Transparent;
        _search.BorderThickness = new Thickness(0);
        _search.Foreground = UiKit.Brush("Text");
        _search.CaretBrush = UiKit.Brush("Accent");
        _search.FontSize = 13;
        _search.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(_search, "Search downloads");
        var hint = new TextBlock { Text = "Search downloads", FontSize = 13, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
        var keys = new TextBlock { Text = "Ctrl+F", FontSize = 11, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        var typed = new Grid();
        typed.Children.Add(hint);
        typed.Children.Add(_search);
        var row = new DockPanel();
        DockPanel.SetDock(glyph, Dock.Left);
        DockPanel.SetDock(keys, Dock.Right);
        row.Children.Add(glyph);
        row.Children.Add(keys);
        row.Children.Add(typed);
        var box = new Border { Width = 300, Height = 30, CornerRadius = new CornerRadius(8), Background = UiKit.Brush("Surface2"), Child = row, Cursor = Cursors.IBeam, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        WindowChrome.SetIsHitTestVisibleInChrome(box, true);
        box.MouseLeftButtonDown += (_, _) => _search.Focus();
        _search.TextChanged += (_, _) => { hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; keys.Visibility = hint.Visibility; _rebuild = true; Tick(); };
        Grid.SetColumn(box, 2);
        bar.Children.Add(box);

        var caps = new StackPanel { Orientation = Orientation.Horizontal };
        caps.Children.Add(Caption("", "Minimize", () => WindowState = WindowState.Minimized));
        var max = Caption("", "Maximize", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        StateChanged += (_, _) => { max.Content = WindowState == WindowState.Maximized ? "" : ""; max.ToolTip = WindowState == WindowState.Maximized ? "Restore" : "Maximize"; };
        caps.Children.Add(max);
        caps.Children.Add(Caption("", "Close", Close, close: true));
        Grid.SetColumn(caps, 3);
        bar.Children.Add(caps);
        return bar;
    }

    private static Button Caption(string glyph, string tip, Action click, bool close = false)
    {
        var b = new Button { Content = glyph, Style = (Style)UiKit.Find(close ? "CloseCaptionButton" : "CaptionButton"), Width = 46, Height = 44, ToolTip = tip };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        b.Click += (_, _) => click();
        return b;
    }

    // ---- The rail ----

    private readonly Dictionary<string, (Button Button, TextBlock Count)> _navs = [];
    private readonly TextBlock _kindsHead = new() { Text = "Kinds", FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 16, 0, 6) };

    private Border Rail()
    {
        var add = new Button { Style = (Style)UiKit.Find("PrimaryButton"), Height = 40, Margin = new Thickness(0, 4, 0, 12), HorizontalAlignment = HorizontalAlignment.Stretch };
        var addFace = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var plus = Glyph('', 14, "AccentInk");
        plus.Margin = new Thickness(0, 0, 8, 0);
        addFace.Children.Add(plus);
        addFace.Children.Add(new TextBlock { Text = "Add", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        add.Content = addFace;
        System.Windows.Automation.AutomationProperties.SetName(add, "Add");
        add.Click += (_, _) => OpenAddMenu(add);
        _rail.Children.Add(add);
        foreach (var s in States) _rail.Children.Add(Nav(s.Id, s.Label, s.Glyph));
        _kindsHead.Foreground = UiKit.Brush("Text3");
        _rail.Children.Add(_kindsHead);
        foreach (var k in Kinds) _rail.Children.Add(Nav(k.Id, k.Label, k.Glyph));

        // The foot: the speed limit for everything, and the way to the rest of the settings.
        var foot = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        var limitBox = new StackPanel();
        limitBox.Children.Add(new TextBlock { Text = "Speed limit", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 0, 0, 8) });
        _limitTrack.Child = LimitChoices();
        limitBox.Children.Add(_limitTrack);
        foot.Children.Add(new Border { Background = UiKit.Brush("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), Child = limitBox });
        var settings = NavButton("Download settings", '');
        settings.Click += (_, _) => ShowSettingsPage();
        _settingsButton = settings;
        foot.Children.Add(settings);

        var grid = new Grid { Margin = new Thickness(12, 8, 12, 12) };
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new ScrollViewer { Content = _rail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Grid.SetRow(foot, 1);
        grid.Children.Add(foot);
        return new Border { Background = UiKit.Brush("Bg"), Child = grid };
    }

    private static readonly (string Label, int KBps)[] Limits = [("None", 0), ("5 MB/s", 5 * 1024), ("1 MB/s", 1024)];

    private UIElement LimitChoices()
    {
        var now = _limit();
        var current = Limits.Any(l => l.KBps == now) ? now : -1;
        var choices = new List<(string, int)>(Limits);
        if (current < 0) choices.Add(($"{Format.Bytes(now * 1024L)}/s", now)); // a limit chosen in Settings stays as it is
        return UiKit.Segmented<int>(choices, now, v => { _setLimit(v); });
    }

    private Button Nav(string id, string label, char glyph)
    {
        var b = NavButton(label, glyph, out var count);
        b.Click += (_, _) =>
        {
            var was = _nav;
            _nav = id;
            _rebuild = true;
            if (_settingsShown) HideSettingsPage();
            NavLook();
            Tick();
            if (was != id) Rise(_scroll, 6); // the new list settles in
        };
        _navs[id] = (b, count);
        return b;
    }

    private static Button NavButton(string label, char glyph) => NavButton(label, glyph, out _);

    private static Button NavButton(string label, char glyph, out TextBlock count)
    {
        var dock = new DockPanel { Height = 34 };
        var g = Glyph(glyph, 15, "Text2");
        g.Width = 20;
        g.Margin = new Thickness(10, 0, 10, 0);
        count = new TextBlock { FontSize = 12, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        DockPanel.SetDock(g, Dock.Left);
        DockPanel.SetDock(count, Dock.Right);
        dock.Children.Add(g);
        dock.Children.Add(count);
        dock.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = UiKit.Brush("Text2") });
        var face = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = dock };
        var b = new Button { Content = face, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1) };
        b.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        b.MouseEnter += (_, _) => { if (b.Tag as string != "on") face.Background = UiKit.Brush("Hover"); };
        b.MouseLeave += (_, _) => { if (b.Tag as string != "on") face.Background = Brushes.Transparent; };
        System.Windows.Automation.AutomationProperties.SetName(b, label);
        return b;
    }

    private void NavLook()
    {
        if (_settingsButton?.Content is Border sf)
        {
            _settingsButton.Tag = _settingsShown ? "on" : null;
            sf.Background = _settingsShown ? UiKit.Brush("Surface3") : Brushes.Transparent;
            if (sf.Child is DockPanel sd && sd.Children.OfType<TextBlock>().LastOrDefault() is { } sl) { sl.Foreground = UiKit.Brush(_settingsShown ? "Text" : "Text2"); sl.FontWeight = _settingsShown ? FontWeights.SemiBold : FontWeights.Normal; }
        }
        foreach (var (id, (b, _)) in _navs)
        {
            var on = !_settingsShown && id == _nav;
            b.Tag = on ? "on" : null;
            if (b.Content is not Border face) continue;
            face.Background = on ? UiKit.Brush("Surface3") : Brushes.Transparent;
            if (face.Child is DockPanel dock && dock.Children.OfType<TextBlock>().LastOrDefault() is { } label) { label.Foreground = UiKit.Brush(on ? "Text" : "Text2"); label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
        }
        _title.Text = States.Concat(Kinds).FirstOrDefault(n => n.Id == _nav).Label ?? "All downloads";
    }

    private void RailCounts(List<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> all)
    {
        if (_navs.Count == 0) return;
        if (_title.Text.Length == 0) NavLook();
        var anyKind = false;
        foreach (var (id, (b, count)) in _navs)
        {
            var n = all.Count(x => Matches(id, x.Item));
            count.Text = n > 0 ? n.ToString(CultureInfo.InvariantCulture) : "";
            if (id.StartsWith("k:", StringComparison.Ordinal))
            {
                // A kind with nothing in it is left out (unless it is the place being looked at).
                var show = n > 0 || id == _nav;
                b.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                anyKind |= show;
            }
        }
        _kindsHead.Visibility = anyKind ? Visibility.Visible : Visibility.Collapsed;
        if (_limitTrack.Tag as int? != _limit()) { _limitTrack.Tag = _limit(); _limitTrack.Child = LimitChoices(); }
    }

    // ---- The middle: the speed, the tools, the list ----

    private Grid Main()
    {
        var grid = new Grid { Background = UiKit.Brush("Bg") };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        _num.Foreground = UiKit.Brush("Accent");
        _num.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        _unit.FontFamily = UiKit.Mono;
        _unit.Foreground = UiKit.Brush("Text2");
        _done.Foreground = UiKit.Brush("Text2");
        var figure = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        figure.Children.Add(_num);
        figure.Children.Add(_unit);
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 6) };
        side.Children.Add(_count);
        side.Children.Add(_done);
        var top = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        top.Children.Add(side);
        top.Children.Add(figure);
        var head = new StackPanel { Margin = new Thickness(24, 16, 24, 6) };
        head.Children.Add(top);
        _graph.Margin = new Thickness(0, 6, 0, 0);
        head.Children.Add(_graph);
        grid.Children.Add(head);

        var tools = new DockPanel { Margin = new Thickness(24, 14, 20, 8), Height = 34 };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _detailsToggle = Ghost("Details", '\uE8A0', () => SetDetails(true));
        _detailsToggle.Visibility = Visibility.Collapsed;
        right.Children.Add(Ghost("Pause all", '', PauseAll));
        right.Children.Add(Ghost("Resume all", '', () => DownloadActions.ResumeAll(_sources().Select(s => s.Engine))));
        right.Children.Add(_sortButton);
        right.Children.Add(_detailsToggle);
        DockPanel.SetDock(right, Dock.Right);
        tools.Children.Add(right);
        tools.Children.Add(_title);
        Grid.SetRow(tools, 1);
        grid.Children.Add(tools);

        _scroll.Content = _list;
        Grid.SetRow(_scroll, 2);
        grid.Children.Add(_scroll);
        return grid;
    }

    private void PauseAll()
    {
        foreach (var (engine, _) in _sources())
            foreach (var i in engine.Items.Where(i => i.Parent is null && i.State is DownloadState.Downloading or DownloadState.Queued)) engine.Pause(i);
    }

    private static Button Ghost(string text, char? glyph, Action click)
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0) };
        if (glyph is { } g) { var t = Glyph(g, 13, "Text2"); t.Margin = new Thickness(0, 0, 7, 0); face.Children.Add(t); }
        var label = new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Foreground = UiKit.Brush("Text2") };
        face.Children.Add(label);
        var bg = new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Transparent, Child = face, Height = 32 };
        var b = new Button { Content = bg, Cursor = Cursors.Hand, Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        b.MouseEnter += (_, _) => { bg.Background = UiKit.Brush("Hover"); label.Foreground = UiKit.Brush("Text"); };
        b.MouseLeave += (_, _) => { bg.Background = Brushes.Transparent; label.Foreground = UiKit.Brush("Text2"); };
        b.Click += (_, _) => click();
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        return b;
    }

    private void OpenSortMenu()
    {
        var items = new[] { new DownloadMenuItem("new", "Newest first"), new DownloadMenuItem("name", "Name"), new DownloadMenuItem("size", "Size, largest first") };
        var menu = DownloadList.Menu(items, id =>
        {
            _sort = id;
            SetGhostText(_sortButton, items.First(i => i.Id == id).Label);
            _rebuild = true;
            Tick();
        }, extra: id => (id == _sort ? "✓" : null, null), icons: false);
        menu.PlacementTarget = _sortButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static void SetGhostText(Button b, string text)
    {
        if (b.Content is Border { Child: StackPanel face } && face.Children.OfType<TextBlock>().LastOrDefault() is { } label) label.Text = text;
    }

    private void Summary(List<DownloadItem> all)
    {
        var s = DownloadView.Summary(all);
        _num.Text = s.Active ? s.Num : "0";
        _unit.Text = s.Active ? s.Unit : "MB/s";
        _num.Foreground = UiKit.Brush(s.Active ? "Accent" : "Text3");
        _count.Text = s.Count.Length > 0 ? s.Count : "Nothing downloading";
        _done.Text = s.Active ? s.Done : "Ready when you are";
        var histories = _sources().Select(x => x.Engine.SpeedHistory()).ToList();
        var length = histories.Count == 0 ? 0 : histories.Max(h => h.Length);
        _speeds.Clear();
        for (var i = 0; i < length; i++) _speeds.Add(histories.Sum(h => h.Length - length + i >= 0 ? h[h.Length - length + i] : 0));
        _graph.Draw(_speeds);

        // The taskbar button: the total progress, like a copy in File Explorer.
        var live = all.Where(i => i.State == DownloadState.Downloading).ToList();
        var total = live.Sum(i => Math.Max(0, i.Total));
        if (TaskbarItemInfo is { } bar)
        {
            if (live.Count == 0) bar.ProgressState = all.Any(i => i.State == DownloadState.Paused) ? TaskbarItemProgressState.None : TaskbarItemProgressState.None;
            else if (total <= 0) bar.ProgressState = TaskbarItemProgressState.Indeterminate;
            else { bar.ProgressState = TaskbarItemProgressState.Normal; bar.ProgressValue = Math.Clamp((double)live.Sum(i => i.Downloaded) / total, 0, 1); }
        }
    }

    private void Rebuild(List<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> shown, DateTime now)
    {
        var keep = shown.Select(x => x.Item.Id).ToHashSet();
        foreach (var k in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(k);
        _list.Children.Clear();
        string? group = null;
        foreach (var (item, engine, tag) in shown)
        {
            var view = DownloadView.Row(item, tag, now);
            if (_sort == "new" && view.Group != group)
            {
                group = view.Group;
                _list.Children.Add(new TextBlock { Text = group, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(12, _list.Children.Count == 0 ? 6 : 22, 0, 8) });
            }
            if (!_rows.TryGetValue(item.Id, out var row)) row = _rows[item.Id] = new StudioRow(this, item, engine);
            row.Show(view, item);
            row.Chosen(item.Id == _selected);
            _list.Children.Add(row);
        }
        if (shown.Count == 0) _list.Children.Add(EmptyList());
    }

    private UIElement EmptyList()
    {
        var searching = _search.Text.Trim().Length > 0;
        var box = new StackPanel { Margin = new Thickness(32, 64, 32, 0) };
        var g = Glyph(searching ? '' : '', 28, "Text3");
        g.HorizontalAlignment = HorizontalAlignment.Center;
        box.Children.Add(g);
        box.Children.Add(new TextBlock { Text = searching ? "Nothing matches" : _nav == "all" ? "No downloads yet" : "Nothing here", FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) });
        box.Children.Add(new TextBlock
        {
            Text = searching ? "Try fewer words, or look in All downloads." : "Use Add to paste links or open a torrent, or download from any page in Vireo.",
            FontSize = 12, Foreground = UiKit.Brush("Text2"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });
        return box;
    }

    private static UIElement EmptyDetails() => new TextBlock { Text = "Pick a download to see it here.", FontSize = 13, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(0, 24, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };

    // ---- The details panel and the settings page ----

    /// <summary>Opens or closes the details on the right (the list widens into the room); Details above the list brings them back.</summary>
    internal void SetDetails(bool open)
    {
        if (_rightPane is null || _detailsOpen == open) return;
        _detailsOpen = open;
        if (_detailsToggle is not null) _detailsToggle.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (_settingsShown) return; // shown again with the list
        Slide(open);
    }

    private void Slide(bool open)
    {
        if (_rightPane is not { } pane) return;
        var from = pane.Visibility == Visibility.Visible ? pane.ActualWidth : 0;
        pane.BeginAnimation(WidthProperty, null);
        pane.Visibility = Visibility.Visible;
        pane.Width = open ? DetailsWidth : 0;
        if (Motion.Reduced) { if (!open) pane.Visibility = Visibility.Collapsed; return; }
        var anim = new System.Windows.Media.Animation.DoubleAnimation(from, open ? DetailsWidth : 0, TimeSpan.FromMilliseconds(open ? 240 : 200))
        {
            EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
            FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop,
        };
        anim.Completed += (_, _) => { if (!_detailsOpen && !_settingsShown) pane.Visibility = Visibility.Collapsed; };
        pane.BeginAnimation(WidthProperty, anim);
    }

    /// <summary>Download settings, in this window (in the list's place); any place on the rail goes back to the list.</summary>
    internal void ShowSettingsPage()
    {
        if (_body is null || _mainGrid is null || _rightPane is null) return;
        if (_settingsView is null)
        {
            _settingsView = new DownloadSettingsView(this) { Background = UiKit.Brush("Bg") };
            Grid.SetColumn(_settingsView, 1);
            Grid.SetColumnSpan(_settingsView, 2);
            _body.Children.Add(_settingsView);
        }
        _settingsView.Build();
        if (!_settingsShown)
        {
            _settingsShown = true;
            _settingsView.Visibility = Visibility.Visible;
            _mainGrid.Visibility = Visibility.Collapsed;
            _rightPane.Visibility = Visibility.Collapsed;
            Rise(_settingsView, 10);
        }
        NavLook();
    }

    private void HideSettingsPage()
    {
        if (!_settingsShown || _settingsView is null || _mainGrid is null || _rightPane is null) return;
        _settingsShown = false;
        _settingsView.Visibility = Visibility.Collapsed;
        _mainGrid.Visibility = Visibility.Visible;
        _rightPane.BeginAnimation(WidthProperty, null);
        _rightPane.Width = _detailsOpen ? DetailsWidth : 0;
        _rightPane.Visibility = _detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        Rise(_mainGrid, 8);
    }

    internal bool SettingsShownForTest => _settingsShown;
    internal bool DetailsOpenForTest => _detailsOpen;
    internal double DetailsWidthForTest => _rightPane is { Visibility: Visibility.Visible } pane ? pane.ActualWidth : 0;

    /// <summary>Something new in a place settles in: it fades up from a few pixels lower (still when animations are off).</summary>
    private static void Rise(UIElement element, double by, double ms = 220)
    {
        if (Motion.Reduced) return;
        var move = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = move;
        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms * 0.8)) { EasingFunction = ease });
        move.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(by, 0, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
    }

    internal void Select(string id, bool picked = true)
    {
        _selected = id;
        _picked |= picked;
        foreach (var (k, r) in _rows) r.Chosen(k == id);
    }

    // ---- Keys ----

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (ctrl && e.Key == Key.F) { e.Handled = true; _search.Focus(); _search.SelectAll(); return; }
        if (ctrl && e.Key == Key.V && !_search.IsKeyboardFocused) { e.Handled = true; OpenAddLinks(DownloadActions.LinkOnClipboard() ?? (Clipboard.ContainsText() ? Clipboard.GetText() : "")); return; }
        if (e.Key == Key.Escape && _search.Text.Length > 0) { e.Handled = true; _search.Text = ""; return; }
        if (_search.IsKeyboardFocused) { if (e.Key == Key.Down) { e.Handled = true; Step(1); } return; }
        if (e.Key is Key.Down or Key.Up) { e.Handled = true; Step(e.Key == Key.Down ? 1 : -1); }
        else if (e.Key == Key.Enter && _rows.TryGetValue(_selected ?? "", out var r)) { e.Handled = true; r.Enter(); }
        else if (e.Key == Key.Delete && _rows.TryGetValue(_selected ?? "", out var d)) { e.Handled = true; d.Delete(); }
    }

    private void Step(int by)
    {
        var rows = _list.Children.OfType<StudioRow>().ToList();
        if (rows.Count == 0) return;
        var at = rows.FindIndex(r => r.Item.Id == _selected);
        var next = Math.Clamp(at < 0 ? 0 : at + by, 0, rows.Count - 1);
        Select(rows[next].Item.Id);
        rows[next].BringIntoView();
        rows[next].Focus();
        Tick();
    }

    // ---- Adding ----

    private void OpenAddMenu(UIElement under)
    {
        var items = new List<DownloadMenuItem>
        {
            new("links", "Links...", "", "Ctrl+V"),
        };
        if (TorrentsOn()) items.Add(new("torrent", "A torrent file...", "\uE8E5"));
        var menu = DownloadList.Menu(items, id =>
        {
            if (id == "links") OpenAddLinks(DownloadActions.LinkOnClipboard() ?? "");
            else if (id == "torrent") OpenTorrentFile();
        });
        menu.PlacementTarget = under;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>Add links: one or many, one per line. Links to files start at once; each torrent opens its own sheet.</summary>
    internal AddLinksSheet OpenAddLinks(string text)
    {
        var sheet = new AddLinksSheet(this, text, TorrentsOn());
        sheet.Added += links =>
        {
            var engine = _sources().FirstOrDefault().Engine;
            if (engine is null) return;
            string? last = null;
            var torrents = new List<string>();
            foreach (var link in links)
            {
                if (IsTorrent(link)) { torrents.Add(link); continue; }
                if (!Uri.TryCreate(link.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;
                last = engine.Add(new DownloadRequest(FileHosts.DirectAddress(uri) ?? link.Trim())).Id;
            }
            if (last is not null) Show(last);
            // After this sheet has gone: one sheet at a time.
            if (torrents.Count > 0) Dispatcher.BeginInvoke(() => OpenTorrents(engine, torrents));
        };
        sheet.Show();
        return sheet;
    }

    private static bool IsTorrent(string link) => link.Trim().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
        || (link.Trim().EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(link.Trim()));

    private void OpenTorrents(DownloadEngine engine, List<string> sources)
    {
        if (sources.Count == 0) return;
        var sheet = OpenTorrent(engine, sources[0]);
        sheet.Closed += (_, _) => Dispatcher.BeginInvoke(() => OpenTorrents(engine, sources.Skip(1).ToList()));
    }

    /// <summary>The Add torrent sheet for a magnet link or a .torrent file (from Add, a page's magnet link, or a file opened with Vireo).</summary>
    internal AddTorrentSheet OpenTorrent(DownloadEngine engine, string source)
    {
        var sheet = new AddTorrentSheet(this, engine, source, engine.Options.TorrentShare);
        sheet.Added += item => Show(item.Id);
        sheet.Show();
        return sheet;
    }

    private void Show(string id)
    {
        _nav = "all";
        NavLook();
        Select(id);
        _rebuild = true;
        Tick();
    }

    private void OpenTorrentFile()
    {
        var pick = new Microsoft.Win32.OpenFileDialog { Filter = "Torrent files (*.torrent)|*.torrent", Title = "Open a torrent" };
        if (pick.ShowDialog(this) != true) return;
        if (_sources().FirstOrDefault().Engine is { } engine) OpenTorrent(engine, pick.FileName);
    }

    // ---- The window's place ----

    private void Place(string place)
    {
        var p = place.Split(',');
        if (p.Length < 5 || !double.TryParse(p[0], CultureInfo.InvariantCulture, out var x) || !double.TryParse(p[1], CultureInfo.InvariantCulture, out var y)
            || !double.TryParse(p[2], CultureInfo.InvariantCulture, out var w) || !double.TryParse(p[3], CultureInfo.InvariantCulture, out var h)) return;
        // Only a place that is still on a screen (a second screen may be gone).
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.IntersectsWith(new Rect(x + 40, y + 10, Math.Max(1, w - 80), 30))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = x; Top = y; Width = Math.Max(MinWidth, w); Height = Math.Max(MinHeight, h);
        if (p[4] == "1") Loaded += (_, _) => WindowState = WindowState.Maximized;
    }

    private void KeepPlace()
    {
        if (!IsLoaded || WindowState == WindowState.Minimized) return;
        var r = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
        if (r.IsEmpty) return;
        PlaceChanged?.Invoke(string.Join(",", new[] { r.X, r.Y, r.Width, r.Height }.Select(v => Math.Round(v).ToString(CultureInfo.InvariantCulture))) + (WindowState == WindowState.Maximized ? ",1" : ",0"));
    }

    // ---- Small parts ----

    internal static TextBlock Glyph(char code, double size, string brush) => new()
    {
        Text = code.ToString(), FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = size, Foreground = UiKit.Brush(brush),
        VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center,
    };

    // ---- For tests ----

    internal string NavForTest { get => _nav; set { _nav = value; _rebuild = true; NavLook(); Tick(); } }
    /// <summary>Presses a place on the rail, as the pointer does.</summary>
    internal void PressNavForTest(string key) => _navs[key].Button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    internal string SearchForTest { set => _search.Text = value; }
    internal IReadOnlyList<string> ShownForTest => _list.Children.OfType<StudioRow>().Select(r => r.Item.Id).ToList();
    internal string? SelectedForTest => _selected;
    internal string DetailsTextForTest => _pane?.TextForTest() ?? "";
    internal void SelectForTest(string id) { Select(id); Tick(); }
    internal string CountsForTest => string.Join(",", _navs.Where(n => n.Value.Button.Visibility == Visibility.Visible).Select(n => n.Key + "=" + n.Value.Count.Text));
    internal double TaskbarProgressForTest => TaskbarItemInfo?.ProgressValue ?? -1;

    /// <summary>One download in the list: its icon, name, size, speed and time left, its bar and its words.</summary>
    private sealed class StudioRow : Border
    {
        private readonly DownloadsStudio _studio;
        private readonly DownloadEngine _engine;
        internal DownloadItem Item { get; }
        private readonly Image _icon = new() { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _noIcon = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Background = UiKit.Brush("Surface3"), Visibility = Visibility.Collapsed };
        private readonly TextBlock _name = new() { FontSize = 13.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _tag = new() { CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly TextBlock _size = Col(), _speed = Col(), _left = Col();
        private readonly Border _bar = new() { Height = 3, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 6, 0, 6), Background = UiKit.Brush("Line2") };
        private readonly Border _fill = new() { CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _meta = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = UiKit.Brush("Text2") };
        private bool _chosen;
        private string _kind = "";
        private DockPanel? _nameCell;

        private static TextBlock Col() => new() { FontSize = 12, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text2"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

        public StudioRow(DownloadsStudio studio, DownloadItem item, DownloadEngine engine)
        {
            _studio = studio;
            Item = item;
            _engine = engine;
            CornerRadius = new CornerRadius(10);
            Padding = new Thickness(12, 10, 14, 10);
            Margin = new Thickness(0, 2, 0, 2);
            BorderThickness = new Thickness(1);
            BorderBrush = Brushes.Transparent;
            Background = Brushes.Transparent;
            Focusable = true;
            FocusVisualStyle = null;
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);

            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            var name = new DockPanel();
            DockPanel.SetDock(_tag, Dock.Right);
            name.Children.Add(_tag);
            name.Children.Add(_name);
            line.Children.Add(name);
            _nameCell = name;
            Grid.SetColumn(_size, 1); line.Children.Add(_size);
            Grid.SetColumn(_speed, 2); line.Children.Add(_speed);
            Grid.SetColumn(_left, 3); line.Children.Add(_left);
            _fill.Background = UiKit.Brush("Accent");
            _bar.Child = _fill;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(line);
            text.Children.Add(_bar);
            text.Children.Add(_meta);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(_noIcon);
            grid.Children.Add(_icon);
            Grid.SetColumn(text, 2);
            grid.Children.Add(text);
            Child = grid;
            _bar.SizeChanged += (_, _) => Fill();

            MouseEnter += (_, _) => Look();
            MouseLeave += (_, _) => Look();
            MouseLeftButtonDown += (_, e) =>
            {
                _studio.Select(Item.Id);
                Focus();
                _studio.Tick();
                if (e.ClickCount == 2) Enter();
            };
            MouseRightButtonUp += (_, e) => { e.Handled = true; _studio.Select(Item.Id); _studio.Tick(); OpenMenu(null); };
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { e.Handled = true; OpenMenu(this); }
            };
        }

        internal void Chosen(bool on) { _chosen = on; Look(); }

        private void Look()
        {
            Background = _chosen ? UiKit.Brush("Surface2") : IsMouseOver ? UiKit.Brush("Hover") : Brushes.Transparent;
            BorderBrush = _chosen ? UiKit.Brush("Line2") : Brushes.Transparent;
        }

        internal void Enter()
        {
            var k = DownloadView.KindOf(Item);
            if (k == "done") DownloadActions.Open(Item);
            else if (k == "paused") _engine.Resume(Item);
            else if (k == "failed") DownloadActions.Retry(_engine, Item);
        }

        internal void Delete()
        {
            if (DownloadView.KindOf(Item) is "live" or "waiting" or "paused") _engine.Cancel(Item);
            else _engine.Remove(Item);
        }

        internal void OpenMenu(UIElement? under)
        {
            var kind = DownloadView.KindOf(Item);
            var items = DownloadMenus.ForRow(kind).ToList();
            if (Item.Torrent is { } t)
            {
                // A torrent has no single link to copy or download again in the usual way; sharing can be stopped.
                items.RemoveAll(m => m.Id is "again" or "checksum");
                if (t.Sharing) items.Insert(0, new DownloadMenuItem("stopshare", "Stop sharing", ""));
            }
            var menu = DownloadList.Menu(items, id =>
            {
                if (id == "stopshare") { _engine.StopSharing(Item); return; }
                DownloadMenus.Do(id, _engine, Item, _studio, () => _studio._pane?.ShowChecksum());
            }, icons: false);
            menu.PlacementTarget = under ?? this;
            menu.Placement = under is null ? PlacementMode.MousePoint : PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private double _share;

        private void Fill()
        {
            var w = _bar.ActualWidth;
            _fill.Width = Math.Max(0, w * Math.Clamp(_share, 0, 1));
        }

        public void Show(DownloadRowView v, DownloadItem i)
        {
            ToolTip = v.Detail;
            System.Windows.Automation.AutomationProperties.SetName(this, $"{v.Name}. {string.Join(", ", new[] { v.Word, v.Figures, v.Note, v.Right, v.Reason }.Where(s => s.Length > 0))}");
            _name.Text = v.Name;
            _name.Foreground = UiKit.Brush(v.Kind is "missing" or "cancelled" ? "Text3" : "Text");
            if (i.Torrent is not null)
            {
                _noIcon.Background = UiKit.Brush("AccentSoft");
                _noIcon.Child ??= Glyph(TorrentGlyph, 14, "Accent");
                _noIcon.Visibility = Visibility.Visible;
            }
            else
            {
                if (_icon.Source is null && FileIcons.Icon(FileIcons.KeyOf(v.Path)) is { } img) _icon.Source = img;
                _noIcon.Visibility = _icon.Source is null ? Visibility.Visible : Visibility.Collapsed;
            }

            // A small word after the name: TORRENT, LIVE (a recording).
            var tag = i.Torrent is not null ? "TORRENT" : i.Stream is { } s && s.Live ? "LIVE" : null;
            if (tag is null) _tag.Visibility = Visibility.Collapsed;
            else
            {
                _tag.Visibility = Visibility.Visible;
                var live = tag == "LIVE";
                _tag.Background = UiKit.Brush(live ? "Danger" : "AccentSoft");
                _tag.Child = new TextBlock { Text = tag, FontSize = 9.5, FontWeight = FontWeights.Bold, FontFamily = UiKit.Mono, Foreground = live ? Brushes.White : UiKit.Brush("Accent") };
                _tag.Opacity = live ? 0.9 : 1;
            }

            var running = v.Kind is "live" or "waiting" or "paused";
            _size.Text = i.Total > 0 ? Format.Bytes(i.Total) : running ? "?" : "";
            _speed.Text = v.Kind == "live" && i.Speed > 1 ? Format.Speed(i.Speed) : "";
            _left.Text = v.Right;
            // Nothing moving (finished, failed): no speed or time left, so the name takes their room and the size sits at the end.
            var still = _speed.Text.Length == 0 && _left.Text.Length == 0;
            if (_nameCell is not null) Grid.SetColumnSpan(_nameCell, still ? 3 : 1);
            Grid.SetColumn(_size, still ? 3 : 1);
            _bar.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            _fill.Background = UiKit.Brush(v.Kind == "live" ? "Accent" : "Text3");
            _share = Math.Max(0, v.Share);
            Fill();

            _meta.Inlines.Clear();
            if (v.Kind == "failed")
            {
                _meta.Foreground = UiKit.Brush("Danger");
                _meta.Inlines.Add(new Run(v.Reason));
            }
            else
            {
                _meta.Foreground = UiKit.Brush("Text2");
                var parts = new List<Inline>();
                if (i.Torrent is { } t && v.Kind is "live" or "done")
                {
                    if (v.Kind == "live") parts.Add(new Run(DownloadView.Sizes(i.Downloaded, i.Total)) { FontFamily = UiKit.Mono });
                    parts.Add(new Run(t.Sharing ? (t.UploadSpeed > 1 ? $"Sharing · {Format.Speed(t.UploadSpeed)} up" : "Sharing") : $"{t.Peers} {(t.Peers == 1 ? "peer" : "peers")}"));
                    if (v.Kind == "done" && !t.Sharing) parts.Add(new Run(v.Figures) { FontFamily = UiKit.Mono });
                }
                else
                {
                    if (v.Word.Length > 0) parts.Add(new Run(v.Word));
                    if (v.Figures.Length > 0) parts.Add(new Run(v.Figures) { FontFamily = UiKit.Mono });
                    if (v.Note.Length > 0) parts.Add(new Run(v.Note));
                }
                if (v.Profile is { } p) parts.Add(new Run(p.Name));
                for (var k = 0; k < parts.Count; k++) { if (k > 0) _meta.Inlines.Add(new Run(" · ")); _meta.Inlines.Add(parts[k]); }
            }
            if (_kind != v.Kind) { _kind = v.Kind; Look(); }
        }
    }

    /// <summary>
    /// The chosen download, on the right: its name and state, how far it is, its connections (a file) or its pieces, peers,
    /// sharing and files (a torrent), where it came from and where it is saved, and what can be done with it.
    /// </summary>
    private sealed class DetailsPane : StackPanel
    {
        private readonly DownloadsStudio _studio;
        private readonly DownloadEngine _engine;
        private readonly ProfileTag? _tag;
        internal DownloadItem Item { get; }
        private readonly TextBlock _state = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        private readonly TextBlock _pct = new() { FontSize = 40, FontWeight = FontWeights.SemiBold, LineHeight = 44 };
        private readonly TextBlock _of = new() { FontSize = 12, FontFamily = UiKit.Mono, Margin = new Thickness(10, 0, 0, 8), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 6, 0, 0) };
        private readonly StackPanel _lanes = new();
        private readonly TextBlock _lanesHead = new() { FontSize = 11, FontFamily = UiKit.Mono, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly StackPanel _big = new();
        private readonly StackPanel _connections = new();
        private readonly StackPanel _torrent = new();
        private readonly StackPanel _about = new();
        private readonly WrapPanel _acts = new() { Margin = new Thickness(0, 16, 0, 0) };
        private readonly StackPanel _checksum = new();
        private PieceMap? _pieces;
        private string _kind = "";
        private string _aboutKey = "";

        public DetailsPane(DownloadsStudio studio, DownloadItem item, DownloadEngine engine, ProfileTag? tag)
        {
            _studio = studio;
            Item = item;
            _engine = engine;
            _tag = tag;
            var name = new TextBlock { Text = NameOf(item), FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 64, TextTrimming = TextTrimming.CharacterEllipsis };
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(name);
            words.Children.Add(_state);
            FrameworkElement icon;
            if (item.Torrent is not null)
                icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = UiKit.Brush("AccentSoft"), Child = Glyph(TorrentGlyph, 18, "Accent") };
            else
            {
                var image = new Image { Width = 40, Height = 40, Source = FileIcons.Icon(FileIcons.KeyOf(item.FinalPath)) };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
                icon = image;
            }
            icon.Margin = new Thickness(0, 0, 14, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            var head = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            head.Children.Add(icon);
            head.Children.Add(words);
            Children.Add(head);

            _pct.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
            var figure = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
            figure.Children.Add(_pct);
            figure.Children.Add(_of);
            _big.Children.Add(figure);
            _big.Children.Add(_chips);
            Children.Add(_big);

            var lanesTitle = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
            DockPanel.SetDock(_lanesHead, Dock.Right);
            lanesTitle.Children.Add(_lanesHead);
            lanesTitle.Children.Add(Section("Connections"));
            _connections.Children.Add(lanesTitle);
            _connections.Children.Add(_lanes);
            Children.Add(_connections);
            Children.Add(_torrent);
            Children.Add(_about);
            Children.Add(_checksum);
            Children.Add(_acts);
            Update();
        }

        private static TextBlock Section(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold };

        internal void ShowChecksum()
        {
            if (_checksum.Children.Count > 0) { _checksum.Children.Clear(); return; }
            _checksum.Children.Add(new ChecksumBox(Item.FinalPath) { Margin = new Thickness(0, 16, 0, 0) });
        }

        public void Update()
        {
            var v = DownloadView.Row(Item, _tag, DateTime.Now);
            var t = Item.Torrent;
            _state.Inlines.Clear();
            var state = v.Kind switch
            {
                "live" => t is not null ? $"Downloading from {t.Peers} {(t.Peers == 1 ? "peer" : "peers")}" : Item.Stream is { Live: true } ? "Recording live" : Item.Note ?? "Downloading",
                "waiting" => "Waiting to start",
                "paused" => "Paused",
                "failed" => v.Reason,
                "done" => t is { Sharing: true } ? "Saved. Sharing with others" : "Saved",
                "missing" => "Moved or deleted",
                _ => "Cancelled",
            };
            if (v.Kind == "failed") _state.Inlines.Add(new Run("  ") { FontFamily = (FontFamily)UiKit.Find("Icons"), Foreground = UiKit.Brush("Danger") });
            _state.Inlines.Add(new Run(state));
            _state.Foreground = UiKit.Brush(v.Kind == "failed" ? "Danger" : "Text2");

            var running = v.Kind is "live" or "waiting" or "paused";
            _big.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (running)
            {
                _pct.Text = Item.Total > 0 ? $"{Math.Floor(Item.Fraction * 100):0}%" : Format.Bytes(Item.Downloaded);
                _pct.Foreground = UiKit.Brush(v.Kind == "live" ? "Text" : "Text2");
                _of.Text = Item.Total > 0 ? DownloadView.Sizes(Item.Downloaded, Item.Total) : "so far";
                _of.Foreground = UiKit.Brush("Text2");
                _chips.Children.Clear();
                _chips.Children.Add(Chip(v.Kind == "live" && Item.Speed > 1 ? Format.Speed(Item.Speed) : "Not moving", on: v.Kind == "live"));
                if (v.Right.Length > 0) _chips.Children.Add(Chip(v.Right, on: false));
                if (Item.ActiveConnections > 0 && t is null) _chips.Children.Add(Chip($"{Item.ActiveConnections} {(Item.ActiveConnections == 1 ? "connection" : "connections")}", on: false));
            }

            // A file split across connections: one lane each, filling as its part arrives.
            List<Segment> segments;
            lock (Item.Lock) segments = Item.Segments.Select(s => new Segment { Start = s.Start, End = s.End, Done = s.Done, Active = s.Active }).OrderBy(s => s.Start).ToList();
            var lanes = running && t is null && segments.Count > 1 && Item.Total > 0;
            _connections.Visibility = lanes ? Visibility.Visible : Visibility.Collapsed;
            if (lanes)
            {
                _lanesHead.Text = $"{segments.Count(s => s.Active)} at once";
                _lanesHead.Foreground = UiKit.Brush("Text3");
                while (_lanes.Children.Count > segments.Count) _lanes.Children.RemoveAt(_lanes.Children.Count - 1);
                for (var k = 0; k < segments.Count; k++)
                {
                    if (_lanes.Children.Count <= k) _lanes.Children.Add(new Lane());
                    ((Lane)_lanes.Children[k]).Show(k + 1, segments[k], v.Kind == "live");
                }
            }

            // A torrent: its pieces, the people it comes from, sharing, and its files.
            _torrent.Visibility = t is null ? Visibility.Collapsed : Visibility.Visible;
            if (t is not null) Torrent(t, v.Kind);

            var aboutKey = v.Kind + Item.FinalPath + Item.Total;
            if (aboutKey != _aboutKey) { _aboutKey = aboutKey; About(v); }
            if (_kind != v.Kind) { _kind = v.Kind; Actions(v.Kind); }
            else if (t is not null) Actions(v.Kind); // Stop sharing comes and goes
        }

        private TorrentFilesView? _files;
        private readonly TextBlock _peers = Figure(), _seeds = Figure(), _up = Figure();
        private readonly Border _shareFill = new() { HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2) };
        private readonly TextBlock _shareHead = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
        private readonly TextBlock _shareFigure = new() { FontSize = 11, FontFamily = UiKit.Mono, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly TextBlock _shareNote = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        private readonly TextBlock _piecesHead = new() { FontSize = 11, FontFamily = UiKit.Mono, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly StackPanel _piecesBox = new();

        private static TextBlock Figure() => new() { FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };

        private void Torrent(TorrentInfo t, string kind)
        {
            if (_torrent.Children.Count == 0)
            {
                var title = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
                DockPanel.SetDock(_piecesHead, Dock.Right);
                title.Children.Add(_piecesHead);
                title.Children.Add(Section("Pieces"));
                _pieces = new PieceMap();
                _piecesBox.Children.Add(title);
                _piecesBox.Children.Add(_pieces);
                var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                foreach (var (label, brush) in new[] { ("Have", "Accent"), ("Still needed", "Surface3") })
                {
                    legend.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = UiKit.Brush(brush), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                    legend.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(0, 0, 14, 0) });
                }
                _piecesBox.Children.Add(legend);
                _torrent.Children.Add(_piecesBox);

                var people = new Grid { Margin = new Thickness(0, 18, 0, 0) };
                for (var k = 0; k < 3; k++) people.ColumnDefinitions.Add(new ColumnDefinition());
                var labels = new[] { ("Peers", _peers), ("Seeds", _seeds), ("Upload", _up) };
                for (var k = 0; k < 3; k++)
                {
                    var cell = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
                    cell.Children.Add(labels[k].Item2);
                    cell.Children.Add(new TextBlock { Text = labels[k].Item1, FontSize = 11, Foreground = UiKit.Brush("Text3"), HorizontalAlignment = HorizontalAlignment.Center });
                    var box = new Border { Background = UiKit.Brush("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 8, 6, 8), Margin = new Thickness(k == 0 ? 0 : 4, 0, k == 2 ? 0 : 4, 0), Child = cell };
                    Grid.SetColumn(box, k);
                    people.Children.Add(box);
                }
                _torrent.Children.Add(people);

                var shareTop = new DockPanel();
                DockPanel.SetDock(_shareFigure, Dock.Right);
                shareTop.Children.Add(_shareFigure);
                shareTop.Children.Add(_shareHead);
                var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = UiKit.Brush("Surface3"), Margin = new Thickness(0, 8, 0, 0), Child = _shareFill };
                _shareFill.Background = UiKit.Brush("Accent");
                track.SizeChanged += (_, _) => ShareWidth(t);
                var share = new StackPanel();
                share.Children.Add(shareTop);
                share.Children.Add(track);
                share.Children.Add(_shareNote);
                _torrent.Children.Add(new Border { Background = UiKit.Brush("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0), Child = share, Tag = track });

                _files = new TorrentFilesView(_engine, Item);
                _torrent.Children.Add(_files);
            }
            _piecesBox.Visibility = kind == "done" ? Visibility.Collapsed : Visibility.Visible;
            var bits = t.Pieces();
            _piecesHead.Text = bits.Length > 0 ? $"{bits.Count(b => b == 2)} of {bits.Length}" : "finding the file list";
            _piecesHead.Foreground = UiKit.Brush("Text3");
            _pieces?.Show(bits);
            _peers.Text = t.Peers.ToString(CultureInfo.InvariantCulture);
            _seeds.Text = t.Seeds.ToString(CultureInfo.InvariantCulture);
            _up.Text = t.UploadSpeed > 1 ? Format.Speed(t.UploadSpeed) : "0";
            _shareHead.Text = t.Sharing ? "Sharing" : kind == "done" ? "Shared" : "Shared so far";
            _shareFigure.Text = t.Limit > 0 ? $"{t.Ratio:0.00} of {t.Limit:0.0}" : $"{t.Ratio:0.00}";
            _shareFigure.Foreground = UiKit.Brush("Text3");
            _shareNote.Foreground = UiKit.Brush("Text2");
            _shareNote.Text = t.Sharing
                ? (t.Limit > 0 ? $"Others are downloading from you. It stops by itself at {t.Limit:0.0}." : "Others are downloading from you, until you stop it.")
                : kind == "done" ? "Done sharing." : "You share pieces while you download.";
            ShareWidth(t);
            _files?.Update();
        }

        private void ShareWidth(TorrentInfo t)
        {
            if (_shareFill.Parent is not Border track) return;
            var share = t.Limit > 0 ? Math.Clamp(t.Ratio / t.Limit, 0, 1) : Math.Clamp(t.Ratio, 0, 1);
            _shareFill.Width = Math.Max(0, track.ActualWidth * share);
        }

        private void About(DownloadRowView v)
        {
            _about.Children.Clear();
            _about.Children.Add(new Border { Height = 1, Background = UiKit.Brush("Line"), Margin = new Thickness(0, 20, 0, 14) });
            _about.Children.Add(Section("About it"));
            var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var rows = new List<(string, string, bool)>();
            var page = DownloadView.HostOf(Item.Referer ?? "");
            rows.Add(("From", Item.Torrent is not null ? "A torrent" : page.Length > 0 ? page : DownloadView.HostOf(Item.Url), false));
            if (Item.Torrent is null) rows.Add(("Link", Item.Url.Replace("https://", "").Replace("http://", ""), true));
            rows.Add(("Saved to", Item.Torrent is { } t && t.IsFolder ? System.IO.Path.Combine(Item.Folder, Item.FileName) : Item.Folder, true));
            rows.Add(("Added", Item.CreatedAt.ToString("ddd d MMM, HH:mm", CultureInfo.GetCultureInfo("en-GB")), false));
            if (v.Kind == "done" && Item.Total > 0) rows.Add(("Size", Format.Bytes(Item.Total), false));
            if (v.Kind == "done" && Item.CompletedAt is { } c) rows.Add(("Finished", c.ToString("ddd d MMM, HH:mm", CultureInfo.GetCultureInfo("en-GB")), false));
            if (_tag is { } p) rows.Add(("Profile", p.Name, false));
            if (v.Kind == "failed" && Item.Error is { Length: > 0 } e) rows.Add(("Why", e, false));
            for (var k = 0; k < rows.Count; k++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var key = new TextBlock { Text = rows[k].Item1, FontSize = 12, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(0, 0, 0, 8) };
                var value = new TextBlock { Text = rows[k].Item2, FontSize = rows[k].Item3 ? 11.5 : 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
                if (rows[k].Item3) value.FontFamily = UiKit.Mono;
                Grid.SetRow(key, k);
                Grid.SetRow(value, k);
                Grid.SetColumn(value, 1);
                grid.Children.Add(key);
                grid.Children.Add(value);
            }
            _about.Children.Add(grid);
        }

        private void Actions(string kind)
        {
            _acts.Children.Clear();
            Button P(string text, Action a) { var b = new Button { Content = text, Style = (Style)UiKit.Find("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(0, 0, 8, 8) }; b.Click += (_, _) => { a(); _studio.Tick(); }; return b; }
            Button S(string text, Action a) { var b = DownloadList.FillButton(text, height: 32); b.Margin = new Thickness(0, 0, 8, 8); b.Click += (_, _) => { a(); _studio.Tick(); }; return b; }
            switch (kind)
            {
                case "done":
                    _acts.Children.Add(P("Open", () => DownloadActions.Open(Item)));
                    _acts.Children.Add(S("Show in folder", () => DownloadActions.ShowInFolder(Item)));
                    if (Item.Torrent is { Sharing: true }) _acts.Children.Add(S("Stop sharing", () => _engine.StopSharing(Item)));
                    break;
                case "live" or "waiting":
                    _acts.Children.Add(S("Pause", () => _engine.Pause(Item)));
                    _acts.Children.Add(S("Cancel", () => _engine.Cancel(Item)));
                    break;
                case "paused":
                    _acts.Children.Add(P("Resume", () => _engine.Resume(Item)));
                    _acts.Children.Add(S("Cancel", () => _engine.Cancel(Item)));
                    break;
                case "failed":
                    _acts.Children.Add(P("Try again", () => DownloadActions.Retry(_engine, Item)));
                    _acts.Children.Add(S("Remove", () => _engine.Remove(Item)));
                    break;
                default:
                    _acts.Children.Add(S("Download again", () => DownloadActions.Again(_engine, Item)));
                    _acts.Children.Add(S("Remove", () => _engine.Remove(Item)));
                    break;
            }
            if (Item.Torrent is null) _acts.Children.Add(S("Copy link", () => DownloadActions.CopyLink(Item)));
            Button? more = null;
            more = S("More", () => _studio._rows.GetValueOrDefault(Item.Id)?.OpenMenu(more));
            _acts.Children.Add(more);
        }

        private static Border Chip(string text, bool on) => new()
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 6, 6),
            Background = UiKit.Brush(on ? "AccentSoft" : "Surface2"),
            Child = new TextBlock { Text = text, FontSize = 12, FontFamily = UiKit.Mono, Foreground = UiKit.Brush(on ? "Accent" : "Text2") },
        };

        internal string TextForTest()
        {
            var words = new List<string>();
            void Walk(DependencyObject d)
            {
                if (d is UIElement { Visibility: not Visibility.Visible }) return;
                if (d is TextBlock tb && tb.Text.Length > 0) words.Add(tb.Text);
                if (d is ContentControl { Content: string label }) words.Add(label);
                if (d is ContentPresenter { Content: string inner }) words.Add(inner);
                var n = d is Visual ? VisualTreeHelper.GetChildrenCount(d) : 0;
                if (n > 0) for (var i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
                else foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()) Walk(c);
            }
            Walk(this);
            return string.Join(" | ", words);
        }
    }

    /// <summary>One connection of a file: its number, the bar of its part, and how much of that part has arrived.</summary>
    private sealed class Lane : Grid
    {
        private readonly TextBlock _n = new() { FontSize = 11, FontFamily = UiKit.Mono, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _track = new() { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _fill = new() { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
        private readonly TextBlock _size = new() { FontSize = 11, FontFamily = UiKit.Mono, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        private double _share;

        public Lane()
        {
            Height = 20;
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
            _n.Foreground = UiKit.Brush("Text3");
            _size.Foreground = UiKit.Brush("Text2");
            _track.Background = UiKit.Brush("Surface3");
            _track.Child = _fill;
            _track.SizeChanged += (_, _) => _fill.Width = _track.ActualWidth * _share;
            Children.Add(_n);
            SetColumn(_track, 1);
            Children.Add(_track);
            SetColumn(_size, 2);
            Children.Add(_size);
        }

        public void Show(int n, Segment s, bool live)
        {
            var length = Math.Max(1, s.End - s.Start + 1);
            var done = Math.Clamp(s.Done - s.Start, 0, length);
            _share = (double)done / length;
            _n.Text = n.ToString(CultureInfo.InvariantCulture);
            _fill.Background = UiKit.Brush(live && s.Active ? "Accent" : done >= length ? "Text3" : "Text3");
            _fill.Opacity = live && s.Active ? 1 : 0.7;
            _fill.Width = _track.ActualWidth * _share;
            _size.Text = done >= length ? "done" : Format.Bytes(done);
        }
    }

    /// <summary>A torrent's pieces as a grid of small squares: have, coming in now, still needed (256 squares at most).</summary>
    private sealed class PieceMap : FrameworkElement
    {
        private byte[] _bits = [];

        // 32 squares across and 8 down, each a square: as tall as its width allows.
        protected override Size MeasureOverride(Size available)
        {
            var w = double.IsInfinity(available.Width) ? 300 : available.Width;
            return new Size(w, w / 32 * 8);
        }

        public void Show(byte[] bits)
        {
            _bits = bits;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            const int cols = 32, rows = 8;
            var w = ActualWidth;
            if (w < 40) return;
            var cell = w / cols;
            var size = Math.Max(2, cell - 2);
            var have = UiKit.Brush("Accent");
            var coming = UiKit.Brush("AccentSoft");
            var need = UiKit.Brush("Surface3");
            var n = cols * rows;
            for (var k = 0; k < n; k++)
            {
                // Each square stands for a run of pieces: it has them all, some are coming, or some are still needed.
                byte state = 0;
                if (_bits.Length > 0)
                {
                    var from = (int)((long)k * _bits.Length / n);
                    var to = Math.Max(from + 1, (int)((long)(k + 1) * _bits.Length / n));
                    var all = true; var any = false;
                    for (var p = from; p < to && p < _bits.Length; p++) { if (_bits[p] != 2) all = false; if (_bits[p] == 1) any = true; }
                    state = all ? (byte)2 : any ? (byte)1 : (byte)0;
                }
                var x = k % cols * cell;
                var y = k / cols * cell;
                dc.DrawRoundedRectangle(state == 2 ? have : state == 1 ? coming : need, null, new Rect(x, y, size, size), 1.5, 1.5);
            }
        }
    }

    /// <summary>A torrent's files: a box to download it or not, its size and its own progress, and its priority.</summary>
    private sealed class TorrentFilesView : StackPanel
    {
        private readonly DownloadEngine _engine;
        private readonly DownloadItem _item;
        private readonly TextBlock _head = new() { FontSize = 11, FontFamily = UiKit.Mono, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly StackPanel _rows = new();
        private string _key = "";

        public TorrentFilesView(DownloadEngine engine, DownloadItem item)
        {
            _engine = engine;
            _item = item;
            var title = new DockPanel { Margin = new Thickness(0, 20, 0, 8) };
            DockPanel.SetDock(_head, Dock.Right);
            title.Children.Add(_head);
            title.Children.Add(new TextBlock { Text = "Files", FontSize = 12, FontWeight = FontWeights.SemiBold });
            Children.Add(title);
            Children.Add(_rows);
        }

        public void Update()
        {
            if (_item.Torrent is not { } t) return;
            var files = t.Files();
            _head.Text = files.Count == 0 ? "" : $"{files.Count(f => f.Priority != TorrentPriority.Skip)} of {files.Count} chosen";
            _head.Foreground = UiKit.Brush("Text3");
            var key = DownloadView.KindOf(_item) + string.Join("|", files.Select(f => f.Path + f.Priority + (int)(f.Fraction * 50)));
            if (key == _key) return;
            _key = key;
            _rows.Children.Clear();
            var done = DownloadView.KindOf(_item) == "done";
            foreach (var f in files)
            {
                var on = f.Priority != TorrentPriority.Skip;
                var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), IsEnabled = !done };
                System.Windows.Automation.AutomationProperties.SetName(box, "Download " + f.Path);
                var path = f.Path;
                box.Click += (_, _) => _engine.SetTorrentFilePriority(_item, path, box.IsChecked == true ? TorrentPriority.Normal : TorrentPriority.Skip);
                var name = new TextBlock { Text = System.IO.Path.GetFileName(f.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Path, Foreground = UiKit.Brush(on ? "Text" : "Text3") };
                var size = new TextBlock { Text = Format.Bytes(f.Size), FontSize = 11, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                var prio = DownloadList.FillButton(on ? (f.Priority == TorrentPriority.High ? "First" : "Normal") : "Skip", height: 24, size: 11.5);
                prio.IsEnabled = !done;
                prio.Click += (_, _) =>
                {
                    var items = new[] { new DownloadMenuItem("high", "Download first"), new DownloadMenuItem("normal", "Normal"), new DownloadMenuItem("skip", "Skip this file") };
                    var menu = DownloadList.Menu(items, id => _engine.SetTorrentFilePriority(_item, path, id == "high" ? TorrentPriority.High : id == "skip" ? TorrentPriority.Skip : TorrentPriority.Normal), icons: false);
                    menu.PlacementTarget = prio;
                    menu.Placement = PlacementMode.Bottom;
                    menu.IsOpen = true;
                };
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(name);
                if (on && !done && f.Size > 1024 * 1024)
                {
                    var bar = new Border { Height = 2, CornerRadius = new CornerRadius(1), Background = UiKit.Brush("Surface3"), Margin = new Thickness(0, 4, 0, 0) };
                    var fill = new Border { Background = UiKit.Brush("Accent"), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(1) };
                    bar.Child = fill;
                    var share = f.Fraction;
                    bar.SizeChanged += (_, _) => fill.Width = bar.ActualWidth * share;
                    text.Children.Add(bar);
                }
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                DockPanel.SetDock(box, Dock.Left);
                DockPanel.SetDock(prio, Dock.Right);
                DockPanel.SetDock(size, Dock.Right);
                row.Children.Add(box);
                row.Children.Add(prio);
                row.Children.Add(size);
                row.Children.Add(text);
                _rows.Children.Add(row);
            }
        }
    }
}

/// <summary>The last minute's speed: a soft line over a fading fill (the same drawing as the tray flyout's).</summary>
internal sealed class SpeedGraph : Grid
{
    private readonly System.Windows.Shapes.Path _line = new() { StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round };
    private readonly System.Windows.Shapes.Path _area = new();
    private readonly double _h;
    private List<double> _speeds = [];

    public SpeedGraph(double height)
    {
        _h = height;
        Height = height;
        var accent = ((SolidColorBrush)UiKit.Brush("Accent")).Color;
        _line.Stroke = UiKit.Brush("Accent");
        _area.Fill = new LinearGradientBrush(Color.FromArgb(56, accent.R, accent.G, accent.B), Color.FromArgb(0, accent.R, accent.G, accent.B), 90);
        Children.Add(new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Fill = UiKit.Brush("Line2") });
        Children.Add(_area);
        Children.Add(_line);
        SizeChanged += (_, _) => Draw(_speeds);
    }

    public void Draw(List<double> speeds)
    {
        _speeds = [.. speeds];
        var w = ActualWidth;
        const double n = 60;
        if (w < 10 || _speeds.Count < 2) { _line.Data = _area.Data = null; return; }
        var peak = Math.Max(1, _speeds.Max()) * 1.25;
        var pow = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        var ceiling = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * pow).First(c => c >= peak);
        var pts = _speeds.Select((v, i) => new Point(w - (_speeds.Count - 1 - i) * w / (n - 1), _h - 2 - v / ceiling * (_h - 4))).ToList();
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open()) Curve(g, pts, false);
        using (var g = area.Open())
        {
            Curve(g, pts, true);
            g.LineTo(new Point(w, _h), false, false);
            g.LineTo(new Point(pts[0].X, _h), false, false);
        }
        line.Freeze();
        area.Freeze();
        _line.Data = line;
        _area.Data = area;

        static void Curve(StreamGeometryContext g, List<Point> p, bool filled)
        {
            g.BeginFigure(p[0], filled, filled);
            for (var i = 1; i < p.Count; i++)
            {
                var mid = (p[i - 1].X + p[i].X) / 2;
                g.BezierTo(new Point(mid, p[i - 1].Y), new Point(mid, p[i].Y), p[i], true, true);
            }
        }
    }
}
