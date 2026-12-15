using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vireo;

/// <summary>
/// One piece of a part of Vireo that the interface draws (Shell/kit.js): text, a stack, a card of rows, a switch... Sent
/// as { k, ...its properties, kids }. What can be clicked has an id the window answers to (<see cref="Ui"/>).
/// </summary>
[JsonConverter(typeof(UiNodeJson))]
internal sealed class UiNode(string kind)
{
    public string Kind { get; } = kind;
    public Dictionary<string, object?> Props { get; } = [];
    public List<UiNode>? Kids { get; set; }

    public object? this[string name] { get => Props.GetValueOrDefault(name); set => Props[name] = value; }

    /// <summary>Space around it (CSS order: top, right, bottom, left), as WPF's Margin.</summary>
    public UiNode Margin(double l, double t, double r, double b) { Props["m"] = new[] { t, r, b, l }; return this; }
    public UiNode Margin(double all) => Margin(all, all, all, all);
    /// <summary>Space inside it, in the same order as WPF's Padding (left, top, right, bottom).</summary>
    public UiNode Padding(double l, double t, double r, double b) { Props["p"] = new[] { t, r, b, l }; return this; }
    public UiNode With(string name, object? value) { Props[name] = value; return this; }
}

internal sealed class UiNodeJson : JsonConverter<UiNode>
{
    public override UiNode Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();

    public override void Write(Utf8JsonWriter w, UiNode node, JsonSerializerOptions options)
    {
        w.WriteStartObject();
        w.WriteString("k", node.Kind);
        foreach (var (name, value) in node.Props)
        {
            if (value is null) continue;
            w.WritePropertyName(name);
            JsonSerializer.Serialize(w, value, value.GetType(), options);
        }
        if (node.Kids is { Count: > 0 } kids)
        {
            w.WritePropertyName("kids");
            w.WriteStartArray();
            foreach (var k in kids) Write(w, k, options);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }
}

/// <summary>
/// Builds what the interface draws, the way <see cref="UiKit"/> built WPF parts (the same names, measures and looks):
/// every control's answer is kept here under the id it was given, and <see cref="Answer"/> runs it when the interface says
/// it was used. One Ui per drawing: a part drawn again gets a new one (an answer from an old drawing finds nothing).
/// </summary>
internal sealed class Ui
{
    private readonly Dictionary<string, Action<JsonElement>> _answers = [];
    private int _next;

    public Ui() : this("", null) { }

    private Ui(string prefix, Ui? root)
    {
        Prefix = prefix;
        Root = root ?? this;
    }

    /// <summary>What this drawing's ids start with: nothing for the whole, "name:" for a slot drawn on its own.</summary>
    public string Prefix { get; }
    public Ui Root { get; }

    /// <summary>The parts that can be drawn again on their own (a list under a search box), by name (kept on the whole).</summary>
    public Dictionary<string, (Func<Ui, UiNode?> Build, Ui Ui)> Slots { get; } = [];

    /// <summary>The site pictures this drawing uses, sent once each (rows refer to them by key).</summary>
    public Dictionary<string, string> Icons { get; } = [];

    public string Bind(Action<JsonElement> answer)
    {
        var id = Prefix + "n" + ++_next;
        _answers[id] = answer;
        return id;
    }

    /// <summary>The interface says a control was used: its answer runs. False when it is not one of this drawing's.</summary>
    public bool Answer(string id, JsonElement value)
    {
        var colon = id.IndexOf(':');
        if (colon > 0 && Prefix.Length == 0)
            return Slots.TryGetValue(id[..colon], out var slot) && slot.Ui.Answer(id, value);
        if (!_answers.TryGetValue(id, out var answer)) return false;
        answer(value);
        return true;
    }

    /// <summary>A part that can be drawn again on its own (<see cref="Redraw"/>) while the rest stays as it is.</summary>
    public UiNode Slot(string name, Func<Ui, UiNode?> build)
    {
        var ui = new Ui(name + ":", Root);
        Root.Slots[name] = (build, ui);
        return Node("slot", build(ui)).With("name", name);
    }

    /// <summary>Draws a slot again: its new content, and the pictures it uses (null when there is no such slot).</summary>
    public (UiNode? Node, Dictionary<string, string> Icons)? Redraw(string name)
    {
        if (!Root.Slots.TryGetValue(name, out var slot)) return null;
        var ui = new Ui(name + ":", Root);
        Root.Slots[name] = (slot.Build, ui);
        return (slot.Build(ui), ui.Icons);
    }

    /// <summary>Every picture of the whole drawing and its slots.</summary>
    public Dictionary<string, string> AllIcons()
    {
        var all = new Dictionary<string, string>(Icons);
        foreach (var (_, (_, ui)) in Slots) foreach (var (k, v) in ui.Icons) all[k] = v;
        return all;
    }

    /// <summary>The key of a site's picture (Vireo has seen it), kept for sending; null: none (a globe is drawn).</summary>
    public string? SiteIcon(string url)
    {
        if (Services.SiteIcons.Key(url) is not { } key || Services.SiteIcons.DataUri(url) is not { } data) return null;
        Icons[key] = data;
        return key;
    }

    private static UiNode Node(string kind, params UiNode?[] kids)
    {
        var n = new UiNode(kind);
        var list = kids.Where(k => k is not null).Cast<UiNode>().ToList();
        if (list.Count > 0) n.Kids = list;
        return n;
    }

    // ---- Text ----

    /// <summary>Plain text: size, weight (400 regular, 500 medium, 600 semibold), colour (a look's name), wrapped unless told.</summary>
    public UiNode Text(string text, double size = 13, int weight = 400, string? color = null, bool mono = false, bool wrap = true, double? lineHeight = null, bool trim = false) =>
        Node("text").With("text", text).With("size", size).With("weight", weight == 400 ? null : weight).With("color", color)
            .With("mono", mono ? true : null).With("nowrap", wrap ? null : true).With("lh", lineHeight).With("trim", trim ? true : null);

    /// <summary>A section title: sentence case, quiet (13 semibold, Text2), 24 above and 8 below, 4 in.</summary>
    public UiNode Heading(string text) => Text(text, 13, 600, "Text2").Margin(4, 24, 0, 8);

    public UiNode Muted(string text, double size = 12) => Text(text, size, color: "Text3");

    /// <summary>A number that changes, in the mono face, so it does not jiggle.</summary>
    public UiNode Number(string text, double size = 12, string color = "Text3") => Text(text, size, color: color, mono: true, wrap: false);

    /// <summary>A glyph of Vireo's icon font.</summary>
    public UiNode Icon(int code, double size = 14, string color = "Text2") => Node("glyph").With("text", ((char)code).ToString()).With("size", size).With("color", color);

    // ---- Layout ----

    /// <summary>
    /// Things one under the other, or side by side (as WPF's StackPanel: side by side, each is as tall as the tallest unless
    /// told where to sit with "self").
    /// </summary>
    public UiNode Stack(params UiNode?[] kids) => Node("stack", kids);
    public UiNode Across(params UiNode?[] kids) => Node("stack", kids).With("dir", "h");

    /// <summary>Columns, as a CSS grid template ("auto 1fr auto"): each kid in its own column.</summary>
    public UiNode Columns(string template, params UiNode?[] kids) => Node("cols", kids).With("cols", template);

    /// <summary>A scrolling page or list (no scrollbar to be seen); a list's rows follow the panel in as it opens.</summary>
    public UiNode Scroll(params UiNode?[] kids) => Node("scroll", kids);
    public UiNode List(params UiNode?[] kids) => Node("scroll", kids).With("list", true);
    public UiNode List(IEnumerable<UiNode> kids) => List([.. kids]);

    /// <summary>
    /// A group of rows (Signal): each a tone up from the panel (Surface2), 2 px apart, 12 px corners at the ends of the group
    /// and 4 inside. No outlines.
    /// </summary>
    public UiNode Card(params UiNode?[] rows) => Node("card", rows);

    /// <summary>A label (and hint) on the left, a control on the right: 16/12/14/12 inside, at least 28 tall.</summary>
    public UiNode Row(string label, string? hint, UiNode control) => Node("row", control).With("label", label).With("hint", hint);

    /// <summary>A control under its label, using the full width.</summary>
    public UiNode Block(string label, string? hint, UiNode control) => Node("block", control).With("label", label).With("hint", hint);

    /// <summary>A 1 px line.</summary>
    public UiNode Rule(double left = 0) => Node("rule").With("left", left > 0 ? left : null);

    /// <summary>The empty state of a list: an outline icon, a line, a hint. No bubble.</summary>
    /// <summary>
    /// A paragraph in parts: some bold, some code (the mono face, a point smaller); 13 px on 19 unless told, wrapped.
    /// </summary>
    public UiNode Rich(IEnumerable<(string Text, bool Bold, bool Code)> spans, double size = 13, double lineHeight = 19, string? color = null) =>
        Node("rich").With("size", size).With("lh", lineHeight).With("color", color)
            .With("spans", spans.Select(x => new { t = x.Text, b = x.Bold ? true : (bool?)null, c = x.Code ? true : (bool?)null }).ToArray());

    /// <summary>Parts folded to a height, with a link under them that unfolds them all ("All notes") and folds them again.</summary>
    public UiNode Fold(double height, string more, string less, params UiNode?[] kids) =>
        Node("fold", kids).With("fold", height).With("more", more).With("less", less);

    public UiNode Empty(int icon, string title, string hint) => Node("empty").With("icon", ((char)icon).ToString()).With("title", title).With("hint", hint);

    // ---- Controls ----

    /// <summary>An on/off switch; <paramref name="label"/> names it for a screen reader (a row names its own).</summary>
    public UiNode Switch(bool on, Action<bool> changed, string? label = null) =>
        Node("switch").With("on", on).With("label", label).With("id", Bind(v => changed(v.ValueKind == JsonValueKind.True)));

    /// <summary>A button: "primary" (the accent), "secondary" (outlined), "ghost" (text only), "danger" (ghost, in red).</summary>
    public UiNode Button(string text, Action click, string style = "secondary", bool disabled = false, string? hint = null) =>
        Node("button").With("text", text).With("style", style).With("disabled", disabled ? true : null).With("hint", hint).With("id", Bind(_ => click()));

    /// <summary>A round-cornered icon button (36 px, the glyph 20): <paramref name="size"/> and <paramref name="glyphSize"/> change that.</summary>
    public UiNode IconButton(int glyph, Action click, string hint, double size = 36, double glyphSize = 20) =>
        Node("iconbtn").With("text", ((char)glyph).ToString()).With("hint", hint).With("size", size == 36 ? null : size).With("gsize", glyphSize == 20 ? null : glyphSize).With("id", Bind(_ => click()));

    /// <summary>One of several, the current one with a chevron (a ghost button, 32 tall); a click opens the short list, ticked.</summary>
    public UiNode Choice<T>(IReadOnlyList<(string Label, T Value)> options, T current, Action<T> changed)
    {
        var at = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, current)));
        var now = options[at].Value;
        return Node("choice").With("options", options.Select(o => o.Label).ToArray()).With("value", at).With("id", Bind(v =>
        {
            if (!v.TryGetInt32(out var i) || i < 0 || i >= options.Count) return;
            if (EqualityComparer<T>.Default.Equals(now, options[i].Value)) return;
            now = options[i].Value;
            changed(now);
        }));
    }

    /// <summary>
    /// One of several, each with a line that says what it is: a list of choices (the title 13 semibold, the line 12 in Text2),
    /// the picked one ringed in the accent with a filled dot. For choices that need explaining (Now playing's players).
    /// </summary>
    public UiNode Picks<T>(IReadOnlyList<(string Title, string About, T Value)> options, T current, Action<T> changed)
    {
        var at = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, current)));
        return Node("picks").With("options", options.Select(o => new { t = o.Title, a = o.About }).ToArray()).With("value", at).With("id", Bind(v =>
        {
            if (v.TryGetInt32(out var i) && i >= 0 && i < options.Count) changed(options[i].Value);
        }));
    }

    /// <summary>A row of choices where exactly one is picked, in a sunken strip (Bg, 10 px corners, 3 inside).</summary>
    public UiNode Segmented<T>(IReadOnlyList<(string Label, T Value)> options, T current, Action<T> changed)
    {
        var at = Math.Max(0, options.ToList().FindIndex(o => EqualityComparer<T>.Default.Equals(o.Value, current)));
        return Node("segmented").With("options", options.Select(o => o.Label).ToArray()).With("value", at).With("id", Bind(v =>
        {
            if (v.TryGetInt32(out var i) && i >= 0 && i < options.Count) changed(options[i].Value);
        }));
    }

    /// <summary>A number with minus and plus buttons (32 px each, the number 12.5 mono, at least 84 wide).</summary>
    public UiNode Stepper(int value, int min, int max, int step, Func<int, string> format, Action<int> changed)
    {
        var now = value;
        var id = Bind(_ => { });
        _answers[id] = v =>
        {
            if (!v.TryGetInt32(out var d) || d == 0) return;
            now = Math.Clamp(now + Math.Sign(d) * step, min, max);
            changed(now);
        };
        // Every value's words go with it, so the interface shows the new one at once.
        var texts = new Dictionary<string, string>();
        for (var x = min; x <= max && texts.Count < 400; x += step) texts[x.ToString()] = format(x);
        return Node("stepper").With("value", value).With("min", min).With("max", max).With("step", step).With("texts", texts).With("id", id);
    }

    /// <summary>
    /// A line to type in (13.5, 6/8 inside, Bg, a Line2 edge): <paramref name="done"/> gets it on Enter or leaving, and
    /// <paramref name="enter"/> (if any) runs after it on Enter.
    /// </summary>
    public UiNode Input(string value, Action<string> done, int max = 200, string? placeholder = null, string? label = null, Action<string>? enter = null) =>
        Node("input").With("value", value).With("max", max).With("placeholder", placeholder).With("label", label)
            .With("id", Bind(v => { if (v.ValueKind == JsonValueKind.String) done(v.GetString() ?? ""); }))
            .With("enter", enter is null ? null : Bind(v => { if (v.ValueKind == JsonValueKind.String) enter(v.GetString() ?? ""); }));

    /// <summary>Colour dots (22 px, 8 apart), the picked one ringed in Text.</summary>
    public UiNode Swatches(IReadOnlyList<string> colors, string current, Action<string> pick) =>
        Node("swatches").With("colors", colors).With("value", current).With("id", Bind(v => { if (v.ValueKind == JsonValueKind.String && colors.Contains(v.GetString()!)) pick(v.GetString()!); }));

    /// <summary>A tick box (16 px, 4 px corners, a Text3 edge; checked: filled with the accent and ticked), its words 8 px on.</summary>
    public UiNode Check(string text, bool on, Action<bool> changed, bool enabled = true) =>
        Node("check").With("text", text).With("on", on).With("disabled", enabled ? null : true).With("id", Bind(v => changed(v.ValueKind == JsonValueKind.True)));

    /// <summary>
    /// A box around something: an edge (a look's colour, its widths in WPF's order: left, top, right, bottom; one width for
    /// all), corners, a fill.
    /// </summary>
    public UiNode Frame(UiNode? kid, string? line = null, double radius = 0, string? fill = null, double[]? edge = null) =>
        Node("frame", kid).With("line", line).With("radius", radius > 0 ? radius : null).With("fill", fill)
            .With("edge", line is null ? null : edge is { Length: 4 } e ? new[] { e[1], e[2], e[3], e[0] } : new[] { 1.0, 1, 1, 1 });

    /// <summary>
    /// The Signal search field: a tone up (Surface2), 40 tall, 10 px corners, outlined in Text while typing; a glass (18) 12 px
    /// in, the words (14) at 38. <paramref name="typed"/> gets every change as it is typed.
    /// </summary>
    public UiNode Search(string placeholder, string value, Action<string> typed, bool focus = false) =>
        Node("search").With("placeholder", placeholder).With("value", value).With("focus", focus ? true : null)
            .With("id", Bind(v => { if (v.ValueKind == JsonValueKind.String) typed(v.GetString() ?? ""); }));

    /// <summary>A button that opens a short list of things to do, under it.</summary>
    public UiNode MenuButton(string text, IReadOnlyList<(string Label, Action Do)> items, string style = "secondary", string? hint = null) =>
        Node("menubtn").With("text", text).With("style", style).With("hint", hint).With("options", items.Select(i => i.Label).ToArray())
            .With("id", Bind(v => { if (v.TryGetInt32(out var i) && i >= 0 && i < items.Count) items[i].Do(); }));

    /// <summary>An icon button (as <see cref="IconButton"/>) that opens a short list of things to do, under it.</summary>
    public UiNode IconMenu(int glyph, IReadOnlyList<(string Label, Action Do)> items, string hint, double size = 32, double glyphSize = 16) =>
        MenuButton("", items, hint: hint).With("glyph", ((char)glyph).ToString()).With("size", size).With("gsize", glyphSize);

    /// <summary>
    /// A page in a list (history, bookmarks): the site's picture on a 28 px tile, the title (14) and a line under it (12,
    /// Text2), a time (12 mono) and a remove button that shows on hover; a click opens it, a right-click offers
    /// <paramref name="menu"/>. 7/10 inside, 8 px corners, the hover tone under it.
    /// </summary>
    public UiNode Entry(string url, string title, string sub, Action open, Action? remove = null, string? time = null,
        IReadOnlyList<(string Label, Action Do)>? menu = null, string removeHint = "Remove") =>
        Node("entry").With("title", title).With("sub", sub).With("tip", url).With("time", time).With("icon", SiteIcon(url))
            .With("id", Bind(_ => open()))
            .With("remove", remove is null ? null : Bind(_ => remove())).With("removeHint", remove is null ? null : removeHint)
            .With("menu", menu?.Select(m => m.Label).ToArray())
            .With("menuId", menu is null ? null : Bind(v => { if (v.TryGetInt32(out var i) && i >= 0 && i < menu.Count) menu[i].Do(); }));

    /// <summary>
    /// A thin progress line (3 px, the Surface4 track): how far, and its colour (the accent while running, Text3 paused,
    /// Danger failed). A key lets the window move it without drawing the rest again.
    /// </summary>
    public UiNode Bar(double share, string tone, string? key = null) => Node("bar").With("share", share).With("tone", tone).With("key", key);

    /// <summary>Text in parts of their own colours (a red "LIVE" before the figures).</summary>
    public UiNode Runs(double size, bool mono, params (string Text, string? Color)[] runs) =>
        Node("runs").With("size", size).With("mono", mono ? true : null).With("runs", runs.Select(r => new { t = r.Text, c = r.Color }).ToArray());

    /// <summary>A picture of a video (its poster), cropped to fill; a glyph shows until (or unless) it loads.</summary>
    public UiNode Thumb(string? src, int glyph, double w, double h) =>
        Node("thumb").With("src", src).With("glyph", ((char)glyph).ToString()).With("tw", w).With("th", h);

    // ---- Pictures ----

    /// <summary>A round badge with a letter (a profile): its colour, the letter bold in AccentInk at 45% of the size.</summary>
    public UiNode Badge(string letter, string color, double size) => Node("badge").With("letter", letter).With("color", color).With("size", size);

    /// <summary>A picture (a data address), <paramref name="size"/> square.</summary>
    public UiNode Image(string src, double size, double radius = 0) => Node("img").With("src", src).With("size", size).With("radius", radius > 0 ? radius : null);

    /// <summary>A letter on a tile of its own hue (an extension without a picture): white, 55% of the size, quarter corners.</summary>
    public UiNode LetterTile(string letter, int hue, double size) => Node("tile").With("letter", letter).With("hue", hue).With("size", size);

    /// <summary>A file's type in letters on a soft tile (MP4, ZIP...), as a download list shows it.</summary>
    public UiNode TypeBadge(string fileName, string color = "Text2", double size = 36)
    {
        var ext = System.IO.Path.GetExtension(fileName).TrimStart('.').ToUpperInvariant();
        if (ext.Length is 0 or > 4) ext = "FILE";
        return Node("typebadge").With("text", ext).With("color", color).With("size", size);
    }
}
