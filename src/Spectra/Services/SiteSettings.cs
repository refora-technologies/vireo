namespace Spectra.Services;

/// <summary>A site's permission: ask each time (the default), always allow, or always block.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<SitePermission>))]
public enum SitePermission { Ask, Allow, Block }

/// <summary>What the person chose for one site. Unset values (Ask, null) follow Spectra's normal behaviour.</summary>
public sealed record SitePrefs
{
    public SitePermission Camera { get; init; }
    public SitePermission Microphone { get; init; }
    public SitePermission Location { get; init; }
    public SitePermission Notifications { get; init; }
    /// <summary>True: pop-ups allowed; false: always blocked; null: Spectra's pop-up rules.</summary>
    public bool? Popups { get; init; }
    /// <summary>Text size in percent for the site; null is the size set for all sites.</summary>
    public int? TextZoom { get; init; }
    /// <summary>Always ask this site for its desktop version.</summary>
    public bool DesktopSite { get; init; }
    /// <summary>"Mute site": its tabs and app windows make no sound until it is unmuted.</summary>
    public bool Muted { get; init; }

    public bool IsEmpty => Camera == SitePermission.Ask && Microphone == SitePermission.Ask && Location == SitePermission.Ask
        && Notifications == SitePermission.Ask && Popups is null && TextZoom is null && !DesktopSite && !Muted;
}

/// <summary>
/// Per-site choices, kept in Settings by site name ("example.com": a site and its subdomains share them). Together with the
/// ads-allowed list and the remembered zoom (kept as before), these are what the Site settings screen shows.
/// </summary>
public static class SiteSettings
{
    public const int MaxSites = 500;

    /// <summary>The name a site's choices are kept under: its host without "www.", lower case ("" for non-web addresses).</summary>
    public static string KeyOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return "";
        var host = u.Host.ToLowerInvariant();
        return host.StartsWith("www.") ? host[4..] : host;
    }

    /// <summary>The choices for a page's site: its own, else its parent domain's ("m.example.com" uses "example.com").</summary>
    public static SitePrefs For(Settings s, string url)
    {
        var key = KeyOf(url);
        for (var k = key; k.Length > 0; k = k.IndexOf('.') is var dot and > 0 && k.IndexOf('.', dot + 1) > 0 ? k[(dot + 1)..] : "")
            if (s.Sites.TryGetValue(k, out var p)) return p;
        return new SitePrefs();
    }

    /// <summary>Changes a site's choices (an empty result is forgotten). Call <see cref="Settings.Commit"/> after.</summary>
    public static void Change(Settings s, string url, Func<SitePrefs, SitePrefs> change)
    {
        var key = KeyOf(url);
        if (key.Length == 0) return;
        var now = change(s.Sites.TryGetValue(key, out var p) ? p : new SitePrefs());
        if (now.IsEmpty) { s.Sites.Remove(key); return; }
        if (!s.Sites.ContainsKey(key) && s.Sites.Count >= MaxSites) s.Sites.Remove(s.Sites.Keys.First());
        s.Sites[key] = now;
    }

    /// <summary>Every site with anything chosen for it (permissions, pop-ups, text size, ads allowed, zoom), by name.</summary>
    public static IReadOnlyList<string> Known(Settings s) =>
        [.. s.Sites.Keys.Concat(s.AdAllowSites).Concat(s.SiteZoom.Keys.Select(h => h.StartsWith("www.") ? h[4..] : h))
            .Select(h => h.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>Forgets everything chosen for a site (its permissions, pop-ups, text size, ads, zoom).</summary>
    public static void Forget(Settings s, string site)
    {
        site = site.ToLowerInvariant();
        s.Sites.Remove(site);
        s.AdAllowSites.RemoveAll(d => string.Equals(d, site, StringComparison.OrdinalIgnoreCase));
        foreach (var k in s.SiteZoom.Keys.Where(k => string.Equals(k, site, StringComparison.OrdinalIgnoreCase) || string.Equals(k, "www." + site, StringComparison.OrdinalIgnoreCase)).ToList())
            s.SiteZoom.Remove(k);
    }
}
