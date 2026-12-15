using System.Windows.Input;

namespace Vireo.Services;

/// <summary>One thing a key can do: its name in Settings, the group it is listed under, and the keys it starts with.</summary>
public sealed record ShortcutCommand(string Id, string Name, string Group, string[] Defaults, bool Global = false);

/// <summary>
/// Every keyboard shortcut, and the keys each one has: the defaults, changed by the person in Settings (only what was
/// changed is saved, see <see cref="Settings.Shortcuts"/>). Keys are written as people read them: "Ctrl+Shift+T",
/// "Alt+Left", "F5", "Ctrl+," (the modifiers always in the order Ctrl, Alt, Shift).
/// </summary>
public static class Shortcuts
{
    public static readonly IReadOnlyList<ShortcutCommand> All =
    [
        new("newtab", "New tab", "Tabs", ["Ctrl+T"]),
        new("closetab", "Close tab", "Tabs", ["Ctrl+W"]),
        new("reopen", "Reopen closed tab", "Tabs", ["Ctrl+Shift+T"]),
        new("nexttab", "Next tab", "Tabs", ["Ctrl+Tab", "Ctrl+PgDn"]),
        new("prevtab", "Previous tab", "Tabs", ["Ctrl+Shift+Tab", "Ctrl+PgUp"]),
        new("tab1", "Go to tab 1", "Tabs", ["Ctrl+1"]),
        new("tab2", "Go to tab 2", "Tabs", ["Ctrl+2"]),
        new("tab3", "Go to tab 3", "Tabs", ["Ctrl+3"]),
        new("tab4", "Go to tab 4", "Tabs", ["Ctrl+4"]),
        new("tab5", "Go to tab 5", "Tabs", ["Ctrl+5"]),
        new("tab6", "Go to tab 6", "Tabs", ["Ctrl+6"]),
        new("tab7", "Go to tab 7", "Tabs", ["Ctrl+7"]),
        new("tab8", "Go to tab 8", "Tabs", ["Ctrl+8"]),
        new("lasttab", "Go to the last tab", "Tabs", ["Ctrl+9"]),
        new("alltabs", "All tabs", "Tabs", ["Ctrl+Shift+A"]),

        new("back", "Back", "Pages", ["Alt+Left"]),
        new("forward", "Forward", "Pages", ["Alt+Right"]),
        new("home", "Home page", "Pages", ["Alt+Home"]),
        new("reload", "Reload", "Pages", ["Ctrl+R", "F5"]),
        new("hardreload", "Reload without the cache", "Pages", ["Ctrl+Shift+R", "Ctrl+F5", "Shift+F5"]),
        new("find", "Find on page", "Pages", ["Ctrl+F"]),
        new("findnext", "Find next", "Pages", ["F3"]),
        new("findprev", "Find previous", "Pages", ["Shift+F3"]),
        new("zoomin", "Zoom in", "Pages", ["Ctrl++", "Ctrl+Num +"]),
        new("zoomout", "Zoom out", "Pages", ["Ctrl+-", "Ctrl+Num -"]),
        new("zoomreset", "Actual size", "Pages", ["Ctrl+0", "Ctrl+Num 0"]),
        new("bookmark", "Bookmark this page", "Pages", ["Ctrl+D"]),
        new("reader", "Reader view", "Pages", ["F9"]),
        new("print", "Print", "Pages", ["Ctrl+P"]),
        new("save", "Save page as", "Pages", ["Ctrl+S"]),
        new("screenshot", "Screenshot of the page", "Pages", ["Ctrl+Shift+S"]),
        new("source", "View page source", "Pages", ["Ctrl+U"]),
        new("devtools", "Developer tools", "Pages", ["F12", "Ctrl+Shift+I"]),

        new("address", "Go to the address bar", "Address and search", ["Ctrl+L", "Alt+D", "F6"]),
        new("palette", "Search tabs, bookmarks and commands", "Address and search", ["Ctrl+K"]),

        new("downloads", "Downloads", "Panels", ["Ctrl+J"]),
        new("downloadswindow", "Downloads window", "Panels", ["Ctrl+Shift+J"]),
        new("history", "History", "Panels", ["Ctrl+H"]),
        new("bookmarks", "Bookmarks", "Panels", ["Ctrl+Shift+O"]),
        new("bookmarksbar", "Show the bookmarks bar", "Panels", ["Ctrl+Shift+B"]),
        new("media", "Media on this page", "Panels", ["Ctrl+Shift+M"]),
        new("profiles", "Profiles", "Panels", ["Ctrl+Shift+U"]),
        new("grabber", "Page Grabber", "Panels", ["Ctrl+Shift+G"]),
        new("extensions", "Extensions", "Panels", ["Ctrl+Shift+E"]),
        new("settings", "Settings", "Panels", ["Ctrl+,"]),
        new("clear", "Clear browsing data", "Panels", ["Ctrl+Shift+Del"]),
        new("openfile", "Open a file", "Panels", ["Ctrl+O"]),

        new("newwindow", "New window", "Windows", ["Ctrl+N"]),
        new("private", "New private window", "Windows", ["Ctrl+Shift+N"]),
        new("closewindow", "Close window", "Windows", ["Ctrl+Shift+W"]),
        new("fullscreen", "Full screen", "Windows", ["F11"]),
        new("apps", "Apps", "Windows", ["Alt+G"], Global: true),
        new("mini", "Mini mode", "Windows", ["Alt+M"], Global: true),
    ];

    /// <summary>Keys that always do the same and cannot be changed (shown in Settings for completeness).</summary>
    public static readonly IReadOnlyList<(string Keys, string What)> Fixed =
    [
        ("Esc", "Stop loading, or close find, a panel or All tabs"),
        ("Alt", "Bring back the hidden top bar"),
        ("Ctrl+Enter", "In the address bar: add www. and .com"),
        ("Alt+Enter", "In the address bar: open in a new tab"),
    ];

    public static ShortcutCommand? Command(string id) => All.FirstOrDefault(c => c.Id == id);

    // ---- The keys in effect ----

    private static IReadOnlyDictionary<string, string[]> s_overrides = new Dictionary<string, string[]>();
    private static Dictionary<string, string>? s_map;
    private static Dictionary<string, string> s_byKey => s_map ??= Build(s_overrides); // built when first asked (after the key names)

    /// <summary>Raised when the keys change (Settings), so menus, tips and the global keys follow.</summary>
    public static event Action? Changed;

    /// <summary>Takes the person's changes (from Settings) as the keys in effect.</summary>
    public static void Use(IReadOnlyDictionary<string, string[]>? overrides)
    {
        s_overrides = overrides is null ? new Dictionary<string, string[]>() : new Dictionary<string, string[]>(overrides);
        s_map = null;
        Changed?.Invoke();
    }

    /// <summary>The keys a command has now (its own changed list, or its defaults).</summary>
    public static IReadOnlyList<string> KeysOf(string id) =>
        s_overrides.TryGetValue(id, out var mine) ? mine : Command(id)?.Defaults ?? [];

    /// <summary>The first key of a command, for menus and tips ("" when it has none).</summary>
    public static string Label(string id) => KeysOf(id).FirstOrDefault() ?? "";

    /// <summary>"Name (keys)" for a tip, or just the name when the command has no key.</summary>
    public static string Tip(string name, string id) => Label(id) is { Length: > 0 } k ? $"{name} ({k})" : name;

    /// <summary>The command these keys start, if any.</summary>
    public static string? CommandFor(Key key, ModifierKeys mods) =>
        Format(key, mods) is { } text && s_byKey.TryGetValue(text, out var id) ? id : null;

    public static string? CommandFor(string keys) => s_byKey.TryGetValue(keys, out var id) ? id : null;

    /// <summary>Which command each keys start, for a set of changes (keys as written by <see cref="Format"/>).</summary>
    public static IReadOnlyDictionary<string, string> MapFor(IReadOnlyDictionary<string, string[]> overrides) => Build(overrides);

    /// <summary>Whether a command's keys differ from its defaults.</summary>
    public static bool IsChanged(string id) => s_overrides.ContainsKey(id);

    private static Dictionary<string, string> Build(IReadOnlyDictionary<string, string[]> overrides)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        // Changed ones first: a key someone gave to a command wins over the same key still in another's defaults.
        foreach (var c in All.OrderBy(c => overrides.ContainsKey(c.Id) ? 0 : 1))
            foreach (var k in overrides.TryGetValue(c.Id, out var mine) ? mine : c.Defaults)
                if (Normalize(k) is { } n) map.TryAdd(n, c.Id);
        return map;
    }

    // ---- Changing them ----

    /// <summary>
    /// The person's changes after giving <paramref name="keys"/> to <paramref name="id"/>: in place of <paramref name="replacing"/>
    /// (one of its keys), or added when that is null. The keys are taken from any other command that had them. A command
    /// back to its defaults is no longer listed as changed.
    /// </summary>
    public static Dictionary<string, string[]> Assign(IReadOnlyDictionary<string, string[]> overrides, string id, string keys, string? replacing)
    {
        var result = new Dictionary<string, string[]>(overrides);
        keys = Normalize(keys) ?? throw new ArgumentException("Not keys: " + keys);
        string[] Now(ShortcutCommand c) => (result.TryGetValue(c.Id, out var t) ? t : c.Defaults).Select(Normalize).OfType<string>().ToArray();
        foreach (var c in All)
            if (c.Id != id && Now(c).Contains(keys)) result[c.Id] = Now(c).Where(k => k != keys).ToArray();
        var mine = Now(Command(id)!).Where(k => k != keys).ToList();
        var at = Normalize(replacing) is { } old ? mine.IndexOf(old) : -1;
        if (at >= 0) mine[at] = keys;
        else mine.Add(keys);
        result[id] = mine.ToArray();
        return Tidy(result);
    }

    /// <summary>The person's changes after taking <paramref name="keys"/> off <paramref name="id"/>.</summary>
    public static Dictionary<string, string[]> Remove(IReadOnlyDictionary<string, string[]> overrides, string id, string keys)
    {
        var result = new Dictionary<string, string[]>(overrides);
        var mine = result.TryGetValue(id, out var m) ? m : Command(id)?.Defaults ?? [];
        result[id] = mine.Where(k => Normalize(k) != Normalize(keys)).ToArray();
        return Tidy(result);
    }

    /// <summary>The person's changes with one command back to its defaults (its keys taken from any command that had them).</summary>
    public static Dictionary<string, string[]> Reset(IReadOnlyDictionary<string, string[]> overrides, string id)
    {
        var result = new Dictionary<string, string[]>(overrides);
        result.Remove(id);
        foreach (var k in Command(id)?.Defaults ?? [])
            foreach (var (other, theirs) in result.ToList())
                if (theirs.Any(x => Normalize(x) == Normalize(k))) result[other] = theirs.Where(x => Normalize(x) != Normalize(k)).ToArray();
        return Tidy(result);
    }

    /// <summary>Drops changes that are the defaults again, and anything that is not a known command or real keys.</summary>
    public static Dictionary<string, string[]> Tidy(IReadOnlyDictionary<string, string[]> overrides)
    {
        var result = new Dictionary<string, string[]>();
        foreach (var (id, keys) in overrides)
        {
            if (Command(id) is not { } c || keys is null) continue;
            var clean = keys.Select(Normalize).OfType<string>().Distinct().ToArray();
            if (clean.SequenceEqual(c.Defaults.Select(Normalize).OfType<string>())) continue;
            result[id] = clean;
        }
        return result;
    }

    /// <summary>
    /// Why these keys cannot be a shortcut, or null when they can. Keys on their own are for typing (except F1 to F24), the
    /// editing keys stay with text boxes, and some belong to Windows. A key that works anywhere in Windows needs Ctrl or Alt.
    /// </summary>
    public static string? WhyNot(Key key, ModifierKeys mods, bool global = false)
    {
        if (mods.HasFlag(ModifierKeys.Windows)) return "Keys with the Windows key belong to Windows.";
        var ctrl = mods.HasFlag(ModifierKeys.Control); var alt = mods.HasFlag(ModifierKeys.Alt); var shift = mods.HasFlag(ModifierKeys.Shift);
        var function = key is >= Key.F1 and <= Key.F24;
        if (Name(key) is null) return "That key cannot be used.";
        if (global && !ctrl && !alt) return "A key that works anywhere in Windows needs Ctrl or Alt.";
        if (!ctrl && !alt && !function) return "Add Ctrl or Alt: keys on their own are for typing.";
        if (alt && !ctrl && key is Key.F4 or Key.Tab or Key.Escape or Key.Space) return "That one belongs to Windows.";
        if (ctrl && !alt && key == Key.Escape) return "That one belongs to Windows.";
        if (ctrl && !alt && !shift && key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.Back or Key.Delete or Key.Insert)
            return "Kept for editing text (select all, copy, paste, undo).";
        if (ctrl && !alt && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End) return "Kept for moving through text.";
        if (ctrl && !alt && shift && key is Key.Z) return "Kept for editing text (redo).";
        return null;
    }

    // ---- Writing keys down and reading them back ----

    /// <summary>The keys as text, "Ctrl+Shift+T", or null for a key that cannot be part of a shortcut (a modifier alone).</summary>
    public static string? Format(Key key, ModifierKeys mods)
    {
        if (Name(key) is not { } name) return null;
        var parts = new List<string>(4);
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(name);
        return string.Join("+", parts);
    }

    /// <summary>Reads keys written as text back ("ctrl+shift+t" and "Shift+Ctrl+T" both give Ctrl+Shift+T; "Ctrl++" is Ctrl and +).</summary>
    public static bool TryParse(string? text, out Key key, out ModifierKeys mods)
    {
        key = Key.None; mods = ModifierKeys.None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        // The key is the end of the text (its name may itself be "+" or have a space, "Num +"): the longest name that ends
        // it, right after a "+" or as the whole text.
        foreach (var (k, name) in s_byLength)
        {
            if (!t.EndsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = t[..^name.Length];
            if (rest.Length > 0 && !rest.EndsWith('+')) continue;
            var ok = true;
            var m = ModifierKeys.None;
            foreach (var part in rest.TrimEnd('+').Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                switch (part.ToLowerInvariant())
                {
                    case "ctrl" or "control": m |= ModifierKeys.Control; break;
                    case "alt": m |= ModifierKeys.Alt; break;
                    case "shift": m |= ModifierKeys.Shift; break;
                    case "win" or "windows": m |= ModifierKeys.Windows; break;
                    default: ok = false; break;
                }
            }
            if (!ok) continue;
            key = k; mods = m;
            return true;
        }
        return false;
    }

    /// <summary>The keys written the one way they are kept ("Ctrl+Shift+T"), or null when they are not keys.</summary>
    public static string? Normalize(string? text) => TryParse(text, out var k, out var m) ? Format(k, m) : null;

    /// <summary>The name a key is written with, or null for one that is not used in shortcuts (Ctrl, Alt, Shift, Win alone).</summary>
    public static string? Name(Key key) => s_names.TryGetValue(key, out var n) ? n : null;

    private static readonly Dictionary<Key, string> s_names = BuildNames();
    private static readonly (Key Key, string Name)[] s_byLength = s_names.Select(kv => (kv.Key, kv.Value)).OrderByDescending(x => x.Value.Length).ToArray();

    private static Dictionary<Key, string> BuildNames()
    {
        var n = new Dictionary<Key, string>();
        for (var k = Key.A; k <= Key.Z; k++) n[k] = k.ToString();
        for (var k = Key.D0; k <= Key.D9; k++) n[k] = ((char)('0' + (k - Key.D0))).ToString();
        for (var k = Key.NumPad0; k <= Key.NumPad9; k++) n[k] = "Num " + (k - Key.NumPad0);
        for (var k = Key.F1; k <= Key.F24; k++) n[k] = k.ToString();
        n[Key.Add] = "Num +"; n[Key.Subtract] = "Num -"; n[Key.Multiply] = "Num *"; n[Key.Divide] = "Num /"; n[Key.Decimal] = "Num .";
        n[Key.OemPlus] = "+"; n[Key.OemMinus] = "-"; n[Key.OemComma] = ","; n[Key.OemPeriod] = ".";
        n[Key.OemQuestion] = "/"; n[Key.OemSemicolon] = ";"; n[Key.OemQuotes] = "'"; n[Key.OemOpenBrackets] = "[";
        n[Key.OemCloseBrackets] = "]"; n[Key.OemPipe] = "\\"; n[Key.OemTilde] = "`";
        n[Key.Left] = "Left"; n[Key.Right] = "Right"; n[Key.Up] = "Up"; n[Key.Down] = "Down";
        n[Key.Home] = "Home"; n[Key.End] = "End"; n[Key.PageUp] = "PgUp"; n[Key.PageDown] = "PgDn";
        n[Key.Insert] = "Ins"; n[Key.Delete] = "Del"; n[Key.Back] = "Backspace"; n[Key.Tab] = "Tab";
        n[Key.Space] = "Space"; n[Key.Enter] = "Enter"; n[Key.Escape] = "Esc";
        n[Key.BrowserBack] = "Browser Back"; n[Key.BrowserForward] = "Browser Forward"; n[Key.BrowserRefresh] = "Browser Refresh";
        n[Key.BrowserHome] = "Browser Home"; n[Key.BrowserSearch] = "Browser Search"; n[Key.BrowserFavorites] = "Browser Favorites";
        return n;
    }
}
