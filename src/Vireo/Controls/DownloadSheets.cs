using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// A sheet over the Downloads window: the window dims and a card opens in its middle, with a quiet Cancel and one main
/// button. Esc cancels; clicking the dimmed part cancels too.
/// </summary>
public abstract class DownloadSheet : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(24, 22, 24, 20) };
    protected readonly Button Main;
    private readonly Border _card;

    protected DownloadSheet(Window owner, string title, string mainText, double width = 520)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(App.LightLook ? (byte)0x52 : (byte)0x7A, 0, 0, 0));
        Native.Cover(this, owner);
        TextElement.SetFontFamily(this, (FontFamily)UiKit.Find("UiFont"));
        TextElement.SetForeground(this, UiKit.Brush("Text"));

        Body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Style = (Style)UiKit.Find("GhostButton"), Content = "Cancel", Height = 40, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close();
        Main = new Button { Style = (Style)UiKit.Find("PrimaryButton"), Content = mainText, Height = 40, Padding = new Thickness(18, 0, 18, 0) };
        Main.Click += (_, _) => { if (Main.IsEnabled && Done()) Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(Main);
        var stack = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        stack.Children.Add(buttons);
        stack.Children.Add(Body);
        _card = new Border
        {
            Width = width, MaxHeight = 720, Background = UiKit.Brush("Surface1"), CornerRadius = new CornerRadius(16), Child = new Border { Margin = new Thickness(0, 0, 0, 0), Child = stack },
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.45, Color = Colors.Black },
            RenderTransform = new ScaleTransform(0.96, 0.96), Opacity = 0,
        };
        buttons.Margin = new Thickness(24, 0, 24, 20);
        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(_card);
        root.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == root) Close(); };
        Content = root;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => Motion.Settle(_card, (ScaleTransform)_card.RenderTransform, 300);
    }

    /// <summary>The main button: true when the sheet can close.</summary>
    protected abstract bool Done();

    protected static TextBlock Hint(string text) => new() { Text = text, FontSize = 13, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 19 };

    internal void PressMainForTest() { if (Main.IsEnabled && Done()) Close(); }
    internal bool MainEnabledForTest => Main.IsEnabled;
    internal string MainTextForTest => Main.Content as string ?? "";
}

/// <summary>Add links: one or many, one per line (links to files, magnet links). What each is shows under the box as it is typed.</summary>
public sealed class AddLinksSheet : DownloadSheet
{
    public event Action<List<string>>? Added;
    private readonly TextBox _box = new();
    private readonly StackPanel _found = new() { Margin = new Thickness(0, 10, 0, 0) };
    private List<string> _links = [];
    private readonly bool _torrents;

    public AddLinksSheet(Window owner, string text, bool torrents = true) : base(owner, "Add links", "Download")
    {
        _torrents = torrents;
        Body.Children.Add(Hint("Paste one link or many, one on each line. Links to files and magnet links work."));
        _box.AcceptsReturn = true;
        _box.TextWrapping = TextWrapping.NoWrap;
        _box.Height = 132;
        _box.Margin = new Thickness(0, 14, 0, 0);
        _box.Padding = new Thickness(10, 8, 10, 8);
        _box.FontFamily = UiKit.Mono;
        _box.FontSize = 12;
        _box.Background = Brushes.Transparent;
        _box.Foreground = UiKit.Brush("Text");
        _box.CaretBrush = UiKit.Brush("Accent");
        _box.BorderThickness = new Thickness(0);
        _box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        System.Windows.Automation.AutomationProperties.SetName(_box, "Links");
        _box.Text = text;
        _box.TextChanged += (_, _) => Read();
        // A quiet field (a step lighter while typing, a fine edge), not Windows' blue ring.
        var field = new Border { CornerRadius = new CornerRadius(10), Background = UiKit.Brush("Surface2"), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Margin = _box.Margin, Child = _box };
        _box.Margin = new Thickness(0);
        _box.GotKeyboardFocus += (_, _) => { field.Background = UiKit.Brush("Surface3"); field.BorderBrush = UiKit.Brush("Line2"); };
        _box.LostKeyboardFocus += (_, _) => { field.Background = UiKit.Brush("Surface2"); field.BorderBrush = Brushes.Transparent; };
        Body.Children.Add(field);
        Body.Children.Add(new ScrollViewer { Content = _found, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        Loaded += (_, _) => { _box.Focus(); _box.CaretIndex = _box.Text.Length; };
        Read();
    }

    private void Read()
    {
        _found.Children.Clear();
        _links = [];
        foreach (var raw in _box.Text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var torrent = line.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase) || (line.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && File.Exists(line));
            var web = !torrent && Uri.TryCreate(line, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
            string name, what;
            if (torrent)
            {
                name = MagnetName(line) ?? Path.GetFileNameWithoutExtension(line);
                what = _torrents ? "Torrent" : "Torrents are off (Settings > Downloads)";
            }
            else if (web)
            {
                name = FileNaming.FromUrl(line);
                what = DownloadView.HostOf(line);
            }
            else { name = line; what = "Not a link"; }
            var ok = web || (torrent && _torrents);
            if (ok) _links.Add(line);
            var glyph = DownloadsStudio.Glyph(torrent ? DownloadsStudio.TorrentGlyph : web ? '' : '', 14, ok ? "Text2" : "Danger");
            glyph.Width = 22;
            var words = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            words.Children.Add(new TextBlock { Text = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = UiKit.Brush(ok ? "Text" : "Text3") });
            words.Children.Add(new TextBlock { Text = what, FontSize = 11.5, Foreground = UiKit.Brush("Text3") });
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            DockPanel.SetDock(glyph, Dock.Left);
            row.Children.Add(glyph);
            row.Children.Add(words);
            _found.Children.Add(row);
        }
        Main.IsEnabled = _links.Count > 0;
        Main.Content = _links.Count > 1 ? $"Download {_links.Count}" : "Download";
    }

    internal static string? MagnetName(string link)
    {
        var q = link.IndexOf('?');
        if (q < 0) return null;
        foreach (var part in link[(q + 1)..].Split('&'))
            if (part.StartsWith("dn=", StringComparison.OrdinalIgnoreCase)) return Uri.UnescapeDataString(part[3..].Replace('+', ' '));
        return null;
    }

    protected override bool Done()
    {
        Added?.Invoke(_links);
        return true;
    }

    internal string TextForTest { set => _box.Text = value; }
    internal int LinksForTest => _links.Count;
}

/// <summary>
/// Add a torrent (his pick, 2026-12-14): its name and size, a line on what a torrent does, its files with boxes to choose,
/// where it goes, and how long it shares once it is done (until it has given back as much as it took, an hour, or not).
/// A magnet link's files come from the people who have it: the sheet says it is looking, and lets it start anyway.
/// </summary>
public sealed class AddTorrentSheet : DownloadSheet
{
    public event Action<DownloadItem>? Added;
    private readonly DownloadEngine _engine;
    private readonly string _source;
    private readonly TextBlock _name = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sub = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _files = new();
    private readonly TextBlock _filesHead = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _folder = new() { FontSize = 12, FontFamily = UiKit.Mono, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, CheckBox> _boxes = [];
    private readonly CancellationTokenSource _cts = new();
    private TorrentPreview? _preview;
    private string _where;
    private ShareRule _share;

    public AddTorrentSheet(Window owner, DownloadEngine engine, string source, ShareRule share) : base(owner, "Add a torrent", "Download", 560)
    {
        _engine = engine;
        _source = source.Trim();
        _share = share;
        _where = engine.Options.Folder;
        Body.Children.Add(Hint("A torrent comes in pieces from other people who have it, and you share pieces back while it downloads."));

        var icon = DownloadsStudio.Glyph(DownloadsStudio.TorrentGlyph, 20, "Accent");
        var mark = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(10), Background = UiKit.Brush("AccentSoft"), Child = icon, Margin = new Thickness(0, 0, 12, 0) };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(_name);
        words.Children.Add(_sub);
        _sub.Foreground = UiKit.Brush("Text2");
        var head = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(mark, Dock.Left);
        head.Children.Add(mark);
        head.Children.Add(words);
        Body.Children.Add(head);

        // Its files.
        var all = DownloadList.FillButton("All", height: 26, size: 12);
        var none = DownloadList.FillButton("None", height: 26, size: 12);
        none.Margin = new Thickness(6, 0, 0, 0);
        all.Click += (_, _) => { foreach (var b in _boxes.Values) b.IsChecked = true; Count(); };
        none.Click += (_, _) => { foreach (var b in _boxes.Values) b.IsChecked = false; Count(); };
        var picks = new StackPanel { Orientation = Orientation.Horizontal };
        picks.Children.Add(all);
        picks.Children.Add(none);
        var filesTitle = new DockPanel { Margin = new Thickness(0, 18, 0, 8) };
        DockPanel.SetDock(picks, Dock.Right);
        filesTitle.Children.Add(picks);
        filesTitle.Children.Add(_filesHead);
        Body.Children.Add(filesTitle);
        Body.Children.Add(new Border
        {
            Background = UiKit.Brush("Surface2"), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 8, 12, 8),
            Child = new ScrollViewer { Content = _files, MaxHeight = 200, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
        });

        // Where it goes.
        var change = DownloadList.FillButton("Change...", height: 30, size: 12);
        change.Click += (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Where should the torrent go?", InitialDirectory = Directory.Exists(_where) ? _where : null };
            if (pick.ShowDialog(this) == true) { _where = pick.FolderName; _folder.Text = _where; }
        };
        _folder.Text = _where;
        _folder.Foreground = UiKit.Brush("Text2");
        var folderRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(change, Dock.Right);
        folderRow.Children.Add(change);
        folderRow.Children.Add(_folder);
        Body.Children.Add(new TextBlock { Text = "Save to", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 0) });
        Body.Children.Add(folderRow);

        // How long it shares once done.
        // The first choice is the ratio Settings gives (1.0, or 2.0 when chosen there).
        var ratio = _share == ShareRule.UntilTwo ? ShareRule.UntilTwo : ShareRule.UntilEven;
        Body.Children.Add(new TextBlock { Text = "After it finishes", FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 0) });
        Body.Children.Add(new TextBlock { Text = "Torrents work because people share back", FontSize = 11.5, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(0, 2, 0, 8) });
        Body.Children.Add(UiKit.Segmented<ShareRule>([(ratio == ShareRule.UntilTwo ? "Share until 2.0" : "Share until 1.0", ratio), ("For 2 hours", ShareRule.TwoHours), ("Don't share", ShareRule.None)], _share, v => _share = v));

        if (System.IO.File.Exists(_source) || !_source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) Loading("Reading the torrent");
        else Loading("Looking for the file list among the people who have it");
        Loaded += async (_, _) => await ReadAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private void Loading(string text)
    {
        _name.Text = AddLinksSheet.MagnetName(_source) ?? Path.GetFileNameWithoutExtension(_source);
        _sub.Text = text + "...";
        _filesHead.Text = "Files";
        _files.Children.Clear();
        _files.Children.Add(new TextBlock { Text = "The files show here once they are known. You can also start now and choose them later.", FontSize = 12, Foreground = UiKit.Brush("Text3"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) });
    }

    private async Task ReadAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(120)); // the first torrent after Vireo starts can take a while to reach people
        _preview = await _engine.PreviewTorrentAsync(_source, limit.Token);
        if (_cts.IsCancellationRequested) return;
        if (_preview is null)
        {
            if (!_source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) { _sub.Text = DownloadEngine.NotATorrent; _sub.Foreground = UiKit.Brush("Danger"); Main.IsEnabled = false; }
            else _sub.Text = "The file list has not come yet (few people may have it right now). Download starts it anyway: it carries on looking, and you can choose files once they show.";
            return;
        }
        _name.Text = _preview.Name;
        _files.Children.Clear();
        _boxes.Clear();
        foreach (var (path, size) in _preview.Files)
        {
            var box = new CheckBox { IsChecked = true, Margin = new Thickness(0, 4, 0, 4), VerticalContentAlignment = VerticalAlignment.Center };
            var row = new DockPanel { LastChildFill = true };
            var sizeText = new TextBlock { Text = Format.Bytes(size), FontSize = 11.5, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text3"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(sizeText, Dock.Right);
            row.Children.Add(sizeText);
            row.Children.Add(new TextBlock { Text = path.Replace('\\', '/'), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = path, VerticalAlignment = VerticalAlignment.Center });
            box.Content = row;
            box.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            box.Click += (_, _) => Count();
            System.Windows.Automation.AutomationProperties.SetName(box, path);
            _boxes[path] = box;
            _files.Children.Add(box);
        }
        Count();
    }

    private void Count()
    {
        if (_preview is null) return;
        var chosen = _preview.Files.Where(f => _boxes.TryGetValue(f.Path, out var b) && b.IsChecked == true).ToList();
        _filesHead.Text = $"Files ({chosen.Count} of {_preview.Files.Count})";
        _sub.Text = $"{Format.Bytes(chosen.Sum(f => f.Size))} chosen of {Format.Bytes(_preview.Size)}";
        _sub.Foreground = UiKit.Brush("Text2");
        Main.IsEnabled = chosen.Count > 0;
    }

    protected override bool Done()
    {
        var priorities = _boxes.ToDictionary(b => b.Key, b => b.Value.IsChecked == true ? TorrentPriority.Normal : TorrentPriority.Skip);
        if (_engine.AddTorrent(_source, _where, priorities, _share) is not { } item)
        {
            _sub.Text = DownloadEngine.NotATorrent;
            _sub.Foreground = UiKit.Brush("Danger");
            return false;
        }
        Added?.Invoke(item);
        return true;
    }

    internal bool ReadForTest => _preview is not null;
    internal void ChooseForTest(string path, bool on) { if (_boxes.TryGetValue(path, out var b)) { b.IsChecked = on; Count(); } }
    internal string SubForTest => _sub.Text;
}
