using System.IO;
using System.Text.Json;
using Vireo.Blocking;
using Vireo.Services;

namespace Vireo.Core;

/// <summary>
/// Which profile a site belongs to ("company.com opens in Work"): matched on the site's registrable name, so
/// mail.company.com follows company.com. Kept in the first profile's folder (site-rules.json): it belongs to Vireo as a whole.
/// </summary>
internal sealed class SiteRules
{
    private readonly string _path;
    private Dictionary<string, string> _rules = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public SiteRules(string folder)
    {
        _path = Path.Combine(folder, "site-rules.json");
        try
        {
            if (File.Exists(_path))
                _rules = new(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_path)) ?? [], StringComparer.OrdinalIgnoreCase);
        }
        catch { /* a damaged file: no rules, links are asked about again */ }
    }

    /// <summary>The site a link is on ("https://mail.company.com/x" gives "company.com"), or null for anything that is not a web page.</summary>
    public static string? SiteOfLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) || u.Host.Length == 0) return null;
        return FilterEngine.SiteOf(u.Host.ToLowerInvariant());
    }

    /// <summary>The profile a link's site belongs to (null: no rule, or the profile is gone).</summary>
    public string? ProfileFor(string link, IReadOnlyCollection<string> profiles)
    {
        if (SiteOfLink(link) is not { } site) return null;
        lock (_lock) return _rules.TryGetValue(site, out var id) && profiles.Contains(id) ? id : null;
    }

    public IReadOnlyList<(string Site, string Profile)> All
    {
        get { lock (_lock) return [.. _rules.OrderBy(r => r.Key).Select(r => (r.Key, r.Value))]; }
    }

    /// <summary>The sites that open in a profile.</summary>
    public IReadOnlyList<string> SitesOf(string profile)
    {
        lock (_lock) return [.. _rules.Where(r => r.Value == profile).Select(r => r.Key).OrderBy(s => s)];
    }

    /// <summary>The site of <paramref name="linkOrSite"/> opens in <paramref name="profile"/> from now on (null: no rule).</summary>
    public void Set(string linkOrSite, string? profile)
    {
        var site = SiteOfLink(linkOrSite) ?? SiteOfLink("https://" + linkOrSite.Trim().Trim('/'));
        if (site is null) return;
        lock (_lock)
        {
            if (profile is null) _rules.Remove(site);
            else _rules[site] = profile;
            Save();
        }
    }

    /// <summary>A removed profile's rules go with it.</summary>
    public void ForgetProfile(string profile)
    {
        lock (_lock)
        {
            if (_rules.Where(r => r.Value == profile).Select(r => r.Key).ToList() is not { Count: > 0 } gone) return;
            foreach (var site in gone) _rules.Remove(site);
            Save();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_rules));
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* written again with the next change */ }
    }
}

/// <summary>Where a link from another program opens, and why (said in the window, so it is never a mystery).</summary>
internal enum LinkRoute { Rule, App, Ask, OnlyProfile, Named, LastUsed }

/// <summary>
/// The one place that decides which profile a link from outside Vireo (an email, a chat, the jump list) opens in:
/// a profile the start named; a site rule; an installed app that owns the link (in the app's profile); with one profile,
/// that one; with more, the chooser (unless "Ask" is off: the profile used last).
/// </summary>
internal static class LinkRouter
{
    public static (LinkRoute Route, string? Profile) Decide(string link, string? named, IReadOnlyCollection<string> profiles,
        SiteRules rules, Func<string, string?> appProfile, bool ask, string lastUsed)
    {
        if (named is not null && profiles.Contains(named)) return (LinkRoute.Named, named);
        if (profiles.Count <= 1) return (LinkRoute.OnlyProfile, profiles.FirstOrDefault() ?? "");
        if (string.IsNullOrWhiteSpace(link) || SiteRules.SiteOfLink(link) is null) return (LinkRoute.LastUsed, lastUsed);
        if (rules.ProfileFor(link, profiles) is { } ruled) return (LinkRoute.Rule, ruled);
        if (appProfile(link) is { } app && profiles.Contains(app)) return (LinkRoute.App, app);
        return ask ? (LinkRoute.Ask, null) : (LinkRoute.LastUsed, profiles.Contains(lastUsed) ? lastUsed : "");
    }
}
