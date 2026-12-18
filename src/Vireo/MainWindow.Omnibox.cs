using System.Text.Json;
using System.Windows.Input;
using Vireo.Host;

namespace Vireo;

/// <summary>
/// The address box as the window knows it. The box itself is in the window's interface (Shell/toolbar.js); this keeps what
/// is in it, what is selected, and whether it has the keyboard, in step both ways:
/// <list type="bullet">
/// <item>typing there arrives here (<see cref="TextChanged"/>), with the selection;</item>
/// <item>the window setting the text or the selection here (completing a site's name as it is typed, putting the page's
/// address back) goes there;</item>
/// <item>the keys the window answers (Enter, Escape, the arrows, Tab, Delete) come here, so the suggestions and the inline
/// completion work as they always have.</item>
/// </list>
/// </summary>
internal sealed class OmniboxModel(MainWindow window)
{
    private string _text = "";
    private int _start, _length;
    /// <summary>
    /// The number of the box's latest change that has arrived here ("v" in its messages). Everything sent back carries it,
    /// so the box can tell an answer made from an older state of itself (and drop it: deleted letters never come back).
    /// </summary>
    private long _seen;

    public bool IsKeyboardFocused { get; private set; }
    public bool IsKeyboardFocusWithin => IsKeyboardFocused;
    public bool IsReadOnly { get; set; }

    /// <summary>The text in the box (setting it puts it there, the caret at the end).</summary>
    public string Text
    {
        get => _text;
        set
        {
            value ??= "";
            if (value == _text) return;
            _text = value;
            _start = value.Length;
            _length = 0;
            Send();
            TextChanged?.Invoke();
        }
    }

    /// <summary>The text the toolbar shows when the box is not being edited.</summary>
    public string ShownText => _text;

    public int SelectionStart { get => _start; set { _start = Math.Clamp(value, 0, _text.Length); _length = Math.Min(_length, _text.Length - _start); Send(); } }
    public int SelectionLength { get => _length; set { _length = Math.Clamp(value, 0, _text.Length - _start); Send(); } }
    public int CaretIndex { get => _start + _length; set { _start = Math.Clamp(value, 0, _text.Length); _length = 0; Send(); } }

    public void Select(int start, int length)
    {
        _start = Math.Clamp(start, 0, _text.Length);
        _length = Math.Clamp(length, 0, _text.Length - _start);
        Send();
    }

    public void SelectAll() => Select(0, _text.Length);

    /// <summary>Gives the box the keyboard (the interface's layer first, then the box in it).</summary>
    private long _focusAskedAt;

    public void Focus()
    {
        _focusAskedAt = Environment.TickCount64;
        window.Input.Focus(window.Shell);
        window.Shell.Post("focus-address", new { text = _text, start = _start, length = _length });
        // As the old box did: it counts as having the keyboard from here (its own word follows a moment later).
        if (!IsKeyboardFocused) { IsKeyboardFocused = true; GotKeyboardFocus?.Invoke(); }
    }

    /// <summary>
    /// A page took the keyboard. The box counts as having it from the moment it is asked for (Focus), so if a page took the
    /// keyboard before the interface's box ever got it, no word of it leaving would come: it is settled here.
    /// </summary>
    public void KeyboardWentToPage()
    {
        // A page's word that arrives just after the box was asked for (Ctrl+L right after a click in the page) is older news,
        // but only if the box really has the keyboard once that moment is over: a page that takes it as it loads would
        // otherwise leave the box counted as in use for good (it held the folded top bar down over the page).
        var since = Environment.TickCount64 - _focusAskedAt;
        if (since < 500)
        {
            var asked = _focusAskedAt;
            var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520 - since) };
            later.Tick += (_, _) =>
            {
                later.Stop();
                if (_focusAskedAt == asked && window.Input.Focused != window.Shell && IsKeyboardFocused) { IsKeyboardFocused = false; LostKeyboardFocus?.Invoke(); }
            };
            later.Start();
            return;
        }
        if (IsKeyboardFocused) { IsKeyboardFocused = false; LostKeyboardFocus?.Invoke(); }
    }

    private void Send() => window.Shell.Post("omni-set", new { text = _text, start = _start, length = _length, v = _seen });

    public event Action? TextChanged;
    /// <summary>A letter typed (not a paste, not the window's own change).</summary>
    public event Action? TextInput;
    public event Action? Pasted;
    public event Action? GotKeyboardFocus;
    public event Action? LostKeyboardFocus;
    /// <summary>A key the window answers, with the keys held; set the result to true when handled.</summary>
    public event Func<Key, ModifierKeys, bool>? KeyDown;
    /// <summary>The box's own menu was asked for, at a point of the interface.</summary>
    public event Action<double, double>? ContextMenuRequested;
    /// <summary>A suggestion was clicked.</summary>
    public event Action<int, ModifierKeys>? SuggestionClicked;
    /// <summary>The pointer came onto a suggestion (-1: off the list).</summary>
    public event Action<int>? SuggestionHovered;
    /// <summary>The x on a page from history was pressed: forget it.</summary>
    public event Action<int>? SuggestionForgotten;

    /// <summary>What the box in the interface did.</summary>
    public void FromShell(string action, JsonElement m)
    {
        if (m.TryGetProperty("v", out var ver) && ver.TryGetInt64(out var v) && v > _seen) _seen = v;
        switch (action)
        {
            case "focus":
                if (!IsKeyboardFocused) { IsKeyboardFocused = true; GotKeyboardFocus?.Invoke(); }
                break;
            case "blur":
                if (IsKeyboardFocused) { IsKeyboardFocused = false; LostKeyboardFocus?.Invoke(); }
                break;
            case "type":
            {
                var text = Str(m, "text");
                var paste = m.TryGetProperty("paste", out var p) && p.ValueKind == JsonValueKind.True;
                ReadSelection(m, text.Length);
                // Only letters put in count as typing (a deletion never brings a finished site name back).
                if (paste) Pasted?.Invoke(); else if (Flag(m, "insert")) TextInput?.Invoke();
                if (text != _text) { _text = text; TextChanged?.Invoke(); }
                break;
            }
            case "select":
                ReadSelection(m, _text.Length);
                break;
            case "key":
            {
                ReadSelection(m, _text.Length);
                var key = Str(m, "key") switch
                {
                    "Enter" => Key.Enter,
                    "Escape" => Key.Escape,
                    "ArrowUp" => Key.Up,
                    "ArrowDown" => Key.Down,
                    "Tab" => Key.Tab,
                    "Delete" => Key.Delete,
                    "Backspace" => Key.Back,
                    "PageUp" => Key.PageUp,
                    "PageDown" => Key.PageDown,
                    _ => Key.None,
                };
                if (key == Key.None) break;
                var mods = (Flag(m, "ctrl") ? ModifierKeys.Control : 0) | (Flag(m, "shift") ? ModifierKeys.Shift : 0) | (Flag(m, "alt") ? ModifierKeys.Alt : 0);
                KeyDown?.Invoke(key, mods);
                break;
            }
            case "pick":
            {
                if (!m.TryGetProperty("index", out var i) || !i.TryGetInt32(out var index)) break;
                var mods = (Flag(m, "ctrl") ? ModifierKeys.Control : 0) | (Flag(m, "shift") ? ModifierKeys.Shift : 0) | (Flag(m, "alt") ? ModifierKeys.Alt : 0);
                SuggestionClicked?.Invoke(index, mods);
                break;
            }
            case "forget":
                if (m.TryGetProperty("index", out var fi) && fi.TryGetInt32(out var fv)) SuggestionForgotten?.Invoke(fv);
                break;
            case "hover":
                SuggestionHovered?.Invoke(m.TryGetProperty("index", out var hi) && hi.TryGetInt32(out var hv) ? hv : -1);
                break;
            case "menu":
                ReadSelection(m, _text.Length);
                ContextMenuRequested?.Invoke(Num(m, "x"), Num(m, "y"));
                break;
        }
    }

    private void ReadSelection(JsonElement m, int length)
    {
        var start = m.TryGetProperty("start", out var s) && s.TryGetInt32(out var sv) ? sv : length;
        var end = m.TryGetProperty("end", out var e) && e.TryGetInt32(out var ev) ? ev : start;
        _start = Math.Clamp(Math.Min(start, end), 0, length);
        _length = Math.Clamp(Math.Abs(end - start), 0, length - _start);
    }

    /// <summary>The selected text.</summary>
    public string SelectedText => _length > 0 && _start + _length <= _text.Length ? _text.Substring(_start, _length) : "";

    /// <summary>Replaces the selection (a paste through the box's menu).</summary>
    public void ReplaceSelection(string text)
    {
        text = text.ReplaceLineEndings(" ");
        _text = _text[.._start] + text + _text[(_start + _length)..];
        _start += text.Length;
        _length = 0;
        Send();
        Pasted?.Invoke();
        TextChanged?.Invoke();
    }

    private static string Str(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double Num(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
    private static bool Flag(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
