using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Ctrl+K: one box for everything (the Classic layout's): open tabs, bookmarks, history and Vireo's own commands in one
/// list, a few letters narrow it, Enter goes. The searching runs off the window's thread, so typing never waits on it.
/// </summary>
public partial class MainWindow
{
    private Popup? _palette;

    internal bool PaletteShowing => _palette?.IsOpen == true;
    private TextBox? _paletteInput;
    internal int PaletteResults { get; private set; }
    internal void PaletteTypeForTest(string text) { if (_paletteInput is not null) _paletteInput.Text = text; }

    private sealed record PaletteItem(string Group, string Title, string Note, string Glyph, ImageSource? Icon, Func<Task> Go);

    private List<(string Title, string Keys, string Glyph, Func<Task> Go)> PaletteCommands() =>
    [
        ("New tab", Shortcuts.Label("newtab"), "", async () => await OpenTabAsync(null)),
        ("New private window", Shortcuts.Label("private"), "", () => { OpenPrivateWindow(); return Task.CompletedTask; }),
        ("New window", Shortcuts.Label("newwindow"), "", () => { OpenWindow(); return Task.CompletedTask; }),
        ("Reopen closed tab", Shortcuts.Label("reopen"), "", ReopenClosedAsync),
        ("All tabs", Shortcuts.Label("alltabs"), "", ToggleOverviewAsync),
        ("Open Settings", Shortcuts.Label("settings"), "", ShowSettingsAsync),
        ("Downloads", Shortcuts.Label("downloads"), "", () => { ShowDownloads(); return Task.CompletedTask; }),
        ("History", Shortcuts.Label("history"), "", () => { ShowHistory(); return Task.CompletedTask; }),
        ("Bookmarks", Shortcuts.Label("bookmarks"), "", () => { ShowBookmarks(); return Task.CompletedTask; }),
        ("Page Grabber", Shortcuts.Label("grabber"), "", ShowBatchGrabberAsync),
        ("Find on page", Shortcuts.Label("find"), "", () => { OnMenuFind(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Save as PDF", "", "", async () => await SaveAsPdfAsync()),
        ("Screenshot of the page", Shortcuts.Label("screenshot"), "", async () => await ScreenshotAsync()),
        ("Print", Shortcuts.Label("print"), "", () => { OnMenuPrint(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Save page as", Shortcuts.Label("save"), "", SavePageAsync),
        ("View page source", Shortcuts.Label("source"), "", () => { ViewSource(); return Task.CompletedTask; }),
        ("Hard reload", Shortcuts.Label("hardreload"), "", () => { HardReload(); return Task.CompletedTask; }),
        ("Picture in picture", "", "", TogglePictureInPictureAsync),
        ("Copy link", "", "", () => { OnMenuShare(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Show bookmarks bar", Shortcuts.Label("bookmarksbar"), "", () => { ToggleBookmarksBar(); return Task.CompletedTask; }),
        ("Clear browsing data", Shortcuts.Label("clear"), "", ShowClearDataAsync),
        ("Translate page", "", "", () => { OnMenuTranslate(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Reader view", Shortcuts.Label("reader"), "", ToggleReaderAsync),
        ("Sleep other tabs", "", "", FreeNowAsync),
        ("Developer tools", Shortcuts.Label("devtools"), "", () => { OnMenuDevTools(this, new RoutedEventArgs()); return Task.CompletedTask; }),
        ("Extensions", Shortcuts.Label("extensions"), "", () => { ShowExtensions(); return Task.CompletedTask; }),
        ("Profiles", "", "", () => { ShowProfiles(); return Task.CompletedTask; }),
    ];

    internal void TogglePalette()
    {
        HidePaletteHint();
        if (_palette is { IsOpen: true }) { _palette.IsOpen = false; return; }
        HideMenu();
        ShowPalette();
    }

    // ---- The one-time note: "Press Ctrl+K" ----

    private Popup? _paletteHint;
    private DispatcherTimer? _paletteHintTimer;
    internal bool PaletteHintShowing => _paletteHint?.IsOpen == true;

    /// <summary>
    /// The first time a page has loaded in a normal window (and after the welcome), a small note under the address says
    /// Ctrl+K is there, once. It goes on a click, on Ctrl+K, after ten seconds, or when another program comes in front.
    /// </summary>
    private void MaybeShowPaletteHint()
    {
        if (_settings.PaletteHintShown || _private || SelfTesting || WelcomeIsDue || Shortcuts.Label("palette").Length == 0) return; // no key to tell of
        _settings.PaletteHintShown = true;
        _settings.Commit();
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.2) };
        wait.Tick += (_, _) => { wait.Stop(); if (IsForeground && Active is { IsStartPage: false } && !OverviewShowing && !SettingsShowing) ShowPaletteHint(); };
        wait.Start();
    }

    internal void ShowPaletteHintForTest() => ShowPaletteHint();

    private void ShowPaletteHint()
    {
        var key = Shortcuts.Label("palette") is { Length: > 0 } k ? k : "Ctrl+K";
        var title = new TextBlock { Text = $"Press {key}", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        var text = new TextBlock { Text = "One box for your tabs, bookmarks, history and commands.", FontSize = 13, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(text);
        // The opposite colour of the window, as the notices: it reads as Vireo speaking, not as part of the page.
        var card = new Border
        {
            Width = 280, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Text"), Child = stack, Cursor = Cursors.Hand,
            Opacity = 0, RenderTransform = new TranslateTransform(0, -6),
            Effect = new DropShadowEffect { BlurRadius = 30, ShadowDepth = 10, Direction = 270, Opacity = 0.35, Color = Colors.Black },
        };
        TextElement.SetForeground(card, UiKit.Brush("Bg"));
        TextElement.SetFontFamily(card, (FontFamily)Look("UiFont"));
        System.Windows.Automation.AutomationProperties.SetName(card, $"Press {key}: one box for your tabs, bookmarks, history and commands.");
        card.MouseLeftButtonUp += (_, _) => HidePaletteHint();
        // The room for its shadow belongs to a plain frame (a popup lines up by where its content starts).
        const double room = 16;
        var frame = new Border { Padding = new Thickness(room), Child = card };
        HidePaletteHint();
        _paletteHint = new Popup { Placement = PlacementMode.Absolute, HorizontalOffset = PageScreenRect().X + 160 - room, VerticalOffset = PageScreenRect().Y + 12 - room, StaysOpen = true, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = frame };
        _paletteHint.IsOpen = true;
        Native.KeepJustAbove(_paletteHint, Handle);
        Motion.CacheWhileMoving(card, 430);
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(220)));
        card.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, Motion.Ms(430)) { EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } });
        _paletteHintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _paletteHintTimer.Tick += (_, _) => HidePaletteHint();
        _paletteHintTimer.Start();
    }

    private void HidePaletteHint()
    {
        _paletteHintTimer?.Stop();
        if (_paletteHint is { } hint) { hint.IsOpen = false; _paletteHint = null; }
    }

    private void ShowPalette()
    {
        var input = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = UiKit.Brush("Text"), CaretBrush = UiKit.Brush("Accent"), FontSize = 16, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(44, 0, 12, 0) };
        var hint = new TextBlock { Text = "Tabs, bookmarks, history and commands", Foreground = UiKit.Brush("Text2"), FontSize = 16, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(44, 0, 0, 0) };
        var glass = UiKit.Icon(0xE721, 20, "Text2");
        glass.HorizontalAlignment = HorizontalAlignment.Left;
        glass.Margin = new Thickness(16, 0, 0, 0);
        var field = new Grid { Height = 56 };
        field.Children.Add(glass);
        field.Children.Add(hint);
        field.Children.Add(input);
        _paletteInput = input;
        var list = new StackPanel { Margin = new Thickness(8, 4, 8, 8) };
        var stack = new StackPanel();
        stack.Children.Add(field);
        stack.Children.Add(new Border { Height = 1, Background = UiKit.Brush("Line") });
        stack.Children.Add(list);
        var card = new Border
        {
            Width = 640, Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = stack,
            Margin = new Thickness(32, 32, 32, 64), Opacity = 0, RenderTransform = new ScaleTransform(0.97, 0.97), RenderTransformOrigin = new Point(0.5, 0),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 12, Direction = 270, Opacity = 0.4, Color = Colors.Black },
        };
        TextElement.SetForeground(card, UiKit.Brush("Text"));
        TextElement.SetFontFamily(card, (FontFamily)Look("UiFont"));
        var popup = new Popup { Placement = PlacementMode.Absolute, HorizontalOffset = PageScreenRect().X + Math.Max(0, (PageScreenRect().Width - 704) / 2), VerticalOffset = PageScreenRect().Y - 16, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = UiKit.Room(card) };
        _palette = popup;
        Native.KeepWithWindow(popup, Handle);

        // What can be found: taken once as the box opens (the lists are copies, so searching them off-thread is safe).
        var tabs = _tabs.Where(t => !t.IsStartPage && !string.IsNullOrEmpty(t.Url)).Select(t => (Tab: t, t.DisplayTitle, t.Url)).ToList();
        var bookmarks = _library.Bookmarks;
        var history = _private ? [] : _library.History;
        var commands = PaletteCommands();
        List<PaletteItem> shown = [];
        var pick = 0;
        var version = 0;

        void Draw()
        {
            list.Children.Clear();
            string? group = null;
            for (var i = 0; i < shown.Count; i++)
            {
                var item = shown[i];
                if (item.Group != group)
                {
                    group = item.Group;
                    list.Children.Add(new TextBlock { Text = group, FontSize = 12, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(10, list.Children.Count == 0 ? 6 : 12, 0, 4) });
                }
                var row = new Grid { Height = 36 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                UIElement mark = item.Icon is { } img ? new Image { Source = img, Width = 16, Height = 16 } : new TextBlock { Text = item.Glyph, FontFamily = (FontFamily)Look("Icons"), FontSize = 18, Foreground = UiKit.Brush("Text2"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(mark);
                var title = new TextBlock { Text = item.Title, FontSize = 14, FontWeight = i == pick ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(title, 1);
                row.Children.Add(title);
                var note = new TextBlock { Text = item.Note, FontSize = 12, FontFamily = UiKit.Mono, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
                Grid.SetColumn(note, 2);
                row.Children.Add(note);
                var b = new Border { Child = row, CornerRadius = new CornerRadius(8), Background = i == pick ? UiKit.Brush("Surface3") : Brushes.Transparent, Padding = new Thickness(4, 0, 8, 0), Cursor = Cursors.Hand };
                var at = i;
                b.MouseLeftButtonUp += (_, _) => { pick = at; Go(); };
                list.Children.Add(b);
            }
            if (shown.Count == 0) list.Children.Add(new TextBlock { Text = input.Text.Length == 0 ? "" : "Nothing found. Enter searches the web.", FontSize = 13, Foreground = UiKit.Brush("Text2"), Margin = new Thickness(10, 10, 0, 8) });
        }

        async Task Find()
        {
            var q = input.Text.Trim();
            var mine = ++version;
            var found = await Task.Run(() => Search(q, tabs, bookmarks, history, commands));
            if (mine != version || !popup.IsOpen) return; // something newer was typed meanwhile
            shown = found;
            PaletteResults = found.Count;
            pick = 0;
            Draw();
        }

        void Go()
        {
            var q = input.Text.Trim();
            popup.IsOpen = false;
            if (pick < shown.Count) _ = shown[pick].Go();
            else if (q.Length > 0) _ = NavigateTypedAsync(q);
        }

        input.TextChanged += (_, _) => { hint.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; _ = Find(); };
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.Down && shown.Count > 0) { pick = (pick + 1) % shown.Count; Draw(); e.Handled = true; }
            else if (e.Key == Key.Up && shown.Count > 0) { pick = (pick - 1 + shown.Count) % shown.Count; Draw(); e.Handled = true; }
            else if (e.Key == Key.Enter) { Go(); e.Handled = true; }
        };
        popup.Opened += (_, _) => input.Focus();
        popup.Closed += (_, _) => { if (_palette == popup) _palette = null; FocusPage(Active?.View); };
        popup.IsOpen = true;
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(140)));
        var grow = new DoubleAnimation(1, Motion.Ms(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        _ = Find();
    }

    /// <summary>
    /// The list for what was typed (off the window's thread): commands and tabs first, then bookmarks, then history;
    /// a few of each, the best match first. Nothing typed: the commands.
    /// </summary>
    private List<PaletteItem> Search(string q, List<(BrowserTab Tab, string Title, string Url)> tabs, IReadOnlyList<Bookmark> bookmarks, IReadOnlyList<HistoryEntry> history,
        List<(string Title, string Keys, string Glyph, Func<Task> Go)> commands)
    {
        static int Score(string text, string q)
        {
            if (q.Length == 0) return 1;
            var at = text.IndexOf(q, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return 0;
            return at == 0 ? 3 : char.IsLetterOrDigit(text[at - 1]) ? 1 : 2; // the start of the text, then the start of a word
        }
        static string Site(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : url;
        var result = new List<PaletteItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (q.Length == 0)
        {
            foreach (var c in commands.Take(8)) result.Add(new("Commands", c.Title, c.Keys, c.Glyph, null, c.Go));
            return result;
        }
        foreach (var t in tabs.Select(t => (t, s: Math.Max(Score(t.Title, q), Score(t.Url, q)))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(4))
        {
            seen.Add(t.t.Url);
            var tab = t.t.Tab;
            result.Add(new("Tabs", t.t.Title, "Switch", "", tab.Favicon is { } f && f.IsFrozen ? f : null, async () => await ActivateAsync(tab)));
        }
        foreach (var c in commands.Select(c => (c, s: Score(c.Title, q))).Where(x => x.s > 0).OrderByDescending(x => x.s).Take(4))
            result.Add(new("Commands", c.c.Title, c.c.Keys, c.c.Glyph, null, c.c.Go));
        foreach (var b in bookmarks.Select(b => (b, s: Math.Max(Score(b.Title, q), Score(b.Url, q)))).Where(x => x.s > 0 && !seen.Contains(x.b.Url)).OrderByDescending(x => x.s).Take(3))
        {
            seen.Add(b.b.Url);
            var url = b.b.Url;
            result.Add(new("Bookmarks", b.b.Title.Length > 0 ? b.b.Title : url, Site(url), "", null, async () => await OpenTabAsync(url)));
        }
        foreach (var h in history.Select(h => (h, s: Math.Max(Score(h.Title, q), Score(h.Url, q)))).Where(x => x.s > 0 && !seen.Contains(x.h.Url)).OrderByDescending(x => x.s).ThenByDescending(x => x.h.Visits).Take(4))
        {
            var url = h.h.Url;
            result.Add(new("History", h.h.Title.Length > 0 ? h.h.Title : url, Format.When(h.h.LastVisit), "", null, async () => await OpenTabAsync(url)));
        }
        return result;
    }

    /// <summary>What was typed, opened as the address bar would (an address, or a search).</summary>
    private async Task NavigateTypedAsync(string text)
    {
        if (TypedTarget(text) is not { } target) return;
        if (Active is { } tab && tab.IsStartPage) Navigate(tab, target); else await OpenTabAsync(target);
    }
}
