using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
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
    /// <summary>The Downloads window (Studio).</summary>
    public event Action? WindowRequested;
    public event Action? QuitRequested;
    /// <summary>The Apps popup (the person's apps, with their profile).</summary>
    public event Action? AppsRequested;
    /// <summary>Settings, at Downloads (opens the browser).</summary>
    public event Action? SettingsRequested;
    /// <summary>Whether Vireo starts with Windows, and how to change it (the same switch as in Settings).</summary>
    public Func<bool>? StartsWithWindows { get; set; }
    public Action<bool>? SetStartsWithWindows { get; set; }

    private List<(string Name, string Color, DownloadEngine Engine)> _profiles = [];
    private readonly DownloadList _list;

    /// <summary>Links or .torrent files were dropped on the flyout.</summary>
    public event Action<IDataObject>? Dropped;

    public TrayDownloadsWindow(DownloadEngine engine)
    {
        _profiles = [("", "", engine)];
        Title = "Vireo downloads";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true; // only while it is open; it closes the moment another window is used
        Width = 400;
        Height = 620;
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

        // The head: Vireo's mark, "Downloads", and the menu (the list's choices, then Vireo's own).
        var head = new DockPanel { Height = 52, Margin = new Thickness(16, 0, 8, 0) };
        var mark = new Image { Source = (System.Windows.Media.ImageSource)Application.Current.FindResource(App.WindowsTheme ? "AppMarkGrey" : "AppMark"), Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var more = DownloadList.GlyphButton("\uE712", "Downloads and Vireo");
        more.Click += (_, _) => OpenMenu(more);
        DockPanel.SetDock(mark, Dock.Left);
        DockPanel.SetDock(more, Dock.Right);
        head.Children.Add(mark);
        head.Children.Add(more);
        head.Children.Add(new TextBlock { Text = "Downloads", FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetRow(head, 0);
        root.Children.Add(head);

        _list = new DownloadList(Sources) { Owner = this };
        Grid.SetRow(_list, 1);
        root.Children.Add(_list);

        // The way on (the approved flyout): the Downloads window, and the browser. Apps has its own icon by the clock.
        var foot = new UniformGrid { Columns = 2, Margin = new Thickness(12, 8, 12, 12) };
        var window = Footer("\uE8A7", "Downloads window", "Surface3", "Text");
        window.ToolTip = "Every download, with its details (Ctrl+Shift+J in the browser)";
        window.Margin = new Thickness(0, 0, 4, 0);
        window.Click += (_, _) => WindowRequested?.Invoke();
        var open = Footer("\uE774", "Browser", "Text", "Bg");
        open.Margin = new Thickness(4, 0, 0, 0);
        open.Click += (_, _) => OpenBrowserRequested?.Invoke();
        foot.Children.Add(window);
        foot.Children.Add(open);
        Grid.SetRow(foot, 2);
        root.Children.Add(foot);
        Content = root;

        // Links and .torrent files dropped here go to the Downloads window (Add links, or the torrent's sheet).
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = DownloadsStudio.LinksIn(e.Data).Count > 0 ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { e.Handled = true; Hide(); Dropped?.Invoke(e.Data); };
        Deactivated += (_, _) => { if (!_menuOpen) Hide(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Hide(); };
        SourceInitialized += (_, _) => Native.StyleWindow(this); // dark frame and rounded corners, like the browser
    }

    private static Button Footer(string glyph, string text, string fill, string ink)
    {
        var b = DownloadList.FillButton(text, fill, ink, height: 40, radius: 8, size: 14);
        if (b.Content is Grid face && face.Children[^1] is ContentPresenter label)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = glyph, FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("Icons"), FontSize = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            label.Content = row;
        }
        return b;
    }

    private bool _menuOpen;

    private void OpenMenu(UIElement under)
    {
        var engine = _profiles.FirstOrDefault().Engine;
        var finished = _profiles.Any(p => p.Engine.Items.Any(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed));
        var on = StartsWithWindows?.Invoke() == true;
        var items = DownloadMenus.ForList(finished).Concat([DownloadMenuItem.Line, new DownloadMenuItem("autostart", "Start with Windows", on ? "\uE73E" : ""), new DownloadMenuItem("quit", "Quit Vireo", "\uE7E8")]);
        var menu = DownloadList.Menu(items, id =>
        {
            if (engine is not null && DownloadMenus.PickWhen(id, engine)) return;
            switch (id)
            {
                case "folder": if (engine is not null) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", engine.Options.Folder) { UseShellExecute = true }); } catch { } break;
                case "clear": foreach (var p in _profiles) DownloadActions.ClearFinished(p.Engine); break;
                case "settings": SettingsRequested?.Invoke(); break;
                case "autostart": SetStartsWithWindows?.Invoke(!on); break;
                case "quit": QuitRequested?.Invoke(); break;
            }
        }, id => id switch
        {
            "start" => (DownloadMenus.StartValue(), DownloadMenus.StartChoices()),
            "then" => (DownloadMenus.DoneValue(), DownloadMenus.DoneChoices()),
            _ => (null, null),
        });
        menu.PlacementTarget = under;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.HorizontalOffset = -menu.MinWidth + 32;
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        menu.IsOpen = true;
    }

    /// <summary>Every profile's downloads in one list; a row from a profile carries its name once more than one has downloads.</summary>
    private IReadOnlyList<(DownloadEngine Engine, ProfileTag? Tag)> Sources()
    {
        var withItems = _profiles.Count(p => p.Engine.Items.Count > 0);
        return _profiles.Select(p => (p.Engine, withItems > 1 && p.Name.Length > 0 ? new ProfileTag(p.Name, p.Color) : null)).ToList();
    }

    /// <summary>The profiles whose downloads the list shows (the first profile first).</summary>
    public void ShowProfiles(IReadOnlyList<(string Name, string Color, DownloadEngine Engine)> profiles)
    {
        if (profiles.Count == 0) return;
        var changed = profiles.Count != _profiles.Count || profiles.Zip(_profiles).Any(x => x.First.Engine != x.Second.Engine);
        _profiles = [.. profiles];
        if (changed && IsVisible) { _list.Stop(); _list.Start(); }
    }

    internal DownloadList ListForTest => _list;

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
        _list.ClearFocus(); // the field is quiet until clicked (or a link is pasted into it)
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
