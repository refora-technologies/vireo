using System.IO;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Vireo.Services;

/// <summary>
/// One site as habits know it: how often (faded with time), at which hours and on which days it was used, and when last.
/// Only the site and a short name are kept: never a page's address or its full title (they can say too much).
/// </summary>
public sealed class HabitSite
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public double Total { get; set; }
    public double[] Hours { get; set; } = new double[24];
    public double[] Days { get; set; } = new double[7];
    public DateTime Last { get; set; }
}

/// <summary>
/// A suggestion for right now: the site, why ("You usually open this around 9 PM"), and how many times it was used
/// (rounded, after fading), for "Why?".
/// </summary>
public sealed record HabitSuggestion(string Host, string Url, string Title, string Reason, int Times = 0);

/// <summary>
/// "Remembers what you do", from GoogleAP: each site's use by hour of the day and day of the week, and which site usually
/// comes next after which. From that, what you are likely to open right now, with the reason.
/// <list type="bullet">
/// <item>It learns only from real use (the window decides: a page in front for a while, or one you worked in), and never
/// from sign-in and payment steps, direct file or picture addresses, local addresses, the search engine, or sensitive
/// sites (<see cref="SensitiveSites"/>).</item>
/// <item>Old habits fade (half of their weight after <see cref="HalfLife"/>), so a new routine shows within days.</item>
/// <item>Only a site used at least twice can be suggested, and only above <see cref="MinScore"/>: nothing rather than a guess.</item>
/// <item>"Not today" and "Never suggest this site" are kept; "Forget" takes one site away.</item>
/// </list>
/// Everything stays on this computer (habits.json in the profile, written through <see cref="Vault"/> when the profile has
/// one); private windows teach it nothing; "Clear what Vireo learned" and clearing history forget it.
/// </summary>
public sealed class Habits
{
    public Dictionary<string, HabitSite> Sites { get; set; } = [];
    /// <summary>from host → (next host → times, faded like the rest).</summary>
    public Dictionary<string, Dictionary<string, double>> Next { get; set; } = [];
    public string LastHost { get; set; } = "";
    public DateTime LastAt { get; set; }
    /// <summary>When the counts were last faded.</summary>
    public DateTime FadedAt { get; set; }
    /// <summary>Sites never to suggest (the person said so). They are not learned either.</summary>
    public HashSet<string> Never { get; set; } = [];
    /// <summary>Sites not to suggest until a time ("Not today": until the next morning).</summary>
    public Dictionary<string, DateTime> Snoozed { get; set; } = [];

    /// <summary>Coming back to the same site within this long is the same visit (a site is not counted twice for one sitting).</summary>
    public static readonly TimeSpan SameVisit = TimeSpan.FromMinutes(30);
    /// <summary>Only a site opened within this long of the last one counts as "next after" it.</summary>
    public static readonly TimeSpan NextWithin = TimeSpan.FromHours(2);
    /// <summary>How long until a habit weighs half as much.</summary>
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(30);
    /// <summary>The least a site must score to be suggested.</summary>
    public const double MinScore = 2.0;
    public const int MaxSites = 400;
    private const int MaxName = 40;

    private string? _path;
    private Vault? _vault;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static Habits Load(string folder, Vault? vault = null)
    {
        var path = Path.Combine(folder, Vault.NameFor("habits.json", vault));
        // Habits are a convenience: a damaged file starts afresh (kept aside, never written over).
        var h = SafeFile.Read(path, t => JsonSerializer.Deserialize<Habits>(t, Json), () => new Habits(), vault);
        h._path = path;
        h._vault = vault;
        h.Never ??= [];
        h.Snoozed ??= [];
        h.Next ??= [];
        foreach (var s in h.Sites.Values)
        {
            if (s.Hours is not { Length: 24 }) s.Hours = new double[24];
            if (s.Days is not { Length: 7 }) s.Days = new double[7];
            // Older files kept whole titles; only a short name stays.
            s.Title = s.Title.Length > MaxName ? "" : s.Title;
        }
        if (vault is not null && File.Exists(path) && !Vault.IsLockedFile(path)) h.Save(); // an older plain file: locked from now on
        return h;
    }

    /// <summary>"www.youtube.com" → "youtube.com"; empty for anything that is not a web page.</summary>
    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0
            ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).ToLowerInvariant() : "";

    // ---- What is never learned ----

    private static readonly HashSet<string> SignInHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "accounts.google.com", "login.microsoftonline.com", "login.live.com", "login.microsoft.com", "account.microsoft.com",
        "appleid.apple.com", "idmsa.apple.com", "signin.aws.amazon.com", "auth0.com", "okta.com", "login.yahoo.com",
        "id.atlassian.com", "github.com/login", "secure.login.gov", "sso.godaddy.com", "checkout.stripe.com", "pay.google.com",
        "www.paypal.com/checkoutnow", "consent.google.com", "consent.youtube.com", "accounts.youtube.com",
    };
    private static readonly Regex StepPath = new(@"(^|/)(log-?in|sign-?in|sign-?up|log-?out|sign-?out|oauth2?|auth|authorize|sso|saml|callback|checkout|payment|pay|2fa|mfa|verify|consent|captcha)(/|$|\.|\?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex FilePath = new(@"\.(jpe?g|png|gif|webp|avif|bmp|svg|ico|tiff?|pdf|zip|rar|7z|gz|tar|exe|msi|dmg|apk|iso|mp4|mkv|webm|mov|avi|mp3|m4a|flac|wav|ogg|txt|csv|json|xml|docx?|xlsx?|pptx?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether a page can teach a habit: a web page of a named site, not a sign-in or payment step, not a file or picture
    /// opened on its own, not a local or numeric address, not the search engine (<paramref name="searchHost"/>), not a
    /// sensitive site, and not a site the person said never to suggest.
    /// </summary>
    public bool Learnable(string url, string? searchHost = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return false;
        var host = HostOf(url);
        if (host.Length == 0 || IsLocal(u.Host)) return false;
        if (SignInHosts.Contains(u.Host) || SignInHosts.Contains(host) || SignInHosts.Contains(host + u.AbsolutePath.TrimEnd('/'))) return false;
        if (StepPath.IsMatch(u.AbsolutePath)) return false;
        if (FilePath.IsMatch(u.AbsolutePath)) return false;
        if (!string.IsNullOrEmpty(searchHost) && host == (searchHost.StartsWith("www.") ? searchHost[4..] : searchHost).ToLowerInvariant()) return false;
        if (Never.Contains(host) || SensitiveSites.Is(host)) return false;
        return true;
    }

    /// <summary>localhost, a numeric address, a name with no dot (a computer on the network), or a local-only name.</summary>
    internal static bool IsLocal(string host)
    {
        host = host.Trim('[', ']').ToLowerInvariant();
        if (host is "localhost" || IPAddress.TryParse(host, out _) || !host.Contains('.')) return true;
        return host.EndsWith(".local") || host.EndsWith(".localhost") || host.EndsWith(".lan") || host.EndsWith(".internal")
            || host.EndsWith(".home.arpa") || host.EndsWith(".intranet") || host.EndsWith(".corp") || host.EndsWith(".test");
    }

    // ---- Learning ----

    /// <summary>
    /// A site was used (a page kept in front, or a tab you came back to). Returns true if it counted as a new visit (not the
    /// same sitting on the same site, and a page that can teach a habit at all).
    /// </summary>
    public bool Record(string url, string title, DateTime now, string? searchHost = null)
    {
        if (!Learnable(url, searchHost)) return false;
        var host = HostOf(url);
        Fade(now);
        if (!Sites.TryGetValue(host, out var site)) Sites[host] = site = new HabitSite();
        // The site's name comes from its front page ("YouTube"), not from a page inside it ("tidal pools - Search"); until
        // the front page is seen, the site is named by its address. Only a short name is kept.
        var u = new Uri(url);
        var front = u.AbsolutePath is "/" or "" && u.Query.Length == 0;
        if (front && !string.IsNullOrWhiteSpace(title))
        {
            var name = ShortName(title, host);
            site.Title = name != host && name.Length <= MaxName ? name : "";
        }
        // A habit is a site: it opens at the site's front page, never at the page that happened to be seen (a search's
        // results, a sign-in step).
        site.Url = $"{u.Scheme}://{u.Authority}/";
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

    /// <summary>Old habits weigh less: every count halves over <see cref="HalfLife"/>; what fades to almost nothing goes.</summary>
    public void Fade(DateTime now)
    {
        if (FadedAt == default || now < FadedAt) { FadedAt = now; return; }
        var days = (now - FadedAt).TotalDays;
        if (days < 1) return;
        var k = Math.Pow(0.5, days / HalfLife.TotalDays);
        foreach (var (host, s) in Sites.ToList())
        {
            s.Total *= k;
            for (var i = 0; i < 24; i++) s.Hours[i] *= k;
            for (var i = 0; i < 7; i++) s.Days[i] *= k;
            if (s.Total < 0.2) Remove(host);
        }
        foreach (var row in Next.Values)
            foreach (var key in row.Keys.ToList())
                if ((row[key] *= k) < 0.2) row.Remove(key);
        foreach (var key in Next.Where(kv => kv.Value.Count == 0).Select(kv => kv.Key).ToList()) Next.Remove(key);
        FadedAt = now;
    }

    // ---- Suggesting ----

    /// <summary>What you are likely to open now, best first, with why. Sites already open (in any window) are left out.</summary>
    public List<HabitSuggestion> Predict(string fromHost, IEnumerable<string> openHosts, DateTime now, int limit = 6)
    {
        var exclude = new HashSet<string>(openHosts.Select(h => h.StartsWith("www.") ? h[4..] : h), StringComparer.OrdinalIgnoreCase);
        var from = fromHost.StartsWith("www.") ? fromHost[4..] : fromHost;
        var nextRow = from.Length > 0 && Next.TryGetValue(from, out var r) ? r : [];
        var fromName = from.Length > 0 && Sites.TryGetValue(from, out var fs) && fs.Title.Length > 0 ? fs.Title : from;
        int hr = now.Hour, day = (int)now.DayOfWeek;
        var weekend = day is 0 or 6;
        var scored = new List<(HabitSuggestion S, double Score)>();
        foreach (var (host, h) in Sites)
        {
            // A site used once is not a habit yet; one the person turned away is not offered.
            if (exclude.Contains(host) || h.Total < 1.5 || h.Url.Length == 0 || Never.Contains(host) || SensitiveSites.Is(host)) continue;
            if (Snoozed.TryGetValue(host, out var until) && now < until) continue;
            var ageH = (now - h.Last).TotalHours;
            var atHour = h.Hours[hr] + (h.Hours[(hr + 23) % 24] + h.Hours[(hr + 1) % 24]) * 0.5;
            var hourShare = atHour / Math.Max(1, h.Total);
            // With little to go on, days are read as weekdays or the weekend (five Mondays are rare in a fortnight).
            var dayShare = h.Total < 10
                ? (weekend ? h.Days[0] + h.Days[6] : h.Days[1] + h.Days[2] + h.Days[3] + h.Days[4] + h.Days[5]) / (weekend ? 2 : 5) / Math.Max(1, h.Total)
                : h.Days[day] / Math.Max(1, h.Total);
            var after = nextRow.GetValueOrDefault(host);
            var recency = ageH < 6 ? 1 : ageH < 48 ? 0.6 : ageH < 24 * 7 ? 0.3 : 0.1;
            var habit = Math.Log2(1 + h.Total);
            var score = habit * (hourShare * 3 + dayShare * 1.2) + after * 2.2 + recency * 1.5;
            if (score < MinScore) continue;
            var reason = "One of your sites";
            if (after >= 2 && after * 2.2 >= habit * hourShare * 3) reason = $"Usually next after {fromName}";
            else if (h.Hours[hr] >= 2 && hourShare >= 0.2) reason = $"You usually open this around {Clock(hr)}";
            else if (h.Days[day] >= 3 && h.Days[day] / Math.Max(1, h.Total) >= 0.3) reason = $"Often on {DayNames[day]}";
            else if (h.Total >= 8) reason = "One of your most used";
            else if (ageH < 6) reason = "Used earlier today";
            scored.Add((new HabitSuggestion(host, h.Url, h.Title.Length > 0 ? h.Title : host, reason, (int)Math.Round(h.Total)), score));
        }
        return scored.OrderByDescending(x => x.Score).Take(limit).Select(x => x.S).ToList();
    }

    // ---- The person's say ----

    /// <summary>"Not today": not suggested again until 5 in the morning.</summary>
    public void Snooze(string host, DateTime now)
    {
        host = Clean(host);
        var morning = now.Date.AddHours(5);
        Snoozed[host] = now < morning ? morning : morning.AddDays(1);
        foreach (var k in Snoozed.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList()) Snoozed.Remove(k);
    }

    /// <summary>"Never suggest this site": what was learned about it goes, and it is not learned again.</summary>
    public void NeverSuggest(string host)
    {
        host = Clean(host);
        Never.Add(host);
        Remove(host);
    }

    /// <summary>Suggest it again (taken off "Never").</summary>
    public void Allow(string host) => Never.Remove(Clean(host));

    /// <summary>A copy of what is known of a site (to put back with <see cref="PutBack"/> when "Never" is undone).</summary>
    public HabitSite? Copy(string host) =>
        Sites.TryGetValue(Clean(host), out var s) ? new HabitSite { Url = s.Url, Title = s.Title, Total = s.Total, Hours = [.. s.Hours], Days = [.. s.Days], Last = s.Last } : null;

    /// <summary>Undoes "Never suggest this site" (and "Not today"): suggested again, with what was known of it.</summary>
    public void PutBack(string host, HabitSite? site)
    {
        host = Clean(host);
        Never.Remove(host);
        Snoozed.Remove(host);
        if (site is not null && !Sites.ContainsKey(host)) Sites[host] = site;
    }

    /// <summary>The sites learned, most used first (for Settings: what Vireo has learned).</summary>
    public List<(string Host, HabitSite Site)> Learned() =>
        [.. Sites.Where(kv => kv.Value.Total >= 1).OrderByDescending(kv => kv.Value.Total).ThenByDescending(kv => kv.Value.Last).Select(kv => (kv.Key, kv.Value))];

    /// <summary>What a site's habit is, in a few words: "Usually around 9 PM", "Often on Mondays", or "Now and then".</summary>
    public static string Describe(HabitSite s)
    {
        var total = Math.Max(1, s.Total);
        var hr = Array.IndexOf(s.Hours, s.Hours.Max());
        var near = s.Hours[hr] + (s.Hours[(hr + 23) % 24] + s.Hours[(hr + 1) % 24]) * 0.5;
        if (s.Hours[hr] >= 2 && near / total >= 0.3) return $"Usually around {Clock(hr)}";
        var day = Array.IndexOf(s.Days, s.Days.Max());
        if (s.Days[day] >= 2 && s.Days[day] / total >= 0.3) return $"Often on {DayNames[day]}";
        return s.Total >= 8 ? "Often" : "Now and then";
    }

    /// <summary>Forgets one site (it may be learned again).</summary>
    public void Forget(string host) => Remove(Clean(host));

    private static string Clean(string host) => (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host).ToLowerInvariant();

    private void Remove(string host)
    {
        Sites.Remove(host);
        Next.Remove(host);
        foreach (var row in Next.Values) row.Remove(host);
        Snoozed.Remove(host);
        if (LastHost == host) LastHost = "";
    }

    public void Clear()
    {
        Sites.Clear();
        Next.Clear();
        Snoozed.Clear();
        LastHost = "";
        LastAt = default;
        FadedAt = default;
        Save();
    }

    public void Save()
    {
        if (_path is null) return;
        string json;
        try { json = JsonSerializer.Serialize(this, Json); } catch { return; }
        var path = _path;
        var vault = _vault;
        _ = Task.Run(() =>
        {
            lock (Json)
            {
                try { SafeFile.Write(path, json, vault); }
                catch { /* next time */ }
            }
        });
    }

    /// <summary>Keeps the file small: the sites used least (and longest ago) go first.</summary>
    private void Trim()
    {
        if (Sites.Count <= MaxSites) return;
        foreach (var host in Sites.OrderBy(kv => kv.Value.Total).ThenBy(kv => kv.Value.Last).Take(Sites.Count - MaxSites).Select(kv => kv.Key).ToList())
            Remove(host);
    }

    private static readonly string[] DayNames = ["Sundays", "Mondays", "Tuesdays", "Wednesdays", "Thursdays", "Fridays", "Saturdays"];
    private static string Clock(int hour) => $"{(hour % 12 == 0 ? 12 : hour % 12)} {(hour >= 12 ? "PM" : "AM")}";

    /// <summary>A "title" that is only an address (a page with no title shows its address there): no name to show.</summary>
    internal static bool LooksLikeAddress(string t) =>
        t.Length > 0 && !t.Contains(' ') && (t.Contains("://") || t.Contains('/') || t.Contains('?') || Regex.IsMatch(t, @"^[\w.-]+\.[a-z]{2,}(:\d+)?$", RegexOptions.IgnoreCase));

    /// <summary>"(77) YouTube" or "Inbox (3) - Gmail" → a short site name for "Usually next after …".</summary>
    internal static string ShortName(string title, string host)
    {
        var t = Regex.Replace(title, @"^\s*\(\d+\+?\)\s*", "").Trim();
        if (LooksLikeAddress(t)) return host;
        foreach (var sep in new[] { " - ", " – ", " — ", " | ", " · " })
        {
            var i = t.LastIndexOf(sep, StringComparison.Ordinal);
            if (i > 0 && t.Length - i - sep.Length is > 0 and <= 24) return t[(i + sep.Length)..];
        }
        return t.Length is > 0 and <= 24 ? t : host;
    }
}
