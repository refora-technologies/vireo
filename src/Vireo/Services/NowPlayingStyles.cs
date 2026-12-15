namespace Vireo.Services;

/// <summary>
/// The seven Now playing players Apps can show (design/prototype/players.html, made one to one; drawn by
/// Assets/prism/nowplaying.js and nowplaying.css). F, the milky glass card, is the default (his pick, 2026-12-15).
/// </summary>
public static class NowPlayingStyles
{
    public const string Default = "F";

    /// <summary>Key, name shown in Settings and Apps, and whether its open card shows bars that follow the sound.</summary>
    public static readonly (string Key, string Name, bool BarsWhenOpen)[] All =
    [
        ("F", "Glass", false),
        ("A", "Black island", true),
        ("C", "Cover", true),
        ("D", "Tall photo", true),
        ("E", "Blue glass", true),
        ("I", "Light", false),
        ("B", "Keys", false),
    ];

    /// <summary>A saved or sent value made safe: one of the seven keys, else the default.</summary>
    public static string Clean(string? key)
    {
        foreach (var s in All) if (string.Equals(s.Key, key?.Trim(), System.StringComparison.OrdinalIgnoreCase)) return s.Key;
        return Default;
    }

    /// <summary>Does the player, as it shows now, draw bars (so Vireo's sound is measured)? The Island's pill always has them.</summary>
    public static bool ShowsBars(string style, string look)
    {
        if (look != "open") return true;
        var k = Clean(style);
        foreach (var s in All) if (s.Key == k) return s.BarsWhenOpen;
        return false;
    }
}
