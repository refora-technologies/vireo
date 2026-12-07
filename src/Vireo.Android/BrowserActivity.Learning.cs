using System.Text.Json;
using Vireo.Services;

namespace Vireo.Mobile;

/// <summary>
/// What Vireo learns from real use, on this phone only and never in private tabs, as on desktop (the same code: Habits,
/// PlaceMemory, Frecency): where you were in a page (an article's place, a video's time) after Vireo was closed, the start
/// page's "Continue" and "Suggested for now", its shortcuts by use, and open tabs in the address bar.
/// </summary>
public sealed partial class BrowserActivity
{
    private static Habits? s_habits;
    private static PlaceMemory? s_places;
    /// <summary>Each site's visits by hour, day and what usually comes next (habits.json).</summary>
    public static Habits HabitsNow => s_habits ??= Habits.Load(App.Profile);
    /// <summary>Where you were in articles and videos (places.json), for coming back to them.</summary>
    public static PlaceMemory Places => s_places ??= new PlaceMemory(Path.Combine(App.Profile, "places.json"));

    private static string? s_memoryScript, s_readerCheckScript;
    /// <summary>desktop's memory.js: the page says how far down it is and where its video is.</summary>
    private static string MemoryScript => s_memoryScript ??= Script("memory.js");
    /// <summary>The quick "is this an article?" check (desktop's), said once the page has loaded: an article's place is worth keeping.</summary>
    private static string ReaderCheckScript => s_readerCheckScript ??= "(() => {\n" + Script("reader/Readability-readerable.js") + "\n" + Script("reader/reader.js") + """

        const say = () => { try { if (window.top !== window || !window.chrome || !window.chrome.webview) return; window.chrome.webview.postMessage({ t: 'readerable', ok: !!window.__vireoReader.check() }); } catch (e) { } };
        const later = () => setTimeout(say, 600);
        if (document.readyState === 'complete') later(); else addEventListener('load', later, { once: true });
        })();
        """;

    /// <summary>The page scripts for learning, in a normal tab (a private one never gets them).</summary>
    private static void AddLearningScripts(Android.Webkit.WebView view, Tab tab)
    {
        if (tab.Private || !AndroidX.WebKit.WebViewFeature.IsFeatureSupported(AndroidX.WebKit.WebViewFeature.DocumentStartScript)) return;
        var web = new HashSet<string> { "*" }; // the scripts themselves only act in web pages (http and https)
        if (MemoryScript.Length > 0) AndroidX.WebKit.WebViewCompat.AddDocumentStartJavaScript(view, MemoryScript, web);
        AndroidX.WebKit.WebViewCompat.AddDocumentStartJavaScript(view, ReaderCheckScript, web);
    }

    private static bool SameAddress(string a, string b) => a.Length > 0 && b.Length > 0 && PlaceMemory.Key(a) == PlaceMemory.Key(b);

    /// <summary>A page of a normal tab finished loading: one more visit for habits, and back to where you were in it.</summary>
    public void PageLoadedForLearning(Tab tab, string url)
    {
        if (tab.Private || !url.StartsWith("http", StringComparison.Ordinal) || tab.View is not { } view) return;
        if (HabitsNow.Record(url, view.Title ?? "", DateTime.Now)) HabitsNow.Save();
        if (!App.Settings.RememberPlaces) { tab.RestorePending = false; return; }
        // A tab brought back after Vireo was closed: where it was (a video stays paused: media never starts by itself).
        if (tab.RestorePending && SameAddress(tab.MemUrl, url))
        {
            tab.RestorePending = false;
            if (tab.ScrollY > 0 || tab.VideoTime > 0) Push(view, new { t = "mem-restore", u = url, y = tab.ScrollY, v = tab.VideoTime, p = false, hold = true, force = true });
            return;
        }
        tab.RestorePending = false;
        // A video or an article seen before: carry on from there (the site's own resume, if it has one, wins).
        if (Places.Find(url) is { } place) Push(view, new { t = "mem-restore", u = url, y = place.Article ? place.Scroll : 0, v = place.Video, p = false, hold = false, force = false });
    }

    /// <summary>The page says where you are in it (memory.js).</summary>
    public void OnPageMemory(Tab tab, JsonElement root)
    {
        if (tab.Private || tab.IsInternal || tab.RestorePending) return; // Vireo's own pages are not places; until it is put back, what it says is only where it starts
        var url = root.TryGetProperty("u", out var u) ? u.GetString() ?? "" : "";
        if (!SessionStore.Restorable(url) || !SameAddress(url, tab.Url.Length > 0 ? tab.Url : url)) return;
        static double Num(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
        tab.MemUrl = url;
        tab.ScrollY = Math.Max(0, Num(root, "y"));
        tab.VideoTime = Math.Max(0, Num(root, "v"));
        tab.VideoPlaying = root.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.True;
        if (App.Settings.RememberPlaces) Places.Note(url, tab.Title, tab.ScrollY, tab.VideoTime, Num(root, "d"), tab.Readable);
    }

    /// <summary>"Clear what Vireo learned" (and clearing history): habits and places go. History itself is separate.</summary>
    public static void ForgetLearned()
    {
        HabitsNow.Clear();
        Places.Clear();
        Places.SaveIfChanged();
    }

    // ---- The start page ----

    /// <summary>The start page's shortcuts, by real use when "Order by use" is on (unused ones keep their places).</summary>
    private List<PinnedSite> SitesInOrder()
    {
        var sites = App.Settings.PinnedSites.Take(12).ToList();
        if (!App.Settings.OrderByUse) return sites;
        var use = App.Library.SiteUse(DateTime.Now);
        return [.. sites.Select((p, i) => (p, i, score: Frecency.SiteOf(p.Url) is { } s && use.TryGetValue(s, out var x) ? x.Score : 0))
            .OrderByDescending(x => x.score).ThenBy(x => x.i).Select(x => x.p)];
    }

    /// <summary>
    /// "Continue": only what really happened, newest first. The video left part-way and the article part-read, then tabs you
    /// closed. Nothing already open in a tab (that is "Jump back in").
    /// </summary>
    private List<object> ContinueItems()
    {
        var items = new List<(string Url, object Item)>();
        bool Open(string url) => _tabs.Any(t => SameAddress(t.Url, url)) || items.Any(i => SameAddress(i.Url, url));
        static bool Web(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host != PageAssets.Host;
        static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.Host.StartsWith("www.") ? u.Host[4..] : u.Host) : "";
        static string Icon(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? SiteIcons.Key(u.Host) + ".png" : "";
        if (App.Settings.RememberPlaces)
            foreach (var p in Places.Recent(12))
            {
                if (items.Count >= 3) break;
                if (!Web(p.Url) || Open(p.Url)) continue;
                var title = p.Title.Length > 0 ? p.Title : Host(p.Url);
                if (p.Video > 0 && p.Duration > 0)
                {
                    var left = TimeSpan.FromSeconds(Math.Max(0, p.Duration - p.Video));
                    var leftText = left.TotalHours >= 1 ? $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00} left" : $"{left.Minutes}:{left.Seconds:00} left";
                    items.Add((p.Url, new { kind = "video", title, host = Host(p.Url), url = p.Url, icon = Icon(p.Url), progress = Math.Round(p.Video / p.Duration, 3), left = leftText }));
                }
                else items.Add((p.Url, new { kind = "article", title, host = Host(p.Url), url = p.Url, icon = Icon(p.Url), progress = 0.0, left = "Reading" }));
            }
        foreach (var c in _closed)
        {
            if (items.Count >= 3) break;
            if (!Web(c.Url) || Open(c.Url)) continue;
            items.Add((c.Url, new { kind = "closed", title = c.Title.Length > 0 ? c.Title : Host(c.Url), host = Host(c.Url), url = c.Url, icon = Icon(c.Url), progress = 0.0, left = "Closed tab" }));
        }
        return [.. items.Select(i => i.Item)];
    }

    /// <summary>"Suggested for now": what you usually open at this hour, on this day, or after the site you were just on.</summary>
    private List<object> HabitSuggestions()
    {
        var open = _tabs.Where(t => !t.Private).Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0);
        var from = _tabs.Where(t => !t.Private && t != _active && Habits.HostOf(t.Url).Length > 0).OrderByDescending(t => t.LastShown)
            .Select(t => Habits.HostOf(t.Url)).FirstOrDefault() ?? HabitsNow.LastHost;
        // Only habits worth the name: the start page's shortcuts are already a tap away.
        var pinned = App.Settings.PinnedSites.Select(p => Habits.HostOf(p.Url)).Where(h => h.Length > 0);
        return [.. HabitsNow.Predict(from, open.Concat(pinned), DateTime.Now, 3)
            .Select(s => (object)new { title = s.Title, url = s.Url, host = s.Host, reason = s.Reason, icon = Uri.TryCreate(s.Url, UriKind.Absolute, out var u) ? SiteIcons.Key(u.Host) + ".png" : "" })];
    }

    // ---- The address bar ----

    /// <summary>Open tabs whose title or address has every typed word (not the tab on screen; private tabs only from a private one).</summary>
    private List<Tab> OpenTabsMatching(string q)
    {
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        var priv = _active?.Private ?? false;
        return [.. _tabs.Where(t => t != _active && t.Private == priv && !t.IsStartPage && !t.IsInternal && t.Url.StartsWith("http", StringComparison.Ordinal)
                && words.All(w => t.Url.Contains(w, StringComparison.OrdinalIgnoreCase) || t.Title.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.LastShown).Take(3)];
    }
}
