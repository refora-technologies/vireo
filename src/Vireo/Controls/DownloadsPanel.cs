using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>The Downloads drawer: paste a link, see the speed, and the list of transfers.</summary>
public sealed class DownloadsPanel : Grid
{
    private readonly DownloadEngine _engine;
    private readonly Dictionary<DownloadItem, DownloadRow> _rows = [];
    private readonly StackPanel _list = new() { Margin = new Thickness(10, 0, 10, 20) };
    private readonly TextBlock _summary = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _clear;
    private readonly TextBox _url = new() { BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Foreground = UiKit.Brush("Text"), CaretBrush = UiKit.Brush("Accent"), FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0) };
    private readonly TextBlock _hint = new() { Text = "Paste a link to download", Foreground = UiKit.Brush("Text3"), FontSize = 13, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border _field;
    private readonly UIElement _empty = UiKit.Empty(0xE896, "No downloads yet", "Files you download appear here. Big files are fetched over several connections at once, and pick up where they stopped after a break.");

    public DownloadsPanel(DownloadEngine engine)
    {
        _engine = engine;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        // Paste a link: one field with its button inside it.
        var add = new Button { Style = (Style)Application.Current.FindResource("PrimaryButton"), Content = "Download", Padding = new Thickness(12, 4, 12, 4), FontSize = 12, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        add.Click += (_, _) => Submit();
        var box = new Grid();
        box.ColumnDefinitions.Add(new ColumnDefinition());
        box.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        box.Children.Add(_hint);
        _url.Margin = new Thickness(40, 0, 4, 0);
        box.Children.Add(_url);
        SetColumn(add, 1);
        box.Children.Add(add);
        var link = UiKit.Icon(0xE71B, 18, "Text2");
        link.HorizontalAlignment = HorizontalAlignment.Left;
        link.Margin = new Thickness(12, 0, 0, 0);
        box.Children.Insert(0, link);
        _hint.Margin = new Thickness(40, 0, 0, 0);
        _field = new Border { Background = UiKit.Brush("Surface2"), BorderBrush = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Height = 40, Child = box, Margin = new Thickness(20, 0, 20, 12) };
        _url.GotKeyboardFocus += (_, _) => _field.BorderBrush = UiKit.Brush("Text");
        _url.LostKeyboardFocus += (_, _) => _field.BorderBrush = System.Windows.Media.Brushes.Transparent;
        add.Visibility = Visibility.Collapsed;
        _url.TextChanged += (_, _) => { _hint.Visibility = _url.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; add.Visibility = _url.Text.Trim().Length == 0 ? Visibility.Collapsed : Visibility.Visible; _url.Foreground = UiKit.Brush("Text"); };
        _url.KeyDown += (_, e) => { if (e.Key == Key.Enter) Submit(); };
        SetRow(_field, 1);
        Children.Add(_field);

        // Live speed, first
        var speed = SpeedStrip();
        SetRow(speed, 0);
        Children.Add(speed);
        var sampler = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        sampler.Tick += (_, _) => Sample();
        sampler.Start();
        Unloaded += (_, _) => sampler.Stop();
        Sample();

        // The list's title line
        _clear = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Content = "Clear finished", FontSize = 11.5, Padding = new Thickness(8, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Right };
        _clear.Click += (_, _) => ClearFinished();
        var header = new Grid { Margin = new Thickness(20, 0, 14, 0) };
        header.Children.Add(_summary);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        tools.Children.Add(WhenDoneButton());
        tools.Children.Add(_clear);
        header.Children.Add(tools);
        SetRow(header, 2);
        Children.Add(header);

        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        SetRow(scroll, 3);
        Children.Add(scroll);

        // The engine lists newest first, and each row goes in at the top: so the oldest goes in first, and the newest ends on top.
        foreach (var item in engine.Items) { _rows[item] = new DownloadRow(item, engine); _groupOf[item] = GroupOf(item); }
        Regroup();
        UpdateSummary();

        engine.ItemAdded += OnAdded;
        engine.ItemRemoved += OnRemoved;
        engine.ItemChanged += OnChanged;
        Unloaded += (_, _) =>
        {
            engine.ItemAdded -= OnAdded;
            engine.ItemRemoved -= OnRemoved;
            engine.ItemChanged -= OnChanged;
        };

        // A link already on the clipboard is probably what you want to download.
        try
        {
            if (Clipboard.ContainsText() && Uri.TryCreate(Clipboard.GetText().Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https") _url.Text = u.ToString();
        }
        catch { /* the clipboard can be busy */ }
    }

    // ---- Speed: a number, what is running, and a minute of history that only shows once something has moved ----

    private readonly List<double> _speeds = [];
    private readonly SpeedGraph _graph = new() { Height = 40, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _speedNumber = new() { FontSize = 34, FontFamily = UiKit.Mono, FontWeight = FontWeights.Medium, Foreground = UiKit.Brush("Text"), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _speedUnit = new() { FontSize = 13, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(6, 0, 0, 4), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly TextBlock _speedNote = new() { FontSize = 12, Foreground = UiKit.Brush("Text3"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4), TextAlignment = TextAlignment.Right, LineHeight = 17 };

    private UIElement SpeedStrip()
    {
        var big = new StackPanel { Orientation = Orientation.Horizontal };
        big.Children.Add(_speedNumber);
        big.Children.Add(_speedUnit);
        var stack = new StackPanel { Margin = new Thickness(20, 0, 20, 12) };
        stack.Children.Add(big);
        stack.Children.Add(_graph);
        _speedNote.HorizontalAlignment = HorizontalAlignment.Left;
        _speedNote.TextAlignment = TextAlignment.Left;
        _speedNote.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(_speedNote);
        return stack;
    }

    private void Sample()
    {
        var active = _engine.Items.Where(i => i.State == DownloadState.Downloading).ToList();
        var speed = active.Sum(i => i.Speed);
        _speeds.Add(speed);
        if (_speeds.Count > 60) _speeds.RemoveAt(0);
        _graph.Show(_speeds);
        _graph.Visibility = _speeds.Any(s => s > 1) ? Visibility.Visible : Visibility.Collapsed;
        var text = Format.Speed(speed);
        var space = text.IndexOf(' ');
        (_speedNumber.Text, _speedUnit.Text) = space > 0 ? (text[..space], text[(space + 1)..]) : ("0", "KB/s");
        _speedNumber.Foreground = UiKit.Brush(active.Count > 0 ? "Text" : "Text3");
        var connections = active.Sum(i => i.ActiveConnections);
        var waiting = _engine.Items.Count(i => i.State == DownloadState.Queued);
        _speedNote.Text = active.Count == 0 ? (waiting > 0 ? $"{waiting} waiting" : "Idle")
            : $"{active.Count} downloading{(waiting > 0 ? $", {waiting} waiting" : "")} · {connections} connection{(connections == 1 ? "" : "s")}";
    }

    private void Submit()
    {
        var text = _url.Text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            _url.Foreground = UiKit.Brush("Danger");
            _field.BeginAnimation(OpacityProperty, new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(420),
                KeyFrames = { new LinearDoubleKeyFrame(0.4, TimeSpan.FromMilliseconds(80)), new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(220)) },
            });
            return;
        }
        _url.Clear();
        // A file host's share page is downloaded from its direct address.
        _engine.Add(new DownloadRequest(FileHosts.DirectAddress(u) ?? u.ToString()));
    }

    /// <summary>
    /// One small menu for time: when paused downloads start by themselves (see Schedule), and what the computer does once
    /// everything has finished (see WhenDone, this time only).
    /// </summary>
    private Button WhenDoneButton()
    {
        var b = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), FontSize = 11.5, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 4, 0), Name = "Schedule" };
        void Show()
        {
            var start = Schedule.At is { } at ? (at.Date == DateTime.Today ? $"Starts {at:HH:mm}" : $"Starts {at:ddd HH:mm}") : null;
            var then = WhenDone.Choice switch { AfterDownloads.Sleep => "sleep", AfterDownloads.ShutDown => "shut down", _ => null };
            b.Content = (start, then) switch
            {
                (null, null) => "Schedule…",
                (_, null) => start,
                (null, _) => $"When done: {then}",
                _ => $"{start}, then {then}",
            };
        }
        Show();
        b.ToolTip = "Start paused downloads at a time, and what the computer does once all downloads have finished";

        var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Heading(string text) => new() { Header = text, IsEnabled = false, FontSize = 11.5 };
        var starts = new List<(MenuItem Item, Func<DateTime?> When)>();
        void AddStart(string label, Func<DateTime?> when)
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => Schedule.Set(when());
            menu.Items.Add(item);
            starts.Add((item, when));
        }
        menu.Items.Add(Heading("Start paused downloads"));
        AddStart("Not scheduled", () => null);
        AddStart("In an hour", () => DateTime.Now.AddHours(1));
        AddStart($"Tonight at 1:00", () => Schedule.Next(1));
        AddStart($"Tomorrow at 8:00", () => DateTime.Today.AddDays(1).AddHours(8));
        menu.Items.Add(new Separator());
        menu.Items.Add(Heading("When everything is done (this time only)"));
        var dones = new List<(MenuItem Item, AfterDownloads Choice)>();
        foreach (var (label, choice) in new[] { ("Do nothing", AfterDownloads.Nothing), ("Sleep", AfterDownloads.Sleep), ("Shut down", AfterDownloads.ShutDown) })
        {
            var item = new MenuItem { Header = label, IsCheckable = true };
            item.Click += (_, _) => WhenDone.Choose(choice, _engine);
            menu.Items.Add(item);
            dones.Add((item, choice));
        }
        menu.Opened += (_, _) =>
        {
            starts[0].Item.IsChecked = Schedule.At is null;
            for (var i = 1; i < starts.Count; i++) starts[i].Item.IsChecked = false;
            if (Schedule.At is { } at) starts[0].Item.Header = $"Not scheduled (now: {at:ddd HH:mm})";
            else starts[0].Item.Header = "Not scheduled";
            foreach (var (item, choice) in dones) item.IsChecked = WhenDone.Choice == choice;
        };
        b.Click += (_, _) => menu.IsOpen = true;
        void OnChanged() => Dispatcher.BeginInvoke(Show);
        void Hook() { WhenDone.Changed -= OnChanged; WhenDone.Changed += OnChanged; Schedule.Changed -= OnChanged; Schedule.Changed += OnChanged; }
        void Unhook() { WhenDone.Changed -= OnChanged; Schedule.Changed -= OnChanged; }
        Hook();
        Unloaded += (_, _) => Unhook();
        Loaded += (_, _) => { Hook(); Show(); };
        return b;
    }

    private void ClearFinished()
    {
        foreach (var item in _engine.Items.Where(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed).ToList())
            _engine.Remove(item);
    }

    /// <summary>For tests: the downloads in the order the list shows them, top first.</summary>
    internal IReadOnlyList<DownloadItem> Shown => _list.Children.OfType<DownloadRow>().Select(r => r.Item).ToList();

    private void AddRow(DownloadItem item, bool animate)
    {
        var row = new DownloadRow(item, _engine);
        _rows[item] = row;
        _groupOf[item] = GroupOf(item);
        Regroup();
        if (animate) row.AnimateIn();
    }

    private readonly Dictionary<DownloadItem, string> _groupOf = [];

    /// <summary>Which group a download is in: Now while it runs, waits or is paused; then the day it finished.</summary>
    private static string GroupOf(DownloadItem i)
    {
        if (i.State is DownloadState.Downloading or DownloadState.Queued or DownloadState.Paused) return "Now";
        var day = (i.CompletedAt ?? i.CreatedAt).Date;
        return day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday" : day.Year == DateTime.Today.Year ? day.ToString("dddd, d MMMM") : day.ToString("d MMMM yyyy");
    }

    /// <summary>The list again in its groups, newest first in each (rows are kept, only their places change).</summary>
    private void Regroup()
    {
        _list.Children.Clear();
        if (_rows.Count == 0) { _list.Children.Add(_empty); return; }
        var ordered = _rows.Keys.OrderBy(i => GroupOf(i) == "Now" ? 0 : 1).ThenByDescending(i => i.State is DownloadState.Downloading or DownloadState.Queued or DownloadState.Paused ? i.CreatedAt : i.CompletedAt ?? i.CreatedAt).ToList();
        string? group = null;
        foreach (var item in ordered)
        {
            var g = GroupOf(item);
            if (g != group)
            {
                group = g;
                _list.Children.Add(new TextBlock { Text = g, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(10, _list.Children.Count == 0 ? 4 : 16, 0, 6) });
            }
            _list.Children.Add(_rows[item]);
        }
    }

    private void OnAdded(DownloadItem item) => Dispatcher.BeginInvoke(() =>
    {
        if (_rows.ContainsKey(item)) return;
        AddRow(item, animate: true);
        UpdateSummary();
    });

    private void OnRemoved(DownloadItem item) => Dispatcher.BeginInvoke(() =>
    {
        if (!_rows.Remove(item, out var row)) return;
        _groupOf.Remove(item);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => { Regroup(); UpdateSummary(); };
        row.BeginAnimation(OpacityProperty, fade);
    });

    private void OnChanged(DownloadItem item) => Dispatcher.BeginInvoke(() =>
    {
        if (!_rows.TryGetValue(item, out var row)) return;
        row.Refresh();
        // A download that moved between groups (it finished, or was resumed) takes its new place.
        var g = GroupOf(item);
        if (_groupOf.TryGetValue(item, out var was) && was != g) { _groupOf[item] = g; Regroup(); UpdateSummary(); }
        else if (_summaryState != Summary()) UpdateSummary();
    });

    private string _summaryState = "";
    private string Summary() => string.Join(",", _engine.Items.Select(i => (int)i.State));

    /// <summary>The tools line: Clear finished only when something has finished (the groups say the rest).</summary>
    private void UpdateSummary()
    {
        _summaryState = Summary();
        _summary.Text = "";
        _clear.Visibility = _engine.Items.Any(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed) ? Visibility.Visible : Visibility.Collapsed;
        if (_rows.Count == 0 && !_list.Children.Contains(_empty)) _list.Children.Add(_empty);
    }
}
