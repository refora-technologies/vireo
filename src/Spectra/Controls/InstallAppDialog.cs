using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// "Install this site as an app": its icon, a name to change, and whether it also goes on the desktop. Installing adds it to
/// the Start menu; it then opens in a window of its own with its own taskbar button.
/// </summary>
public sealed class InstallAppDialog : Window
{
    public string AppName => _name.Text.Trim().Length > 0 ? _name.Text.Trim() : _fallbackName;
    public bool Desktop => _desktop.IsChecked == true;
    public BitmapSource AppIcon { get; private set; }

    private readonly TextBox _name;
    private readonly CheckBox _desktop;
    private readonly Image _preview;
    private readonly string _fallbackName;

    public InstallAppDialog(Window owner, string name, BitmapSource? icon, Func<Task<BitmapSource?>>? findIcon)
    {
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        _fallbackName = name;
        AppIcon = icon ?? WebApps.LetterIcon(name);
        var font = (FontFamily)UiKit.Find("UiFont");

        var stack = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Width = 380 };
        stack.Children.Add(new TextBlock { Text = "Install app", FontSize = 12, Foreground = UiKit.Brush("Text3"), FontFamily = font });

        // The icon and the name, side by side.
        _preview = new Image { Source = AppIcon, Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(_preview, BitmapScalingMode.HighQuality);
        _name = new TextBox
        {
            Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, FontFamily = font, Foreground = UiKit.Brush("Text"),
            Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 7, 10, 7), CaretBrush = UiKit.Brush("Text"), VerticalAlignment = VerticalAlignment.Center,
            MaxLength = 40,
        };
        var row = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(_preview, Dock.Left);
        _preview.Margin = new Thickness(0, 0, 14, 0);
        row.Children.Add(_preview);
        row.Children.Add(_name);
        stack.Children.Add(row);

        stack.Children.Add(new TextBlock
        {
            Text = "It opens in its own window with its own taskbar button, and you can pin it. It is added to the Start menu.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, LineHeight = 18, Margin = new Thickness(0, 12, 0, 0), Foreground = UiKit.Brush("Text2"), FontFamily = font,
        });
        _desktop = new CheckBox
        {
            Content = new TextBlock { Text = "Also add to the desktop", FontSize = 12.5, FontFamily = font, Foreground = UiKit.Brush("Text") },
            Margin = new Thickness(0, 14, 0, 0), VerticalContentAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(_desktop);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)UiKit.Find("SecondaryButton"), Padding = new Thickness(16, 7, 16, 7), FontSize = 12.5, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var install = new Button { Content = "Install", Style = (Style)UiKit.Find("PrimaryButton"), Padding = new Thickness(18, 7, 18, 7), FontSize = 12.5, IsDefault = true };
        cancel.Click += (_, _) => DialogResult = false;
        install.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(install);
        stack.Children.Add(buttons);

        var scale = new ScaleTransform(1, 1);
        var card = new Border
        {
            RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5),
            Margin = new Thickness(24), CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Surface2"),
            BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
        };
        Content = card;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        Loaded += async (_, _) =>
        {
            _name.Focus();
            _name.SelectAll();
            Motion.Settle(card, scale, 300); // opens with the same calm settle as the menus
            // The site's own best icon arrives a moment later (the letter tile shows meanwhile).
            if (findIcon is not null && await findIcon() is { } found && IsLoaded)
            {
                AppIcon = found;
                _preview.Source = found;
            }
        };
    }
}
