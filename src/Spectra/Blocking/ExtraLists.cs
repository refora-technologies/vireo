using System.IO;
using System.Net.Http;

namespace Spectra.Blocking;

/// <summary>
/// Lists on top of the community ones, each switched on its own: cookie notices (EasyList Cookie, on unless switched off)
/// and other nags such as "open in app" banners, newsletter pop-ups and chat bubbles (Fanboy's Annoyance list, off unless
/// switched on). Kept beside the other lists and refreshed at most once a day. Used on the computer and the phone.
/// </summary>
public static class ExtraLists
{
    public sealed record List(string Key, string File, string[] Urls);

    public static readonly List Cookies = new("cookies", "easylist-cookie.txt",
        ["https://secure.fanboy.co.nz/fanboy-cookiemonster.txt", "https://easylist-downloads.adblockplus.org/easylist-cookie.txt"]);
    public static readonly List Annoyances = new("annoyances", "fanboy-annoyance.txt",
        ["https://easylist.to/easylist/fanboy-annoyance.txt", "https://secure.fanboy.co.nz/fanboy-annoyance.txt"]);
    public static readonly List[] All = [Cookies, Annoyances];

    /// <summary>The lists switched on.</summary>
    public static IEnumerable<List> Wanted(bool cookies, bool annoyances)
    {
        if (cookies) yield return Cookies;
        if (annoyances) yield return Annoyances;
    }

    /// <summary>The copy on disk, without going online (null when there is none yet).</summary>
    public static string? Cached(string folder, List list)
    {
        try { var path = Path.Combine(folder, list.File); return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    public static bool Due(string folder, List list) =>
        !File.Exists(Path.Combine(folder, list.File)) || DateTime.Now - File.GetLastWriteTime(Path.Combine(folder, list.File)) > TimeSpan.FromDays(1);

    /// <summary>The list, downloaded when due (or forced); the copy on disk when the download fails.</summary>
    public static async Task<string?> GetAsync(string folder, List list, bool force)
    {
        if (!force && !Due(folder, list)) return Cached(folder, list);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Spectra (filter list update)");
        foreach (var url in list.Urls)
        {
            try
            {
                var text = await http.GetStringAsync(url);
                // A truncated or error page must never replace a good list (the same check as the community lists).
                if (!LooksLikeList(text)) continue;
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, list.File);
                await File.WriteAllTextAsync(path + ".tmp", text);
                File.Move(path + ".tmp", path, overwrite: true);
                return text;
            }
            catch { /* try the next address */ }
        }
        return Cached(folder, list);
    }

    public static bool LooksLikeList(string text) =>
        text.Length >= 5_000 && (text.Contains("[Adblock", StringComparison.Ordinal) || text.Contains("! Title:", StringComparison.Ordinal));
}
