using System.Text.Json;

namespace Spectra.Services;

/// <summary>
/// A search engine: where a search goes ({0} is what was searched for), where it asks for suggestions ("" when it has
/// none), and the keyword that searches it straight from the address bar ("w fjord").
/// </summary>
public sealed record SearchEngine(string Name, string Template, string SuggestTemplate, string Keyword = "");

public static class SearchEngines
{
    /// <summary>The engines that can be the default (each with suggestions).</summary>
    public static readonly IReadOnlyList<SearchEngine> All =
    [
        new("Google", "https://www.google.com/search?q={0}", "https://suggestqueries.google.com/complete/search?client=chrome&q={0}", "g"),
        new("DuckDuckGo", "https://duckduckgo.com/?q={0}", "https://duckduckgo.com/ac/?q={0}&type=list", "d"),
        new("Bing", "https://www.bing.com/search?q={0}", "https://api.bing.com/osjson.aspx?query={0}", "b"),
        new("Brave", "https://search.brave.com/search?q={0}", "https://search.brave.com/api/suggest?q={0}", "br"),
    ];

    /// <summary>Known by keyword only (not offered as the default engine).</summary>
    public static readonly IReadOnlyList<SearchEngine> Extra =
    [
        new("Wikipedia", "https://en.wikipedia.org/wiki/Special:Search?search={0}", "", "w"),
    ];

    /// <summary>The engine a saved search address belongs to, or null for one Spectra does not know.</summary>
    public static SearchEngine? For(string? template) =>
        All.FirstOrDefault(e => string.Equals(e.Template, template, StringComparison.OrdinalIgnoreCase));

    /// <summary>The same, also among the engines the person added.</summary>
    public static SearchEngine? For(string? template, Settings settings) =>
        For(template) ?? settings.CustomEngines.FirstOrDefault(e => string.Equals(e.Template, template, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every engine with a keyword: the person's own first (theirs win over a built-in one with the same word).</summary>
    public static IEnumerable<SearchEngine> WithKeywords(Settings settings) =>
        settings.CustomEngines.Concat(All).Concat(Extra).Where(e => e.Keyword.Length > 0);

    /// <summary>The engine a keyword search goes to ("w fjord": Wikipedia, "fjord"), or null when the first word is no keyword.</summary>
    public static (SearchEngine Engine, string Query)? KeywordOf(string? typed, Settings settings)
    {
        var text = typed?.Trim() ?? "";
        var space = text.IndexOf(' ');
        if (space <= 0 || space >= text.Length - 1) return null;
        var word = text[..space];
        var rest = text[(space + 1)..].Trim();
        return rest.Length > 0 && WithKeywords(settings).FirstOrDefault(e => string.Equals(e.Keyword, word, StringComparison.OrdinalIgnoreCase)) is { } e
            ? (e, rest) : null;
    }

    /// <summary>
    /// What typed text opens: "keyword words" searches that engine; anything else is an address or a search with the
    /// chosen engine (<see cref="UrlInput.Resolve"/>).
    /// </summary>
    public static string? Resolve(string? typed, Settings settings) =>
        KeywordOf(typed, settings) is { } k ? string.Format(k.Engine.Template, Uri.EscapeDataString(k.Query)) : UrlInput.Resolve(typed, settings.SearchTemplate);

    /// <summary>
    /// An engine the person adds: its address with %s where the words go (as other browsers write it). Null, with the reason,
    /// when it is not a web address with %s, or the keyword is taken or has a space.
    /// </summary>
    public static (SearchEngine? Engine, string? Problem) Make(string name, string address, string keyword, Settings settings, string? replacing = null)
    {
        name = name.Trim(); address = address.Trim(); keyword = keyword.Trim();
        if (name.Length == 0) return (null, "Give it a name.");
        if (!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !address.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return (null, "The address starts with https://.");
        if (!address.Contains("%s")) return (null, "Put %s in the address where the words go.");
        if (keyword.Contains(' ')) return (null, "The keyword is one word.");
        var template = address.Replace("{", "{{").Replace("}", "}}").Replace("%s", "{0}");
        if (keyword.Length > 0 && WithKeywords(settings).Any(e => string.Equals(e.Keyword, keyword, StringComparison.OrdinalIgnoreCase) && e.Template != replacing))
            return (null, $"\u201c{keyword}\u201d is already the keyword of another engine.");
        return (new SearchEngine(name.Length > 40 ? name[..40] : name, template, "", keyword.ToLowerInvariant()), null);
    }

    /// <summary>The address to ask for suggestions about <paramref name="query"/>, or null when the engine has none.
    /// Suggestions always come from the engine the person chose, never from another one.</summary>
    public static string? SuggestUrl(string? template, string query) =>
        For(template) is { SuggestTemplate.Length: > 0 } e && !string.IsNullOrWhiteSpace(query) ? string.Format(e.SuggestTemplate, Uri.EscapeDataString(query)) : null;

    /// <summary>Reads the usual answer, <c>["query", ["suggestion", ...], ...]</c>. Anything else gives an empty list.</summary>
    public static List<string> ParseSuggestions(string json, int max = 5)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 || root[1].ValueKind != JsonValueKind.Array) return list;
            foreach (var item in root[1].EnumerateArray())
            {
                var text = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
                if (string.IsNullOrWhiteSpace(text) || list.Contains(text, StringComparer.OrdinalIgnoreCase)) continue;
                list.Add(text.Trim());
                if (list.Count >= max) break;
            }
        }
        catch (JsonException) { /* not suggestions */ }
        return list;
    }
}
