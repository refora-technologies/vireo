using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Vireo.Services;

namespace Vireo.Controls;

/// <summary>The History and Bookmarks drawers: a search box above a list. Click a row to open it.</summary>
public sealed class LibraryPanel : Grid
{
    private readonly Library _lib;
    private readonly bool _history;
    private readonly Action<string> _open;
    private readonly StackPanel _list = new() { Margin = new Thickness(10, 0, 10, 20) };
    private readonly TextBox _search = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = UiKit.Brush("Text"), CaretBrush = UiKit.Brush("Accent"), FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(38, 0, 8, 0) };
    private readonly TextBlock _hint;
    private Dictionary<string, int> _visits = [];

    public LibraryPanel(Library library, bool history, Action<string> open)
    {
        _lib = library;
        _history = history;
        _open = open;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());

        _hint = new TextBlock { Text = history ? "Search history" : "Search bookmarks", Foreground = UiKit.Brush("Text2"), FontSize = 14, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(38, 0, 0, 0) };
        var box = new Grid();
        var glass = UiKit.Icon(0xE721, 18, "Text2");
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(12, 0, 0, 0);
        box.Children.Add(glass);
        box.Children.Add(_hint);
        box.Children.Add(_search);
        // Signal's field: a tone up, outlined in the text colour only while typing.
        var field = new Border { Background = UiKit.Brush("Surface2"), BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), Height = 40, Child = box };
        _search.GotKeyboardFocus += (_, _) => field.BorderBrush = UiKit.Brush("Text");
        _search.LostKeyboardFocus += (_, _) => field.BorderBrush = Brushes.Transparent;

        var top = new Grid { Margin = new Thickness(12, 0, 12, 8) };
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(field);
        if (history)
        {
            // Clear, always at the top: how far back (the choice in the menu is the confirmation; bookmarks stay).
            var clear = new Button { Style = (Style)Application.Current.FindResource("SecondaryButton"), Content = "Clear…", Margin = new Thickness(8, 0, 0, 0), Height = 40, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Clear history from a time you choose" };
            var menu = new ContextMenu { PlacementTarget = clear, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (var (label, since) in new (string, DateTime?)[] { ("Clear the last hour", DateTime.Now.AddHours(-1)), ("Clear today", DateTime.Today), ("Clear the last 7 days", DateTime.Now.AddDays(-7)), ("Clear the last 4 weeks", DateTime.Now.AddDays(-28)), ("Clear all history", null) })
            {
                var item = new MenuItem { Header = label };
                var from = since;
                item.Click += (_, _) => { if (from is { } f) _lib.RemoveHistorySince(f); else { _lib.ClearHistory(); BlockDays.Clear(); } };
                menu.Items.Add(item);
            }
            clear.Click += (_, _) => menu.IsOpen = true;
            Grid.SetColumn(clear, 1);
            top.Children.Add(clear);
        }
        SetRow(top, 0);
        Children.Add(top);

        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        SetRow(scroll, 1);
        Children.Add(scroll);

        _search.TextChanged += (_, _) => { _hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; Fill(); };
        library.Changed += OnChanged;
        Unloaded += (_, _) => library.Changed -= OnChanged;
        Fill();
        Loaded += (_, _) => _search.Focus();
    }

    private void OnChanged() => Dispatcher.BeginInvoke(Fill);

    /// <summary>The group a visit is under: Today, Yesterday, the days of this week by name, then whole months.</summary>
    private static string DayLabel(DateTime t)
    {
        var today = DateTime.Now.Date;
        if (t.Date == today) return "Today";
        if (t.Date == today.AddDays(-1)) return "Yesterday";
        if (t.Date > today.AddDays(-7)) return t.ToString("dddd, d MMMM");
        return t.ToString("MMMM yyyy");
    }

    private static bool Recent(DateTime t) => t.Date > DateTime.Now.Date.AddDays(-7);

    private void Fill()
    {
        _list.Children.Clear();
        if (_history) { var all = _lib.History; _visits = new Dictionary<string, int>(all.Count); foreach (var h in all) _visits[h.Url] = h.Visits; }
        var query = _search.Text.Trim();
        var rows = new List<(string Url, string Title, DateTime? When)>();
        if (query.Length > 0)
        {
            var hits = _lib.Search(query, 80);
            rows.AddRange(hits.Where(h => !_history || !h.IsBookmark || true).Select(h => (h.Url, h.Title, (DateTime?)null)));
            if (!_history) rows = rows.Where(r => _lib.IsBookmarked(r.Url)).ToList();
        }
        else if (_history) rows.AddRange(_lib.History.Take(800).Select(h => (h.Url, h.Title, (DateTime?)h.LastVisit)));
        else rows.AddRange(_lib.Bookmarks.Select(b => (b.Url, b.Title, (DateTime?)b.AddedAt)));

        if (rows.Count == 0)
        {
            _list.Children.Add(_history
                ? UiKit.Empty(0xE81C, query.Length > 0 ? "No matches" : "No history yet", query.Length > 0 ? "Try different words." : "Pages you visit show up here. Private windows leave nothing.")
                : UiKit.Empty(0xE734, query.Length > 0 ? "No matches" : "No bookmarks yet", query.Length > 0 ? "Try different words." : "Press the star in the address bar (Ctrl+D) to keep a page."));
            return;
        }

        string? day = null;
        foreach (var (url, title, when) in rows)
        {
            if (_history && when is { } w && query.Length == 0 && DayLabel(w) != day)
            {
                day = DayLabel(w);
                _list.Children.Add(new TextBlock { Text = day, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(10, 20, 0, 6) });
            }
            _list.Children.Add(Row(url, title, when));
        }
    }

    private UIElement Row(string url, string title, DateTime? when)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority + (u.PathAndQuery.Length > 1 ? u.PathAndQuery : "") : url;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var visits = _history && when is not null && _visits.TryGetValue(url, out var v) ? v : 0;
        text.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(title) ? host : title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        // The site, not the whole address (that is in the row's tooltip), as in the Classic layout.
        var siteName = u is not null && u.Host.Length > 0 ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : host;
        text.Children.Add(new TextBlock { Text = siteName + (visits > 1 ? $" · {visits} visits" : ""), FontSize = 12, Foreground = UiKit.Brush("Text2"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0), ToolTip = url });

        var remove = new Button { Style = (Style)Application.Current.FindResource("IconButton"), Content = ((char)0xE711).ToString(), Width = 28, Height = 28, FontSize = 16, Opacity = 0, ToolTip = "Remove" };
        remove.Click += (_, _) => { if (_history) _lib.RemoveHistory(url); else _lib.RemoveBookmark(url); };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The site's own icon when Vireo has seen it; otherwise a plain globe.
        UIElement mark = Services.SiteIcons.For(url) is { } img
            ? new Image { Source = img, Width = 16, Height = 16, Stretch = Stretch.Uniform }
            : UiKit.Icon(0xE774, 13, "Text3");
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
        var icon = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), Background = UiKit.Brush("Surface2"), Margin = new Thickness(0, 0, 12, 0), Child = mark };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(remove, 3);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        if (_history && when is { } t)
        {
            var time = new TextBlock { Text = Recent(t) ? t.ToString("HH:mm") : t.ToString("d MMM HH:mm"), FontSize = 12, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            Grid.SetColumn(time, 2);
            time.HorizontalAlignment = HorizontalAlignment.Right;
            grid.Children.Add(time);
        }
        grid.Children.Add(remove);

        var card = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 4, 7), Child = grid, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = url };
        card.MouseEnter += (_, _) => { card.Background = UiKit.Brush("Hover"); remove.Opacity = 1; };
        card.MouseLeave += (_, _) => { card.Background = Brushes.Transparent; remove.Opacity = 0; };
        card.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not Button && !IsInside<Button>(e.OriginalSource)) _open(url); };
        // Right-click: remove this page, or every visit to its site.
        if (_history && Uri.TryCreate(url, UriKind.Absolute, out var site))
        {
            var menu = new ContextMenu();
            var one = new MenuItem { Header = "Remove from history" };
            one.Click += (_, _) => _lib.RemoveHistory(url);
            var all = new MenuItem { Header = $"Remove everything from {site.Host.Replace("www.", "")}" };
            all.Click += (_, _) => _lib.RemoveHistoryOfSite(site.Host);
            menu.Items.Add(one);
            menu.Items.Add(all);
            card.ContextMenu = menu;
        }
        return card;
    }

    private static bool IsInside<T>(object source) where T : DependencyObject
    {
        for (var d = source as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is T) return true;
        return false;
    }
}
