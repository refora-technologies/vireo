using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Vireo.Services;

namespace Vireo;

// Settings, Shortcuts: every keyboard shortcut, and its keys. A click on a key waits for the new keys (pressed as they are
// to be used); + adds another; a changed command has a button to put its keys back. Keys taken from another command say
// so. Keys on their own (typing), the editing keys and Windows' own are refused, with the reason.
public partial class MainWindow
{
    /// <summary>Set while a shortcut row waits for keys: they go to it, not to the commands (nor to Apps anywhere in Windows).</summary>
    internal bool CapturingKeys { get; private set; }

    /// <summary>Redraws the rows' keys (the keys changed here, in another window, or were reset).</summary>
    private Action? _refreshShortcutRows;

    /// <summary>For the self-test: the key buttons of a command's row, and its note.</summary>
    internal Dictionary<string, (Panel Keys, TextBlock Note, Button Add)> ShortcutRowsForTest { get; } = [];

    private FrameworkElement[] ShortcutCards()
    {
        _refreshShortcutRows = null;
        ShortcutRowsForTest.Clear();
        var resetAll = new Button { Style = (Style)FindResource("GhostButton"), Content = "Reset all", Height = 32, Padding = new Thickness(12, 0, 12, 0), Tag = "shortcuts-reset-all" };
        resetAll.Click += (_, _) => SaveShortcuts([], null);
        void RefreshResetAll() => resetAll.IsEnabled = Shortcuts.All.Any(c => Shortcuts.IsChanged(c.Id));
        _refreshShortcutRows += RefreshResetAll;
        RefreshResetAll();
        var cards = new List<FrameworkElement>
        {
            UiKit.Card(UiKit.Row("Keyboard shortcuts", "Click keys to change them, or + to add more. They work while a page has the keyboard too. Esc stops changing.", resetAll)),
        };
        foreach (var group in Shortcuts.All.GroupBy(c => c.Group))
        {
            var rows = new List<UIElement> { GroupLabel(group.Key) };
            rows.AddRange(group.Select(ShortcutRow));
            cards.Add(UiKit.Card([.. rows]));
        }
        var fixedRows = new List<UIElement> { GroupLabel("Always the same") };
        foreach (var (keys, what) in Shortcuts.Fixed)
        {
            var row = UiKit.Row(what, null, KeyChip(keys, interactive: false));
            fixedRows.Add(row);
        }
        cards.Add(UiKit.Card([.. fixedRows]));
        return [.. cards];
    }

    private static Grid GroupLabel(string text)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 14, 6) };
        g.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Text2") });
        return g;
    }

    /// <summary>A key as a small raised plate ("Ctrl+T"); a button when it can be changed.</summary>
    private Button KeyChip(string keys, bool interactive = true)
    {
        var chip = new Button
        {
            Style = (Style)FindResource("GhostButton"), Background = UiKit.Brush("Surface3"), Height = 28, Padding = new Thickness(9, 0, 9, 0),
            Margin = new Thickness(6, 2, 0, 2), Focusable = interactive, IsHitTestVisible = interactive, Cursor = interactive ? Cursors.Hand : Cursors.Arrow,
            Content = new TextBlock { Text = keys, FontFamily = UiKit.Mono, FontSize = 12, Foreground = UiKit.Brush("Text"), VerticalAlignment = VerticalAlignment.Center },
        };
        if (interactive) chip.ToolTip = "Click, then press the new keys. Right-click to remove.";
        System.Windows.Automation.AutomationProperties.SetName(chip, keys);
        return chip;
    }

    private Grid ShortcutRow(ShortcutCommand command)
    {
        var grid = new Grid { Margin = new Thickness(16, 8, 10, 8), MinHeight = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), MinWidth = 150 };
        text.Children.Add(new TextBlock { Text = command.Name, FontSize = 14, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        if (command.Global)
            text.Children.Add(new TextBlock { Text = "Also anywhere in Windows, unless turned off in Tabs and memory.", FontSize = 12, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var note = new TextBlock { FontSize = 12, Foreground = UiKit.Brush("Text2"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        text.Children.Add(note);
        grid.Children.Add(text);

        var keys = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 330 };
        Grid.SetColumn(keys, 1);
        grid.Children.Add(keys);
        var add = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE710", Width = 28, Height = 28, FontSize = 12, Margin = new Thickness(4, 2, 0, 2), Focusable = true, ToolTip = "Add keys" };
        System.Windows.Automation.AutomationProperties.SetName(add, $"Add keys for {command.Name}");
        var reset = new Button { Style = (Style)FindResource("IconButton"), Content = "\uE7A7", Width = 28, Height = 28, FontSize = 12, Margin = new Thickness(2, 2, 0, 2) };
        reset.Click += (_, _) => SaveShortcuts(Shortcuts.Reset(_settings.ShortcutKeys, command.Id), null);
        ShortcutRowsForTest[command.Id] = (keys, note, add);

        void Refresh()
        {
            if (CapturingKeys && keys.IsKeyboardFocusWithin) return; // waiting for keys: drawn again once they come
            keys.Children.Clear();
            var mine = Shortcuts.KeysOf(command.Id);
            if (mine.Count == 0) keys.Children.Add(new TextBlock { Text = "None", FontSize = 12, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0) });
            foreach (var k in mine)
            {
                var chip = KeyChip(k);
                var was = k;
                chip.Click += (_, _) => Capture(chip, was);
                var menu = new ContextMenu();
                var change = new MenuItem { Header = "Change" };
                change.Click += (_, _) => Capture(chip, was);
                var remove = new MenuItem { Header = "Remove" };
                remove.Click += (_, _) => SaveShortcuts(Shortcuts.Remove(_settings.ShortcutKeys, command.Id, was), null);
                menu.Items.Add(change);
                menu.Items.Add(remove);
                chip.ContextMenu = menu;
                keys.Children.Add(chip);
            }
            if (mine.Count < 4) keys.Children.Add(add);
            if (Shortcuts.IsChanged(command.Id))
            {
                var defaults = string.Join(", ", command.Defaults);
                reset.ToolTip = defaults.Length > 0 ? $"Back to {defaults}" : "Back to none";
                System.Windows.Automation.AutomationProperties.SetName(reset, $"Reset {command.Name}");
                keys.Children.Add(reset);
            }
        }
        add.Click += (_, _) =>
        {
            // A new plate, waiting for its keys, in place of the + (which comes back after).
            var chip = KeyChip("");
            var at = keys.Children.IndexOf(add);
            keys.Children.Insert(Math.Max(0, at), chip);
            add.Visibility = Visibility.Collapsed;
            Capture(chip, null);
        };

        void Capture(Button chip, string? replacing)
        {
            if (CapturingKeys) return;
            var label = (TextBlock)chip.Content;
            note.Visibility = Visibility.Collapsed;
            label.Text = "Press keys";
            label.Foreground = UiKit.Brush("Accent");
            chip.Background = UiKit.Brush("Hover");
            CapturingKeys = true;
            Controls.PrismWidget.UnregisterHotkeys(); // Alt+G and Alt+M come here too while it waits
            var done = false;

            void Finish()
            {
                if (done) return;
                done = true;
                chip.PreviewKeyDown -= OnKey;
                chip.LostKeyboardFocus -= OnLost;
                CapturingKeys = false;
                Controls.PrismWidget.RegisterHotkeys();
                add.Visibility = Visibility.Visible;
                Refresh();
            }
            void Say(string text)
            {
                note.Text = text;
                note.Visibility = Visibility.Visible;
            }
            void OnLost(object? sender, KeyboardFocusChangedEventArgs e) => Finish();
            void OnKey(object? sender, KeyEventArgs e)
            {
                e.Handled = true;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                var mods = Keyboard.Modifiers;
                if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                    or Key.ImeProcessed or Key.DeadCharProcessed or Key.None)
                {
                    // Only modifiers so far: they show as they are held ("Ctrl+Shift+").
                    label.Text = (Shortcuts.Format(Key.A, mods) is { } f ? f[..^1] : "") is { Length: > 0 } held ? held : "Press keys";
                    return;
                }
                if (key == Key.Escape && mods == ModifierKeys.None) { Finish(); return; }
                if (key is Key.Back or Key.Delete && mods == ModifierKeys.None && replacing is not null)
                {
                    done = true; // the rows are drawn again by the save
                    chip.PreviewKeyDown -= OnKey;
                    chip.LostKeyboardFocus -= OnLost;
                    CapturingKeys = false;
                    Controls.PrismWidget.RegisterHotkeys();
                    add.Visibility = Visibility.Visible;
                    SaveShortcuts(Shortcuts.Remove(_settings.ShortcutKeys, command.Id, replacing), null);
                    return;
                }
                if (Shortcuts.WhyNot(key, mods, command.Global) is { } why)
                {
                    Say(why + " Esc stops.");
                    label.Text = "Press keys";
                    return; // still waiting
                }
                var keysText = Shortcuts.Format(key, mods)!;
                var owner = Shortcuts.CommandFor(keysText);
                done = true;
                chip.PreviewKeyDown -= OnKey;
                chip.LostKeyboardFocus -= OnLost;
                CapturingKeys = false;
                add.Visibility = Visibility.Visible;
                if (owner == command.Id) { Controls.PrismWidget.RegisterHotkeys(); Refresh(); return; }
                var from = owner is not null ? Shortcuts.Command(owner)?.Name : null;
                SaveShortcuts(Shortcuts.Assign(_settings.ShortcutKeys, command.Id, keysText, replacing), null);
                if (from is not null) Say($"Moved here from {from}.");
            }
            chip.PreviewKeyDown += OnKey;
            chip.LostKeyboardFocus += OnLost;
            chip.Focus();
            Keyboard.Focus(chip);
        }

        _refreshShortcutRows += Refresh;
        Refresh();
        return grid;
    }

    /// <summary>Keeps the person's shortcuts, puts them in effect in every window (and anywhere in Windows) and redraws the rows.</summary>
    private void SaveShortcuts(Dictionary<string, string[]> next, string? _)
    {
        _settings.ShortcutKeys = Shortcuts.Tidy(next);
        _settings.Commit();
        Shortcuts.Use(_settings.ShortcutKeys); // every window's menus and tips follow (see ApplyShortcutLabels)
        Controls.PrismWidget.RegisterHotkeys();
        _refreshShortcutRows?.Invoke();
    }
}
