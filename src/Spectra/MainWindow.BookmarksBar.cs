using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Spectra.Services;

namespace Spectra;

/// <summary>
/// The bookmarks bar (the Classic layout's): an optional row under the toolbar, off, always, or only on the start page
/// (Settings). The top level's folders open as a short list; bookmarks open in the tab, or a new one with Ctrl or the
/// middle button.
/// </summary>
public partial class MainWindow
{
    private const double BarHeight = 32;
    private string _barKey = "";

    internal bool BookmarksBarShown => BookmarksBar.Visibility == Visibility.Visible;

    /// <summary>Shows or hides the bar for the tab shown, and fills it when the bookmarks change.</summary>
    private void UpdateBookmarksBar()
    {
        if (IsApp) { BookmarksBar.Visibility = Visibility.Collapsed; return; } // an app window has no bookmarks bar
        var mode = _settings.BookmarksBar;
        var show = _settings.TabSide == TabSide.Top && !_fullscreen && (mode == "always" || (mode == "start" && Active is { IsStartPage: true }))
            && (_library.BookmarksIn("").Count > 0 || _library.FoldersIn("").Count > 0);
        BookmarksBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_settings.TabSide == TabSide.Top && !_fullscreen)
        {
            ToolbarRow.Height = new GridLength(48 + (show ? BarHeight : 0));
            ApplyReveal(_reveal); // a hidden bar slides by its new height
        }
        if (!show) return;
        // Drawn again only when the bookmarks change (the key is what it shows).
        var folders = _library.FoldersIn("");
        var marks = _library.BookmarksIn("");
        var key = string.Join("|", folders.Select(f => f.Id + f.Title)) + "#" + string.Join("|", marks.Select(b => b.Url + b.Title));
        if (key == _barKey) return;
        _barKey = key;
        BookmarksBarItems.Children.Clear();
        foreach (var f in folders) BookmarksBarItems.Children.Add(BarButton("", f.Title, null, f.Id));
        foreach (var b in marks) BookmarksBarItems.Children.Add(BarButton(null, b.Title.Length > 0 ? b.Title : UrlInput.Display(b.Url), b.Url, null));
    }

    private Button BarButton(string? glyph, string title, string? url, string? folder)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph is not null) row.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 15, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        else if (url is not null && SiteIcons.For(url) is { } icon) row.Children.Add(new Image { Source = icon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        else row.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(new TextBlock { Text = title, FontSize = 12, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Style = (Style)FindResource("GhostButton"), Content = row, Height = 26, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 2, 0), ToolTip = url is null ? title : UrlInput.Display(url), Focusable = false };
        if (url is not null)
        {
            b.Click += async (_, _) =>
            {
                if (System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control)) await OpenTabAsync(url, activate: false);
                else if (Active is { } tab) Navigate(tab, url);
            };
            b.MouseDown += async (_, e) => { if (e.ChangedButton == System.Windows.Input.MouseButton.Middle) await OpenTabAsync(url, activate: false); };
        }
        else if (folder is not null) b.Click += (_, _) => FolderMenu(b, folder).IsOpen = true;
        return b;
    }

    /// <summary>A folder's bookmarks (and folders in it) as a short list under its button.</summary>
    private ContextMenu FolderMenu(UIElement target, string folder)
    {
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Bottom };
        void Fill(ItemsControl into, string id)
        {
            foreach (var f in _library.FoldersIn(id))
            {
                var sub = new MenuItem { Header = f.Title };
                Fill(sub, f.Id);
                into.Items.Add(sub);
            }
            foreach (var bm in _library.BookmarksIn(id))
            {
                var item = new MenuItem { Header = bm.Title.Length > 0 ? bm.Title : UrlInput.Display(bm.Url), ToolTip = UrlInput.Display(bm.Url) };
                var url = bm.Url;
                item.Click += (_, _) => { if (Active is { } tab) Navigate(tab, url); };
                into.Items.Add(item);
            }
            if (into.Items.Count == 0) into.Items.Add(new MenuItem { Header = "Empty", IsEnabled = false });
        }
        Fill(menu, folder);
        return menu;
    }
}
