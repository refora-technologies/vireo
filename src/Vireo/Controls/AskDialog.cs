using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>
/// A question in the Classic layout's way: a small card in the middle of the window, which it dims, with a quiet Cancel and
/// one main button. Esc cancels, Enter takes the main choice.
/// </summary>
public sealed class AskDialog : Window
{
    private bool _yes;

    private AskDialog(Window owner, string title, string text, string yes, string no)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromArgb(App.LightLook ? (byte)0x52 : (byte)0x7A, 0, 0, 0));
        // Over the whole window it belongs to (the dim), with the card in its middle.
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
        stack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = text, FontSize = 14, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), LineHeight = 20 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Style = (Style)FindResource("GhostButton"), Content = no, Height = 40, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Finish(false);
        var main = new Button { Style = (Style)FindResource("PrimaryButton"), Content = yes, Height = 40, Padding = new Thickness(18, 0, 18, 0) };
        main.Click += (_, _) => Finish(true);
        buttons.Children.Add(cancel);
        buttons.Children.Add(main);
        stack.Children.Add(buttons);

        var card = new Border
        {
            Width = 400, Background = UiKit.Brush("Surface1"), CornerRadius = new CornerRadius(16), Child = stack,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect { BlurRadius = 40, ShadowDepth = 12, Opacity = 0.45, Color = Colors.Black },
            RenderTransform = new ScaleTransform(0.96, 0.96), Opacity = 0,
        };
        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(card);
        root.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == root) Finish(false); };
        Content = root;
        TextElement.SetFontFamily(this, (FontFamily)FindResource("UiFont"));
        TextElement.SetForeground(this, UiKit.Brush("Text"));
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Finish(false); else if (e.Key == Key.Enter) Finish(true); };
        Loaded += (_, _) =>
        {
            // Surface tension: the card opens from 96% with a fade, a hair past full size, and settles (instant when
            // reduced); the dim fades with the window.
            Motion.Settle(card, (ScaleTransform)card.RenderTransform, 300);
            main.Focus();
        };
    }

    private void Finish(bool yes) { _yes = yes; Close(); }

    /// <summary>Asks, over <paramref name="owner"/>; true for the main choice.</summary>
    public static bool Ask(Window owner, string title, string text, string yes, string no = "Cancel")
    {
        var d = new AskDialog(owner, title, text, yes, no);
        d.ShowDialog();
        return d._yes;
    }
}
