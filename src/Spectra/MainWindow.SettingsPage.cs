using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Spectra.Models;
using Spectra.Services;

namespace Spectra;

/// <summary>
/// Settings as a page of its own in a tab (the Classic layout's): "Spectra / Settings" in the address, the sections down the
/// left, a search box over the rows, and the rows in one readable column. The tab holds a plain page of Spectra's
/// (settings.html, for its name and icon); the rows are drawn over it.
/// </summary>
public partial class MainWindow
{
    internal string SettingsUrl => $"https://{StartHost}/settings.html" + (App.LightLook && !_private ? "#light" : "");

    internal static bool IsSettingsUrl(string url) => url.StartsWith($"https://{StartHost}/settings.html", StringComparison.Ordinal);

    internal bool SettingsShowing => SettingsHost.Visibility == Visibility.Visible;
    internal ScrollViewer? SettingsScroll => SettingsShowing ? _settingsScroll : null;

    /// <summary>Closes the Settings tab (for tests and the panels that replace it).</summary>
    internal async Task CloseSettingsAsync()
    {
        if (_tabs.FirstOrDefault(t => IsSettingsUrl(t.Url)) is { } tab) await CloseTabAsync(tab);
    }

    /// <summary>Opens Settings: the tab it is already in, or a new one.</summary>
    internal void ShowSettings() => _ = ShowSettingsAsync();

    internal async Task ShowSettingsAsync()
    {
        MenuPopup.IsOpen = false;
        CloseDrawer();
        _settingsPage = null; // drawn again, so it shows what is chosen now
        if (_tabs.FirstOrDefault(t => IsSettingsUrl(t.Url)) is { } open)
        {
            if (open == Active) UpdateSettingsHost(open); else await ActivateAsync(open);
            return;
        }
        await OpenTabAsync(SettingsUrl, title: "Settings");
        // The page has the focus, not the address field (it is not a new tab to type in).
        await Dispatcher.InvokeAsync(() => { _settingsPage?.Focus(); RefreshToolbar(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private FrameworkElement? _settingsPage;
    private ScrollViewer? _settingsScroll;
    private TextBox? _settingsSearch;

    /// <summary>The Settings rows over the page while the Settings tab is the one shown; nothing otherwise.</summary>
    private void UpdateSettingsHost(BrowserTab? tab)
    {
        var settings = tab is not null && IsSettingsUrl(tab.Url);
        if (!settings) { SettingsHost.Visibility = Visibility.Collapsed; return; }
        _settingsPage ??= BuildSettingsPage();
        SettingsHost.Child = _settingsPage;
        SettingsHost.Visibility = Visibility.Visible;
        if (tab!.View is { } view) view.Visibility = Visibility.Collapsed;
    }

    /// <summary>The sections, in the order of the list on the left.</summary>
    private FrameworkElement BuildSettingsPage()
    {
        var sections = SettingsSections();
        var column = new StackPanel { MaxWidth = 656, Margin = new Thickness(32, 28, 32, 48), HorizontalAlignment = HorizontalAlignment.Left };
        column.Children.Add(new TextBlock { Text = "Settings", FontSize = 30, FontWeight = FontWeights.SemiBold, Margin = new Thickness(4, 0, 0, 16) });

        // Search: rows whose words match stay, the rest (and a section left empty) step aside.
        var search = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = UiKit.Brush("Text"), CaretBrush = UiKit.Brush("Accent"), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 0, 12, 0) };
        var hint = new TextBlock { Text = "Search settings", Foreground = UiKit.Brush("Text2"), FontSize = 14, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(40, 0, 0, 0) };
        var glass = UiKit.Icon(0xE721, 18, "Text2");
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(14, 0, 0, 0);
        var box = new Grid();
        box.Children.Add(glass);
        box.Children.Add(hint);
        box.Children.Add(search);
        var field = new Border { Background = UiKit.Brush("Surface2"), BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Height = 40, Child = box, Margin = new Thickness(0, 0, 0, 8) };
        search.GotKeyboardFocus += (_, _) => field.BorderBrush = UiKit.Brush("Text");
        search.LostKeyboardFocus += (_, _) => field.BorderBrush = Brushes.Transparent;
        column.Children.Add(field);
        _settingsSearch = search;
        var nothing = new TextBlock { Text = "No setting has those words.", Foreground = UiKit.Brush("Text2"), FontSize = 14, Margin = new Thickness(4, 16, 0, 0), Visibility = Visibility.Collapsed };

        var heads = new Dictionary<string, FrameworkElement>();
        foreach (var (name, _, cards) in sections)
        {
            var head = UiKit.Heading(name);
            heads[name] = head;
            column.Children.Add(head);
            for (var i = 0; i < cards.Length; i++)
            {
                if (i > 0) cards[i].Margin = new Thickness(0, 8, 0, 0); // two cards in a section stand apart
                column.Children.Add(cards[i]);
            }
        }
        column.Children.Add(nothing);
        search.TextChanged += (_, _) =>
        {
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var q = search.Text.Trim();
            var any = false;
            foreach (var (name, _, cards) in sections)
            {
                var shown = false;
                foreach (var card in cards)
                {
                    // Each row of a card is its own tone-up block (UiKit.Card): match its words.
                    if (card is Border { Child: StackPanel rows })
                        foreach (var row in rows.Children.OfType<FrameworkElement>())
                        {
                            var match = q.Length == 0 || Words(row).Contains(q, StringComparison.OrdinalIgnoreCase) || name.Contains(q, StringComparison.OrdinalIgnoreCase);
                            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                            shown |= match;
                        }
                    card.Visibility = card is Border { Child: StackPanel r2 } && r2.Children.OfType<FrameworkElement>().All(x => x.Visibility != Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
                }
                heads[name].Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                any |= shown;
            }
            nothing.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        };

        var scroll = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _settingsScroll = scroll;

        // The sections down the left: a click brings its heading to the top.
        var nav = new StackPanel { Margin = new Thickness(12, 28, 12, 12) };
        var marks = new Dictionary<string, Border>();
        foreach (var (name, glyph, _) in sections)
        {
            var b = new Button { Style = (Style)FindResource("MenuItem"), Height = 40 };
            b.Content = new DockPanel { Children = { new TextBlock { Style = (Style)FindResource("MenuGlyph"), Text = glyph }, new TextBlock { Text = name, FontSize = 14 } } };
            var n = name;
            b.Click += (_, _) =>
            {
                if (search.Text.Length > 0) search.Text = "";
                var head = heads[n];
                var y = head.TransformToAncestor(column).Transform(new Point(0, 0)).Y;
                scroll.ScrollToVerticalOffset(Math.Max(0, y - 8));
                // The section is remembered: Settings opens on it next time.
                if (!_private && _settings.SettingsSection != n) { _settings.SettingsSection = n; _settings.Commit(); }
            };
            // The section being read is marked (a soft fill behind its name, as Windows' Settings marks its page).
            var mark = new Border { CornerRadius = new CornerRadius(8), Background = UiKit.Brush("Surface1"), Opacity = 0, IsHitTestVisible = false };
            marks[name] = mark;
            nav.Children.Add(new Grid { Margin = new Thickness(0, 0, 0, 2), Children = { mark, b } });
        }
        string? current = null;
        void MarkCurrent()
        {
            if (heads.Count == 0) return;
            string? now = null;
            try
            {
                foreach (var (name, _, _) in sections)
                {
                    if (heads[name].Visibility != Visibility.Visible) continue;
                    var y = heads[name].TransformToAncestor(column).Transform(new Point(0, 0)).Y - scroll.VerticalOffset;
                    if (now is null || y <= 48) now = name; // the last heading at or above the top of the view
                }
                // At the very end the last section is the one being read, even when its heading cannot reach the top.
                if (scroll.ScrollableHeight > 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 1)
                    now = sections.Select(x => x.Item1).LastOrDefault(n => heads[n].Visibility == Visibility.Visible) ?? now;
            }
            catch (InvalidOperationException) { return; } // not laid out yet
            if (now == current) return;
            current = now;
            foreach (var (name, m) in marks)
            {
                var to = name == now ? 1.0 : 0.0;
                if (Motion.Reduced) { m.BeginAnimation(OpacityProperty, null); m.Opacity = to; }
                else m.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(200)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
            }
        }
        scroll.ScrollChanged += (_, _) => MarkCurrent();

        // Opens on the section last looked at.
        if (_settings.SettingsSection.Length > 0 && heads.TryGetValue(_settings.SettingsSection, out var lastHead))
        {
            var once = false;
            column.Loaded += (_, _) => { if (once) return; once = true; Dispatcher.BeginInvoke(() =>
            {
                try { scroll.ScrollToVerticalOffset(Math.Max(0, lastHead.TransformToAncestor(column).Transform(new Point(0, 0)).Y - 8)); } catch (InvalidOperationException) { /* not laid out */ }
            }, System.Windows.Threading.DispatcherPriority.Loaded); };
        }
        var root = new Grid { Background = UiKit.Brush("Bg"), Focusable = true, FocusVisualStyle = null };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(248) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(nav);
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);
        TextElement.SetForeground(root, UiKit.Brush("Text"));
        TextElement.SetFontFamily(root, (FontFamily)FindResource("UiFont"));
        root.PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); e.Handled = true; } };
        return root;
    }

    /// <summary>All the words a row shows (its label and note), for the search.</summary>
    private static string Words(DependencyObject o)
    {
        var parts = new List<string>();
        void Walk(DependencyObject d)
        {
            if (d is TextBlock t) parts.Add(t.Text);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
            if (d is FrameworkElement fe && VisualTreeHelper.GetChildrenCount(d) == 0)
                foreach (var c in LogicalTreeHelper.GetChildren(fe).OfType<DependencyObject>()) Walk(c);
        }
        Walk(o);
        return string.Join(" ", parts);
    }
}
