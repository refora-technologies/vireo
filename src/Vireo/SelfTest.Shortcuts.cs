using System.Windows.Input;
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

        // Settings, at its Shortcuts (a page of Vireo's own: its rows are read and clicked there).
        w.ShowSettings();
        await WaitFor(() => w.SettingsShowing, 5000);
        async Task<string> Js(string script) => (await w.SettingsEvalAsync(script)).Trim('"');
        string Row(string cmd) => $"document.querySelector('[data-cmd=\"{cmd}\"]')";
        var rows = await Js("document.querySelectorAll('[data-cmd]').length");
        Check("Settings has a Shortcuts section listing every command", rows == Shortcuts.All.Count.ToString(), $"{rows} of {Shortcuts.All.Count}");
        var settingsTab = w.Active;
        async Task ScrollTo(string cmd, int above = 160)
        {
            await Js($"scrollTo(0, {Row(cmd)}.getBoundingClientRect().top + scrollY - {above})");
            await Task.Delay(400);
        }
        // A click as a person makes it: the window in front, the page holding the keyboard, then the click.
        async Task Click(string element) { await Front(); await w.SettingsClickAsync($"{element}.click()"); await Task.Delay(250); }
        string Chip(string cmd, string keys) => $"{Row(cmd)}.querySelector('.st-key[data-keys=\"{keys}\"]')";
        string Add(string cmd) => $"{Row(cmd)}.querySelector('.st-add')";
        async Task<string> Note(string cmd) => await Js($"(() => {{ const n = {Row(cmd)}.querySelector('.st-short-note'); return n.hidden ? '' : n.textContent; }})()");
        await ScrollTo("newtab", 230);
        await Shot("settings-shortcuts");

        // 1. New keys for New tab, pressed for real on its key.
        await Click(Chip("newtab", "Ctrl+T"));
        Check("a key waits for the new keys once clicked", w.CapturingKeys);
        await Shot("settings-shortcuts-waiting");
        Press(Key.LeftCtrl, Key.LeftShift, Key.Y);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("pressed keys become the shortcut", Shortcuts.KeysOf("newtab").SequenceEqual(["Ctrl+Shift+Y"]) && w.Settings.ShortcutKeys.ContainsKey("newtab"),
            string.Join(", ", Shortcuts.KeysOf("newtab")));
        var menuKey = w.MainMenuKeyForTest("newtab");
        Check("the menu shows the new keys", menuKey == "Ctrl+Shift+Y", menuKey ?? "not found");
        await Task.Delay(300);
        var shown = await Js($"{Row("newtab")}.querySelector('.st-key').textContent");
        Check("and the row shows them", shown == "Ctrl+Shift+Y", shown);

        // 2. Keys another command has: they move here, and the row says so.
        await ScrollTo("history", 260);
        await Click(Add("history"));
        Press(Key.LeftCtrl, Key.J);
        await WaitFor(() => !w.CapturingKeys, 2000);
        await Task.Delay(300);
        var historyNote = await Note("history");
        Check("keys taken from another command move, and the row says from where",
            Shortcuts.KeysOf("history").Contains("Ctrl+J") && !Shortcuts.KeysOf("downloads").Contains("Ctrl+J") && historyNote.Contains("Downloads"),
            $"history {string.Join(", ", Shortcuts.KeysOf("history"))}; downloads {string.Join(", ", Shortcuts.KeysOf("downloads"))}; \"{historyNote}\"");
        await Shot("settings-shortcuts-moved");

        // 3. Keys on their own are refused, with the reason; Esc stops waiting and changes nothing.
        await Click(Add("palette"));
        Press(Key.K);
        await Task.Delay(400);
        var paletteNote = await Note("palette");
        Check("a key on its own is refused, with the reason", w.CapturingKeys && paletteNote.Contains("Ctrl or Alt"), $"\"{paletteNote}\"");
        Press(Key.Escape);
        await WaitFor(() => !w.CapturingKeys, 2000);
        Check("Esc stops waiting and changes nothing", !w.CapturingKeys && Shortcuts.KeysOf("palette").SequenceEqual(["Ctrl+K"]), string.Join(", ", Shortcuts.KeysOf("palette")));

        // 4. Delete on a key takes it off.
        await Click(Chip("reload", "F5"));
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
        Check("keys moved to another command start that one (Ctrl+J: History)", w.IsDrawerShowing("History"), w.DrawerContent?.ToString() ?? "nothing");
        if (w.DrawerContent is not null) w.CloseDrawerForTest();

        // 6. Reset all: every key as it was.
        w.ShowSettings();
        await WaitFor(() => w.SettingsShowing, 3000);
        var resetAll = await Js("!!document.querySelector('[data-key=\"shortcuts-reset-all\"]:not([disabled])')") == "true";
        if (resetAll) await Click("document.querySelector('[data-key=\"shortcuts-reset-all\"]')");
        Check("Reset all puts every key back", resetAll && Shortcuts.All.All(c => !Shortcuts.IsChanged(c.Id)) && w.Settings.ShortcutKeys.Count == 0
            && Shortcuts.CommandFor("Ctrl+T") == "newtab" && Shortcuts.CommandFor("Ctrl+J") == "downloads", !resetAll ? "no button" : $"{w.Settings.ShortcutKeys.Count} changed");
        if (w.Active is { } s && w.SettingsShowing && s != page) await w.CloseTabAsync(s);

        w.Settings.ShortcutKeys = before;
        w.Settings.Commit();
        Shortcuts.Use(before);
        await w.CloseTabAsync(page, remember: false);
    }
}
