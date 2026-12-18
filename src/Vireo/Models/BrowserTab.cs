using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Vireo.Media;
using Vireo.Services;
using Microsoft.Web.WebView2.Wpf;

namespace Vireo.Models;

/// <summary>What a page records: the microphone, the camera, the screen (or a window or tab of it).</summary>
[Flags]
public enum CaptureKind { None = 0, Microphone = 1, Camera = 2, Screen = 4 }

/// <summary>One tab: what the person sees, plus the page behind it while it is alive.</summary>
public sealed class BrowserTab : INotifyPropertyChanged
{
    private string _title = "";
    private string _url = "";
    private ImageSource? _favicon;
    private bool _isLoading;
    private bool _isPlayingAudio;
    private TabLife _life = TabLife.Background;
    private bool _canGoBack;
    private bool _canGoForward;

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>The page. Null once the tab has been freed to save memory.</summary>
    public Vireo.Host.PageView? View { get; set; }

    /// <summary>When the tab was last shown; used to decide how long it has been hidden.</summary>
    public DateTime? HiddenSince { get; set; } = DateTime.UtcNow;

    /// <summary>The browser's own start page: no address to show and nothing to restore.</summary>
    public bool IsStartPage { get; set; }

    public bool IsPinned { get; set; }

    // Where you were in the page (Assets/memory.js reports it; the session keeps it, see MainWindow.Memory).
    /// <summary>The address the scroll and video numbers belong to.</summary>
    public string MemUrl { get; set; } = "";
    public double ScrollY { get; set; }
    public double VideoTime { get; set; }
    public bool VideoPlaying { get; set; }
    /// <summary>The page should be put back where it was (scroll, video time) once it has loaded: set by a restore, or when a freed tab wakes.</summary>
    public bool RestorePending { get; set; }
    /// <summary>Back and Forward kept by Vireo, so they survive the tab's sleep and a restart (Services/NavTrail).</summary>
    public NavTrail Trail { get; } = new();
    /// <summary>When Vireo itself last sent the tab somewhere (Environment.TickCount64), for how a page was reached.</summary>
    public long OwnNavigationAt { get; set; }
    /// <summary>The one address of Vireo's own pages Vireo is opening in this tab now (used once): only that one may open.</summary>
    public string? OwnPageTarget { get; set; }
    /// <summary>How the page being opened was reached, for the history's timeline: "you", "link", "back" or "reload".</summary>
    public string How { get; set; } = "you";
    /// <summary>When the tab was last shown (the memory saver frees the longest-unseen tabs first).</summary>
    public DateTime LastShown { get; set; } = DateTime.UtcNow;
    /// <summary>How many times the tab was brought on screen: how often you come back to it (Services/TabSleepPolicy).</summary>
    public int ShownCount { get; set; }
    /// <summary>Freed because Windows ran low on memory (said in Settings and the menu); cleared when it is shown again.</summary>
    public bool FreedForMemory { get; set; }

    /// <summary>The plain-http address we swapped for https, in case the secure one cannot be reached.</summary>
    public string? UpgradedFrom { get; set; }

    /// <summary>
    /// A page Vireo drew itself in place of a site (the "not available securely" page) stands in for this address: the address
    /// box shows it, so it can be read and changed, and the tab is remembered at it.
    /// </summary>
    public string? StandsInFor { get; set; }
    /// <summary>The token Vireo's error page standing in now carries: only that page's buttons are heard.</summary>
    public string? StandInToken { get; set; }
    /// <summary>What the error page standing in now is about.</summary>
    internal ErrorKind StandInKind { get; set; }
    /// <summary>The address the tab's page is going to (from the latest start of a navigation, redirects included).</summary>
    internal string? Opening { get; set; }

    // Videos and audio found on the current page.
    /// <summary>The tab was opened by a page (a pop-up or a link opening a new tab), so it loads by itself and the page, not the address bar, gets the keyboard.</summary>
    public bool OpenedByPage { get; set; }
    /// <summary>The tab whose page opened this one (a link to a new tab, a pop-up, Ctrl or middle click): it sits beside it.</summary>
    public BrowserTab? OpenedFrom { get; set; }
    /// <summary>The group the tab is in (null: none). Its tabs stand together in the row (see TabGroup.Together).</summary>
    public TabGroup? Group { get; set; }
    /// <summary>When this tab's page process last crashed (a second crash soon after is not reloaded automatically).</summary>
    public DateTime LastCrash { get; set; } = DateTime.MinValue;
    // What the page was stopped from doing (shown on the shield, counted by the self-test)
    public DateTime DialogWindowStart { get; set; } = DateTime.MinValue;
    public int DialogCount { get; set; }
    public int DialogsSuppressed { get; set; }
    public int NotificationsRefused { get; set; }
    public List<DetectedMedia> Media { get; } = [];
    /// <summary>Addresses of the pieces of streams already listed: a player loading them is not a new video.</summary>
    public HashSet<string> ChildKeys { get; } = [];
    /// <summary>Addresses of frames inside the page: one of them may be the page a stream really belongs to (kept to a few dozen).</summary>
    public HashSet<string> FrameUrls { get; } = new(StringComparer.OrdinalIgnoreCase);
    public const int MaxFrameUrls = 40;
    public const int MaxRememberedReferers = 200;

    public void AddFrameUrl(string url)
    {
        lock (FrameUrls) { if (FrameUrls.Count < MaxFrameUrls) FrameUrls.Add(url); }
    }

    /// <summary>Remembers who asked for an address, but only for addresses that look like media: a page makes hundreds of other requests.</summary>
    public void RememberReferer(string uri, string referer)
    {
        if (!Vireo.Media.MediaClassifier.LooksLikeMediaUrl(uri)) return;
        if (RequestReferers.Count >= MaxRememberedReferers) RequestReferers.Clear();
        RequestReferers[uri] = referer;
    }
    public List<Microsoft.Web.WebView2.Core.CoreWebView2Frame> Frames { get; } = [];
    public System.Collections.Concurrent.ConcurrentDictionary<string, string> RequestReferers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public event Action? MediaChanged;
    public void RaiseMediaChanged() => MediaChanged?.Invoke();
    /// <summary>How many answers on this page have been looked inside (for playlists without a telling address); capped so a busy page costs little.</summary>
    public int Sniffs;
    public const int MaxSniffs = 250;

    /// <summary>Addresses the page's own &lt;video&gt;/&lt;audio&gt; elements asked for: whatever their answer says about itself, they are media.</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, byte> MediaElementRequests { get; } = new(StringComparer.Ordinal);

    /// <summary>The page's preview picture (og:image), shown for a found video that has no poster of its own.</summary>
    public string? PageImage { get; set; }

    /// <summary>The window the tab is in now (a tab can be dragged to another window).</summary>
    public MainWindow? Owner { get; set; }
    /// <summary>Its blocks count toward the start page's week (not in a private window).</summary>
    public bool CountsDays { get; init; } = true;

    public void ClearMedia()
    {
        Sniffs = 0;
        MediaElementRequests.Clear();
        PageImage = null;
        lock (FrameUrls) FrameUrls.Clear();
        lock (Frames) Frames.Clear();
        RequestReferers.Clear();
        if (Media.Count == 0 && ChildKeys.Count == 0) return;
        Media.Clear();
        ChildKeys.Clear();
        MediaChanged?.Invoke();
    }

    // What blocking stopped on the current page.
    /// <summary>The YouTube ads script this tab's page engine has (null: none), and its id to remove it.</summary>
    internal string? YouTubeAdsText;
    internal string? YouTubeAdsScript;

    public int Blocked { get; private set; }
    public int BlockedAds { get; private set; }
    public int BlockedTrackers { get; private set; }
    public Dictionary<string, int> BlockedHosts { get; } = [];

    /// <summary>Everything stopped since Vireo started, in all tabs (shown on the start page).</summary>
    public static long TotalAds, TotalTrackers;

    private readonly HashSet<string> _blockedUrls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _blockedTimes = new(StringComparer.Ordinal);

    /// <summary>How many times this address (without its query) has now been blocked on this page, counting this time.</summary>
    public int BlockedAgain(string url)
    {
        var q = url.IndexOf('?');
        var key = q > 0 ? url[..q] : url;
        var n = _blockedTimes.GetValueOrDefault(key) + 1;
        if (n > 1 || _blockedTimes.Count < 20_000) _blockedTimes[key] = n;
        return n;
    }

    /// <summary>
    /// Counts a blocked request once per address (without its query): an ad script that retries a blocked request in a loop,
    /// often with a new cache-busting query each time, is one blocked item, not thousands. True when the count changed.
    /// </summary>
    public bool CountBlocked(string url, string host, int category)
    {
        var q = url.IndexOf('?');
        var key = q > 0 ? url[..q] : url;
        if (_blockedUrls.Contains(key)) return false;
        if (_blockedUrls.Count < 20_000) _blockedUrls.Add(key);
        Blocked++;
        if (category == 1) { BlockedTrackers++; Interlocked.Increment(ref TotalTrackers); } else { BlockedAds++; Interlocked.Increment(ref TotalAds); }
        if (CountsDays) Services.BlockDays.Add(tracker: category == 1);
        BlockedHosts[host] = BlockedHosts.GetValueOrDefault(host) + 1;
        return true;
    }

    public void ResetBlocked()
    {
        Blocked = BlockedAds = BlockedTrackers = 0;
        BlockedHosts.Clear();
        _blockedUrls.Clear();
        _blockedTimes.Clear();
    }

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Url { get => _url; set => Set(ref _url, value); }
    /// <summary>A small picture of the page (a JPEG data address) for the start page's "Jump back in"; kept while it sleeps.</summary>
    public string? Picture { get; set; }

    /// <summary>The page is an article (the reader button shows), and the article the reader was opened with.</summary>
    public bool Readable { get; set; }
    /// <summary>The page is built to work as an app (a web app manifest that asks for its own window): Vireo offers to install it.</summary>
    public bool Installable { get; set; }
    /// <summary>The page just asked for its own picture-in-picture window, and the size it asked for (capture.js).</summary>
    internal (DateTime At, double Width, double Height)? PipAsked { get; set; }
    public string? ReaderArticle { get; set; }
    public ImageSource? Favicon { get => _favicon; set => Set(ref _favicon, value); }
    public bool IsLoading { get => _isLoading; set => Set(ref _isLoading, value); }
    public bool IsPlayingAudio
    {
        get => _isPlayingAudio;
        set { if (_isPlayingAudio && !value) AudioStoppedAt = DateTime.UtcNow; Set(ref _isPlayingAudio, value); }
    }

    private bool _isMuted;
    /// <summary>The tab's sound is off (CoreWebView2.IsMuted; the speaker on the tab shows it crossed out).</summary>
    public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    /// <summary>The tab was muted because its site is muted ("Mute site"): it is unmuted again when it leaves that site.</summary>
    public bool MutedBySite { get; set; }
    /// <summary>The site the tab's sound was last decided for ("Mute site" is applied on arriving at a site, not on every address).</summary>
    internal string? SoundSiteKey { get; set; }
    internal bool SoundWatched { get; set; }
    /// <summary>Frames that reported recording (told to stop with the page; forgotten when they go).</summary>
    internal HashSet<object> CaptureFrames { get; } = [];

    // The page is using the microphone, the camera or the screen now (Assets/capture.js tells, per frame).
    private CaptureKind _capture;
    private readonly Dictionary<object, CaptureKind> _captureByFrame = [];
    /// <summary>What the page records now (microphone, camera, screen), all its frames together.</summary>
    public CaptureKind Capturing { get => _capture; private set => Set(ref _capture, value); }

    /// <summary>One frame (null: the page itself) says what it records now.</summary>
    public void SetCapture(object? frame, CaptureKind what)
    {
        var key = frame ?? this;
        if (what == CaptureKind.None) _captureByFrame.Remove(key); else _captureByFrame[key] = what;
        Capturing = _captureByFrame.Values.Aggregate(CaptureKind.None, (a, b) => a | b);
        if (Capturing != CaptureKind.None) InCall = true;
    }

    /// <summary>The page went away (a new page, a crash, the tab asleep): nothing is recorded any more.</summary>
    public void ClearCapture(object? frame = null)
    {
        if (frame is null) _captureByFrame.Clear(); else _captureByFrame.Remove(frame);
        Capturing = _captureByFrame.Values.Aggregate(CaptureKind.None, (a, b) => a | b);
    }

    /// <summary>When the tab last went quiet. A playlist goes quiet for a few seconds between songs: not a reason to sleep.</summary>
    public DateTime AudioStoppedAt { get; set; } = DateTime.MinValue;
    public static readonly TimeSpan QuietGrace = TimeSpan.FromMinutes(2);
    private bool PlayedLately => IsPlayingAudio || DateTime.UtcNow - AudioStoppedAt < QuietGrace;
    public TabLife Life { get => _life; set => Set(ref _life, value); }
    public bool CanGoBack { get => _canGoBack; set => Set(ref _canGoBack, value); }

    /// <summary>The engine's number for the latest navigation that began in this tab.</summary>
    public ulong LastNavigationId { get; set; }

    /// <summary>The window settings its page was made with (scripts, look): a start page kept for later must match them.</summary>
    public string MadeWith { get; set; } = "";
    public bool CanGoForward { get => _canGoForward; set => Set(ref _canGoForward, value); }

    public string DisplayTitle => !string.IsNullOrWhiteSpace(Title) ? Title : IsStartPage || string.IsNullOrEmpty(Url) ? "New tab"
        : Uri.TryCreate(Url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? MainWindow.SiteName(u) : Url;

    /// <summary>The page asked for the camera or microphone and was not refused (a call): never put to sleep behind your back.</summary>
    public bool InCall { get; set; }
    /// <summary>What the page itself said its sound is, for Apps' Now playing (Services/NowPlayingRules.cs), and when; null
    /// until asked, and again for each new page.</summary>
    public NowPlayingRules.Sound? SoundKind { get; set; }
    public DateTime SoundKindAt { get; set; }
    /// <summary>What the playing page last said it plays (title, artist, picture), asked now and then for the start page.</summary>
    public (string Title, string Artist, string Art, string Url) PageMedia { get; set; }
    public DateTime PageMediaAt { get; set; }
    public bool PageMediaAsking { get; set; }
    /// <summary>Downloads the engine itself is running for this page (blob: and data: files Vireo leaves to it).</summary>
    public int EngineDownloads { get; set; }

    public TabFacts Facts => new(PlayedLately, IsLoading, HasAddress: !IsStartPage && !string.IsNullOrEmpty(Url) && Url != "about:blank", IsPinned);

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(Title) or nameof(Url)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayTitle)));
    }
}
