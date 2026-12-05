using Android.Graphics;
using Android.OS;
using Android.Webkit;
using AndroidX.WebKit;
using AWebView = Android.Webkit.WebView;

namespace Vireo.Mobile;

public enum TabLife { Active, Asleep }

/// <summary>
/// One tab: its page (a WebView while awake), what it shows, and what the shield counted on it. A tab that sleeps has no
/// WebView: its address, title, picture and back-and-forward history (saved state) stay, and it loads again when shown.
/// </summary>
public sealed class Tab
{
    private static int s_next;
    public int Id { get; } = Interlocked.Increment(ref s_next);
    public bool Private { get; init; }
    public AWebView? View { get; set; }
    public Bundle? Saved { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public Bitmap? Favicon { get; set; }
    public Bitmap? Picture { get; set; }
    public bool Pinned { get; set; }
    public bool DesktopSite { get; set; }
    /// <summary>Sound is playing in the page (it reports play and pause): the tab never sleeps then.</summary>
    public bool Playing { get; set; }
    /// <summary>Names pages gave their downloads (the link's download attribute), by address, for a few seconds.</summary>
    public Dictionary<string, (string Name, DateTime At)> DownloadNames { get; } = [];
    public string? NameFor(string url)
    {
        lock (DownloadNames)
        {
            foreach (var old in DownloadNames.Where(k => DateTime.Now - k.Value.At > TimeSpan.FromSeconds(20)).Select(k => k.Key).ToList()) DownloadNames.Remove(old);
            return DownloadNames.TryGetValue(url, out var n) && n.Name.Length > 0 ? n.Name : null;
        }
    }
    /// <summary>The page whose found video the bar has already announced (it says so once per page).</summary>
    public string FoundFor { get; set; } = "";
    /// <summary>The article last opened in the reader (JSON from reader.js), handed to the reader page when it asks.</summary>
    public string? ReaderArticle { get; set; }
    /// <summary>The page says it is an article (the reader's quick check): its place is worth keeping.</summary>
    public bool Readable { get; set; }
    /// <summary>This tab plays no sound (its site may be muted too: Page info).</summary>
    public bool Muted { get; set; }
    /// <summary>Where you were in the page (memory.js): kept with the tabs, so it comes back after Vireo was closed.</summary>
    public string MemUrl { get; set; } = "";
    public double ScrollY { get; set; }
    public double VideoTime { get; set; }
    public bool VideoPlaying { get; set; }
    /// <summary>Brought back from the last session: its place is put back once its page has loaded.</summary>
    public bool RestorePending { get; set; }
    /// <summary>The script that gives Vireo's own pages in this tab their look (swapped when the look changes).</summary>
    public IScriptHandler? ThemeScript { get; set; }
    public int Progress { get; set; } = 100;
    public bool Loading { get; set; }
    public DateTime LastShown { get; set; } = DateTime.Now;
    public TabLife Life => View is null ? TabLife.Asleep : TabLife.Active;
    public Tab? Opener { get; set; }
    /// <summary>The video and audio this tab's page offers.</summary>
    public MediaHub Media { get; set; } = null!;

    /// <summary>The page the requests come from, set off the main thread by the page client.</summary>
    public volatile string Top = "";

    // ---- What the shield counts: each address once (an ad retrying the same address counts once) ----
    private readonly HashSet<string> _blocked = [];
    private readonly object _gate = new();
    public int Ads { get; private set; }
    public int Trackers { get; private set; }
    public int Popups { get; private set; }
    public int Blocked => Ads + Trackers;

    public bool CountBlocked(string url, int category)
    {
        lock (_gate)
        {
            if (!_blocked.Add(url)) return false;
            if (category == 1) Trackers++; else Ads++;
            Interlocked.Increment(ref s_totalBlocked);
            if (category == 1) Interlocked.Increment(ref s_totalTrackers); else Interlocked.Increment(ref s_totalAds);
            if (!Private) BlockStats.Add(category == 1); // private tabs leave nothing behind, not even a count
            return true;
        }
    }

    public void CountPopup() { lock (_gate) Popups++; }

    public void ResetBlocked()
    {
        lock (_gate) { _blocked.Clear(); Ads = Trackers = Popups = 0; }
    }

    private static int s_totalBlocked, s_totalAds, s_totalTrackers;
    public static int TotalAds => s_totalAds;
    public static int TotalTrackers => s_totalTrackers;

    public bool IsStartPage => Url.StartsWith("https://" + PageAssets.Host + "/newtab", StringComparison.Ordinal) || Url.Length == 0;
    public bool IsInternal => Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host == PageAssets.Host;
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";

    /// <summary>Takes a small picture of the page for the tab grid.</summary>
    public void TakePicture()
    {
        var v = View;
        if (v is null || v.Width == 0 || v.Height == 0) return;
        try
        {
            const float scale = 0.35f;
            var bmp = Bitmap.CreateBitmap((int)(v.Width * scale), (int)(v.Height * scale), Bitmap.Config.Rgb565!)!;
            using var canvas = new Canvas(bmp);
            canvas.Scale(scale, scale);
            canvas.Translate(-v.ScrollX, -v.ScrollY);
            v.Draw(canvas);
            Picture?.Recycle();
            Picture = bmp;
        }
        catch { /* no picture this time */ }
    }

    /// <summary>Lets the page go (saving where it was): it takes no memory until shown again.</summary>
    public void Sleep()
    {
        if (View is not { } v) return;
        TakePicture();
        var state = new Bundle();
        try { v.SaveState(state); Saved = state; } catch { Saved = null; }
        (v.Parent as Android.Views.ViewGroup)?.RemoveView(v);
        try { v.StopLoading(); v.Destroy(); } catch { }
        View = null;
    }
}

/// <summary>The private side: its own engine profile (cookies, storage, cache), deleted when the last private tab closes.</summary>
public static class PrivateProfile
{
    public const string Name = "vireo-private";
    public static bool Supported => WebViewFeature.IsFeatureSupported(WebViewFeature.MultiProfile);

    public static void Use(AWebView view)
    {
        if (Supported) WebViewCompat.SetProfile(view, Name);
    }

    /// <summary>Everything the private tabs kept (cookies, storage, cache, history in the engine) goes.</summary>
    public static void Forget()
    {
        if (!Supported) return;
        try
        {
            var store = IProfileStore.Instance;
            if (store.AllProfileNames.Contains(Name)) store.DeleteProfile(Name);
        }
        catch (Exception e) { Crash.Log("forgetting the private profile", e); }
    }
}
