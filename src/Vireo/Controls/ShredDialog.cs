using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// The Shred question, as a card in the middle of the window, which it dims: All tabs (every tab and every site's data,
/// one new tab left) or only the site of the tab you are on; what goes, what stays, and "Shred when Vireo closes". The main
/// button is the danger red with white words. Esc cancels, Enter shreds.
/// </summary>
public sealed class ShredDialog : Window
{
    /// <summary>null: cancelled; true: all tabs; false: only the site.</summary>
    private bool? _answer;
    private bool _all = true;

    private ShredDialog(Window owner, int tabs, int sites, string? site, int siteTabs, Settings settings, Action save)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(App.LightLook ? (byte)0x52 : (byte)0x7A, 0, 0, 0));
        var b = Native.WindowBounds(owner);
        var dpi = VisualTreeHelper.GetDpi(owner);
        Left = b.X / dpi.DpiScaleX; Top = b.Y / dpi.DpiScaleY; Width = b.Width / dpi.DpiScaleX; Height = b.Height / dpi.DpiScaleY;
        // Maximized, the window reaches past its screen's edges: the dim covers that screen's work area instead (the owner's
        // own screen, in its pixels; never the primary screen's area, which is another screen when the owner is elsewhere).
        if (owner.WindowState == WindowState.Maximized && Native.ScreenOf(new System.Windows.Interop.WindowInteropHelper(owner).Handle) is { } screen)
        {
            var w = screen.Work;
            Left = w.X / dpi.DpiScaleX; Top = w.Y / dpi.DpiScaleY; Width = w.Width / dpi.DpiScaleX; Height = w.Height / dpi.DpiScaleY;
        }

        var stack = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        var title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { FontSize = 14, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 12), LineHeight = 20 };
        stack.Children.Add(title);
        stack.Children.Add(text);

        var dots = new List<(Ellipse Ring, Ellipse Dot, bool All)>();
        void Paint()
        {
            title.Text = _all ? "Shred all tabs?" : $"Shred {site}?";
            text.Text = _all ? "Every tab closes and every site's data goes. It cannot be undone." : "Its tabs close and everything it keeps on this computer goes. It cannot be undone.";
            foreach (var (ring, dot, all) in dots)
            {
                var on = all == _all;
                ring.Stroke = UiKit.Brush(on ? "Text" : "Text3");
                dot.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        Border Choice(string label, string note, bool all)
        {
            var ring = new Ellipse { Width = 20, Height = 20, StrokeThickness = 2 };
            var dot = new Ellipse { Width = 10, Height = 10, Fill = UiKit.Brush("Text") };
            var mark = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            mark.Children.Add(ring);
            mark.Children.Add(dot);
            dots.Add((ring, dot, all));
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(0, 2, 0, 0) });
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(words);
            Grid.SetColumn(mark, 1);
            grid.Children.Add(mark);
            var row = new Border { Child = grid, Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(10), Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(-12, 0, -12, 0) };
            row.MouseEnter += (_, _) => row.Background = UiKit.Brush("Surface3");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => { _all = all; Paint(); };
            AutomationProperties(row, label);
            return row;
        }
        stack.Children.Add(Choice("All tabs", $"{tabs} {(tabs == 1 ? "tab" : "tabs")}{(sites > 1 ? $" · {sites} sites" : "")}", true));
        if (site is not null) stack.Children.Add(Choice($"Only {site}", siteTabs == 1 ? "1 tab" : $"{siteTabs} tabs", false));

        var goes = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (glyph, line) in new[] { (0xE8D7, "Cookies and sign-ins (signs you out)"), (0xE74C, "Stored site data and the cache") })
        {
            var r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
            var icon = UiKit.Icon(glyph, 14, "Text3");
            icon.Margin = new Thickness(0, 0, 10, 0);
            icon.VerticalAlignment = VerticalAlignment.Center;
            r.Children.Add(icon);
            r.Children.Add(new TextBlock { Text = line, FontSize = 13, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center });
            goes.Children.Add(r);
        }
        stack.Children.Add(goes);
        var onExit = UiKit.Switch(settings.ShredOnExit, on => { settings.ShredOnExit = on; save(); });
        var exitRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        exitRow.ColumnDefinitions.Add(new ColumnDefinition());
        exitRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var exitWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        exitWords.Children.Add(new TextBlock { Text = "Shred when Vireo closes", FontSize = 14, FontWeight = FontWeights.SemiBold });
        exitWords.Children.Add(new TextBlock { Text = "All tabs and site data, every time", FontSize = 12, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(0, 2, 0, 0) });
        exitRow.Children.Add(exitWords);
        Grid.SetColumn(onExit, 1);
        exitRow.Children.Add(onExit);
        stack.Children.Add(exitRow);
        stack.Children.Add(new TextBlock { Text = "History, bookmarks and downloads stay.", FontSize = 13, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(0, 14, 0, 0) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Style = (Style)FindResource("GhostButton"), Content = "Cancel", Height = 40, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Finish(null);
        buttons.Children.Add(cancel);
        buttons.Children.Add(DangerButton("Shred", () => Finish(_all)));
        stack.Children.Add(buttons);

        var card = new Border
        {
            Width = 420, Background = UiKit.Brush("Surface1"), CornerRadius = new CornerRadius(16), Child = stack,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.45, Color = Colors.Black },
            RenderTransform = new ScaleTransform(0.96, 0.96), Opacity = 0,
        };
        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(card);
        root.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == root) Finish(null); };
        Content = root;
        TextElement.SetFontFamily(this, (FontFamily)FindResource("UiFont"));
        TextElement.SetForeground(this, UiKit.Brush("Text"));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Finish(null); else if (e.Key == Key.Enter) Finish(_all); };
        Paint();
        Loaded += (_, _) =>
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, Motion.Ms(180)));
            var grow = new DoubleAnimation(1, Motion.Ms(260)) { EasingFunction = ease };
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            Focus();
        };
    }

    private static void AutomationProperties(UIElement e, string name) => System.Windows.Automation.AutomationProperties.SetName(e, name);

    /// <summary>White words on the danger red (#D42A4A dark, #C21A3A light), a little darker under the pointer.</summary>
    private static Border DangerButton(string label, Action click)
    {
        var red = ShredPlay.Red;
        var b = new Border
        {
            Height = 40, Padding = new Thickness(20, 0, 20, 0), CornerRadius = new CornerRadius(9), Background = new SolidColorBrush(red), Cursor = Cursors.Hand,
            Child = new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center },
        };
        AutomationProperties(b, label);
        b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(ShredPlay.Mix(red, Colors.Black, .12));
        b.MouseLeave += (_, _) => b.Background = new SolidColorBrush(red);
        b.MouseLeftButtonUp += (_, _) => click();
        return b;
    }

    private void Finish(bool? answer) { _answer = answer; Close(); }

    /// <summary>Asks over <paramref name="owner"/>: null when cancelled, true for all tabs, false for only <paramref name="site"/>.</summary>
    public static bool? Ask(Window owner, int tabs, int sites, string? site, int siteTabs, Settings settings, Action save)
    {
        var d = new ShredDialog(owner, tabs, sites, site, siteTabs, settings, save);
        d.ShowDialog();
        return d._answer;
    }
}
