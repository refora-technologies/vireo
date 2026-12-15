namespace Vireo.Models;

/// <summary>
/// A named, coloured run of tabs in one window. Its tabs always stand together in the row; it can fold to its name alone.
/// A tab knows its group (<see cref="BrowserTab.Group"/>); a group with no tabs left is gone.
/// </summary>
public sealed class TabGroup
{
    public const int MaxName = 40;

    /// <summary>The six colours a group can have. Never teal or green: that is the colour of the tab you are on.</summary>
    public static readonly (string Name, string Hex)[] Colors =
    [
        ("Blue", "#7AA7FF"), ("Violet", "#B39DFF"), ("Pink", "#F48FB1"), ("Orange", "#FF9A6B"), ("Amber", "#F5B83D"), ("Grey", "#A3ADA9"),
    ];

    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Group";
    public string Color { get; set; } = Colors[0].Hex;
    public bool Folded { get; set; }

    /// <summary>A name as typed: trimmed, one line, at most <see cref="MaxName"/> characters; empty becomes "Group".</summary>
    public static string CleanName(string? name)
    {
        var one = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (one.Length > MaxName) one = one[..MaxName].TrimEnd();
        return one.Length == 0 ? "Group" : one;
    }

    /// <summary>One of the six colours (anything else: the first).</summary>
    public static string CleanColor(string? color) =>
        Colors.FirstOrDefault(c => string.Equals(c.Hex, color, StringComparison.OrdinalIgnoreCase)).Hex ?? Colors[0].Hex;

    /// <summary>The first colour no other group here has (all taken: the one used least).</summary>
    public static string FreeColor(IEnumerable<TabGroup> others)
    {
        var used = others.GroupBy(g => g.Color, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return Colors.Select(c => c.Hex).OrderBy(h => used.GetValueOrDefault(h)).ThenBy(h => Array.FindIndex(Colors, c => c.Hex == h)).First();
    }

    /// <summary>
    /// The row put in order so every group's tabs stand together, each group where its first tab is (the others join it in
    /// the order they were in). Tabs in no group stay where they are among themselves.
    /// </summary>
    public static List<T> Together<T>(IReadOnlyList<T> tabs, Func<T, TabGroup?> groupOf)
    {
        var result = new List<T>(tabs.Count);
        var placed = new HashSet<TabGroup>();
        foreach (var t in tabs)
        {
            var g = groupOf(t);
            if (g is null) { result.Add(t); continue; }
            if (!placed.Add(g)) continue;
            result.AddRange(tabs.Where(x => groupOf(x) == g));
        }
        return result;
    }
}
