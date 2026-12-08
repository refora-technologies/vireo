using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Vireo's sound system: its sound is called "Vireo" in Windows' volume mixer (not "Microsoft Edge WebView2"), each tab
// can be muted (the speaker on the tab, its right-click menu, "Mute site"), an app window mutes from its bar and its ⋯ menu,
// and a page using the microphone, camera or screen shows it on its tab and in the bar, with the site's controls one click away.
public partial class MainWindow
{
    private static AudioSessions? s_audio;
    private static DispatcherTimer? s_audioTimer;
    private static string? s_captureScript;

    /// <summary>For the self-test: the sessions Windows has for Vireo's engine now.</summary>
    internal static Task<List<AudioSessionInfo>> AudioSessionsNowAsync() => s_audio?.ReadAsync() ?? Task.FromResult(new List<AudioSessionInfo>());
    internal static int AudioSessionsRenamed => s_audio?.Renamed ?? 0;

    // ---- The name in Windows' volume mixer ----

    /// <summary>A new page engine: its processes are watched so their sound carries Vireo's name.</summary>
    private static void WatchAudio(CoreWebView2Environment env)
    {
        if (Environment.GetEnvironmentVariable("VIREO_NOAUDIONAME") == "1") return;
        try
        {
            s_audio ??= new AudioSessions();
            env.ProcessInfosChanged += (_, _) => RefreshAudioName();
        }
        catch (Exception e) { App.Log("Audio sessions", e); }
        RefreshAudioName();
    }

    /// <summary>Names the sessions again a moment from now (once for a burst of changes).</summary>
    internal static void RefreshAudioName()
    {
        if (s_audio is null) return;
        if (s_audioTimer is null)
        {
            s_audioTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
            s_audioTimer.Tick += (_, _) => { s_audioTimer.Stop(); _ = ApplyAudioNameAsync(); };
        }
        s_audioTimer.Stop();
        s_audioTimer.Start();
    }

    private static async Task ApplyAudioNameAsync()
    {
        if (s_audio is null || !EngineRunning) return;
        var list = new List<uint>();
        foreach (var p in Core.ProfileContext.Loaded.ToList())
            if (p.Env is { } env)
                try { list.AddRange((await env).GetProcessInfos().Select(i => (uint)i.ProcessId)); } catch { /* that engine went away */ }
        uint[] pids = [.. list];
        var playing = EveryWindow.SelectMany(w => w._tabs.Where(t => t.IsPlayingAudio).Select(t => w)).ToList();
        var apps = playing.Where(w => w.IsApp).Select(w => w._app!.Name).ToList();
        var name = AudioNaming.Label(apps, browserPlaying: playing.Any(w => !w.IsApp));
        var icon = App.IconPath;
        // One app window playing: its own name and icon ("Vireo – YouTube").
        if (name != AudioNaming.Name && playing.FirstOrDefault(w => w.IsApp)?._app is { } app && Core.ProfileContext.Get(app.Profile).Apps.IcoPath(app.Id) is var ico && File.Exists(ico)) icon = ico;
        s_audio.Update(pids, name, icon);
    }

    // ---- Each tab ----

    /// <summary>A tab's page: its mute, its site's mute, what it records, and the mixer name when it starts or stops playing.</summary>
    private void AttachSound(BrowserTab tab, CoreWebView2 core)
    {
        MainWindow O() => tab.Owner ?? this;
        s_captureScript ??= ReadAsset("capture.js");
        // The second way the top page tells Vireo what it records and when it asks for its own picture in picture (the engine
        // does not pass on the usual messages from some sites, Google Meet's among them): a hook added through the engine. It
        // does not carry over to the next site's page, so it is added again as each page loads.
        void AddHook() { try { _ = core.CallDevToolsProtocolMethodAsync("Runtime.addBinding", "{\"name\":\"__vireoTell\"}"); } catch { /* gone */ } }
        AddHook();
        core.ContentLoading += (_, _) => AddHook();
        core.GetDevToolsProtocolEventReceiver("Runtime.bindingCalled").DevToolsProtocolEventReceived += (_, e) => OnHookMessage(tab, e.ParameterObjectAsJson);
        if (s_captureScript.Length > 0) _ = core.AddScriptToExecuteOnDocumentCreatedAsync(s_captureScript);
        // A tab muted before it slept stays muted when it wakes.
        if (tab.IsMuted) { try { core.IsMuted = true; } catch { } }
        tab.SoundSiteKey = null;
        core.IsMutedChanged += (_, _) => tab.IsMuted = core.IsMuted;
        core.IsDocumentPlayingAudioChanged += (_, _) => RefreshAudioName();
        core.NavigationStarting += (_, _) => tab.ClearCapture();
        core.ProcessFailed += (_, _) => tab.ClearCapture();
        core.SourceChanged += (_, _) => ApplySiteMute(O()._settings, tab, force: false);
        if (tab.SoundWatched) return;
        tab.SoundWatched = true;
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(BrowserTab.Capturing) or nameof(BrowserTab.IsMuted) or nameof(BrowserTab.IsPlayingAudio))) return;
            if (tab.Owner is { } w) w.Dispatcher.BeginInvoke(() => { if (tab == w.Active) w.UpdateSoundChrome(); });
        };
    }

    /// <summary>
    /// The tab arrived on a site: a muted site mutes it; leaving a muted site unmutes a tab only that site had muted. Only on
    /// arriving (not on every address change inside the site), so a tab unmuted by hand on a muted site stays unmuted there.
    /// </summary>
    private static void ApplySiteMute(Settings settings, BrowserTab tab, bool force)
    {
        if (tab.View?.CoreWebView2 is not { } core) return;
        string url;
        try { url = core.Source; } catch { return; }
        var key = SiteSettings.KeyOf(url);
        if (!force && key == tab.SoundSiteKey) return;
        tab.SoundSiteKey = key;
        var (muted, bySite) = SoundRules.OnPage(key.Length > 0 && SiteSettings.For(settings, url).Muted, tab.IsMuted, tab.MutedBySite);
        tab.MutedBySite = bySite;
        try { if (core.IsMuted != muted) core.IsMuted = muted; } catch { }
    }

    /// <summary>Mutes or unmutes a tab (its speaker, its menu, an app window's bar, the tray, the widget).</summary>
    internal static void ToggleMute(BrowserTab tab)
    {
        tab.MutedBySite = false;
        if (tab.View?.CoreWebView2 is { } core)
        {
            try { core.IsMuted = !core.IsMuted; return; } catch { /* going away */ }
        }
        tab.IsMuted = !tab.IsMuted; // asleep: applied when it wakes
    }

    /// <summary>"Mute site": every tab and app window of the site, now and from now on (remembered with the site's settings).</summary>
    internal void MuteSite(BrowserTab tab, bool on)
    {
        if (_private || SiteSettings.KeyOf(tab.Url).Length == 0) return;
        SiteSettings.Change(_settings, tab.Url, p => p with { Muted = on });
        _settings.Commit();
        foreach (var w in EveryWindow.Where(w => !w._private))
            foreach (var t in w._tabs)
                ApplySiteMute(w._settings, t, force: true);
        // Unmuting the site from this tab unmutes this tab too, even if it had been muted by hand.
        if (!on && tab.View?.CoreWebView2 is { } core) { try { core.IsMuted = false; } catch { } }
    }

    internal bool IsSiteMuted(BrowserTab tab) => SiteSettings.KeyOf(tab.Url).Length > 0 && SiteSettings.For(_settings, tab.Url).Muted;

    // ---- Microphone, camera, screen ----

    /// <summary>capture.js, through the hook (__vireoTell): only what it is for, from the top page.</summary>
    private static void OnHookMessage(BrowserTab tab, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetProperty("name").GetString() != "__vireoTell") return;
            using var message = JsonDocument.Parse(doc.RootElement.GetProperty("payload").GetString() ?? "{}");
            var root = message.RootElement;
            var type = root.TryGetProperty("t", out var t) ? t.GetString() : null;
            static double N(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            static bool B(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            if (type == "docpip") tab.PipAsked = (DateTime.UtcNow, N(root, "w"), N(root, "h"));
            else if (type == "cap") tab.SetCapture(null, SoundRules.FromReport(B(root, "a"), B(root, "v"), B(root, "s")));
        }
        catch { /* not one of ours */ }
    }

    /// <summary>capture.js: what this page (or one of its frames) records now.</summary>
    private void OnCaptureMessage(BrowserTab tab, CoreWebView2Frame? frame, JsonElement root)
    {
        static bool B(JsonElement r, string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        tab.SetCapture(frame, SoundRules.FromReport(B(root, "a"), B(root, "v"), B(root, "s")));
        if (frame is not null && tab.CaptureFrames.Add(frame))
            frame.Destroyed += (_, _) => { tab.CaptureFrames.Remove(frame); tab.ClearCapture(frame); };
    }

    /// <summary>"Stop": the page's microphone, camera and screen tracks end (the page sees them stop, as if it had stopped them).</summary>
    internal static void StopCapture(BrowserTab tab)
    {
        const string stop = "{\"t\":\"cap-stop\"}";
        try { tab.View?.CoreWebView2?.PostWebMessageAsJson(stop); } catch { }
        foreach (var f in tab.CaptureFrames.OfType<CoreWebView2Frame>().ToList())
        {
            try { f.PostWebMessageAsJson(stop); } catch { }
        }
    }

    // ---- The bar: what the page records, and an app window's sound ----

    /// <summary>The bar for the tab shown: the recording pill, and in an app window its speaker.</summary>
    private void UpdateSoundChrome()
    {
        var tab = Active;
        var capture = tab?.Capturing ?? CaptureKind.None;
        var b = _bar;
        // The pill lands like the other pills (the interface's droplet); it goes at once (nothing is recorded any more).
        b.Capture = string.Concat(new[] { (CaptureKind.Camera, Glyph.Camera), (CaptureKind.Microphone, Glyph.Mic), (CaptureKind.Screen, Glyph.Screen) }
            .Where(x => capture.HasFlag(x.Item1)).Select(x => x.Item2));
        b.CaptureTip = capture != CaptureKind.None ? $"{SoundRules.Using(capture)}. Click for this site's controls." : null;
        var sound = IsApp && tab is not null && (tab.IsPlayingAudio || tab.IsMuted);
        b.Sound = !sound ? "" : tab!.IsMuted ? "muted" : "playing";
        b.SoundTip = !sound ? null : tab!.IsMuted ? "Unmute" : "Mute";
        QueueToolbar();
    }

    /// <summary>The menu's Mute / Unmute line (app windows).</summary>
    private MenuEntry? SoundMenuEntry()
    {
        if (!IsApp || Active is not { } tab) return null;
        var name = _app?.Name ?? "";
        return new MenuEntry("mute", tab.IsMuted ? $"Unmute {name}".Trim() : $"Mute {name}".Trim(), Icon: tab.IsMuted ? Glyph.Speaker : Glyph.Muted);
    }

    private void OnMenuMute(object sender, RoutedEventArgs e)
    {
        HideMenu();
        if (Active is { } tab) ToggleMute(tab);
    }

    private void OnSoundButton(object sender, RoutedEventArgs e) { if (Active is { } tab) ToggleMute(tab); }

    private void OnCaptureButton(object sender, RoutedEventArgs e)
    {
        if (PageInfoOpen) { ClosePageInfo(); return; }
        if (Environment.TickCount64 - _pageInfoClosedAt < 300) return;
        ShowPageInfo();
    }

    // For the self-test.
    internal string? TabMarkForTest(BrowserTab tab)
    {
        var sound = SoundRules.Mark(tab.IsPlayingAudio, tab.IsMuted, tab.Capturing);
        if (Compact) return "";
        return sound switch
        {
            TabSound.Recording => tab.Capturing.HasFlag(CaptureKind.Camera) ? Glyph.Camera : tab.Capturing.HasFlag(CaptureKind.Screen) ? Glyph.Screen : Glyph.Mic,
            TabSound.Muted => Glyph.Muted,
            TabSound.Playing => Glyph.Speaker,
            _ => tab.IsPinned ? ((char)0xE718).ToString() : "",
        };
    }
    internal bool CaptureShowingForTest => _bar.Capture.Length > 0;
    internal bool SoundShowingForTest => _bar.Sound.Length > 0;
    internal void MuteFromMenuForTest() { if (SoundMenuEntry() is not null) OnMenuMute(this, new RoutedEventArgs()); }

    /// <summary>The tray menu's "Unmute", and the widget's mute button: the tab playing.</summary>
    internal static void ToggleNowPlayingMute()
    {
        if (NowPlaying() is { } now) ToggleMute(now.Tab);
    }
}
