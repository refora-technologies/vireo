using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Vireo.Downloads;

namespace Vireo.Controls;

/// <summary>
/// The small window the tray icon opens while Vireo downloads in the background: every download with its progress, pause,
/// resume and cancel (the same panel as in the browser), and the way back to the browser. Closes when it loses focus, the way
/// the notification area's own pop-ups do, so it never stays over another program.
/// </summary>
public sealed class TrayDownloadsWindow : Window
{
    public event Action? OpenBrowserRequested;
    public event Action? QuitRequested;
    private readonly TextBlock _note = new() { FontSize = 11.5, Foreground = UiKit.Brush("Text3"), TextWrapping = TextWrapping.Wrap };
    private readonly Button _open = new() { Content = "Open Vireo", Padding = new Thickness(16, 7, 16, 7) };

    /// <summary>Says whether the browser is closed (only the downloader runs) or open.</summary>
    public void Describe(bool browserClosed)
    {
        _note.Text = browserClosed ? "The browser is closed. Downloads carry on here, using very little." : "Your downloads, from the notification area.";
        _open.Content = browserClosed ? "Open Vireo" : "Go to Vireo";
    }

    public TrayDownloadsWindow(DownloadEngine engine)
    {
        Title = "Vireo downloads";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true; // only while it is open; it closes the moment another window is used
        Width = 400;
        Height = 560;
        Background = UiKit.Brush("Surface1");
        BorderBrush = UiKit.Brush("Line2");
        BorderThickness = new Thickness(1);
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("UiFont");
        Foreground = UiKit.Brush("Text");
        UseLayoutRounding = true;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(18, 16, 12, 6) };
        var mark = new Image { Source = (System.Windows.Media.ImageSource)Application.Current.FindResource("AppMark"), Width = 22, Height = 22, Margin = new Thickness(0, 0, 10, 0) };
        head.Children.Add(mark);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "Vireo Downloads", FontSize = 15, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(_note);
        head.Children.Add(titles);
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        root.RowDefinitions.Insert(1, new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_chips, 1);
        root.Children.Add(_chips);
        _body.Content = new DownloadsPanel(engine);
        _shown = engine;
        Grid.SetRow(_body, 2);
        root.Children.Add(_body);

        var foot = new Grid { Margin = new Thickness(16, 8, 16, 14) };
        foot.ColumnDefinitions.Add(new ColumnDefinition());
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var quit = new Button { Style = (Style)Application.Current.FindResource("GhostButton"), Content = "Quit", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), ToolTip = "Stop downloading and close Vireo (unfinished downloads carry on next time)" };
        quit.Click += (_, _) => QuitRequested?.Invoke();
        foot.Children.Add(quit);
        var open = _open;
        open.Style = (Style)Application.Current.FindResource("PrimaryButton");
        open.Click += (_, _) => OpenBrowserRequested?.Invoke();
        Grid.SetColumn(open, 1);
        foot.Children.Add(open);
        Grid.SetRow(foot, 3);
        root.Children.Add(foot);
        Content = root;
        Describe(true);

        Deactivated += (_, _) => Hide();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        SourceInitialized += (_, _) => Native.StyleWindow(this); // dark frame and rounded corners, like the browser
    }

    // ---- Downloads by profile (two or more profiles with downloads) ----

    private readonly WrapPanel _chips = new() { Margin = new Thickness(14, 4, 14, 4), Visibility = Visibility.Collapsed };
    private readonly ContentControl _body = new();
    private DownloadEngine _shown;

    /// <summary>One downloader, every profile's downloads: a chip per profile (with how many run), the list of the chosen one.</summary>
    public void ShowProfiles(IReadOnlyList<(string Name, string Color, DownloadEngine Engine)> profiles)
    {
        if (profiles.All(p => p.Engine != _shown) && profiles.Count > 0) Show(profiles[0].Engine);
        _chips.Children.Clear();
        _chips.Visibility = profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (profiles.Count < 2) return;
        foreach (var (name, color, engine) in profiles)
        {
            var ink = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
            var running = engine.Items.Count(i => i.IsActive);
            var on = engine == _shown;
            var face = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = new System.Windows.Media.SolidColorBrush(ink),
                Child = new TextBlock { Text = name.Trim().Length > 0 ? name.Trim()[..1].ToUpperInvariant() : "?", FontSize = 10, FontWeight = FontWeights.Bold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0A, 0x0D, 0x0C)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(face);
            row.Children.Add(new TextBlock { Text = running > 0 ? $"{name}  {running}" : name, Margin = new Thickness(7, 0, 0, 0), FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var chip = new Border
            {
                Child = row, Padding = new Thickness(4, 4, 11, 4), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(14), Cursor = Cursors.Hand,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb((byte)(on ? 0x3D : 0x14), ink.R, ink.G, ink.B)),
                ToolTip = running > 0 ? $"{name}: {running} downloading" : $"{name}'s downloads",
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, $"{name}'s downloads");
            var target = engine;
            chip.MouseLeftButtonUp += (_, _) => { Show(target); ShowProfiles(profiles); };
            _chips.Children.Add(chip);
        }
    }

    private void Show(DownloadEngine engine)
    {
        if (engine == _shown) return;
        _shown = engine;
        _body.Content = new DownloadsPanel(engine);
    }

    /// <summary>For tests: shown off screen, without taking the focus from whatever the person is using.</summary>
    internal void ShowOffScreenForTest()
    {
        Left = -4000;
        Top = 0;
        ShowActivated = false;
        Show();
    }

    /// <summary>
    /// Opens beside Vireo's icon in the notification area (<paramref name="icon"/>, in screen pixels; null: by the clock of the
    /// screen the pointer is on), inside that screen's work area, at its own scaling.
    /// </summary>
    public void ShowNearTray(Services.PixelRect? icon)
    {
        PlaceNearTray(this, icon, Width, Height);
        Show();
        Activate();
    }

    /// <summary>
    /// Puts a window that opens from the notification area beside the icon, in screen pixels (Services.TrayPlacement). Moved
    /// twice: the first move takes it onto its screen, where Windows tells it that screen's scaling; the second puts it in
    /// its exact place at that scaling.
    /// </summary>
    internal static Services.PixelRect? PlaceNearTray(Window window, Services.PixelRect? icon, double widthDip, double heightDip)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        Host.Win32.GetCursorPos(out var pointer);
        if (Services.TrayPlacement.ScreenOf(icon, (pointer.X, pointer.Y), Native.Screens()) is not { } screen) return null;
        var r = Services.TrayPlacement.Place(screen, icon, widthDip, heightDip);
        Native.PlaceWindow(hwnd, r.X, r.Y, r.Width, r.Height);
        Native.PlaceWindow(hwnd, r.X, r.Y, r.Width, r.Height);
        return r;
    }
}
