using System.Text.Json;
using Spectra.Models;
using Spectra.Services;

namespace Spectra;

// The sound system: Spectra's name in Windows' volume mixer, per-tab mute and "Mute site", the tray's Unmute, an app window's
// mute, and the microphone/camera indicator. The sound it plays is a very quiet tone, a few seconds long. The camera and
// microphone are only opened when the page engine was started with fake devices (--use-fake-device-for-media-stream in
// WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS); otherwise the indicator is tested with the page's own report alone.
internal sealed partial class SelfTest
{
    private const string QuietTone =
        "(()=>{const c=new AudioContext();const o=c.createOscillator();const g=c.createGain();g.gain.value=0.002;o.connect(g).connect(c.destination);o.start();window.__tone=c;return c.state})()";

    private static async Task<string> GestureEval(BrowserTab tab, string expression, bool awaitPromise = false)
    {
        if (tab.View?.CoreWebView2 is not { } core) return "";
        var args = JsonSerializer.Serialize(new { expression, returnByValue = true, userGesture = true, awaitPromise });
        try { return await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args); } catch (Exception e) { return e.Message; }
    }

    private async Task RunSoundStepsAsync()
    {
        var url = baseUrl + "/pages/file.html";
        var tab = await w.OpenTabAsync(url);
        await WaitFor(() => !tab.IsLoading && tab.Title.Length > 0);

        // Playing: the speaker on the tab, and the mixer's name.
        await GestureEval(tab, QuietTone);
        Check("a playing tab says so", await WaitFor(() => tab.IsPlayingAudio, 8000));
        Check("its mark is the speaker", w.TabMarkForTest(tab) == Glyph.Speaker, w.TabMarkForTest(tab));
        List<AudioSessionInfo> sessions = [];
        await WaitFor(() => { sessions = MainWindow.AudioSessionsNowAsync().GetAwaiter().GetResult(); return sessions.Any(s => s.DisplayName == AudioNaming.Name && !s.Capture); }, 10000);
        Check("Windows' volume mixer calls the sound Spectra", sessions.Any(s => s.DisplayName == AudioNaming.Name && s.IconPath.EndsWith("spectra.ico", StringComparison.OrdinalIgnoreCase)),
            string.Join("; ", sessions.Select(s => $"{s.ProcessId} '{s.DisplayName}' {(s.Capture ? "in" : "out")} state={s.State}")));

        // Mute and unmute.
        MainWindow.ToggleMute(tab);
        Check("muting a tab mutes its page", await WaitFor(() => tab.IsMuted && tab.View?.CoreWebView2?.IsMuted == true, 3000));
        await Task.Delay(200);
        Check("a muted tab shows it", w.TabMarkForTest(tab) == Glyph.Muted, w.TabMarkForTest(tab));
        Check("the tray offers Unmute", MainWindow.ParkTrayMenu.Contains(CloseRules.Unmute), string.Join(" | ", MainWindow.ParkTrayMenu));
        await Shot("sound-muted-tab");
        MainWindow.ToggleMute(tab);
        Check("unmuting brings the sound back", await WaitFor(() => !tab.IsMuted && tab.View?.CoreWebView2?.IsMuted == false, 3000));

        // Mute site: this tab and a new one of the same site; another site is not muted, and leaving the site unmutes.
        w.MuteSite(tab, true);
        Check("Mute site mutes the tab", await WaitFor(() => tab.IsMuted && tab.MutedBySite, 3000));
        var same = await w.OpenTabAsync(baseUrl + "/pages/mixed.html");
        await WaitFor(() => !same.IsLoading && same.Title.Length > 0);
        Check("a new tab of a muted site is muted", await WaitFor(() => same.IsMuted, 3000));
        var other = new Uri(baseUrl);
        w.NavigateActive($"http://localhost:{other.Port}/pages/mixed.html");
        await WaitFor(() => same.Url.Contains("localhost") && !same.IsLoading);
        Check("leaving the muted site unmutes it", await WaitFor(() => !same.IsMuted, 3000), same.Url);
        w.MuteSite(tab, false);
        Check("Unmute site unmutes", await WaitFor(() => !tab.IsMuted, 3000));
        Check("the site's mute is forgotten", !SiteSettings.For(w.Settings, url).Muted);
        await w.CloseTabAsync(same);

        // Microphone and camera: the page's report shows on the tab and in the bar, and goes when it stops.
        await w.ActivateAsync(tab);
        await w.EvalAsync(tab, "chrome.webview.postMessage({ t: 'cap', a: true, v: true, s: false })");
        Check("a page using the camera and microphone shows it", await WaitFor(() => tab.Capturing == (CaptureKind.Camera | CaptureKind.Microphone), 3000), tab.Capturing.ToString());
        await Task.Delay(300);
        Check("the tab's mark is the camera", w.TabMarkForTest(tab) == Glyph.Camera, w.TabMarkForTest(tab));
        Check("the bar shows the recording pill", w.CaptureShowingForTest);
        await Shot("sound-recording");
        w.ShowPageInfo();
        await Task.Delay(400);
        await Shot("sound-recording-card");
        w.ClosePageInfo();
        await w.EvalAsync(tab, "chrome.webview.postMessage({ t: 'cap', a: false, v: false, s: false })");
        Check("it goes when the page stops", await WaitFor(() => tab.Capturing == CaptureKind.None && !w.CaptureShowingForTest, 3000));

        var fake = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")?.Contains("--use-fake-device-for-media-stream") == true;
        if (fake)
        {
            var got = await GestureEval(tab, "navigator.mediaDevices.getUserMedia({audio:true,video:true}).then(s=>{window.__s=s;return s.getTracks().length})", awaitPromise: true);
            Check("a real call (fake devices) shows on the tab", await WaitFor(() => tab.Capturing == (CaptureKind.Camera | CaptureKind.Microphone), 5000), got);
            MainWindow.StopCapture(tab);
            Check("Stop ends the page's camera and microphone", await WaitFor(() => tab.Capturing == CaptureKind.None, 5000));
            var state = await w.EvalAsync(tab, "window.__s.getTracks().map(t=>t.readyState).join(',')");
            Check("the page's tracks have ended", state.Contains("ended") && !state.Contains("live"), state);
            await GestureEval(tab, "navigator.mediaDevices.getUserMedia({audio:true}).then(s=>{window.__s=s;return 1})", awaitPromise: true);
            await WaitFor(() => tab.Capturing == CaptureKind.Microphone, 5000);
            w.NavigateActive(url);
            Check("a new page clears the indicator", await WaitFor(() => tab.Capturing == CaptureKind.None, 5000));
        }
        else Console.WriteLine("SKIP  a real call (the engine was not started with fake devices)");
        await w.CloseTabAsync(tab);

        // An app window: its sound has its own name in the mixer, and it mutes from its bar and its menu.
        var app = new WebApp("soundtest", "Sound Test", baseUrl + "/pages/file.html");
        var win = await MainWindow.OpenAppAsync(app);
        await win.Ready;
        var appTab = win.Active!;
        await WaitFor(() => !appTab.IsLoading && appTab.Title.Length > 0);
        await GestureEval(appTab, QuietTone);
        await WaitFor(() => appTab.IsPlayingAudio, 8000);
        await WaitFor(() => { sessions = MainWindow.AudioSessionsNowAsync().GetAwaiter().GetResult(); return sessions.Any(s => s.DisplayName == "Spectra – Sound Test"); }, 10000);
        Check("an app window playing alone is named after it", sessions.Any(s => s.DisplayName == "Spectra – Sound Test"), string.Join("; ", sessions.Select(s => $"'{s.DisplayName}'")));
        Check("the app window's bar shows its sound", await WaitFor(() => win.SoundShowingForTest, 3000));
        win.MuteFromMenuForTest();
        Check("Mute in the app window's menu mutes it", await WaitFor(() => appTab.IsMuted, 3000));
        win.MuteFromMenuForTest();
        await WaitFor(() => !appTab.IsMuted, 3000);
        win.Close();
    }
}
