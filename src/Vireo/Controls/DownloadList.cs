using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// The downloads list of the tray window: the same design, words and menus as the browser's Downloads panel
/// (Shell/downloads.js), both drawing the rows of Downloads/DownloadView. From the top: the speed of everything at once (only
/// while something downloads), the field to paste a link, then the list: a note after a restart, Now, then the days. It shows
/// every profile's downloads; a row from another profile carries that profile's name and colour.
/// </summary>
public sealed class DownloadList : Grid
{
    private const double Side = 16;
    private readonly Func<IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)>> _sources;
    private readonly HashSet<DownloadEngine> _hooked = [];
    private readonly Dictionary<string, Row> _rows = [];
    private readonly Dictionary<string, (string Group, string Kind, bool Restart)> _shown = [];
    private readonly HashSet<string> _changed = [];
    private readonly List<double> _speeds = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _queued, _drawnOnce, _summaryShown;

    // The top: speed, how many, when all are done, the last minute.
    private readonly Border _now = new() { Margin = new Thickness(Side, 0, Side, 0), ClipToBounds = true, Visibility = Visibility.Collapsed };
    private readonly TextBlock _num = new() { FontSize = 28, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Accent"), LineHeight = 32 };
    private readonly TextBlock _unit = new() { FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(6, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom, Foreground = UiKit.Brush("Text2") };
    private readonly TextBlock _count = new() { FontSize = 12, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _done = new() { FontSize = 12, Foreground = UiKit.Brush("Text2"), HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Path _line = new() { StrokeThickness = 1.5, Stroke = UiKit.Brush("Accent"), StrokeLineJoin = PenLineJoin.Round };
    private readonly Path _area = new();
    private readonly Grid _graph = new() { Height = 32, Margin = new Thickness(0, 8, 0, 12) };

    // Paste a link.
    private readonly TextBox _input = new();
    private readonly Button _go = new() { Content = "Download", Visibility = Visibility.Collapsed, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4) };

    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    private readonly StackPanel _list = new() { Margin = new Thickness(8, 0, 8, 16) };

    /// <summary>The window the list is in (for the delete question).</summary>
    public Window? Owner { get; set; }

    public DownloadList(Func<IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)>> sources)
    {
        _sources = sources;
        TextElement.SetFontFamily(this, (FontFamily)UiKit.Find("UiFont"));
        TextElement.SetForeground(this, UiKit.Brush("Text"));
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        _num.SetValue(Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        _unit.FontFamily = UiKit.Mono;
        var figure = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        figure.Children.Add(_num);
        figure.Children.Add(_unit);
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        side.Children.Add(_count);
        side.Children.Add(_done);
        var top = new DockPanel();
        DockPanel.SetDock(side, Dock.Right);
        top.Children.Add(side);
        top.Children.Add(figure);
        _area.Fill = new LinearGradientBrush(Color.FromArgb(46, Accent.R, Accent.G, Accent.B), Color.FromArgb(0, Accent.R, Accent.G, Accent.B), 90);
        _graph.Children.Add(new Rectangle { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Fill = UiKit.Brush("Line2") });
        _graph.Children.Add(_area);
        _graph.Children.Add(_line);
        _graph.SizeChanged += (_, _) => DrawGraph();
        var nowBox = new StackPanel();
        nowBox.Children.Add(top);
        nowBox.Children.Add(_graph);
        _now.Child = nowBox;
        Children.Add(_now);

        var field = LinkField();
        SetRow(field, 1);
        Children.Add(field);

        _scroll.Content = _list;
        _scroll.SizeChanged += (_, _) => FadeEnd();
        SetRow(_scroll, 2);
        Children.Add(_scroll);

        _timer.Tick += (_, _) => Summary(sample: true);
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        IsVisibleChanged += (_, _) => { if (IsVisible) Start(); else Stop(); };
    }

    private static Color Accent => ((SolidColorBrush)UiKit.Brush("Accent")).Color;

    // ---- Keeping up with the downloads ----

    /// <summary>Starts following the downloads (on show): the whole list now, then what changes.</summary>
    public void Start()
    {
        foreach (var (engine, _) in _sources())
        {
            if (!_hooked.Add(engine)) continue;
            engine.ItemAdded += OnAdded;
            engine.ItemRemoved += OnRemoved;
            engine.ItemChanged += OnChanged;
        }
        Rebuild();
        Summary(sample: true);
        _timer.Start();
        if (DownloadActions.LinkOnClipboard() is { } link && _input.Text.Length == 0) { _input.Text = link; _go.Visibility = Visibility.Visible; }
    }

    /// <summary>Stops following them (on hide): nothing runs for a window no one sees.</summary>
    public void Stop()
    {
        _timer.Stop();
        foreach (var engine in _hooked)
        {
            engine.ItemAdded -= OnAdded;
            engine.ItemRemoved -= OnRemoved;
            engine.ItemChanged -= OnChanged;
        }
        _hooked.Clear();
    }

    private void OnAdded(DownloadItem item) => Dispatcher.BeginInvoke(() => Rebuild(added: item.Id));
    private void OnRemoved(DownloadItem item) => Dispatcher.BeginInvoke(() => Rebuild());

    private void OnChanged(DownloadItem item)
    {
        // Figures move many times a second: gathered and drawn together, at most every 100 ms.
        lock (_changed) _changed.Add(item.Id);
        if (_queued) return;
        _queued = true;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(100);
            _queued = false;
            string[] keys;
            lock (_changed) { keys = [.. _changed]; _changed.Clear(); }
            var now = DateTime.Now;
            var all = All();
            if (all.Any(x => _shown.TryGetValue(x.Item.Id, out var was) && (was.Group != DownloadView.GroupOf(x.Item, now) || was.Kind != DownloadView.KindOf(x.Item) || was.Restart != x.Item.StoppedByClose)))
            {
                Rebuild();
                return;
            }
            foreach (var (item, engine, tag) in all.Where(x => keys.Contains(x.Item.Id)))
                if (_rows.TryGetValue(item.Id, out var r)) r.Show(DownloadView.Row(item, tag, now));
            Summary(sample: false);
        });
    }

    private List<(DownloadItem Item, DownloadEngine Engine, ProfileTag? Tag)> All() =>
        _sources().SelectMany(s => s.Engine.Items.Select(i => (i, s.Engine, s.Tag))).ToList();

    /// <summary>The list in its groups. Rows are kept (only their places change); new ones and ones that changed group slide in.</summary>
    private void Rebuild(string? added = null)
    {
        var now = DateTime.Now;
        var all = All();
        var engineOf = all.ToDictionary(x => x.Item, x => x.Engine);
        var ordered = DownloadView.Order(all.Select(x => (x.Item, x.Tag)), now);
        var moved = new List<Row>();
        var keep = ordered.Select(x => x.Item.Id).ToHashSet();
        foreach (var k in _rows.Keys.Where(k => !keep.Contains(k)).ToList()) _rows.Remove(k);
        _shown.Clear();
        var kids = new List<UIElement>();
        if (DownloadView.Restarted(ordered) is { } note) kids.Add(RestartNote(note));
        string? group = null;
        foreach (var (item, tag) in ordered)
        {
            var view = DownloadView.Row(item, tag, now);
            _shown[item.Id] = (view.Group, view.Kind, item.StoppedByClose);
            if (view.Group != group)
            {
                group = view.Group;
                kids.Add(new TextBlock { Text = group, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(8, 16, 8, 4) });
            }
            if (_rows.TryGetValue(item.Id, out var r))
            {
                if (r.View?.Group != view.Group) moved.Add(r);
                r.Show(view);
            }
            else
            {
                r = _rows[item.Id] = new Row(this, item, engineOf[item]);
                r.Show(view);
                if (item.Id == added) moved.Add(r);
            }
            kids.Add(r);
        }
        if (ordered.Count == 0) kids.Add(Empty());
        var focused = Keyboard.FocusedElement as Row;
        _list.Children.Clear();
        foreach (var k in kids) _list.Children.Add(k);
        if (focused is not null && _list.Children.Contains(focused)) focused.Focus();
        if (_drawnOnce && SystemParameters.ClientAreaAnimation) foreach (var r in moved) Arrive(r);
        _drawnOnce = true;
        Summary(sample: false);
    }

    private static void Arrive(UIElement e)
    {
        var shift = new TranslateTransform(0, -8);
        e.RenderTransform = shift;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
    }

    /// <summary>The top: shown only while something downloads, its height sliding in and out.</summary>
    private void Summary(bool sample)
    {
        var all = All();
        var s = DownloadView.Summary(all.Select(x => x.Item));
        // The last minute, from the engines (each keeps its own while anything downloads), added up.
        var histories = _sources().Select(x => x.Engine.SpeedHistory()).ToList();
        var length = histories.Count == 0 ? 0 : histories.Max(h => h.Length);
        _speeds.Clear();
        for (var i = 0; i < length; i++) _speeds.Add(histories.Sum(h => h.Length - length + i >= 0 ? h[h.Length - length + i] : 0));
        if (s.Active)
        {
            _num.Text = s.Num;
            _unit.Text = s.Unit;
            _count.Text = s.Count;
            _done.Text = s.Done;
            _done.Visibility = s.Done.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            DrawGraph();
        }
        if (s.Active == _summaryShown) return;
        _summaryShown = s.Active;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        if (s.Active)
        {
            _now.Visibility = Visibility.Visible;
            _now.Child.Measure(new Size(Math.Max(100, ActualWidth - 2 * Side), double.PositiveInfinity));
            var full = _now.Child.DesiredSize.Height;
            if (!_drawnOnce || !IsVisible) { _now.BeginAnimation(HeightProperty, null); _now.Height = double.NaN; return; }
            var grow = new DoubleAnimation(0, full, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease };
            grow.Completed += (_, _) => { _now.BeginAnimation(HeightProperty, null); _now.Height = double.NaN; };
            _now.BeginAnimation(HeightProperty, grow);
        }
        else
        {
            if (!IsVisible) { _now.Visibility = Visibility.Collapsed; return; }
            var shrink = new DoubleAnimation(_now.ActualHeight, 0, TimeSpan.FromMilliseconds(360)) { EasingFunction = ease };
            shrink.Completed += (_, _) => { if (!_summaryShown) { _now.Visibility = Visibility.Collapsed; _now.BeginAnimation(HeightProperty, null); _now.Height = double.NaN; } };
            _now.BeginAnimation(HeightProperty, shrink);
        }
    }

    /// <summary>
    /// The last minute's speed: a soft line with a fading fill. Its top is a round figure above the peak (1, 2, 2.5 or 5
    /// times ten to a power), so the line rises and falls instead of lying flat along the top (as in the browser's panel).
    /// </summary>
    private void DrawGraph()
    {
        var w = _graph.ActualWidth;
        const double h = 32, n = 60;
        if (w < 10 || _speeds.Count < 2) { _line.Data = _area.Data = null; return; }
        var peak = Math.Max(1, _speeds.Max()) * 1.25;
        var pow = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        var ceiling = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * pow).First(c => c >= peak);
        var pts = _speeds.Select((v, i) => new Point(w - (_speeds.Count - 1 - i) * w / (n - 1), h - 2 - v / ceiling * (h - 4))).ToList();
        var line = new StreamGeometry();
        var area = new StreamGeometry();
        using (var g = line.Open()) Curve(g, pts, false);
        using (var g = area.Open())
        {
            Curve(g, pts, true);
            g.LineTo(new Point(w, h), false, false);
            g.LineTo(new Point(pts[0].X, h), false, false);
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

    /// <summary>The end of the list fades under the window's buttons (20 px).</summary>
    private void FadeEnd()
    {
        var h = _scroll.ActualHeight;
        if (h < 40) return;
        var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        fade.GradientStops.Add(new GradientStop(Colors.Black, 0));
        fade.GradientStops.Add(new GradientStop(Colors.Black, (h - 20) / h));
        fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        _scroll.OpacityMask = fade;
    }

    // ---- The parts ----

    private Border LinkField()
    {
        var glyph = new TextBlock { Text = "", FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = 18, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _input.Background = Brushes.Transparent;
        _input.BorderThickness = new Thickness(0);
        _input.Foreground = UiKit.Brush("Text");
        _input.CaretBrush = UiKit.Brush("Accent");
        _input.FontSize = 14;
        _input.VerticalAlignment = VerticalAlignment.Center;
        _input.Padding = new Thickness(0);
        AutomationHelp(_input, "Paste a link to download");
        var hint = new TextBlock { Text = "Paste a link to download", FontSize = 14, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(2, 0, 0, 0) };
        var typed = new Grid();
        typed.Children.Add(hint);
        typed.Children.Add(_input);
        _go.Style = (Style)UiKit.Find("PrimaryButton");
        var row = new DockPanel();
        DockPanel.SetDock(glyph, Dock.Left);
        DockPanel.SetDock(_go, Dock.Right);
        row.Children.Add(glyph);
        row.Children.Add(_go);
        row.Children.Add(typed);
        var box = new Border
        {
            Height = 40, CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Surface2"), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
            Margin = new Thickness(Side, 0, Side, 4), Child = row, Cursor = Cursors.IBeam,
        };
        box.MouseLeftButtonDown += (_, _) => _input.Focus();
        // Typing in it: a quiet change (a step lighter, a fine edge), not a bright ring.
        _input.GotKeyboardFocus += (_, _) => { box.Background = UiKit.Brush("Surface3"); box.BorderBrush = UiKit.Brush("Line2"); };
        _input.LostKeyboardFocus += (_, _) => { box.Background = UiKit.Brush("Surface2"); box.BorderBrush = Brushes.Transparent; };
        _input.TextChanged += (_, _) =>
        {
            hint.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _go.Visibility = _input.Text.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _input.Foreground = UiKit.Brush("Text");
        };
        void Submit()
        {
            var engine = _sources().FirstOrDefault().Engine;
            if (engine is null) return;
            if (!DownloadActions.AddLink(engine, _input.Text)) { _input.Foreground = UiKit.Brush("Danger"); return; }
            _input.Text = "";
        }
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(); } };
        _go.Click += (_, _) => Submit();
        return box;
    }

    private Border RestartNote(RestartNote note)
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = note.Title, FontSize = 14, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        words.Children.Add(new TextBlock { Text = note.Detail, FontSize = 12, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var resume = new Button { Content = "Resume all", Style = (Style)UiKit.Find("PrimaryButton"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(14, 7, 14, 7) };
        resume.Click += (_, _) => DownloadActions.ResumeAll(_sources().Select(s => s.Engine));
        var dock = new DockPanel();
        DockPanel.SetDock(resume, Dock.Right);
        dock.Children.Add(resume);
        dock.Children.Add(words);
        return new Border { Background = UiKit.Brush("Surface2"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 12, 12, 12), Margin = new Thickness(0, 12, 0, 4), Child = dock };
    }

    private static StackPanel Empty()
    {
        var box = new StackPanel { Margin = new Thickness(32, 72, 32, 0) };
        box.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = 28, Foreground = UiKit.Brush("Text3"), HorizontalAlignment = HorizontalAlignment.Center });
        box.Children.Add(new TextBlock { Text = "No downloads yet", FontSize = 14, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) });
        box.Children.Add(new TextBlock { Text = "Paste a link above, or download from any page.", FontSize = 12, Foreground = UiKit.Brush("Text2"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        return box;
    }

    private static void AutomationHelp(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    /// <summary>A small filled button ("Try again", "Remove"): 28 high, the raised tone, 8 corners.</summary>
    internal static Button FillButton(string text, string fill = "Surface3", string ink = "Text", double height = 28, double radius = 8, double size = 13)
    {
        var bg = new Border { CornerRadius = new CornerRadius(radius), Background = UiKit.Brush(fill) };
        var over = new Border { CornerRadius = new CornerRadius(radius), Background = UiKit.Brush("Hover"), Opacity = 0 };
        var face = new Grid();
        face.Children.Add(bg);
        face.Children.Add(over);
        var label = new ContentPresenter { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        face.Children.Add(label);
        var b = new Button { Height = height, Cursor = Cursors.Hand, Focusable = true, FontSize = size, FontWeight = FontWeights.Medium, Foreground = UiKit.Brush(ink) };
        b.Template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        b.Content = face;
        label.Content = text;
        b.MouseEnter += (_, _) => over.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)));
        b.MouseLeave += (_, _) => over.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
        b.PreviewMouseLeftButtonDown += (_, _) => bg.Opacity = 0.8;
        b.PreviewMouseLeftButtonUp += (_, _) => bg.Opacity = 1;
        return b;
    }

    internal static Button GlyphButton(string glyph, string tip, double size = 32)
    {
        var b = new Button { Content = glyph, Style = (Style)UiKit.Find("IconButton"), Width = size, Height = size, FontSize = 16, ToolTip = tip };
        AutomationHelp(b, tip);
        return b;
    }

    // ---- Menus (Downloads/DownloadMenus, as in the browser's panel) ----

    /// <summary>A menu of Vireo's style at the pointer or under an element; submenus open to the side.</summary>
    internal static ContextMenu Menu(IEnumerable<DownloadMenuItem> items, Action<string> pick, Func<string, (string? Value, IReadOnlyList<(string Id, string Label, bool On)>? Sub)>? extra = null, bool icons = true)
    {
        var menu = new ContextMenu { MinWidth = 248 };
        foreach (var m in items)
        {
            if (m.IsLine) { menu.Items.Add(new Separator()); continue; }
            var (value, sub) = extra?.Invoke(m.Id) ?? (null, null);
            var item = MenuLine(icons ? m.Glyph : null, m.Label, sub is not null ? null : value ?? m.Key, m.Danger, m.Disabled, sub is not null ? value : null, more: sub is not null);
            if (sub is not null)
            {
                item.StaysOpenOnClick = true;
                void OpenSub()
                {
                    var side = new ContextMenu { MinWidth = 200, PlacementTarget = item, Placement = PlacementMode.Right, HorizontalOffset = 4, VerticalOffset = -5 };
                    foreach (var (id, label, on) in sub)
                    {
                        var choice = MenuLine(on ? "" : "", label, null, false, false, null);
                        choice.Click += (_, _) => { side.IsOpen = false; menu.IsOpen = false; pick(id); };
                        side.Items.Add(choice);
                    }
                    side.IsOpen = true;
                }
                item.Click += (_, _) => OpenSub();
            }
            else
            {
                var id = m.Id;
                item.Click += (_, _) => pick(id);
            }
            menu.Items.Add(item);
        }
        return menu;
    }

    private static MenuItem MenuLine(string? glyph, string label, string? key, bool danger, bool disabled, string? value, bool more = false)
    {
        var ink = UiKit.Brush(danger ? "Danger" : "Text");
        var head = new DockPanel { MinHeight = 20 };
        var icon = new TextBlock { Text = glyph, Width = 16, FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = 15, Foreground = danger ? ink : UiKit.Brush("Text2"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        if (glyph is not null) head.Children.Add(icon);
        if (more)
        {
            // A submenu's arrow, in the icon font (the text font has none).
            var arrow = new TextBlock { Text = "", FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = 12, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(arrow, Dock.Right);
            head.Children.Add(arrow);
        }
        if (value is not null)
        {
            var v = new TextBlock { Text = value, FontSize = 12, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(v, Dock.Right);
            head.Children.Add(v);
        }
        head.Children.Add(new TextBlock { Text = label, Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
        var item = new MenuItem { Header = head, IsEnabled = !disabled };
        if (key is { Length: > 0 }) item.InputGestureText = key;
        return item;
    }

    // ---- A row ----

    /// <summary>One download: its icon, name, buttons, line and figures. Parts are made once; Show changes what moved.</summary>
    private sealed class Row : Border
    {
        private readonly DownloadList _list;
        private readonly DownloadItem _item;
        private readonly DownloadEngine _engine;
        private readonly Image _icon = new() { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _noIcon = new() { Width = 32, Height = 32, CornerRadius = new CornerRadius(6), Background = UiKit.Brush("Surface3"), Visibility = Visibility.Collapsed };
        private readonly TextBlock _head = new() { FontSize = 14, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _tail = new() { FontSize = 14, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center };
        private readonly DockPanel _name = new() { LastChildFill = true, ClipToBounds = true };
        private readonly StackPanel _acts = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(4, -4, -4, -4), VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _bar = new() { Height = 2, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 5, 0, 6), Background = UiKit.Brush("Line2") };
        private readonly Border _fill = new() { CornerRadius = new CornerRadius(1), HorizontalAlignment = HorizontalAlignment.Stretch, RenderTransformOrigin = new Point(0, 0.5) };
        private readonly ScaleTransform _scale = new(0, 1);
        private readonly TextBlock _left = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = UiKit.Brush("Text2") };
        private readonly TextBlock _right = new() { FontSize = 12, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(12, 0, 0, 0) };
        private readonly StackPanel _text = new() { VerticalAlignment = VerticalAlignment.Center };
        private ChecksumBox? _checksum;
        private string _drawnKind = "";
        private string _drawnName = "";

        public DownloadRowView? View { get; private set; }

        public Row(DownloadList list, DownloadItem item, DownloadEngine engine)
        {
            _list = list;
            _item = item;
            _engine = engine;
            CornerRadius = new CornerRadius(8);
            Padding = new Thickness(8);
            Background = Brushes.Transparent;
            Focusable = true;
            FocusVisualStyle = null;
            BorderThickness = new Thickness(2);
            BorderBrush = Brushes.Transparent;
            Margin = new Thickness(-2, 0, -2, 0);
            RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);

            _tail.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(_tail, Dock.Right);
            _name.Children.Add(_tail);
            _name.Children.Add(_head);
            _name.SizeChanged += (_, e) => { if (e.WidthChanged) FitName(); };
            var line1 = new DockPanel { Height = 24 };
            DockPanel.SetDock(_acts, Dock.Right);
            line1.Children.Add(_acts);
            line1.Children.Add(_name);
            _fill.Background = UiKit.Brush("Accent");
            _fill.RenderTransform = _scale;
            _bar.Child = _fill;
            _right.FontFamily = UiKit.Mono;
            var meta = new DockPanel { Height = 16 };
            DockPanel.SetDock(_right, Dock.Right);
            meta.Children.Add(_right);
            meta.Children.Add(_left);
            _text.Children.Add(line1);
            _text.Children.Add(_bar);
            _text.Children.Add(meta);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(_noIcon);
            grid.Children.Add(_icon);
            SetColumn(_text, 2);
            grid.Children.Add(_text);
            Child = grid;

            MouseEnter += (_, _) => Hover(true);
            MouseLeave += (_, _) => Hover(false);
            GotKeyboardFocus += (_, _) => { BorderBrush = IsKeyboardFocused ? UiKit.Brush("Accent") : Brushes.Transparent; Hover(true); };
            LostKeyboardFocus += (_, _) => { BorderBrush = Brushes.Transparent; Hover(IsMouseOver); };
            MouseLeftButtonUp += (_, e) =>
            {
                if (InButton(e.OriginalSource) || View?.Kind != "done") return;
                DownloadActions.Open(_item);
            };
            MouseRightButtonUp += (_, e) =>
            {
                if (_checksum?.IsMouseOver == true) return;
                e.Handled = true;
                OpenMenu(null);
            };
            KeyDown += (_, e) =>
            {
                if (e.OriginalSource != this) return;
                var k = View?.Kind;
                if (e.Key == Key.Enter && k == "done") { e.Handled = true; DownloadActions.Open(_item); }
                else if (e.Key == Key.Delete && k is not ("live" or "waiting" or "paused")) { e.Handled = true; _engine.Remove(_item); }
                else if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) { e.Handled = true; OpenMenu(this); }
                else if (e.Key is Key.Down or Key.Up)
                {
                    e.Handled = true;
                    var rows = _list._list.Children.OfType<Row>().ToList();
                    var next = rows.IndexOf(this) + (e.Key == Key.Down ? 1 : -1);
                    if (next >= 0 && next < rows.Count) rows[next].Focus();
                }
            };
        }

        private static bool InButton(object source)
        {
            for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                if (d is ButtonBase or ChecksumBox) return true;
            return false;
        }

        private void Hover(bool on)
        {
            Background = on ? UiKit.Brush("Hover") : Brushes.Transparent;
            foreach (var b in _acts.Children.OfType<FrameworkElement>().Where(b => b.Tag as string == "hover"))
                b.BeginAnimation(OpacityProperty, new DoubleAnimation(on || IsKeyboardFocusWithin ? 1 : 0, TimeSpan.FromMilliseconds(160)));
        }

        private void OpenMenu(UIElement? under)
        {
            // A right-click menu, as the browser's: words only, no icons.
            var menu = Menu(DownloadMenus.ForRow(View?.Kind ?? "done"), id => DownloadMenus.Do(id, _engine, _item, _list.Owner, ToggleChecksum), icons: false);
            menu.PlacementTarget = under ?? this;
            menu.Placement = under is null ? PlacementMode.MousePoint : PlacementMode.Bottom;
            if (under is Button) { menu.Placement = PlacementMode.Bottom; menu.HorizontalOffset = -menu.MinWidth + 32; }
            menu.IsOpen = true;
        }

        internal ChecksumBox? OpenChecksum()
        {
            if (_checksum is null) ToggleChecksum();
            return _checksum;
        }

        private void ToggleChecksum()
        {
            if (_checksum is not null) { _text.Children.Remove(_checksum); _checksum = null; return; }
            _checksum = new ChecksumBox(_item.FinalPath) { Margin = new Thickness(0, 8, 0, 2) };
            _text.Children.Add(_checksum);
        }

        public void Show(DownloadRowView v)
        {
            View = v;
            ToolTip = v.Detail;
            System.Windows.Automation.AutomationProperties.SetName(this, $"{v.Name}. {string.Join(", ", new[] { v.Word, v.Figures, v.Note, v.Right, v.Reason }.Where(s => s.Length > 0))}");
            if (_drawnName != v.Name) { _drawnName = v.Name; FitName(); }
            var greyed = v.Kind is "missing" or "cancelled";
            _head.Foreground = _tail.Foreground = UiKit.Brush(greyed ? "Text3" : "Text");
            if (_icon.Source is null && FileIcons.Icon(FileIcons.KeyOf(v.Path)) is { } img) _icon.Source = img;
            _noIcon.Visibility = _icon.Source is null ? Visibility.Visible : Visibility.Collapsed;

            var live = v.Kind is "live" or "waiting" or "paused";
            _bar.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            if (live)
            {
                _fill.Background = UiKit.Brush(v.Kind == "live" ? "Accent" : "Text3");
                var to = Math.Max(0, v.Share);
                if (Math.Abs(to - _scale.ScaleX) > 0.0005)
                    _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(_drawnKind == v.Kind ? 500 : 0)));
            }
            MinHeight = live ? 72 : 56;

            _left.Inlines.Clear();
            if (v.Kind == "failed")
            {
                _left.Foreground = UiKit.Brush("Danger");
                _left.Inlines.Add(new Run("  ") { FontFamily = (FontFamily)UiKit.Find("Icons"), FontSize = 13, BaselineAlignment = BaselineAlignment.Center });
                _left.Inlines.Add(new Run(v.Reason));
            }
            else
            {
                _left.Foreground = UiKit.Brush("Text2");
                var any = false;
                if (v.Word.Length > 0) { _left.Inlines.Add(new Run(v.Word)); any = true; }
                if (v.Figures.Length > 0) { _left.Inlines.Add(new Run((any ? " · " : "") + v.Figures) { FontFamily = UiKit.Mono }); any = true; }
                if (v.Note.Length > 0) { _left.Inlines.Add(new Run((any ? " · " : "") + v.Note)); any = true; }
                if (v.Profile is { } p)
                {
                    _left.Inlines.Add(new Run(any ? " · " : ""));
                    var colour = (Color)ColorConverter.ConvertFromString(p.Color);
                    _left.Inlines.Add(new InlineUIContainer(new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(colour), Margin = new Thickness(0, 0, 4, 0) }) { BaselineAlignment = BaselineAlignment.Center });
                    _left.Inlines.Add(new Run(p.Name));
                }
            }
            _right.Text = v.Right;

            if (_drawnKind != v.Kind)
            {
                _drawnKind = v.Kind;
                _acts.Children.Clear();
                foreach (var b in Buttons(v.Kind)) _acts.Children.Add(b);
                Hover(IsMouseOver);
                if (v.Kind != "done" && _checksum is not null) { _text.Children.Remove(_checksum); _checksum = null; }
            }
        }

        private IEnumerable<FrameworkElement> Buttons(string kind)
        {
            Button G(string glyph, string tip, Action a, bool hover = false)
            {
                var b = GlyphButton(glyph, tip);
                b.Click += (_, _) => a();
                if (hover) { b.Tag = "hover"; b.Opacity = 0; }
                return b;
            }
            Button T(string text, Action a, bool hover = false)
            {
                var b = FillButton(text);
                b.Margin = new Thickness(0, 0, 4, 0);
                b.Click += (_, _) => a();
                if (hover) { b.Tag = "hover"; b.Opacity = 0; }
                return b;
            }
            switch (kind)
            {
                case "live" or "waiting":
                    yield return G("", "Pause", () => _engine.Pause(_item));
                    yield return G("", "Cancel", () => _engine.Cancel(_item));
                    break;
                case "paused":
                    yield return G("", "Resume", () => _engine.Resume(_item));
                    yield return G("", "Cancel", () => _engine.Cancel(_item));
                    break;
                case "failed":
                    yield return T("Try again", () => DownloadActions.Retry(_engine, _item));
                    yield return G("", "Remove from the list", () => _engine.Remove(_item));
                    break;
                case "done":
                    yield return G("", "Show in folder", () => DownloadActions.ShowInFolder(_item), hover: true);
                    Button? more = null;
                    more = G("", "More", () => OpenMenu(more), hover: true);
                    yield return more;
                    break;
                default:
                    yield return T("Remove", () => _engine.Remove(_item), hover: true);
                    break;
            }
        }

        /// <summary>A long name keeps its end ("...(signed).pdf"): the start gives way first. The whole name is in the tooltip.</summary>
        private void FitName()
        {
            var name = _drawnName;
            var width = _name.ActualWidth;
            if (width <= 0 || name.Length <= 16) { _head.Text = name; _tail.Visibility = Visibility.Collapsed; return; }
            var face = new Typeface(_head.FontFamily, FontStyles.Normal, _head.FontWeight, FontStretches.Normal);
            var full = new FormattedText(name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, _head.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).WidthIncludingTrailingWhitespace;
            if (full <= width) { _head.Text = name; _tail.Visibility = Visibility.Collapsed; return; }
            var cut = name.Length - 12;
            while (cut < name.Length - 4 && char.IsWhiteSpace(name[cut])) cut++; // the end never starts with a space
            _head.Text = name[..cut].TrimEnd();
            _tail.Text = name[cut..];
            _tail.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Nothing in the list has the keyboard: the field shows its quiet look until it is clicked.</summary>
    public void ClearFocus() => Keyboard.ClearFocus();

    // ---- For tests ----

    internal IReadOnlyList<string> ShownKeys => _list.Children.OfType<Row>().Select(r => r.View?.Key ?? "").ToList();

    /// <summary>For tests: opens the checksum box under a finished download's row.</summary>
    internal ChecksumBox? OpenChecksumForTest(string key) => _rows.TryGetValue(key, out var r) ? r.OpenChecksum() : null;
}
