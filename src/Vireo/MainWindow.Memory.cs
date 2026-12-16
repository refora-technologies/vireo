using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Remembering what you were doing (Prism's intelligent session store, made better): where each window was (screen, size,
// maximized, full screen), where you were in each page (scroll, video time), what else was on screen (a side panel, mini
// mode, the widget), and coming back after a crash or a Windows restart, quietly when Windows starts Vireo at sign-in.
public partial class MainWindow
{
    /// <summary>Started by Windows (at sign-in, "--startup", or after an update restart, "--restore"): no welcome, nothing in front of what the person is doing.</summary>
    internal static bool QuietStart { get; set; }
    /// <summary>Starting with Windows with "Start minimized" chosen: the windows come back minimized to the taskbar.</summary>
    internal static bool StartMinimizedNow { get; set; }

    /// <summary>This window's profile's memory of where you were in pages.</summary>
    private PlaceMemory? Places => _private || SelfTesting ? null : Profile.Places; // none in the self-test, as before
    private static bool s_crashChecked;
    /// <summary>The session being brought back was in mini mode (its windows stay out of sight).</summary>
    private static bool s_startMini;
    private static bool s_crashedLastTime;

    /// <summary>A window opened to bring back one of the last session's windows goes where that window was.</summary>
    private WindowPlace? _place;
    /// <summary>The window's last normal rectangle (screen pixels): what a maximized or full-screen window goes back to.</summary>
    private PixelRect? _normalRect;
    /// <summary>Where a window that starts out of sight (mini mode, "Start minimized") belongs: WPF shows such a window at a spot of
    /// its own (Windows' default one) rather than where it was put before showing, so it is put back once (see SettleStartPlace).</summary>
    private PixelRect? _startRect;
    private string _lastShownState = "normal";
    /// <summary>Started minimized (mini mode, or "Start minimized"): how it is shown when it comes back.</summary>
    private WindowState? _unminimizeTo;
    private bool _restoreFullscreen;
    private bool _fullscreenFromPage;
    private bool _visitEnded;

    private void InitMemory()
    {
        if (_private) return;
        SourceInitialized += (_, _) => ApplyRememberedPlace();
        LocationChanged += (_, _) => NoteWindowPlace();
        SizeChanged += (_, _) => NoteWindowPlace();
        StateChanged += (_, _) => { NoteWindowPlace(); ComeOutOfStartMinimized(); };
        Loaded += (_, _) => { if (QuietStart && !IsApp) Native.TuckBehindForeground(Handle); };
    }

    /// <summary>The last session: read once when Vireo starts, then the one saved last (a browser opened again gets its tabs back).</summary>
    private SessionState? LastSession()
    {
        if (Profile.StartSessionRead) return Profile.StartSession;
        Profile.StartSessionRead = true;
        var path = Path.Combine(Profile.Folder, "session.json");
        Profile.StartSession = SessionStore.Load(path, Profile.Vault);
        // Kept among the earlier sessions before anything is saved over it.
        if (!InSelfTest || SessionTest) SessionStore.KeepAtStart(path, Profile.StartSession, Profile.Vault);
        return Profile.StartSession;
    }

    private static bool InSelfTest => SelfTest.TryParse(Environment.GetCommandLineArgs(), out _, out _);

    // ---- Windows: screen, size, state ----

    /// <summary>Before the window is first shown: it goes where it was (or, for a window of the last session, where that window was).</summary>
    private void ApplyRememberedPlace()
    {
        // App windows: the place their app remembered (set by PlaceAppWindow), if any.
        if (InSelfTest || (IsApp && _place is null)) return;
        var place = _place;
        // Shown minimized on purpose ("--widget"), or a window of a session that comes back in mini mode: it stays out of sight.
        // App windows are not part of mini mode: they come back as they were.
        var mini = WindowState == WindowState.Minimized || (!IsApp && place is not null && s_startMini);
        if (place is null && _fill is null && FirstWindowOf(Profile) == this)
        {
            var settings = Profile.Settings;
            var last = LastSession();
            place = last?.Place;
            s_startMini = (last?.Mini == true && settings.RestoreTabs) || StartsInTray(last, settings);
            mini |= s_startMini;
        }
        if (place is null) return;
        var hwnd = Handle;
        var screens = Native.Screens();
        if (hwnd == IntPtr.Zero || screens.Count == 0) return;
        var (rect, _) = WindowMemory.Fit(place, screens);
        // Twice: moving to a screen with another scaling resizes the window as it arrives; the second move is exact.
        Native.MoveWindow(hwnd, rect);
        Native.MoveWindow(hwnd, rect);
        _normalRect = rect;
        var shown = place.State is "maximized" or "fullscreen" ? WindowState.Maximized : WindowState.Normal;
        _restoreFullscreen = place.State == "fullscreen";
        _lastShownState = place.State;
        var want = mini || StartMinimizedNow ? WindowState.Minimized : shown;
        if (want == WindowState.Minimized) { _unminimizeTo = shown; _startRect = rect; }
        WindowState = want;
        // WPF can show the window normal whatever was set this early: the state is made sure of as soon as it is on screen.
        void Ensure(object? s, EventArgs e) { IsVisibleChanged -= Ensure; if (WindowState != want && (want != WindowState.Minimized || _unminimizeTo is not null)) WindowState = want; }
        IsVisibleChanged += Ensure;
    }

    /// <summary>A window started minimized comes back the way it was (maximized, say) the first time it is shown.</summary>
    private void ComeOutOfStartMinimized()
    {
        if (_unminimizeTo is not { } to || WindowState == WindowState.Minimized) return;
        _unminimizeTo = null;
        SettleStartPlace();
        if (to == WindowState.Maximized && WindowState == WindowState.Normal) WindowState = WindowState.Maximized;
        if (_restoreFullscreen) { _restoreFullscreen = false; SetFullscreen(true); }
    }

    /// <summary>
    /// A window that started out of sight goes back where it was remembered: while hidden (put away in mini mode), or once shown
    /// normal again. Until then its place is not noted, so quitting while still in mini mode keeps the remembered place.
    /// </summary>
    internal void SettleStartPlace()
    {
        if (_startRect is not { } r) return;
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || (IsVisible && WindowState == WindowState.Minimized)) return; // still minimized: when it comes back
        _startRect = null;
        if (IsVisible && WindowState != WindowState.Normal) return; // maximized: Windows keeps the normal place itself
        Native.MoveWindow(hwnd, r);
        Native.MoveWindow(hwnd, r);
        _normalRect = r;
    }

    /// <summary>Shown again from minimized (a link, the tray, the widget): back as it was, not merely "normal".</summary>
    internal void UnminimizeAsItWas()
    {
        // Started out of sight (mini mode, "Start minimized"): it comes back as it was, maximized included.
        if (_unminimizeTo is { } to)
        {
            _unminimizeTo = null;
            WindowState = to;
            SettleStartPlace();
            if (_restoreFullscreen) { _restoreFullscreen = false; SetFullscreen(true); }
            return;
        }
        if (WindowState != WindowState.Minimized) return;
        WindowState = _lastShownState is "maximized" or "fullscreen" ? WindowState.Maximized : WindowState.Normal;
    }

    private void NoteWindowPlace()
    {
        var hwnd = Handle;
        if (hwnd == IntPtr.Zero || !IsLoaded) return;
        if (WindowState == WindowState.Normal && !_fullscreen && Native.IsNormalShown(hwnd) && _startRect is null) _normalRect = Native.PixelBounds(hwnd);
        if (WindowState != WindowState.Minimized) _lastShownState = _fullscreen && !_fullscreenFromPage ? "fullscreen" : _fullscreen ? (_beforeFullscreen == WindowState.Maximized ? "maximized" : "normal")
            : WindowState == WindowState.Maximized ? "maximized" : "normal";
    }

    /// <summary>Where this window is now, to be remembered. Null for private windows and before the window exists.</summary>
    internal WindowPlace? CurrentPlace()
    {
        if (_private) return null;
        var hwnd = Handle;
        // Already closed (the session is saved once more as the window goes): where it was when last seen, never "nowhere".
        if (hwnd == IntPtr.Zero) return _lastPlace;
        return _lastPlace = PlaceNow(hwnd) ?? _lastPlace;
    }

    /// <summary>The place last worked out for this window (kept for the save made after it has closed).</summary>
    private WindowPlace? _lastPlace;

    private WindowPlace? PlaceNow(IntPtr hwnd)
    {
        var rect = _normalRect;
        if (rect is null && WindowState == WindowState.Normal && !_fullscreen && Native.IsNormalShown(hwnd)) rect = Native.PixelBounds(hwnd);
        if (rect is null)
        {
            // Never seen normal (it opened maximized): the size WPF would give it back, in this screen's pixels.
            var b = RestoreBounds;
            var s = (Native.ScreenOf(hwnd)?.Dpi ?? 96) / 96.0;
            if (b.IsEmpty || double.IsInfinity(b.Width)) return null;
            rect = new PixelRect((int)(b.X * s), (int)(b.Y * s), (int)(b.Width * s), (int)(b.Height * s));
        }
        var r = rect.Value;
        var screens = Native.Screens();
        if ((WindowState == WindowState.Maximized || _fullscreen) && Native.ScreenOf(hwnd) is { } here) r = WindowMemory.OnScreen(r, here, screens);
        var screen = WindowMemory.ScreenFor(r, screens) ?? Native.ScreenOf(hwnd);
        var state = WindowState == WindowState.Minimized || !IsVisible ? _lastShownState
            : _fullscreen ? (_fullscreenFromPage ? (_beforeFullscreen == WindowState.Maximized ? "maximized" : "normal") : "fullscreen")
            : WindowState == WindowState.Maximized ? "maximized" : "normal";
        return new WindowPlace(r.X, r.Y, r.Width, r.Height, state, screen?.Name, screen?.Bounds.ToArray(), screen?.Dpi ?? 96);
    }

    /// <summary>What else was on screen: the side panel that was open (it opens again).</summary>
    private WindowLook? CurrentLook() => _drawerOpen && _panelTitle is "Downloads" or "History" or "Bookmarks" or "Media" or "Extensions" ? new WindowLook(_panelTitle) : null;

    private void RestoreLook(WindowLook? look)
    {
        switch (look?.Panel)
        {
            case "Downloads": ShowDownloads(); break;
            case "History": ShowHistory(); break;
            case "Bookmarks": ShowBookmarks(); break;
            case "Media": ShowMedia(); break;
            case "Extensions": ShowExtensions(); break;
        }
    }

    /// <summary>
    /// Once the first window has brought the session back: Windows' restart registration, Start with Windows, and what else was
    /// on screen (mini mode, the widget).
    /// </summary>
    private void AfterRestore(SessionState? last)
    {
        Profile.StartSessionRead = false; // a browser opened again later in this run (from the downloader, say) reads the session afresh
        RegisterWithRestartManager();
        DecideStartWithWindows();
        var mini = last?.Mini == true && _settings.RestoreTabs;
        // In the tray when Windows restarted (or signed out): back in the tray, quietly, with its icon; the icon brings back
        // what was on screen before (mini mode or the browser).
        if (StartsInTray(last, _settings))
            HideToTray(mini ? TrayRestore.Widget : CloseRules.Restore(false, Controls.PrismWidget.KeepBoth && Controls.PrismWidget.WasVisible), quiet: true);
        else if (mini) Park(animate: false);
        // In browser mode the widget comes back only when it is pinned to stay with the browser and was showing when Vireo
        // closed (in mini mode it is always there).
        else if (Controls.PrismWidget.KeepBoth && Controls.PrismWidget.WasVisible) Controls.PrismWidget.ShowWidget(quiet: true);
    }

    /// <summary>Vireo was in the tray when it last ended and Windows is starting it (sign-in, restart): it starts in the tray.</summary>
    private static bool StartsInTray(SessionState? last, Settings settings) => last?.Tray == true && QuietStart && CloseRules.ToTray(settings.CloseAction);

    /// <summary>A window that was in full screen (F11) comes back in full screen (not one a video made full screen).</summary>
    private void ApplyStartFullscreen()
    {
        if (!_restoreFullscreen || WindowState == WindowState.Minimized || !IsVisible) return;
        _restoreFullscreen = false;
        SetFullscreen(true);
    }

    // ---- Where you were in each page ----

    private static string? s_memoryScript;
    private static string MemoryScript => s_memoryScript ??= ReadMemoryScript();
    private static string ReadMemoryScript()
    {
        try { return File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "memory.js")); } catch { return ""; }
    }

    /// <summary>Every page of a normal window reports where you are in it (never in a private window).</summary>
    private void AttachMemory(BrowserTab tab, CoreWebView2 core)
    {
        if (_private || MemoryScript.Length == 0) return;
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(MemoryScript);
        core.NavigationCompleted += (_, e) => { if (e.IsSuccess) (tab.Owner ?? this).OnPageLoadedForMemory(tab, core, newDocument: true); };
        // A page that changes its address without loading a new one (YouTube going from video to video): that video's place too.
        core.SourceChanged += (_, e) => { if (!e.IsNewDocument) _ = Task.Delay(1500).ContinueWith(_ => Dispatcher.BeginInvoke(() => (tab.Owner ?? this).OnPageLoadedForMemory(tab, core, newDocument: false))); };
    }

    private static bool SameAddress(string a, string b) => a.Length > 0 && b.Length > 0 && PlaceMemory.Key(a) == PlaceMemory.Key(b);

    private void OnPageLoadedForMemory(BrowserTab tab, CoreWebView2 core, bool newDocument)
    {
        if (_private || !_settings.RememberPlaces) return;
        string source;
        try { source = core.Source; } catch { return; } // the tab closed meanwhile
        // A tab brought back from the last session (or woken after being freed): where it was, paused (media never starts by itself).
        if (newDocument && tab.RestorePending && SameAddress(tab.MemUrl, source))
        {
            tab.RestorePending = false;
            if (tab.ScrollY > 0 || tab.VideoTime > 0) PostRestore(core, source, tab.ScrollY, tab.VideoTime, force: true);
            return;
        }
        if (newDocument) tab.RestorePending = false;
        // A video or an article seen before: carry on from there (the page's own resume, if it has one, wins).
        if (Places?.Find(source) is { } place) PostRestore(core, source, place.Article ? place.Scroll : 0, place.Video, force: false);
    }

    private static void PostRestore(CoreWebView2 core, string url, double scroll, double video, bool force)
    {
        var json = JsonSerializer.Serialize(new { t = "mem-restore", u = url, y = scroll, v = video, p = false, hold = force, force });
        try { core.PostWebMessageAsJson(json); } catch { /* the page went away */ }
    }

    /// <summary>The page says where you are in it (Assets/memory.js).</summary>
    private void OnMemMessage(BrowserTab tab, JsonElement root)
    {
        if (_private || tab.RestorePending) return; // until the page is put back, what it says is only where it starts
        var url = root.TryGetProperty("u", out var u) ? u.GetString() ?? "" : "";
        if (!SessionStore.Restorable(url) || !SameAddress(url, tab.Url.Length > 0 ? tab.Url : url)) return;
        static double Num(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
        tab.MemUrl = url;
        tab.ScrollY = Math.Max(0, Num(root, "y"));
        tab.VideoTime = Math.Max(0, Num(root, "v"));
        tab.VideoPlaying = root.TryGetProperty("p", out var p) && p.ValueKind == JsonValueKind.True;
        if (_settings.RememberPlaces) Places?.Note(url, tab.DisplayTitle, tab.ScrollY, tab.VideoTime, Num(root, "d"), tab.Readable);
    }

    /// <summary>What to remember of a tab: its page and, while it is still on that page, where you were in it.</summary>
    private SessionTab TabMemory(BrowserTab t)
    {
        var here = _settings.RememberPlaces && SameAddress(t.MemUrl, t.Url);
        // When it was last looked at (changes only on switching tabs, so the session is not written again for it).
        return new SessionTab(t.Url, t.Title, t.IsPinned, here ? t.ScrollY : 0, here ? t.VideoTime : 0, here && t.VideoPlaying, t.LastShown,
            Muted: t.IsMuted && !t.MutedBySite, Back: t.Trail.Back(), Forward: t.Trail.Forward(), Group: t.IsPinned ? null : t.Group?.Id);
    }

    private static void PrepareMemory(BrowserTab tab, SessionTab t)
    {
        if (t.Seen is { } seen && seen <= DateTime.UtcNow) tab.LastShown = seen;
        tab.MemUrl = t.Url;
        tab.ScrollY = t.Scroll;
        tab.VideoTime = t.Video;
        tab.VideoPlaying = t.Playing;
        tab.RestorePending = t.Scroll > 0 || t.Video > 0;
        tab.IsMuted = t.Muted;
        tab.Trail.Restore(t.Url, t.Title, t.Back, t.Forward);
    }

    // ---- Crashes and Windows restarts ----

    private static string RunningMarker => Core.ProfileContext.Default.RunningMarker;

    /// <summary>
    /// Was the last run ended without closing (a crash, the task manager, power lost)? A small file says Vireo is running; a
    /// clean exit removes it. Checked once per run, then written for this run.
    /// </summary>
    private static bool CheckCrashMarker()
    {
        if (s_crashChecked) return false;
        s_crashChecked = true;
        try
        {
            s_crashedLastTime = File.Exists(RunningMarker);
            File.WriteAllText(RunningMarker, Environment.ProcessId.ToString());
        }
        catch { s_crashedLastTime = false; }
        return s_crashedLastTime;
    }

    /// <summary>Vireo is ending properly (App.OnExit, Windows ending the session): the marker goes.</summary>
    internal static void ClearCrashMarker()
    {
        if (!s_crashChecked) return;
        try { File.Delete(RunningMarker); } catch { /* next start says it crashed: harmless */ }
    }

    /// <summary>Windows reopens Vireo (and its tabs) after it restarts for an update.</summary>
    private static void RegisterWithRestartManager() =>
        Native.RegisterRestart("--restore");

    /// <summary>Windows is signing out or shutting down: everything is written now, while there is still time.</summary>
    internal static void SaveEverythingNow()
    {
        try
        {
            foreach (var p in Core.ProfileContext.Loaded)
            {
                FirstWindowOf(p)?.SaveSession(inBackground: false, closing: true);
                if (p.HasPlaces) p.Places.SaveIfChanged();
            }
            foreach (var app in s_apps.ToList()) app.Remember(stillOpen: true);
            Controls.PrismWidget.SaveNow();
            Services.Settings.WaitForWrites();
        }
        catch (Exception e) { App.Log("Saving at the end of the Windows session", e); }
        ClearCrashMarker();
    }

    // ---- Start with Windows ----

    /// <summary>"Start Vireo with Windows" (Settings, and the widget's own switch): the one Run entry of this profile.</summary>
    internal static bool SetStartWithWindows(bool on) => Environment.ProcessPath is { } exe && AutoStart.Set(on, exe, "", AutoStartKey);

    /// <summary>
    /// Once: Vireo starts with Windows (a decision for 1.3), said in a notice with a way to turn it off. The downloader's and
    /// the widget's old entries become the one entry. A copy that moved is pointed at itself.
    /// </summary>
    private void DecideStartWithWindows()
    {
        if (Environment.ProcessPath is not { } exe) return;
        // A self-test never reaches Windows' real Run key, even before it has switched to its own test key.
        if (SelfTesting && AutoStartKey == AutoStart.DefaultRunKey) return;
        AutoStart.FoldProfiles(exe, AutoStartKey); // 1.3's one entry per profile: one Vireo runs them all now
        AutoStart.Migrate(exe, "", AutoStartKey);
        AutoStart.Refresh(exe, "", AutoStartKey);
        if (_settings.StartupDecided) return;
        _settings.StartupDecided = true;
        _settings.Commit();
        // On for everyone once (only the small icon by the clock starts, see App.OnStartup "--startup"); the welcome shows it,
        // with its switch, and Settings, Tabs and memory, has it too.
        if (!AutoStart.IsOn("", AutoStartKey)) SetStartWithWindows(true);
    }

    // ---- Memory saver (Prism's memory budget) ----

    // ---- Now playing (the widget's mini player) ----

    private static BrowserTab? s_pausedFromWidget;

    /// <summary>The tab playing a video or music (or the one paused from the widget), for the widget's "Now playing" row:
    /// never a call or a meeting, nor a page's other sounds (Services/NowPlayingRules.cs).</summary>
    internal static (BrowserTab Tab, bool Playing)? NowPlaying()
    {
        // Browser tabs first, then app windows (music in a YouTube app window counts too).
        var all = s_windows.Concat(s_apps).ToList();
        var now = DateTime.UtcNow;
        var playing = all.SelectMany(w => w._tabs).FirstOrDefault(t => t.IsPlayingAudio
            && NowPlayingRules.MayShow(t.Url, t.Capturing != CaptureKind.None, t.SoundKind, now - t.SoundKindAt));
        if (playing is not null) return (playing, true);
        if (s_pausedFromWidget is { View: not null } paused && all.Any(w => w._tabs.Contains(paused))) return (paused, false);
        return null;
    }

    /// <summary>
    /// What the playing page tells the system about what it plays (as Windows' media panel shows it): title, artist, its
    /// picture, where it is in it, and whether it answers previous and next. Null when the page cannot say. And what its sound
    /// is ("kind", Services/NowPlayingRules.cs): media (a video or audio of its own, or a title it gave), call (only live call
    /// streams), frame (none of its own, but frames that may hold some), other (a game's or a notification's sounds). Short
    /// clips (under 15 s: a message's ding) and live call streams are not media.
    /// </summary>
    internal const string NowPlayingScript =
        "(()=>{const ms=navigator.mediaSession,md=ms&&ms.metadata,v=window[Symbol.for('vireo.media')];" +
        "const live=x=>typeof MediaStream!=='undefined'&&x.srcObject instanceof MediaStream;const els=[...document.querySelectorAll('video,audio')];" +
        "const all=els.filter(x=>!live(x)&&!(isFinite(x.duration)&&x.duration<15));" +
        "const m=all.find(x=>!x.paused&&x.currentTime>0)||all.filter(x=>x.currentTime>0).sort((a,b)=>b.currentTime-a.currentTime)[0];" +
        "const kind=(md&&(md.title||md.artist))||m||all.some(x=>!x.paused)?'media':els.some(x=>live(x))?'call':document.querySelector('iframe,embed,object')?'frame':'other';" +
        "let art='';if(md&&md.artwork&&md.artwork.length){let best=0;for(const a of md.artwork){const n=parseInt(String(a.sizes||'').split(/[x ]/)[0])||96;" +
        "if(a.src&&(!art||(n>best&&n<=640)||(best>640&&n<best))){art=a.src;best=n}}}" +
        "const site=(document.querySelector('meta[property=\"og:site_name\"]')||{}).content||'';" +
        "const ok=x=>typeof x==='number'&&isFinite(x)&&x>=0;" +
        "return{t:md&&md.title||'',a:md&&md.artist||'',al:md&&md.album||'',art:/^https?:|^data:image[/]/.test(art)?art:'',site:site.slice(0,40)," +
        "cur:m&&ok(m.currentTime)?m.currentTime:0,dur:m&&ok(m.duration)?m.duration:0,rate:m&&!m.paused?m.playbackRate:0," +
        "prev:!!(v&&v.has('previoustrack')),next:!!(v&&v.has('nexttrack')),kind}})()";

    /// <summary>The installed app (or Apps popup app) window the tab plays in, by its name; null for a browser tab.</summary>
    internal static string? AppNameOf(BrowserTab tab) => s_apps.FirstOrDefault(w => w._tabs.Contains(tab))?._app?.Name;

    /// <summary>
    /// The Now playing card (or its "This tab" chip) was clicked: what plays comes in front. A browser tab: its window shows
    /// (out of mini mode or the tray if put away) with that tab chosen. An app window: it comes in front.
    /// </summary>
    internal static void ShowNowPlaying()
    {
        if (NowPlaying() is not { } now || EveryWindow.FirstOrDefault(w => w._tabs.Contains(now.Tab)) is not { } owner) { ToggleMini(); return; }
        if (owner.IsApp) { owner.OpenFromOutside(""); return; }
        if (Parked) Unpark();
        owner.OpenFromOutside("");
        if (owner.Active != now.Tab) _ = owner.ActivateAsync(now.Tab);
    }

    /// <summary>Presses one of the page's own media buttons (previous, next), as a media key would.</summary>
    internal static void PressNowPlaying(string action)
    {
        if (action is not ("previoustrack" or "nexttrack") || NowPlaying() is not { } now || now.Tab.View?.CoreWebView2 is not { } core) return;
        try { RunQuietly(core, $"(()=>{{const v=window[Symbol.for('vireo.media')];if(v)v.press('{action}')}})()"); } catch { /* the page went away */ }
    }

    /// <summary>
    /// Moves what plays to <paramref name="fraction"/> of its length (the seek line in Apps). The same media the card shows:
    /// the one playing, else the one furthest along; never a live call stream or a short clip.
    /// </summary>
    internal static void SeekNowPlaying(double fraction)
    {
        if (!double.IsFinite(fraction) || NowPlaying() is not { } now || now.Tab.View?.CoreWebView2 is not { } core) return;
        var f = Math.Clamp(fraction, 0, 1).ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture);
        var script = "(()=>{const live=x=>typeof MediaStream!=='undefined'&&x.srcObject instanceof MediaStream;" +
            "const all=[...document.querySelectorAll('video,audio')].filter(x=>!live(x)&&isFinite(x.duration)&&x.duration>=15);" +
            "const m=all.find(x=>!x.paused&&x.currentTime>0)||all.filter(x=>x.currentTime>0).sort((a,b)=>b.currentTime-a.currentTime)[0];" +
            $"if(m)m.currentTime=m.duration*{f}}})()";
        try { RunQuietly(core, script); } catch { /* the page went away */ }
    }

    internal static void ToggleNowPlaying()
    {
        if (NowPlaying() is not { } now) return;
        if (now.Playing) { PauseMedia(now.Tab); s_pausedFromWidget = now.Tab; return; }
        if (now.Tab.View?.CoreWebView2 is not { } core) return;
        const string play = "(()=>{const m=[...document.querySelectorAll('video,audio')].filter(x=>x.currentTime>0).sort((a,b)=>b.currentTime-a.currentTime)[0];if(m){const p=m.play();if(p&&p.catch)p.catch(()=>{})}})()";
        try { _ = EvaluateQuietlyAsync(core, play).ContinueWith(t => _ = t.Exception); } catch { /* the page went away */ }
        s_pausedFromWidget = null;
    }
}
