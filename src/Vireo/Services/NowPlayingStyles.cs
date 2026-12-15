namespace Vireo.Services;

/// <summary>
/// The seven Now playing players Apps can show (design/prototype/players.html, made one to one; drawn by
/// Assets/prism/nowplaying.js and nowplaying.css). F, the milky glass card, is the default (his pick, 2026-12-15).
/// </summary>
public static class NowPlayingStyles
{
    public const string Default = "F";

    /// <summary>Key, name shown in Settings and Apps, whether its open card shows bars that follow the sound, and what it is.</summary>
    public static readonly (string Key, string Name, bool BarsWhenOpen, string About)[] All =
    [
        ("F", "Glass", false, "A photo card in milky glass over the picture's own colours, with round glass buttons."),
        ("A", "Black island", true, "A small black island that opens into a dark card: the cover, a glow of its colour, bars."),
        ("C", "Cover", true, "The picture fills the card, with a film grain, a round play button and a hairline seek line."),
        ("D", "Tall photo", true, "A tall photo card with soft corners, a wave of bars and a frosted Pause button. The largest."),
        ("E", "Blue glass", true, "Blue-grey glass over the blurred cover: the cover large on the left, the album under the artist."),
        ("I", "Light", false, "A clean light panel: the cover, a bold title and three joined white buttons."),
        ("B", "Keys", false, "Raised keys that press in, and the sound's wave as the seek line."),
    ];

    /// <summary>The two ways it shows, with what each is.</summary>
    public static readonly (string Key, string Name, string About)[] Looks =
    [
        ("island", "Island", "A small pill above your apps while something plays; rest the pointer on it and it opens into the player."),
        ("open", "Always open", "The player always sits above your apps, and the apps move down to make room."),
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
