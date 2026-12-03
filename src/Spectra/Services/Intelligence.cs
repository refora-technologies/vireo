using System.Globalization;

namespace Spectra.Services;

/// <summary>
/// How often and how lately, in one number ("frecency", as Firefox calls it): a site visited ten times this week beats one
/// visited fifty times last year. Everything it reads is local (history, launches); nothing is sent anywhere.
/// </summary>
public static class Frecency
{
    /// <summary>How much one visit counts by its age: the last 4 days fully, then less and less.</summary>
    public static double Weight(DateTime last, DateTime now)
    {
        var days = (now - last).TotalDays;
        return days <= 4 ? 100 : days <= 14 ? 70 : days <= 31 ? 50 : days <= 90 ? 30 : 10;
    }

    /// <summary>Visits count less and less (the 100th adds little), weighted by how recent the last one was.</summary>
    public static double Score(int visits, DateTime last, DateTime now) =>
        visits <= 0 ? 0 : Weight(last, now) * Math.Log2(1 + Math.Min(visits, 10000));

    /// <summary>A site's name as people mean it: "www.youtube.com" and "youtube.com" are the same site.</summary>
    public static string Site(string host)
    {
        host = (host ?? "").Trim().ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public static string? SiteOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? Site(u.Host) : null;
}

/// <summary>The address bar's small smarts: finishing a site's name as you type, and quick sums.</summary>
public static class Omni
{
    /// <summary>
    /// The site to finish what was typed with ("yout" → "youtube.com"), from the best matches first. Only the start of a
    /// site's name is finished (never the middle of a word, a search with spaces, or an address with a path).
    /// Returns the whole text to show (what was typed, then the rest), or null.
    /// </summary>
    public static string? InlineCompletion(string typed, IEnumerable<string> urls)
    {
        if (typed.Length < 2 || typed.Any(char.IsWhiteSpace) || typed.Contains('/') || typed.Contains(':')) return null;
        var t = typed.ToLowerInvariant();
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) continue;
            var host = u.IsDefaultPort ? u.Host.ToLowerInvariant() : u.Authority.ToLowerInvariant();
            foreach (var name in new[] { host, Frecency.Site(host) })
                if (name.Length > t.Length && name.StartsWith(t, StringComparison.Ordinal)) return typed + name[t.Length..];
        }
        return null;
    }

    /// <summary>
    /// A sum typed in the address bar ("12*4+2", "=(3+4)/2", "2^10"). Needs at least two numbers and an operator, and
    /// nothing but numbers, + - * / ^ x × ÷, brackets and spaces, so ordinary searches never turn into sums.
    /// </summary>
    public static bool TryCalculate(string text, out double result)
    {
        result = 0;
        var s = (text ?? "").Trim();
        var asked = s.StartsWith('=');
        if (asked) s = s[1..];
        if (s.Length < 3 || s.Length > 80) return false;
        s = s.Replace('×', '*').Replace('÷', '/').Replace('x', '*').Replace('X', '*');
        if (s.Any(c => !(char.IsAsciiDigit(c) || c is '.' or '+' or '-' or '*' or '/' or '^' or '(' or ')' or ' '))) return false;
        // At least one operator between two numbers: "-5" or "(3)" alone is not a sum.
        var numbers = 0;
        var inNumber = false;
        foreach (var c in s)
        {
            var digit = char.IsAsciiDigit(c) || c == '.';
            if (digit && !inNumber) numbers++;
            inNumber = digit;
        }
        if (numbers < 2) return false;
        // Only minus signs: a date ("2026-12-03") or a phone number ("555-1234") is not a sum unless spaced ("10 - 3") or asked for ("=10-3").
        if (!s.Any(c => c is '+' or '*' or '/' or '^') && !(asked || s.Contains(" - "))) return false;
        try
        {
            var p = new Parser(s.Replace(" ", ""));
            var v = p.Expression();
            if (!p.Done || !double.IsFinite(v)) return false;
            result = v;
            return true;
        }
        catch (FormatException) { return false; }
    }

    /// <summary>A sum's answer as people write it: up to 10 significant digits, no trailing zeros.</summary>
    public static string FormatNumber(double v)
    {
        if (Math.Abs(v) >= 1e15 || (v != 0 && Math.Abs(v) < 1e-9)) return v.ToString("G10", CultureInfo.InvariantCulture);
        var rounded = Math.Round(v, Math.Max(0, 10 - (int)Math.Floor(Math.Log10(Math.Max(1, Math.Abs(v)))) - 1));
        return rounded.ToString("#,0.##########", CultureInfo.InvariantCulture);
    }

    private sealed class Parser(string s)
    {
        private int _i;
        public bool Done => _i == s.Length;
        private char Peek => _i < s.Length ? s[_i] : '\0';

        public double Expression()
        {
            var v = Term();
            while (Peek is '+' or '-') v = s[_i++] == '+' ? v + Term() : v - Term();
            return v;
        }

        private double Term()
        {
            var v = Power();
            while (Peek is '*' or '/')
            {
                var op = s[_i++];
                var r = Power();
                v = op == '*' ? v * r : v / r;
            }
            return v;
        }

        private double Power()
        {
            var b = Unary();
            if (Peek != '^') return b;
            _i++;
            return Math.Pow(b, Power()); // 2^3^2 is 2^9, as in maths
        }

        private double Unary()
        {
            if (Peek == '-') { _i++; return -Unary(); }
            if (Peek == '+') { _i++; return Unary(); }
            return Atom();
        }

        private double Atom()
        {
            if (Peek == '(')
            {
                _i++;
                var v = Expression();
                if (Peek != ')') throw new FormatException();
                _i++;
                return v;
            }
            var start = _i;
            while (char.IsAsciiDigit(Peek) || Peek == '.') _i++;
            if (_i == start || !double.TryParse(s.AsSpan(start, _i - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)) throw new FormatException();
            return n;
        }
    }
}

/// <summary>Housekeeping for open tabs: the same page open twice, and tabs left untouched for days. Only ever suggested.</summary>
public static class TabSense
{
    /// <summary>A tab not looked at for this long is offered for closing (never closed by itself).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(3);

    /// <summary>The page a tab shows, for spotting the same page twice (the part after # does not count).</summary>
    public static string? PageKey(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? Library.Key(url) : null;

    /// <summary>
    /// The tabs that repeat a page already open in another tab: of each page, the tab on screen stays (or else a pinned one,
    /// or else the first); pinned tabs are never offered for closing.
    /// </summary>
    public static List<T> Duplicates<T>(IReadOnlyList<T> tabs, Func<T, string> url, Func<T, bool> active, Func<T, bool> pinned)
    {
        var extra = new List<T>();
        foreach (var group in tabs.Select((t, i) => (t, i, key: PageKey(url(t)))).Where(x => x.key is not null).GroupBy(x => x.key))
        {
            if (group.Count() < 2) continue;
            var keep = group.FirstOrDefault(x => active(x.t)).t ?? group.FirstOrDefault(x => pinned(x.t)).t ?? group.First().t;
            extra.AddRange(group.Where(x => !EqualityComparer<T>.Default.Equals(x.t, keep) && !pinned(x.t)).Select(x => x.t));
        }
        return extra;
    }

    /// <summary>A tab untouched for days: not the one on screen, not pinned, not playing sound, not a new-tab page.</summary>
    public static bool IsStale(DateTime lastShownUtc, DateTime nowUtc, bool active, bool pinned, bool playing) =>
        !active && !pinned && !playing && nowUtc - lastShownUtc >= StaleAfter;
}

/// <summary>Offering a site as an app, once: only after real, repeated visits, and never again once offered.</summary>
public static class AppSense
{
    /// <summary>Visits to a site (all its pages together) before its app is offered.</summary>
    public const int OfferAfterVisits = 8;

    public static bool ShouldOffer(int visitsToSite, bool alreadyOffered, bool installed, bool appWindowOpen) =>
        !alreadyOffered && !installed && !appWindowOpen && visitsToSite >= OfferAfterVisits;

    /// <summary>
    /// An app whose name starts with what was typed ("you" → YouTube; "goo" never matches every Google app: the name
    /// itself must start with it). Installed apps match from two letters, the widget's other apps from three.
    /// </summary>
    public static bool NameMatches(string typed, string name, bool installed)
    {
        typed = typed.Trim();
        if (typed.Length < (installed ? 2 : 3) || typed.Contains(' ')) return false;
        return name.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase)
            || name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Any(w => w.StartsWith(typed, StringComparison.CurrentCultureIgnoreCase) && typed.Length >= 4);
    }
}
