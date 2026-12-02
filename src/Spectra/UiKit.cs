using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Spectra;

/// <summary>Small builders so every panel (settings, downloads, history...) looks the same.</summary>
internal static class UiKit
{
    /// <summary>
    /// The window whose look new parts take: a private window has its own (navy) colours and theme, so what is built for
    /// it while it is in front is looked up through it. Null: the app's look (every normal window).
    /// </summary>
    internal static FrameworkElement? Scope { get; set; }

    /// <summary>A colour, brush, style or font of the look in use (the private window's own while it is the scope).</summary>
    public static object Find(string key) => Scope?.TryFindResource(key) ?? Application.Current.FindResource(key);

    public static Brush Brush(string key) => (Brush)Find(key);

    /// <summary>
    /// A popup's content: the card inside a plain frame that holds the room around it (for its shadow). A popup lines itself
    /// up by where its content starts, so a margin (or a grow-in transform) on the card itself would move the whole popup.
    /// </summary>
    public static Border Room(FrameworkElement card)
    {
        var room = card.Margin;
        card.Margin = new Thickness(0);
        return new Border { Padding = room, Child = card };
    }

    /// <summary>The card inside a popup made with <see cref="Room"/>.</summary>
    public static T? CardOf<T>(System.Windows.Controls.Primitives.Popup popup) where T : class => (popup.Child as Border)?.Child as T;

    public static FontFamily Mono => (FontFamily)Find("MonoFont");

    /// <summary>A section title: sentence case, quiet, with room above it.</summary>
    public static TextBlock Heading(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold,
        Foreground = Brush("Text2"), Margin = new Thickness(4, 24, 0, 8),
    };

    public static TextBlock Muted(string text, double size = 12) => new()
    {
        Text = text, FontSize = size, Foreground = Brush("Text3"), TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A number that changes (sizes, counts, speeds) in the mono face, so it does not jiggle.</summary>
    public static TextBlock Number(string text, double size = 12, string brush = "Text3") => new()
    {
        Text = text, FontSize = size, FontFamily = Mono, Foreground = Brush(brush), VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>
    /// A group of rows (Signal, as on the phone): each row a tone up from the panel, 2 px apart, 12 px corners at the ends of
    /// the group and 4 px inside. No outlines, no hairlines: the tones do the separating.
    /// </summary>
    public static Border Card(params UIElement[] rows)
    {
        var stack = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            double top = i == 0 ? 12 : 4, bottom = i == rows.Length - 1 ? 12 : 4;
            stack.Children.Add(new Border
            {
                Background = Brush("Surface2"), CornerRadius = new CornerRadius(top, top, bottom, bottom),
                Margin = new Thickness(0, i == 0 ? 0 : 2, 0, 0), Child = rows[i],
            });
        }
        return new Border { Child = stack };
    }

    /// <summary>A label (and optional hint) on the left, a control on the right.</summary>
    public static Grid Row(string label, string? hint, UIElement control)
    {
        var grid = new Grid { Margin = new Thickness(16, 12, 14, 12), MinHeight = 28 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The words always keep room to be read; a control that wants more than half the row belongs in a Block.
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), MinWidth = 150 };
        text.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        if (hint is not null) text.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), LineHeight = 16 });
        grid.Children.Add(text);
        Grid.SetColumn((FrameworkElement)control, 1);
        ((FrameworkElement)control).VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>A control that sits under its label, using the full width.</summary>
    public static StackPanel Block(string label, string? hint, UIElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 12, 14, 14) };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.Medium });
        if (hint is not null) panel.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), LineHeight = 16 });
        ((FrameworkElement)control).Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(control);
        return panel;
    }

    public static ToggleButton Switch(bool on, Action<bool> changed)
    {
        var t = new ToggleButton { Style = (Style)Find("Switch"), IsChecked = on };
        t.Click += (_, _) => changed(t.IsChecked == true);
        return t;
    }

    /// <summary>A row of choices where exactly one is picked.</summary>
    public static Border Segmented<T>(IReadOnlyList<(string Label, T Value)> options, T current, Action<T> changed)
    {
        // Each choice gets a share of the width in proportion to its label (plus room for padding), so a long one
        // ("DuckDuckGo") is never cut while short ones ("Bing") still fill the strip evenly.
        var grid = new Grid();
        var group = Guid.NewGuid().ToString();
        foreach (var (label, value) in options)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(label.Length + 5, GridUnitType.Star) });
            var r = new RadioButton { Style = (Style)Find("Segment"), Content = label, GroupName = group, IsChecked = EqualityComparer<T>.Default.Equals(value, current) };
            var chosen = value;
            r.Checked += (_, _) => changed(chosen);
            Grid.SetColumn(r, grid.Children.Count);
            grid.Children.Add(r);
        }
        return Track(grid);
    }

    /// <summary>What a <see cref="Choice{T}"/> offers, by label (tests pick through it).</summary>
    public sealed record ChoiceTag(IReadOnlyDictionary<string, Action> Pick);

    /// <summary>
    /// A choice of several (the Classic layout's Settings): the current one with a chevron, at the right of its row; a click
    /// opens the short list, the chosen one ticked.
    /// </summary>
    public static Button Choice<T>(IReadOnlyList<(string Label, T Value)> options, T current, Action<T> changed)
    {
        var label = new TextBlock { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var shown = options.FirstOrDefault(o => EqualityComparer<T>.Default.Equals(o.Value, current));
        label.Text = shown.Label ?? options[0].Label;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(label);
        row.Children.Add(new TextBlock { Text = ((char)0xE70D).ToString(), FontFamily = (FontFamily)Find("Icons"), FontSize = 16, Foreground = Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        var b = new Button { Style = (Style)Find("GhostButton"), Content = row, Height = 32, Padding = new Thickness(10, 0, 6, 0) };
        var now = current;
        void Pick(string text, T value)
        {
            label.Text = text;
            if (EqualityComparer<T>.Default.Equals(now, value)) return;
            now = value;
            changed(value);
        }
        b.Tag = new ChoiceTag(options.ToDictionary(o => o.Label, o => (Action)(() => Pick(o.Label, o.Value))));
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (text, value) in options)
            {
                var item = new MenuItem { Header = text, IsChecked = EqualityComparer<T>.Default.Equals(value, now) };
                var (t, v) = (text, value);
                item.Click += (_, _) => Pick(t, v);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        return b;
    }

    /// <summary>The sunken strip a segmented choice sits in.</summary>
    public static Border Track(UIElement choices) => new() { Background = Brush("Bg"), CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = choices };

    /// <summary>A number with minus and plus buttons.</summary>
    public static StackPanel Stepper(int value, int min, int max, int step, Func<int, string> format, Action<int> changed)
    {
        var shown = new TextBlock { Text = format(value), FontSize = 12.5, MinWidth = 84, FontFamily = Mono, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Button Make(string glyph, int delta)
        {
            var b = new Button { Style = (Style)Find("IconButton"), Content = glyph, Width = 32, Height = 32, FontSize = 18 };
            b.Click += (_, _) =>
            {
                value = Math.Clamp(value + delta * step, min, max);
                shown.Text = format(value);
                changed(value);
            };
            return b;
        }
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Make(((char)0xE738).ToString(), -1)); // Remove
        panel.Children.Add(shown);
        panel.Children.Add(Make(((char)0xE710).ToString(), 1));  // Add
        return panel;
    }

    /// <summary>A scrolling page of sections, with the slim scrollbar.</summary>
    public static ScrollViewer Page(params UIElement[] children)
    {
        var stack = new StackPanel { Margin = new Thickness(12, 0, 12, 28) };
        foreach (var c in children) stack.Children.Add(c);
        return new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    public static TextBlock Icon(int code, double size = 14, string brush = "Text2") => new()
    {
        Text = ((char)code).ToString(), FontFamily = (FontFamily)Find("Icons"),
        FontSize = size, Foreground = Brush(brush), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
    };

    /// <summary>The empty state shown when a list has nothing in it: an outline icon, a line, a hint. No bubble.</summary>
    public static StackPanel Empty(int icon, string title, string hint)
    {
        var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 56, 30, 0) };
        p.Children.Add(Icon(icon, 32, "Text2"));
        p.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 4), HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = hint, FontSize = 13, Foreground = Brush("Text2"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280, LineHeight = 18 });
        return p;
    }

    /// <summary>A small square badge with a file's type in letters (MP4, ZIP...), the way a download list shows it.</summary>
    public static Border TypeBadge(string fileName, string brush = "Text2", double size = 36)
    {
        var ext = System.IO.Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        if (ext.Length is 0 or > 4) ext = "FILE";
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(8), Background = Brush("Surface3"),
            Child = new TextBlock { Text = ext, FontFamily = Mono, FontSize = ext.Length > 3 ? 9 : 10, FontWeight = FontWeights.Medium, Foreground = Brush(brush), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    /// <summary>The first element of a kind with this tag inside a built panel (its rows are wrapped, so look all the way down).</summary>
    public static T? FindTagged<T>(object root, string tag) where T : FrameworkElement
    {
        if (root is T t && Equals(t.Tag, tag)) return t;
        if (root is not DependencyObject d) return null;
        foreach (var child in LogicalTreeHelper.GetChildren(d))
            if (FindTagged<T>(child, tag) is { } found) return found;
        return null;
    }

    /// <summary>A thin line across a list.</summary>
    public static Border Rule(double left = 0) => new() { Height = 1, Background = Brush("Line"), Margin = new Thickness(left, 0, 0, 0) };
}
