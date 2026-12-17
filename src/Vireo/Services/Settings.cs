using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vireo.Services;

public enum TabSide { Top, Bottom, Left, Right }

public enum TrackingLevel { Off, Basic, Balanced, Strict }

/// <summary>Everything the person can change. Saved to settings.json in the profile folder.</summary>
public sealed record PinnedSite(string Title, string Url);

public sealed class Settings
{
    // Tabs
    public TabSide TabSide { get; set; } = TabSide.Top;
    public bool VerticalCollapsed { get; set; }
    /// <summary>How wide the side tab list is (CSS pixels, 200 to 380), when the tabs are on the left or right.</summary>
    public int SideTabsWidth { get; set; } = 248;
    /// <summary>Vireo asked once whether to keep its tray icons next to the clock.</summary>
    public bool TrayKeepAsked { get; set; }
    /// <summary>The person chose to keep Vireo's tray icons next to the clock (from the notification or a tray menu).</summary>
    public bool TrayKeepInView { get; set; }
    /// <summary>
    /// Tray icons (ids) Vireo has already put next to the clock: each only once, so that moving one back into the ^ in
    /// Windows' settings stays that way.
    /// </summary>
    public List<string> TrayPromoted { get; set; } = [];
    /// <summary>Extensions whose button is not shown next to the address bar (unpinned in the Extensions panel).</summary>
    public List<string> ExtensionsUnpinned { get; set; } = [];
    /// <summary>The Extensions panel shows ids, Reload and the folder on each row.</summary>
    public bool ExtensionsDeveloper { get; set; }
    /// <summary>How the start page looks and what is on it (Customize on the page).</summary>
    public StartLook StartPage { get; set; } = new();
    /// <summary>The top bar folds away while you are in the page and comes back at the window's top edge (Zen's tab mode).</summary>
    public bool HideTopBar { get; set; }
    /// <summary>The same for app windows, where it is on unless turned off.</summary>
    public bool HideTopBarInApps { get; set; } = true;
    /// <summary>Off: no scrollbars in pages or in Vireo (the wheel and touch still scroll).</summary>
    public bool ShowScrollbars { get; set; }

    // Memory
    public bool SleepHiddenTabs { get; set; } = true;
    /// <summary>Phone: videos and music keep playing when their tab is left, the tab screen is open or Vireo is in the
    /// background (with a notification to pause or stop). Off: they pause as soon as you leave them.</summary>
    public bool BackgroundPlay { get; set; } = true;
    /// <summary>Before 1.4's smarter sleeping (fixed times; zero meant automatic). Kept so older settings still read.</summary>
    public int SleepAfterSeconds { get; set; }
    public int FreeAfterMinutes { get; set; }
    /// <summary>Tab sleeping (Services/TabSleepPolicy): "auto" pauses tabs by how much they are used and frees them only when
    /// Windows runs low; "more" saves more memory; "off" frees tabs only when Windows is nearly out.</summary>
    public string TabSleep { get; set; } = "auto";
    /// <summary>Sites never put to sleep, whatever happens (host names without "www."): mail, chat, music.</summary>
    public List<string> KeepAwakeSites { get; set; } = [];

    // Blocking and privacy
    /// <summary>Translate page has been explained once (it sends the address to Google Translate).</summary>
    public bool TranslateAsked { get; set; }
    /// <summary>The bookmarks bar: "off", "always", or "start" (only on the start page).</summary>
    public string BookmarksBar { get; set; } = "start";
    public bool BlockAds { get; set; } = true;
    public bool BlockPopups { get; set; } = true;
    /// <summary>Also load EasyList and EasyPrivacy (downloaded and refreshed in the background).</summary>
    public bool UseCommunityLists { get; set; } = true;
    public DateTime? ListsUpdatedAt { get; set; }
    public List<string> AdAllowSites { get; set; } = [];
    public TrackingLevel Tracking { get; set; } = TrackingLevel.Balanced;
    public bool HttpsOnly { get; set; }
    public bool StripTrackingParams { get; set; } = true;
    public bool BlockWebRtcLeak { get; set; }
    public bool ClearDataOnExit { get; set; }

    // Downloads
    /// <summary>Connections per download; 0 is automatic (see AutoConnectionsUpTo).</summary>
    public int DownloadConnections { get; set; }
    /// <summary>The most an automatic download uses, when a server rewards more connections.</summary>
    public const int AutoConnectionsUpTo = 16;
    public int MaxActiveDownloads { get; set; } = 3;
    /// <summary>Kilobytes per second shared by all downloads; 0 means no limit.</summary>
    public int SpeedLimitKBps { get; set; }
    public string DownloadFolder { get; set; } = "";
    /// <summary>The Downloads window's place: "x,y,w,h,max" (empty: centred on the screen).</summary>
    public string DownloadsWindowPlace { get; set; } = "";
    /// <summary>When the Downloads window opens by itself as a download starts: "never", "big" (500 MB and up, every torrent), "always".</summary>
    public string DownloadsWindowOpen { get; set; } = "big";
    /// <summary>Magnet links and .torrent files open in Vireo Downloads (off: they are left to other apps).</summary>
    public bool Torrents { get; set; } = true;
    /// <summary>How long a finished torrent shares: "even" (until it has given back as much as it took, 1.0), "two" (2.0),
    /// "hours" (two hours), "none". ("hour" from before is read as "hours".)</summary>
    public string TorrentShare { get; set; } = "even";
    /// <summary>The most torrents upload, in kilobytes per second; 0 means no limit.</summary>
    public int TorrentUploadKBps { get; set; } = 1024;
    /// <summary>No sharing while Windows says the connection is metered (phone hotspots, capped Wi-Fi).</summary>
    public bool TorrentNotOnMetered { get; set; } = true;
    /// <summary>The port torrents listen on; 0 lets Windows pick one.</summary>
    public int TorrentPort { get; set; }
    /// <summary>Where a private window's downloads go: "" until asked (at the first private download), "same" for
    /// <see cref="DownloadFolder"/>, or a folder of its own. Only the place is kept, never what was saved there.</summary>
    public string PrivateDownloadFolder { get; set; } = "";
    /// <summary>Closing Vireo while downloads run: "ask", "background" (keep downloading, browser closed) or "stop".</summary>
    public string CloseWithDownloads { get; set; } = "ask";
    /// <summary>Closing the last browser window: "free" (the windows close and give their memory back; Vireo stays in the
    /// notification area, the Apps popup and downloads carry on), "tray" (nothing closes: Vireo hides in the notification area
    /// and music carries on) or "quit". See CloseRules.</summary>
    public string CloseAction { get; set; } = "free";
    /// <summary>Something is playing as the browser closes (with "free"): "ask", "keep" (it keeps playing, the window hides) or "close".</summary>
    public string PlayingWhenClosing { get; set; } = "ask";
    /// <summary>Closing the Apps popup: "free" (its memory goes back) or "ready" (it stays ready and opens at once).</summary>
    public string AppsCloseAction { get; set; } = "free";
    /// <summary>Now playing in Apps: "island" (a small glass pill that opens into the player when the pointer rests on it) or
    /// "open" (no pill: the full player always sits above the apps).</summary>
    public string AppsNowPlaying { get; set; } = "island";
    /// <summary>The Now playing player's style in Apps (Services/NowPlayingStyles): "F" (glass, the default) or another of the seven.</summary>
    public string AppsNowPlayingStyle { get; set; } = NowPlayingStyles.Default;
    /// <summary>At sign-in (Start with Windows) the Apps popup is made ready in the background, so it opens at once.</summary>
    public bool KeepAppsReadyAtSignIn { get; set; }
    /// <summary>Alt+G (Apps) and Alt+M (mini mode) anywhere in Windows.</summary>
    public bool GlobalShortcuts { get; set; } = true;
    /// <summary>The "Vireo is still running in the tray" note has been shown once.</summary>
    public bool CloseToTrayHintShown { get; set; }
    /// <summary>Download new versions in the background and install them when Vireo closes.</summary>
    public bool AutoUpdate { get; set; } = true;

    // Download manager
    /// <summary>
    /// The person uses Vireo as their download manager: the downloader keeps its icon in the notification area, stays when
    /// the browser closes, and says when downloads finish. (Starting with Windows is Windows' own Run entry, see AutoStart.)
    /// </summary>
    public bool DownloadManager { get; set; }
    /// <summary>Offer to download a link to a file copied in another program. Read on this computer only, never kept.</summary>
    public bool WatchClipboard { get; set; }

    /// <summary>
    /// A link from another program with two or more profiles and no site rule: "ask" (a small chooser, once per site if
    /// told to remember), "last" (the profile used last), or a profile's id (always that one).
    /// </summary>
    public string LinkProfile { get; set; } = "ask";

    /// <summary>The profile Apps showed last (Apps shows one profile's apps at a time).</summary>
    public string AppsProfile { get; set; } = "";
    /// <summary>Put downloads in Video, Music, Documents, ... folders inside the download folder.</summary>
    public bool SortByType { get; set; }
    /// <summary>Android: downloads wait while the phone is on mobile data, and carry on on Wi-Fi.</summary>
    public bool WifiOnly { get; set; }
    /// <summary>Android: cookie notices ("accept all?") hidden by the EasyList Cookie list.</summary>
    public bool HideCookieNotices { get; set; } = true;
    /// <summary>Android: other nags hidden too (app banners, newsletter pop-ups, chat bubbles: Fanboy's Annoyance list).</summary>
    public bool HideAnnoyances { get; set; }
    /// <summary>Android: pages without a dark look of their own are darkened.</summary>
    public bool DarkPages { get; set; }
    /// <summary>The phone app's own look: "system" (follow the phone), "light" or "dark".</summary>
    public string Look { get; set; } = "system";
    /// <summary>The colour theme: "vireo" (teal, the default) or "windows" (Windows' accent colour, Mica and greys; from Spectra).</summary>
    public string ColorTheme { get; set; } = "vireo";
    /// <summary>What the phone app shows when it opens: "last" (the tab you were on) or "new" (a new tab in front, the others kept).</summary>
    public string OpenWith { get; set; } = "last";
    /// <summary>Android: text size of pages, in percent.</summary>
    public int TextZoom { get; set; } = 100;
    /// <summary>When paused downloads start by themselves (see Schedule); null when nothing is scheduled.</summary>
    public DateTime? ScheduledStart { get; set; }
    /// <summary>The "Vireo Downloads stays here" message has been shown once.</summary>
    public bool TrayHintShown { get; set; }
    /// <summary>Desktop: the "Press Ctrl+K" note has been shown once.</summary>
    public bool PaletteHintShown { get; set; }
    /// <summary>Phone: Shred (every site's cookies, storage and cache) each time Vireo closes.</summary>
    public bool ShredOnExit { get; set; }
    /// <summary>How the tabs go when shredded: splash, ribbons, button, slash or crosscut.</summary>
    public string ShredMotion { get; set; } = "splash";
    /// <summary>The version whose "What's new" has been shown (or was installed fresh, with nothing to tell).</summary>
    public string WhatsNewSeen { get; set; } = "";
    /// <summary>The version (major.minor) whose What's new page was shown last.</summary>
    public string WhatsNewPageSeen { get; set; } = "";

    // Welcome
    /// <summary>The welcome this person has seen (0: none yet); a new welcome for an update raises the number.</summary>
    public int WelcomeSeen { get; set; }
    /// <summary>Phone only: which one-time changes of the phone's defaults have been made (1: player download buttons off).</summary>
    public int PhoneDefaults { get; set; }
    /// <summary>Phone: how many times the "pull the bar up" note was shown (99 once the gesture was used or the note dismissed).</summary>
    public int GestureHint { get; set; }
    /// <summary>No settings file existed: this is a first start (not someone updating).</summary>
    [JsonIgnore] public bool IsNew { get; private set; }

    // Buttons drawn on videos and audio in pages
    /// <summary>
    /// The Download button over videos and audio on pages: off unless turned on (Settings, Downloads; or the media panel).
    /// A new name in 1.3.0, so the button starts off for everyone once (1.2.0 saved it as on for everybody).
    /// </summary>
    public bool PageDownloadButtons { get; set; }
    /// <summary>"hover" shows the button when you move over a video; "always" keeps it visible.</summary>
    public string DownloadButtonMode { get; set; } = "hover";
    public List<string> NoButtonSites { get; set; } = [];
    /// <summary>Sites allowed to start several downloads in a row by themselves.</summary>
    public List<string> AutoDownloadSites { get; set; } = [];

    // Start page
    /// <summary>Sites the person put on the start page themselves; they come first, in this order.</summary>
    public List<PinnedSite> PinnedSites { get; set; } = [];
    /// <summary>Often-visited sites the person took off the start page.</summary>
    public List<string> HiddenSites { get; set; } = [];

    // Search
    /// <summary>Which version of the file this is; lets an older default be replaced once.</summary>
    public int Version { get; set; }
    public string SearchTemplate { get; set; } = UrlInput.DefaultSearch;
    /// <summary>Ask the search engine for ideas while typing. This sends what you type in the address bar to that engine.</summary>
    public bool SearchSuggestions { get; set; } = true;
    /// <summary>"Suggested for now" on the start page (learned on this computer only; off: nothing is shown or learned).</summary>
    public bool SuggestSites { get; set; } = true;
    /// <summary>"Learn from what I open": off pauses learning (what is known stays and can still be suggested).</summary>
    public bool LearnHabits { get; set; } = true;
    /// <summary>How long the History timeline keeps single visits, in days (30, 90 or 365).</summary>
    public int KeepVisitsDays { get; set; } = 90;
    /// <summary>Engines the person added (searched by keyword, or picked as the default).</summary>
    public List<SearchEngine> CustomEngines { get; set; } = [];

    // Starting and remembering
    /// <summary>Open the tabs of the last visit when Vireo starts.</summary>
    public bool RestoreTabs { get; set; } = true;
    /// <summary>"Start Vireo with Windows" was decided (turned on once for everyone in 1.3; the person can turn it off).
    /// The switch itself is Windows' Run entry (see AutoStart).</summary>
    public bool StartupDecided { get; set; }
    /// <summary>Starting with Windows, the windows come back minimized to the taskbar (otherwise where they were, behind what you are doing).</summary>
    public bool StartMinimized { get; set; }
    /// <summary>Pages come back where you were: scroll position, and the time a video had reached (also when you reopen it later).</summary>
    public bool RememberPlaces { get; set; } = true;
    /// <summary>Memory saver: above this much memory for pages, the tabs you have not looked at longest are freed first. 0: off.</summary>
    public int MemoryBudgetMB { get; set; }
    /// <summary>"Save memory in mini mode": while the browser is put away (mini mode or the tray) its background tabs sleep. On by default, as GoogleAP did.</summary>
    public bool SaveRamInMini { get; set; } = true;
    /// <summary>Smooth scrolling with the mouse wheel: "off" (the engine's own, the default), "zen" (soft glide) or "quick".</summary>
    public string SmoothScroll { get; set; } = "off";
    /// <summary>The widget's apps and the start page's sites in order of real use (how often and how lately), not your own order.</summary>
    public bool OrderByUse { get; set; }
    /// <summary>The phone said once that translating sends the page's address to the translation service.</summary>
    public bool TranslateNoticeSeen { get; set; }
    /// <summary>The section of Settings last looked at.</summary>
    public string SettingsSection { get; set; } = "";
    /// <summary>The find bar's last search (the find bar opens with it, as in other browsers).</summary>
    public string FindText { get; set; } = "";

    /// <summary>Let the engine's password manager offer to save passwords and fill them in.</summary>
    public bool SavePasswords { get; set; } = true;
    /// <summary>Fill in names, addresses and similar form fields.</summary>
    public bool FillForms { get; set; } = true;

    // Pages
    /// <summary>Zoom chosen for a site (1.0 is not stored). Remembered like other browsers do, per site.</summary>
    public Dictionary<string, double> SiteZoom { get; set; } = [];
    /// <summary>
    /// Zoom chosen in an app window, by app (1.0 is not stored): it stays whichever of the app's sites it is on (a mail app
    /// goes through a sign-in site and back), and is never pushed out by other sites' zooms.
    /// </summary>
    public Dictionary<string, double> AppZoom { get; set; } = [];
    /// <summary>What the person chose for each site: permissions, pop-ups, text size, desktop site (see <see cref="SiteSettings"/>).</summary>
    public Dictionary<string, SitePrefs> Sites { get; set; } = [];
    /// <summary>Keyboard shortcuts the person changed (Settings, Shortcuts): a command's keys, only where they differ from its defaults.</summary>
    public Dictionary<string, string[]> ShortcutKeys { get; set; } = [];
    public const int MaxSiteZooms = 300;

    [JsonIgnore] public string? Path { get; private set; }

    /// <summary>Stop saving to disk. A private window uses the settings but leaves no trace.</summary>
    public void Detach() => Path = null;

    public event Action? Changed;

    /// <summary>
    /// The file's settings. One value of the wrong kind (a hand edit, an older or newer Vireo) costs only that value, not
    /// every setting: it is dropped and the rest are read. Text that is not JSON at all still counts as damaged.
    /// </summary>
    internal static Settings? Parse(string text)
    {
        try { return JsonSerializer.Deserialize(text, SettingsJson.Default.Settings); }
        catch (JsonException first) when (first.Path is { Length: > 2 })
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject obj) throw;
            var path = first.Path;
            for (var tries = 0; tries < 20; tries++)
            {
                // "$.WelcomeSeen" or "$.Sites.x.y": the top-level setting it belongs to goes.
                var name = path![2..].Split('.', '[')[0].Trim('\'', '[', ']');
                if (!obj.Remove(name)) throw;
                try { return obj.Deserialize(SettingsJson.Default.Settings); }
                catch (JsonException next) when (next.Path is { Length: > 2 }) { path = next.Path; }
            }
            throw;
        }
    }

    public static Settings Load(string folder)
    {
        WaitForWrites(); // a save still on its way is read, not the file before it
        var path = System.IO.Path.Combine(folder, "settings.json");
        Settings s;
        var existed = File.Exists(path);
        // A damaged file must never stop the browser from starting; it is kept aside (SafeFile) before the defaults are saved over it.
        s = SafeFile.Read(path, Parse, () => new());
        s.IsNew = !existed;
        s.Path = path;
        if (s.Version < 2)
        {
            // Before version 2 the saved engine was only ever the old default (the setting did nothing), so move to the new default.
            s.SearchTemplate = UrlInput.DefaultSearch;
            s.Version = 2;
        }
        if (s.Version < 3)
        {
            // Automatic connections arrived: 8 was the old default, so whoever still has it gets the new default.
            if (s.DownloadConnections == 8) s.DownloadConnections = 0;
            s.Version = 3;
        }
        if (s.Version < 4)
        {
            // GoogleAP's system arrived: going to mini mode puts the background tabs to sleep (the switch stays in Settings).
            s.SaveRamInMini = true;
            s.Version = 4;
        }
        if (s.Version < 5)
        {
            // Smooth scrolling is off unless chosen (the engine's own scrolling): "zen" was only ever the old default.
            if (s.SmoothScroll == "zen") s.SmoothScroll = "off";
            s.Version = 5;
        }
        if (s.Version < 6)
        {
            // The bubble became a splash in 1.3: whoever had it keeps it, under its new name.
            if (s.ShredMotion == "bubble") s.ShredMotion = "splash";
            s.Version = 6;
        }
        if (s.Version < 7)
        {
            // Tab sleeping became one choice: whoever had switched sleeping off keeps it off.
            if (!s.SleepHiddenTabs) s.TabSleep = "off";
            s.Version = 7;
        }
        if (s.Version < 8)
        {
            // Now playing in Apps settled on Black island, as an Island, by default (1.3's test builds had Glass and let
            // it be always open): once, everyone starts from that; a choice made after this is kept.
            s.AppsNowPlayingStyle = NowPlayingStyles.Default;
            s.AppsNowPlaying = "island";
            s.Version = 8;
        }
        if (s.Version < 9)
        {
            // Recent downloads on the start page became off by default: once, it goes off for everyone; turning it back
            // on in Customize after this is kept.
            s.StartPage ??= new();
            s.StartPage.Off ??= [];
            if (!s.StartPage.Off.Contains("dl")) s.StartPage.Off.Add("dl");
            s.Version = 9;
        }
        if (s.TabSleep is not ("auto" or "more" or "off")) s.TabSleep = "auto";
        s.KeepAwakeSites ??= [];
        if (!s.SearchTemplate.Contains("{0}")) s.SearchTemplate = UrlInput.DefaultSearch;
        s.CustomEngines.RemoveAll(e => e is null || !e.Template.Contains("{0}") || !e.Template.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        s.Sites = s.Sites.Where(kv => kv.Value is not null && kv.Key.Length is > 0 and < 254).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (string.IsNullOrWhiteSpace(s.DownloadFolder))
            // A copy on a data folder of its own (VIREO_DATA: tests) saves beside it, never into the person's own Downloads.
            s.DownloadFolder = Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 } data
                ? System.IO.Path.Combine(data, "Downloads")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        s.DownloadConnections = Math.Clamp(s.DownloadConnections, 0, 32);
        s.MaxActiveDownloads = Math.Clamp(s.MaxActiveDownloads, 1, 10);
#if !ANDROID // keyboard shortcuts are the desktop's (the phone shares this file)
        s.ShortcutKeys = Vireo.Services.Shortcuts.Tidy(s.ShortcutKeys ?? []);
        Vireo.Services.Shortcuts.Use(s.ShortcutKeys);
#endif
        return s;
    }

    private static readonly object s_writes = new();
    private static Task s_lastWrite = Task.CompletedTask;
    private long _version;

    /// <summary>
    /// Tells everything that listens, and saves: the settings are put into words here (a snapshot), and written to disk on
    /// a background thread, in order, the newest winning (a burst of changes, like zooming, writes once or twice).
    /// </summary>
    public void Commit()
    {
        Changed?.Invoke();
        if (Path is null) return;
        string json;
        try { json = JsonSerializer.Serialize(this, SettingsJson.Default.Settings); }
        catch { return; /* settings are a convenience; never crash over them */ }
        var path = Path;
        var version = Interlocked.Increment(ref _version);
        lock (s_writes)
            s_lastWrite = s_lastWrite.ContinueWith(_ =>
            {
                if (Interlocked.Read(ref _version) != version) return; // a newer one is queued after this
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    File.WriteAllText(path + ".tmp", json);
                    File.Move(path + ".tmp", path, overwrite: true);
                }
                catch { /* the next change tries again */ }
            }, TaskScheduler.Default);
    }

    /// <summary>
    /// The settings that belong to Vireo as a whole, the same in every profile: the look, keyboard shortcuts, what closing
    /// does, updates, the memory saver, scrolling and the top bar, and the downloader by the clock. Everything else is the
    /// profile's own. (A unit test checks every property is in exactly one of the two lists.)
    /// </summary>
    public static readonly string[] AppWide =
    [
        nameof(Look), nameof(ColorTheme), nameof(ShortcutKeys), nameof(GlobalShortcuts), nameof(AutoUpdate), nameof(WhatsNewSeen), nameof(WhatsNewPageSeen),
        nameof(CloseAction), nameof(PlayingWhenClosing), nameof(AppsCloseAction), nameof(KeepAppsReadyAtSignIn), nameof(CloseToTrayHintShown),
        nameof(TrayHintShown), nameof(CloseWithDownloads), nameof(StartMinimized), nameof(StartupDecided), nameof(SaveRamInMini),
        nameof(WelcomeSeen), nameof(PaletteHintShown), nameof(ShowScrollbars), nameof(HideTopBar), nameof(HideTopBarInApps),
        nameof(SmoothScroll), nameof(DownloadManager), nameof(WatchClipboard), nameof(MemoryBudgetMB), nameof(SleepHiddenTabs),
        nameof(SleepAfterSeconds), nameof(FreeAfterMinutes), nameof(ShredMotion), nameof(LinkProfile), nameof(AppsProfile),
        nameof(TabSleep), nameof(KeepAwakeSites), nameof(AppsNowPlaying), nameof(AppsNowPlayingStyle),
    ];

    /// <summary>Takes the app-wide settings (see <see cref="AppWide"/>) from <paramref name="s"/>.</summary>
    public void TakeAppWideFrom(Settings s)
    {
        Look = s.Look; ColorTheme = s.ColorTheme; ShortcutKeys = new(s.ShortcutKeys); GlobalShortcuts = s.GlobalShortcuts;
        AutoUpdate = s.AutoUpdate; WhatsNewSeen = s.WhatsNewSeen; WhatsNewPageSeen = s.WhatsNewPageSeen; CloseAction = s.CloseAction; PlayingWhenClosing = s.PlayingWhenClosing;
        AppsCloseAction = s.AppsCloseAction; KeepAppsReadyAtSignIn = s.KeepAppsReadyAtSignIn; CloseToTrayHintShown = s.CloseToTrayHintShown;
        TrayHintShown = s.TrayHintShown; CloseWithDownloads = s.CloseWithDownloads; StartMinimized = s.StartMinimized;
        StartupDecided = s.StartupDecided; SaveRamInMini = s.SaveRamInMini; WelcomeSeen = s.WelcomeSeen; PaletteHintShown = s.PaletteHintShown;
        ShowScrollbars = s.ShowScrollbars; HideTopBar = s.HideTopBar; HideTopBarInApps = s.HideTopBarInApps; SmoothScroll = s.SmoothScroll;
        DownloadManager = s.DownloadManager; WatchClipboard = s.WatchClipboard; MemoryBudgetMB = s.MemoryBudgetMB;
        SleepHiddenTabs = s.SleepHiddenTabs; SleepAfterSeconds = s.SleepAfterSeconds; FreeAfterMinutes = s.FreeAfterMinutes;
        ShredMotion = s.ShredMotion; LinkProfile = s.LinkProfile; AppsProfile = s.AppsProfile;
        TabSleep = s.TabSleep; KeepAwakeSites = [.. s.KeepAwakeSites]; AppsNowPlaying = s.AppsNowPlaying; AppsNowPlayingStyle = s.AppsNowPlayingStyle;
    }

    /// <summary>Whether any app-wide setting differs from <paramref name="s"/>'s.</summary>
    public bool DiffersAppWide(Settings s) =>
        Look != s.Look || ColorTheme != s.ColorTheme || GlobalShortcuts != s.GlobalShortcuts || AutoUpdate != s.AutoUpdate
        || WhatsNewSeen != s.WhatsNewSeen || WhatsNewPageSeen != s.WhatsNewPageSeen || CloseAction != s.CloseAction || PlayingWhenClosing != s.PlayingWhenClosing
        || AppsCloseAction != s.AppsCloseAction || KeepAppsReadyAtSignIn != s.KeepAppsReadyAtSignIn || CloseToTrayHintShown != s.CloseToTrayHintShown
        || TrayHintShown != s.TrayHintShown || CloseWithDownloads != s.CloseWithDownloads || StartMinimized != s.StartMinimized
        || StartupDecided != s.StartupDecided || SaveRamInMini != s.SaveRamInMini || WelcomeSeen != s.WelcomeSeen || PaletteHintShown != s.PaletteHintShown
        || ShowScrollbars != s.ShowScrollbars || HideTopBar != s.HideTopBar || HideTopBarInApps != s.HideTopBarInApps || SmoothScroll != s.SmoothScroll
        || DownloadManager != s.DownloadManager || WatchClipboard != s.WatchClipboard || MemoryBudgetMB != s.MemoryBudgetMB
        || SleepHiddenTabs != s.SleepHiddenTabs || SleepAfterSeconds != s.SleepAfterSeconds || FreeAfterMinutes != s.FreeAfterMinutes
        || ShredMotion != s.ShredMotion || LinkProfile != s.LinkProfile || AppsProfile != s.AppsProfile
        || TabSleep != s.TabSleep || !KeepAwakeSites.SequenceEqual(s.KeepAwakeSites) || AppsNowPlaying != s.AppsNowPlaying || AppsNowPlayingStyle != s.AppsNowPlayingStyle
        || ShortcutKeys.Count != s.ShortcutKeys.Count || ShortcutKeys.Any(kv => !s.ShortcutKeys.TryGetValue(kv.Key, out var v) || !v.SequenceEqual(kv.Value));

    /// <summary>Waits for settings still being written (before reading them, and when Vireo closes).</summary>
    public static void WaitForWrites()
    {
        Task last;
        lock (s_writes) last = s_lastWrite;
        try { last.Wait(TimeSpan.FromSeconds(3)); } catch { /* written or not, go on */ }
    }

}

/// <summary>
/// Reads and writes settings.json with code made when Vireo is built, not worked out by reflection each start (that took
/// about a second when the phone app opened). Same file as before: indented, enums as words.
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

/// <summary>
/// The start page's look and parts, as Customize sets them: the background (a picture Vireo draws that follows the time of day,
/// a plain one, or your own picture), how dim it is, and which parts show (clock, greeting, search, shortcuts, Now playing),
/// then the sections in their order, each on or off.
/// </summary>
public sealed class StartLook
{
    public static readonly string[] Backgrounds = ["ridge", "glow", "lines", "plain", "picture"];
    public static readonly string[] Times = ["morning", "day", "evening", "night"];
    public static readonly string[] AllSections = ["jump", "suggest", "cont", "dl", "week"];

    public string Background { get; set; } = "ridge";
    public bool FollowTime { get; set; } = true;
    public string Time { get; set; } = "evening";
    public int Dim { get; set; } = 10;
    public bool Clock { get; set; } = true;
    public bool Clock24 { get; set; } = true;
    public bool Greeting { get; set; } = true;
    public bool Search { get; set; } = true;
    public bool Shortcuts { get; set; } = true;
    /// <summary>"own": the sites you chose; "most": the sites you visit most.</summary>
    public string ShortcutsFrom { get; set; } = "own";
    public bool NowPlaying { get; set; } = true;
    /// <summary>The sections in their order.</summary>
    public List<string> Sections { get; set; } = [.. AllSections];
    /// <summary>The sections switched off (Recent downloads starts off: you turn it on in Customize).</summary>
    public List<string> Off { get; set; } = ["dl"];

    /// <summary>The same, made sound (anything unknown back to its default; every section once, in a known order).</summary>
    public StartLook Clean()
    {
        var order = (Sections ?? []).Where(AllSections.Contains).Distinct().ToList();
        order.AddRange(AllSections.Where(x => !order.Contains(x)));
        return new StartLook
        {
            Background = Backgrounds.Contains(Background) ? Background : "ridge",
            FollowTime = FollowTime,
            Time = Times.Contains(Time) ? Time : "evening",
            Dim = Math.Clamp(Dim, 0, 60),
            Clock = Clock, Clock24 = Clock24, Greeting = Greeting, Search = Search, Shortcuts = Shortcuts,
            ShortcutsFrom = ShortcutsFrom == "most" ? "most" : "own",
            NowPlaying = NowPlaying,
            Sections = order,
            Off = [.. (Off ?? []).Where(AllSections.Contains).Distinct()],
        };
    }
}
