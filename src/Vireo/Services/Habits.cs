using System.IO;
using System.Text.Json;

namespace Vireo.Services;

/// <summary>One site as habits know it: how often, at which hours and on which days it was opened, and when last.</summary>
public sealed class HabitSite
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public int Total { get; set; }
    public int[] Hours { get; set; } = new int[24];
    public int[] Days { get; set; } = new int[7];
    public DateTime Last { get; set; }
}

/// <summary>A suggestion for right now: the site, and why ("You usually open this around 9 PM").</summary>
public sealed record HabitSuggestion(string Host, string Url, string Title, string Reason);

/// <summary>
/// "Remembers what you do", from GoogleAP: each site's visits by hour of the day and day of the week, and which site
/// usually comes next after which. From that, what you are likely to open right now, with the reason. Everything stays on this
/// computer (habits.json in the profile); private windows teach it nothing; "Clear what Vireo learned" and clearing history
/// forget it.
/// </summary>
public sealed class Habits
{
    public Dictionary<string, HabitSite> Sites { get; set; } = [];
    /// <summary>from host → (next host → times).</summary>
    public Dictionary<string, Dictionary<string, int>> Next { get; set; } = [];
    public string LastHost { get; set; } = "";
    public DateTime LastAt { get; set; }

    /// <summary>Coming back to the same site within this long is the same visit (a site is not counted twice for one sitting).</summary>
    public static readonly TimeSpan SameVisit = TimeSpan.FromMinutes(30);
    /// <summary>Only a site opened within this long of the last one counts as "next after" it.</summary>
    public static readonly TimeSpan NextWithin = TimeSpan.FromHours(2);
    public const int MaxSites = 400;

    private string? _path;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static Habits Load(string folder)
    {
        var path = Path.Combine(folder, "habits.json");
        Habits h;
        try { h = File.Exists(path) ? JsonSerializer.Deserialize<Habits>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch { h = new(); } // habits are a convenience: a damaged file starts afresh
        h._path = path;
        foreach (var s in h.Sites.Values)
        {
            if (s.Hours is not { Length: 24 }) s.Hours = new int[24];
            if (s.Days is not { Length: 7 }) s.Days = new int[7];
        }
        return h;
    }

    /// <summary>"www.youtube.com" → "youtube.com"; empty for anything that is not a web page.</summary>
    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0
            ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).ToLowerInvariant() : "";

    /// <summary>A page was opened. Returns true if it counted as a new visit (not the same sitting on the same site).</summary>
    public bool Record(string url, string title, DateTime now)
    {
        var host = HostOf(url);
        if (host.Length == 0) return false;
        if (!Sites.TryGetValue(host, out var site)) Sites[host] = site = new HabitSite();
        // The site's name comes from its front page ("YouTube"), not from a page inside it ("tidal pools - Search"); until
        // the front page is seen, the site is named by its address.
        var front = Uri.TryCreate(url, UriKind.Absolute, out var at) && at.AbsolutePath is "/" or "" && at.Query.Length == 0;
        if (front && !string.IsNullOrWhiteSpace(title)) site.Title = title.Length > 120 ? title[..120] : title;
        // A habit is a site: it opens at the site's front page, never at the page that happened to be seen (a search's
        // results, a sign-in step).
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") site.Url = $"{u.Scheme}://{u.Authority}/";
        var previousAt = LastAt;
        // (A clock that went back, or visits read out of order, never count as "the same sitting" or "next after".)
        var sameSitting = host == LastHost && now >= previousAt && now - previousAt < SameVisit;
        if (now > site.Last) site.Last = now;
        if (now > LastAt) LastAt = now;
        if (sameSitting) return false;
        site.Total++;
        site.Hours[now.Hour]++;
        site.Days[(int)now.DayOfWeek]++;
        if (LastHost.Length > 0 && LastHost != host && now >= previousAt && now - previousAt < NextWithin)
        {
            if (!Next.TryGetValue(LastHost, out var row)) Next[LastHost] = row = [];
            row[host] = row.GetValueOrDefault(host) + 1;
        }
        LastHost = host;
        Trim();
        return true;
    }

    /// <summary>What you are likely to open now, best first, with why. Sites already open are left out.</summary>
    public List<HabitSuggestion> Predict(string fromHost, IEnumerable<string> openHosts, DateTime now, int limit = 6)
    {
        var exclude = new HashSet<string>(openHosts.Select(h => h.StartsWith("www.") ? h[4..] : h), StringComparer.OrdinalIgnoreCase);
        var from = fromHost.StartsWith("www.") ? fromHost[4..] : fromHost;
        var nextRow = from.Length > 0 && Next.TryGetValue(from, out var r) ? r : [];
        var fromName = from.Length > 0 && Sites.TryGetValue(from, out var fs) && fs.Title.Length > 0 ? ShortName(fs.Title, from) : from;
        int hr = now.Hour, day = (int)now.DayOfWeek;
        var scored = new List<(HabitSuggestion S, double Score)>();
        foreach (var (host, h) in Sites)
        {
            var ageH = (now - h.Last).TotalHours;
            // A site opened only once is not a habit yet (unless it was in the last few hours).
            if (exclude.Contains(host) || h.Total == 0 || h.Url.Length == 0 || (h.Total < 2 && ageH > 6)) continue;
            var atHour = h.Hours[hr] + (h.Hours[(hr + 23) % 24] + h.Hours[(hr + 1) % 24]) * 0.5;
            var hourShare = atHour / Math.Max(1, h.Total);
            var dayShare = (double)h.Days[day] / Math.Max(1, h.Total);
            var after = nextRow.GetValueOrDefault(host);
            var recency = ageH < 6 ? 1 : ageH < 48 ? 0.6 : ageH < 24 * 7 ? 0.3 : 0.1;
            var habit = Math.Log2(1 + h.Total);
            var score = habit * (hourShare * 3 + dayShare * 1.2) + after * 2.2 + recency * 1.5;
            var reason = "Recently used";
            if (after >= 2 && after * 2.2 >= habit * hourShare * 3) reason = $"Usually next after {fromName}";
            else if (h.Hours[hr] >= 2 && hourShare >= 0.2) reason = $"You usually open this around {Clock(hr)}";
            else if (h.Days[day] >= 3 && dayShare >= 0.3) reason = $"Often on {DayNames[day]}";
            else if (h.Total >= 8) reason = "One of your most used";
            // Named as a site ("Amazon", not a page's slogan; the address when the title is no name).
            scored.Add((new HabitSuggestion(host, Uri.TryCreate(h.Url, UriKind.Absolute, out var hu) ? $"{hu.Scheme}://{hu.Authority}/" : h.Url, h.Title.Length > 0 ? ShortName(h.Title, host) : host, reason), score));
        }
        return scored.OrderByDescending(x => x.Score).Take(limit).Select(x => x.S).ToList();
    }

    public void Clear()
    {
        Sites.Clear();
        Next.Clear();
        LastHost = "";
        LastAt = default;
        Save();
    }

    public void Save()
    {
        if (_path is null) return;
        string json;
        try { json = JsonSerializer.Serialize(this, Json); } catch { return; }
        var path = _path;
        _ = Task.Run(() =>
        {
            lock (Json) { try { File.WriteAllText(path + ".tmp", json); File.Move(path + ".tmp", path, overwrite: true); } catch { /* next time */ } }
        });
    }

    /// <summary>Keeps the file small: the sites used least (and longest ago) go first.</summary>
    private void Trim()
    {
        if (Sites.Count <= MaxSites) return;
        foreach (var host in Sites.OrderBy(kv => kv.Value.Total).ThenBy(kv => kv.Value.Last).Take(Sites.Count - MaxSites).Select(kv => kv.Key).ToList())
        {
            Sites.Remove(host);
            Next.Remove(host);
            foreach (var row in Next.Values) row.Remove(host);
        }
    }

    private static readonly string[] DayNames = ["Sundays", "Mondays", "Tuesdays", "Wednesdays", "Thursdays", "Fridays", "Saturdays"];
    private static string Clock(int hour) => $"{(hour % 12 == 0 ? 12 : hour % 12)} {(hour >= 12 ? "PM" : "AM")}";

    /// <summary>"(77) YouTube" or "Inbox (3) - Gmail" → a short site name for "Usually next after …".</summary>
    /// <summary>A "title" that is only an address (a page with no title shows its address there): no name to show.</summary>
    internal static bool LooksLikeAddress(string t) =>
        t.Length > 0 && !t.Contains(' ') && (t.Contains("://") || t.Contains('/') || t.Contains('?') || System.Text.RegularExpressions.Regex.IsMatch(t, @"^[\w.-]+\.[a-z]{2,}(:\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    internal static string ShortName(string title, string host)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(title, @"^\s*\(\d+\+?\)\s*", "").Trim();
        if (LooksLikeAddress(t)) return host;
        foreach (var sep in new[] { " - ", " – ", " — ", " | ", " · " })
        {
            var i = t.LastIndexOf(sep, StringComparison.Ordinal);
            if (i > 0 && t.Length - i - sep.Length is > 0 and <= 24) return t[(i + sep.Length)..];
        }
        return t.Length is > 0 and <= 24 ? t : host;
    }
}
