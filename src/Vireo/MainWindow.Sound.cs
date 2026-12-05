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
        if (s_audio is null || s_env is null) return;
        uint[] pids;
        try { pids = [.. (await s_env).GetProcessInfos().Select(p => (uint)p.ProcessId)]; }
        catch { return; }
        var playing = EveryWindow.SelectMany(w => w._tabs.Where(t => t.IsPlayingAudio).Select(t => w)).ToList();
        var apps = playing.Where(w => w.IsApp).Select(w => w._app!.Name).ToList();
        var name = AudioNaming.Label(apps, browserPlaying: playing.Any(w => !w.IsApp));
        var icon = App.IconPath;
        // One app window playing: its own name and icon ("Vireo – YouTube").
        if (name != AudioNaming.Name && playing.FirstOrDefault(w => w.IsApp)?._app is { } app && WebApps.IcoPath(app.Id) is var ico && File.Exists(ico)) icon = ico;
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
        if (CaptureButton is null) return;
        var tab = Active;
        var capture = tab?.Capturing ?? CaptureKind.None;
        var show = capture != CaptureKind.None;
        if (show)
        {
            CaptureGlyphs.Children.Clear();
            foreach (var (kind, glyph) in new[] { (CaptureKind.Camera, Glyph.Camera), (CaptureKind.Microphone, Glyph.Mic), (CaptureKind.Screen, Glyph.Screen) })
                if (capture.HasFlag(kind))
                    CaptureGlyphs.Children.Add(new TextBlock
                    {
                        Text = glyph, FontFamily = (System.Windows.Media.FontFamily)FindResource("Icons"), FontSize = 16, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = UiKit.Brush("Text"), Margin = new Thickness(CaptureGlyphs.Children.Count > 0 ? 6 : 0, 0, 0, 0),
                    });
            CaptureButton.ToolTip = $"{SoundRules.Using(capture)}. Click for this site's controls.";
            System.Windows.Automation.AutomationProperties.SetName(CaptureButton, SoundRules.Using(capture));
        }
        if (show != (CaptureButton.Visibility == Visibility.Visible))
        {
            CaptureButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            // It lands like the other pills (the Save video pill, the downloads ring: Motion.Pop); it goes at once (nothing
            // is recorded any more).
            if (show && IsLoaded) Motion.Pop(CaptureButton, 300);
        }

        var sound = IsApp && tab is not null && (tab.IsPlayingAudio || tab.IsMuted);
        SoundButton.Visibility = sound ? Visibility.Visible : Visibility.Collapsed;
        if (sound)
        {
            SoundButton.Content = tab!.IsMuted ? Glyph.Muted : Glyph.Speaker;
            SoundButton.ToolTip = tab.IsMuted ? "Unmute" : "Mute";
            System.Windows.Automation.AutomationProperties.SetName(SoundButton, tab.IsMuted ? "Unmute" : "Mute");
        }
    }

    /// <summary>The ⋯ menu of an app window: Mute / Unmute.</summary>
    private void FillSoundMenu()
    {
        var tab = Active;
        MenuMuteButton.Visibility = IsApp && tab is not null ? Visibility.Visible : Visibility.Collapsed;
        if (tab is null) return;
        var name = _app?.Name ?? "";
        MenuMuteText.Text = tab.IsMuted ? $"Unmute {name}".Trim() : $"Mute {name}".Trim();
        MenuMuteGlyph.Text = tab.IsMuted ? Glyph.Speaker : Glyph.Muted;
    }

    private void OnMenuMute(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
        if (Active is { } tab) ToggleMute(tab);
    }

    private void OnSoundButton(object sender, RoutedEventArgs e) { if (Active is { } tab) ToggleMute(tab); }

    private void OnCaptureButton(object sender, RoutedEventArgs e)
    {
        if (_pageInfo is { IsOpen: true }) { _pageInfo.IsOpen = false; return; }
        if (Environment.TickCount64 - _pageInfoClosedAt < 300) return;
        ShowPageInfo();
    }

    /// <summary>Where the page card opens: under the address field, or (an app window showing its title) under the recording pill.</summary>
    private UIElement PageInfoAnchor() => OmniBox.IsVisible ? OmniBox : CaptureButton.IsVisible ? CaptureButton : Toolbar;

    // For the self-test.
    internal string? TabMarkForTest(BrowserTab tab) => _headers.TryGetValue(tab, out var h) ? h.MarkForTest : null;
    internal bool CaptureShowingForTest => CaptureButton.Visibility == Visibility.Visible;
    internal bool SoundShowingForTest => SoundButton.Visibility == Visibility.Visible;
    internal void MuteFromMenuForTest() { FillAppMenu(); if (MenuMuteButton.Visibility == Visibility.Visible) OnMenuMute(this, new RoutedEventArgs()); }

    /// <summary>The tray menu's "Unmute", and the widget's mute button: the tab playing.</summary>
    internal static void ToggleNowPlayingMute()
    {
        if (NowPlaying() is { } now) ToggleMute(now.Tab);
    }
}
