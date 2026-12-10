using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vireo.Services;

/// <summary>The extension stores Vireo installs from.</summary>
public enum ExtensionStore { Chrome, Edge }

/// <summary>What an extension asks for, in plain words, and what of it Vireo's engine may not run.</summary>
public sealed record ExtensionAsks(List<string> Can, List<string> MayNotWork);

/// <summary>
/// Extensions from the Chrome Web Store and Edge Add-ons: which page is an extension's page, where its file comes from (the
/// store's own update address, the one browsers use), what it asks for, said plainly before it is added, and the publisher's
/// key written into its manifest so it keeps its real id (as the store installs it in Chrome and Edge).
/// </summary>
public static partial class StoreExtensions
{
    [GeneratedRegex("^[a-p]{32}$")]
    private static partial Regex IdPattern();

    /// <summary>The store and extension id of an extension's page in a store, or null for any other page.</summary>
    public static (ExtensionStore Store, string Id)? FromPage(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") return null;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // chromewebstore.google.com/detail/<name>/<id>, and the old chrome.google.com/webstore/detail/<name>/<id>
        if (u.Host.Equals("chromewebstore.google.com", StringComparison.OrdinalIgnoreCase) && parts.Length >= 2 && parts[0] == "detail")
            return Id(ExtensionStore.Chrome, parts[^1]);
        if (u.Host.Equals("chrome.google.com", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3 && parts[0] == "webstore" && parts[1] == "detail")
            return Id(ExtensionStore.Chrome, parts[^1]);
        // microsoftedge.microsoft.com/addons/detail/<name>/<id>
        if (u.Host.Equals("microsoftedge.microsoft.com", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3 && parts[0] == "addons" && parts[1] == "detail")
            return Id(ExtensionStore.Edge, parts[^1]);
        return null;

        static (ExtensionStore, string)? Id(ExtensionStore store, string last) =>
            IdPattern().IsMatch(last.ToLowerInvariant()) ? (store, last.ToLowerInvariant()) : null;
    }

    /// <summary>Where the store serves the extension's newest file (the address Chrome and Edge themselves use).</summary>
    public static string DownloadUrl(ExtensionStore store, string id, string engineVersion)
    {
        var x = Uri.EscapeDataString($"id={id}&installsource=ondemand&uc");
        return store == ExtensionStore.Edge
            ? $"https://edge.microsoft.com/extensionwebstorebase/v1/crx?response=redirect&x={x}"
            : $"https://clients2.google.com/service/update2/crx?response=redirect&prodversion={Uri.EscapeDataString(engineVersion)}&acceptformat=crx3&x={x}";
    }

    /// <summary>
    /// Whether the store's file may be fetched from this address. https from the stores' hosts; plain http only from Edge
    /// Add-ons' own delivery host, which serves its files that way (Edge fetches them the same way). The file itself is
    /// trusted only after its publisher's signature and id are checked (Services/Crx3.cs), whatever it came over.
    /// </summary>
    public static bool MayFetch(Uri url) =>
        TrustedHost(url.Host) && (url.Scheme == "https"
            || url.Scheme == "http" && url.Host.EndsWith(".dl.delivery.mp.microsoft.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a download may come from this host (the stores and the places they send their files from).</summary>
    public static bool TrustedHost(string host)
    {
        host = host.ToLowerInvariant();
        string[] ok = ["google.com", "googleusercontent.com", "gvt1.com", "microsoft.com"];
        return ok.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal));
    }

    /// <summary>The extension's manifest with its publisher's key in it, so the engine gives it its real id.</summary>
    public static string WithKey(string manifestJson, byte[] publicKey)
    {
        var node = JsonNode.Parse(manifestJson, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            as JsonObject ?? throw new InvalidDataException("The extension's manifest cannot be read.");
        node["key"] = Convert.ToBase64String(publicKey);
        return node.ToJsonString();
    }

    /// <summary>What the extension asks to do, in plain words (the harmless ones are not listed), and what may not work in Vireo.</summary>
    public static ExtensionAsks Describe(string manifestJson)
    {
        using var doc = JsonDocument.Parse(manifestJson, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var m = doc.RootElement;
        var perms = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new List<string>();
        void Read(string name, bool hostsToo)
        {
            if (!m.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) return;
            foreach (var p in list.EnumerateArray())
                if (p.ValueKind == JsonValueKind.String && p.GetString() is { } s)
                {
                    if (s.Contains("://") || s == "<all_urls>") { if (hostsToo) hosts.Add(s); }
                    else perms.Add(s);
                }
        }
        Read("permissions", true);
        Read("host_permissions", true);
        Read("optional_permissions", false);
        if (m.TryGetProperty("content_scripts", out var scripts) && scripts.ValueKind == JsonValueKind.Array)
            foreach (var cs in scripts.EnumerateArray())
                if (cs.TryGetProperty("matches", out var matches) && matches.ValueKind == JsonValueKind.Array)
                    foreach (var p in matches.EnumerateArray()) if (p.GetString() is { } s) hosts.Add(s);

        var can = new List<string>();
        var everySite = hosts.Any(h => h is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*" or "*://*/" or "https://*/" || h.StartsWith("*://*/", StringComparison.Ordinal));
        if (everySite) can.Add("Read and change what you see on every site");
        else
        {
            var sites = hosts.Select(SiteOf).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (sites.Count > 0)
                can.Add($"Read and change what you see on {string.Join(", ", sites.Take(3))}{(sites.Count > 3 ? $" and {sites.Count - 3} more sites" : "")}");
        }
        (string Perm, string Words)[] said =
        [
            ("debugger", "Take full control of pages, as developer tools do"),
            ("nativeMessaging", "Talk to programs on this computer"),
            ("cookies", "Read and change your cookies (it can act as you on sites)"),
            ("history", "Read and change your browsing history"),
            ("tabs", "See the address and title of every tab"),
            ("bookmarks", "Read and change your bookmarks"),
            ("downloads", "Manage your downloads"),
            ("clipboardRead", "Read what you copy"),
            ("clipboardWrite", "Change what you copy"),
            ("webRequest", "See what pages load"),
            ("declarativeNetRequest", "Block or change what pages load"),
            ("declarativeNetRequestWithHostAccess", "Block or change what pages load"),
            ("proxy", "Change how Vireo connects to the internet"),
            ("privacy", "Change your privacy settings"),
            ("management", "Manage your other extensions"),
            ("geolocation", "Know where you are"),
            ("notifications", "Show notifications"),
        ];
        foreach (var (perm, words) in said) if (perms.Contains(perm) && !can.Contains(words)) can.Add(words);

        // What the engine has no place for (no browser around it to show them, or no API).
        var mayNot = new List<string>();
        if (perms.Contains("sidePanel") || m.TryGetProperty("side_panel", out _)) mayNot.Add("its side panel");
        if (m.TryGetProperty("devtools_page", out _)) mayNot.Add("its developer tools panel");
        if (m.TryGetProperty("chrome_url_overrides", out _)) mayNot.Add("the page it puts in place of a new tab");
        if (m.TryGetProperty("omnibox", out _)) mayNot.Add("its address box keyword");
        if (perms.Contains("contextMenus")) mayNot.Add("its items in the right-click menu");
        if (m.TryGetProperty("commands", out _)) mayNot.Add("its keyboard shortcuts");
        if (perms.Contains("tabCapture") || perms.Contains("desktopCapture")) mayNot.Add("recording tabs or the screen");
        if (perms.Contains("identity")) mayNot.Add("signing in through the browser");
        if (perms.Contains("tts") || perms.Contains("ttsEngine")) mayNot.Add("reading aloud");
        return new ExtensionAsks(can, mayNot);
    }

    /// <summary>"https://*.example.com/*" -> "example.com".</summary>
    private static string SiteOf(string pattern)
    {
        var p = pattern;
        var scheme = p.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) p = p[(scheme + 3)..];
        var slash = p.IndexOf('/');
        if (slash >= 0) p = p[..slash];
        p = p.TrimStart('*', '.');
        return p.Contains('*') ? "" : p;
    }
}
