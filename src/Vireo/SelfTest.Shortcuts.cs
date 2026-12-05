using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Settings, Shortcuts, used as a person uses it: keys pressed for real (through Windows) on its key buttons change a
/// shortcut, take keys from another command, are refused with a reason, and are removed and reset; the new keys then work
/// with the page holding the keyboard, the old ones no longer do, and the menu shows the new ones.
/// </summary>
internal sealed partial class SelfTest
{
    private async Task RunShortcutStepsAsync()
    {
        var before = new Dictionary<string, string[]>(w.Settings.ShortcutKeys);
        var page = await w.OpenTabAsync(baseUrl + "/pages/long.html");
        await WaitFor(() => !page.IsLoading, 8000);

        // Settings, at its Shortcuts.
        w.ShowSettings();
        await WaitFor(() => w.SettingsShowing && w.ShortcutRowsForTest.ContainsKey("newtab"), 4000);
        Check("Settings has a Shortcuts section listing every command", Shortcuts.All.All(c => w.ShortcutRowsForTest.ContainsKey(c.Id)), $"{w.ShortcutRowsForTest.Count} of {Shortcuts.All.Count}");
        var settingsTab = w.Active;
        var (newtabKeys, newtabNote, _) = w.ShortcutRowsForTest["newtab"];
        void ScrollTo(FrameworkElement e, double above = 160)
        {
            if (w.SettingsScroll is not { Content: System.Windows.Media.Visual column } scroll) return;
            try { scroll.ScrollToVerticalOffset(Math.Max(0, e.TransformToAncestor(column).Transform(new Point(0, 0)).Y - above)); } catch (InvalidOperationException) { }
        }
        await Task.Delay(600); // laid out first
        w.SettingsScroll?.UpdateLayout();
        ScrollTo(newtabKeys, 230);
        await Task.Delay(500);
        await Shot("settings-shortcuts");

        Button ChipOf(Panel keys, string text) => keys.Children.OfType<Button>().First(b => b.Content is TextBlock t && t.Text == text);
        async Task Click(Button b) { await Front(); b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await Task.Delay(250); }

        // 1. New keys for New tab, pressed for real on its key.
        await Click(ChipOf(newtabKeys, "Ctrl+T"));
        Check("a key waits for the new keys once clicked", w.CapturingKeys);
        await Shot("settings-shortcuts-waiting");
        Press(Key.LeftCtrl, Key.LeftShift, Key.Y);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("pressed keys become the shortcut", Shortcuts.KeysOf("newtab").SequenceEqual(["Ctrl+Shift+Y"]) && w.Settings.ShortcutKeys.ContainsKey("newtab"),
            string.Join(", ", Shortcuts.KeysOf("newtab")));
        var menuKey = UiKit.FindTagged<TextBlock>(w, "key:newtab");
        Check("the menu shows the new keys", menuKey?.Text == "Ctrl+Shift+Y", menuKey?.Text ?? "not found");

        // 2. Keys another command has: they move here, and the row says so.
        var (historyKeys, historyNote, historyAdd) = w.ShortcutRowsForTest["history"];
        ScrollTo(historyKeys, 260);
        await Task.Delay(300);
        await Click(historyAdd);
        Press(Key.LeftCtrl, Key.J);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("keys taken from another command move, and the row says from where",
            Shortcuts.KeysOf("history").Contains("Ctrl+J") && !Shortcuts.KeysOf("downloads").Contains("Ctrl+J") && historyNote.Text.Contains("Downloads"),
            $"history {string.Join(", ", Shortcuts.KeysOf("history"))}; downloads {string.Join(", ", Shortcuts.KeysOf("downloads"))}; \"{historyNote.Text}\"");
        await Shot("settings-shortcuts-moved");

        // 3. Keys on their own are refused, with the reason; Esc stops waiting and changes nothing.
        var (paletteKeys, paletteNote, paletteAdd) = w.ShortcutRowsForTest["palette"];
        await Click(paletteAdd);
        Press(Key.K);
        await Task.Delay(400);
        Check("a key on its own is refused, with the reason", w.CapturingKeys && paletteNote.Text.Contains("Ctrl or Alt"), $"\"{paletteNote.Text}\"");
        Press(Key.Escape);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("Esc stops waiting and changes nothing", !w.CapturingKeys && Shortcuts.KeysOf("palette").SequenceEqual(["Ctrl+K"]), string.Join(", ", Shortcuts.KeysOf("palette")));

        // 4. Delete on a key takes it off.
        var (reloadKeys, _, _) = w.ShortcutRowsForTest["reload"];
        await Click(ChipOf(reloadKeys, "F5"));
        Press(Key.Delete);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("Delete takes a key off", Shortcuts.KeysOf("reload").SequenceEqual(["Ctrl+R"]), string.Join(", ", Shortcuts.KeysOf("reload")));

        // 5. The new keys work with the page holding the keyboard; the old ones do nothing now.
        if (settingsTab is not null && w.SettingsShowing) await w.CloseTabAsync(settingsTab);
        await w.ActivateAsync(page);
        await FocusPage();
        var tabs = w.AllTabs.Count;
        Press(Key.LeftCtrl, Key.LeftShift, Key.Y);
        await WaitFor(() => w.AllTabs.Count == tabs + 1, 2500);
        Check("the new keys work in a page", w.AllTabs.Count == tabs + 1, $"{tabs} -> {w.AllTabs.Count}");
        if (w.AllTabs.Count == tabs + 1) await w.CloseTabAsync(w.AllTabs[^1]);
        await w.ActivateAsync(page);
        await FocusPage();
        tabs = w.AllTabs.Count;
        Press(Key.LeftCtrl, Key.T);
        await Task.Delay(900);
        Check("the old keys no longer do it", w.AllTabs.Count == tabs, $"{tabs} -> {w.AllTabs.Count}");
        await FocusPage();
        Press(Key.LeftCtrl, Key.J);
        await WaitFor(() => w.DrawerContent is not null, 2500);
        Check("keys moved to another command start that one (Ctrl+J: History)", w.DrawerContent is Controls.LibraryPanel, w.DrawerContent?.GetType().Name ?? "nothing");
        if (w.DrawerContent is not null) w.CloseDrawerForTest();

        // 6. Reset all: every key as it was.
        w.ShowSettings();
        await WaitFor(() => w.SettingsShowing, 3000);
        var resetAll = UiKit.FindTagged<Button>(w, "shortcuts-reset-all");
        if (resetAll is not null) { await Click(resetAll); }
        Check("Reset all puts every key back", resetAll is not null && Shortcuts.All.All(c => !Shortcuts.IsChanged(c.Id)) && w.Settings.ShortcutKeys.Count == 0
            && Shortcuts.CommandFor("Ctrl+T") == "newtab" && Shortcuts.CommandFor("Ctrl+J") == "downloads", resetAll is null ? "no button" : $"{w.Settings.ShortcutKeys.Count} changed");
        if (w.Active is { } s && w.SettingsShowing && s != page) await w.CloseTabAsync(s);

        w.Settings.ShortcutKeys = before;
        w.Settings.Commit();
        Shortcuts.Use(before);
        await w.CloseTabAsync(page, remember: false);
    }
}
