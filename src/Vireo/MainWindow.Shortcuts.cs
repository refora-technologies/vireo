using System.Text.Json;
using System.Windows.Input;
using Vireo.Services;

namespace Vireo;

// Settings, Shortcuts: every keyboard shortcut, and its keys. A click on a key waits for the new keys (pressed as they are
// to be used); + adds another; a changed command has a button to put its keys back. Keys taken from another command say
// so. Keys on their own (typing), the editing keys and Windows' own are refused, with the reason.
//
// The rows are drawn by the Settings page (settings.js: "shortcut"); the keys pressed while one waits come here, from the
// page (keys that type) or from the engine (keys with Ctrl or Alt, and the others that are not typing), and are judged here.
public partial class MainWindow
{
    /// <summary>Set while a shortcut row waits for keys: they go to it, not to the commands (nor to Apps anywhere in Windows).</summary>
    internal bool CapturingKeys { get; private set; }

    /// <summary>The command waiting for keys, and the keys being replaced (null: new keys are added).</summary>
    private (string Cmd, string? Was)? _capture;

    /// <summary>What a row says under its name after a change ("Moved here from Downloads."), until it is changed again.</summary>
    private readonly Dictionary<string, string> _shortcutNotes = [];

    /// <summary>For the self-test: the note a command's row shows.</summary>
    internal string ShortcutNoteForTest(string id) => _shortcutNotes.GetValueOrDefault(id, "");

    private UiNode? ShortcutCards(Ui ui)
    {
        var cards = new List<UiNode>
        {
            ui.Card(ui.Row("Keyboard shortcuts", "Click keys to change them, or + to add more. They work while a page has the keyboard too. Esc stops changing.",
                ui.Button("Reset all", () => SaveShortcuts([]), "ghost", disabled: !Shortcuts.All.Any(c => Shortcuts.IsChanged(c.Id)))
                    .With("h", 32).Padding(12, 0, 12, 0).With("key", "shortcuts-reset-all"))),
        };
        UiNode GroupLabel(string text) => ui.Text(text, 12, 600, "Text2").Margin(16, 10, 14, 6);
        foreach (var group in Shortcuts.All.GroupBy(c => c.Group))
            cards.Add(ui.Card([GroupLabel(group.Key), .. group.Select(c => ShortcutRow(ui, c))]));
        cards.Add(ui.Card([GroupLabel("Always the same"), .. Shortcuts.Fixed.Select(f => ui.Row(f.What, null, new UiNode("keychip").With("text", f.Keys)))]));
        return ui.Stack([.. cards]);
    }

    /// <summary>
    /// A command's row: its name (14 medium), a line when it works anywhere in Windows, a note after a change; its keys as
    /// small plates on the right (at most four), + while there is room, and the reset button once changed.
    /// </summary>
    private UiNode ShortcutRow(Ui ui, ShortcutCommand command)
    {
        var defaults = string.Join(", ", command.Defaults);
        return new UiNode("shortcut")
            .With("cmd", command.Id).With("name", command.Name)
            .With("global", command.Global ? "Also anywhere in Windows, unless turned off in Tabs and memory." : null)
            .With("note", _shortcutNotes.GetValueOrDefault(command.Id))
            .With("keys", Shortcuts.KeysOf(command.Id).ToArray())
            .With("reset", Shortcuts.IsChanged(command.Id) ? defaults.Length > 0 ? $"Back to {defaults}" : "Back to none" : null)
            .With("id", ui.Bind(v => OnShortcutUse(command, v)));
    }

    /// <summary>A row was used: a key clicked (wait for new keys), + (wait for more), Remove, or reset.</summary>
    private void OnShortcutUse(ShortcutCommand command, JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("a", out var a)) return;
        var was = v.TryGetProperty("was", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
        if (was is not null && !Shortcuts.KeysOf(command.Id).Contains(was)) return; // keys it does not have (an old drawing)
        switch (a.GetString())
        {
            case "capture":
                if (CapturingKeys) return;
                _shortcutNotes.Remove(command.Id);
                _capture = (command.Id, was);
                CapturingKeys = true;
                Controls.PrismWidget.UnregisterHotkeys(); // Alt+G and Alt+M come here too while it waits
                break;
            case "remove" when was is not null:
                SaveShortcuts(Shortcuts.Remove(_settings.ShortcutKeys, command.Id, was));
                break;
            case "reset":
                SaveShortcuts(Shortcuts.Reset(_settings.ShortcutKeys, command.Id));
                break;
        }
    }

    /// <summary>A key pressed while a row waits: held modifiers show as they are, Esc stops, Delete takes the key off, keys that are refused say why, the rest become the shortcut.</summary>
    private void CaptureKey(Key key, ModifierKeys mods)
    {
        if (_capture is not { } cap) return;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.ImeProcessed or Key.DeadCharProcessed or Key.None)
        {
            // Only modifiers so far: they show as they are held ("Ctrl+Shift+").
            var held = Shortcuts.Format(Key.A, mods) is { } f ? f[..^1] : "";
            PostToSettings("settings-capture", new { cmd = cap.Cmd, label = held.Length > 0 ? held : "Press keys" });
            return;
        }
        if (key == Key.Escape && mods == ModifierKeys.None) { FinishCapture(); return; }
        if (key is Key.Back or Key.Delete && mods == ModifierKeys.None && cap.Was is not null)
        {
            EndCapture();
            SaveShortcuts(Shortcuts.Remove(_settings.ShortcutKeys, cap.Cmd, cap.Was));
            return;
        }
        if (Shortcuts.WhyNot(key, mods, Shortcuts.Command(cap.Cmd)?.Global == true) is { } why)
        {
            PostToSettings("settings-capture", new { cmd = cap.Cmd, label = "Press keys", note = why + " Esc stops." });
            return; // still waiting
        }
        var keysText = Shortcuts.Format(key, mods)!;
        var owner = Shortcuts.CommandFor(keysText);
        EndCapture();
        if (owner == cap.Cmd) { RedrawSettings("shortcuts"); return; }
        if (owner is not null && Shortcuts.Command(owner)?.Name is { } from) _shortcutNotes[cap.Cmd] = $"Moved here from {from}.";
        SaveShortcuts(Shortcuts.Assign(_settings.ShortcutKeys, cap.Cmd, keysText, cap.Was));
    }

    /// <summary>Stops waiting for keys, changing nothing.</summary>
    private void FinishCapture()
    {
        EndCapture();
        RedrawSettings("shortcuts");
    }

    private void EndCapture()
    {
        _capture = null;
        CapturingKeys = false;
        Controls.PrismWidget.RegisterHotkeys();
    }

    /// <summary>Keeps the person's shortcuts, puts them in effect in every window (and anywhere in Windows) and redraws the rows.</summary>
    private void SaveShortcuts(Dictionary<string, string[]> next)
    {
        _settings.ShortcutKeys = Shortcuts.Tidy(next);
        _settings.Commit();
        Shortcuts.Use(_settings.ShortcutKeys); // every window's menus and tips follow (see ApplyShortcutLabels)
        Controls.PrismWidget.RegisterHotkeys();
        RedrawSettings("shortcuts");
    }
}
