using Spectra.Models;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class SoundTests
{
    [Fact]
    public void MixerNameIsSpectraUnlessOneAppWindowPlaysAlone()
    {
        Assert.Equal("Spectra", AudioNaming.Label([], browserPlaying: false));
        Assert.Equal("Spectra", AudioNaming.Label([], browserPlaying: true));
        Assert.Equal("Spectra – YouTube", AudioNaming.Label(["YouTube"], browserPlaying: false));
        Assert.Equal("Spectra – YouTube", AudioNaming.Label(["YouTube", "youtube"], browserPlaying: false)); // one app, two tabs
        Assert.Equal("Spectra", AudioNaming.Label(["YouTube"], browserPlaying: true)); // one session for everything: no single owner
        Assert.Equal("Spectra", AudioNaming.Label(["YouTube", "Meet"], browserPlaying: false));
        Assert.Equal("Spectra", AudioNaming.Label(["  "], browserPlaying: false));
        Assert.True(AudioNaming.Label([new string('x', 100)], false).Length < 60);
    }

    [Fact]
    public void EngineTreeTakesEveryDescendantAndNothingElse()
    {
        // 100 = Spectra, 200 = engine browser process, 201/202 its helpers, 300 = audio service under 201, 900 = someone else's.
        var parents = new Dictionary<uint, uint> { [200] = 100, [201] = 200, [202] = 200, [300] = 201, [900] = 1, [901] = 900, [5] = 5 };
        var tree = AudioNaming.Tree([200], parents);
        Assert.Equal(new HashSet<uint> { 200, 201, 202, 300 }, tree);
        Assert.DoesNotContain(100u, tree); // never upward (Spectra itself, or Windows)
        Assert.Empty(AudioNaming.Tree([0], parents));
        Assert.Equal(new HashSet<uint> { 5 }, AudioNaming.Tree([5], parents)); // a process its own parent does not loop
    }

    [Fact]
    public void TabMarkPutsRecordingFirstThenMutedThenPlaying()
    {
        Assert.Equal(TabSound.None, SoundRules.Mark(false, false, CaptureKind.None));
        Assert.Equal(TabSound.Playing, SoundRules.Mark(true, false, CaptureKind.None));
        Assert.Equal(TabSound.Muted, SoundRules.Mark(true, true, CaptureKind.None));
        Assert.Equal(TabSound.Muted, SoundRules.Mark(false, true, CaptureKind.None));
        Assert.Equal(TabSound.Recording, SoundRules.Mark(true, true, CaptureKind.Microphone));
    }

    [Fact]
    public void MuteSiteMutesOnArrivalAndOnlyUnmutesWhatItMuted()
    {
        Assert.Equal((true, true), SoundRules.OnPage(siteMuted: true, muted: false, bySite: false));   // arrives on a muted site
        Assert.Equal((true, false), SoundRules.OnPage(siteMuted: true, muted: true, bySite: false));   // already muted by hand: stays the person's
        Assert.Equal((false, false), SoundRules.OnPage(siteMuted: false, muted: true, bySite: true));  // leaves the muted site
        Assert.Equal((true, false), SoundRules.OnPage(siteMuted: false, muted: true, bySite: false));  // muted by hand stays muted elsewhere
        Assert.Equal((false, false), SoundRules.OnPage(siteMuted: false, muted: false, bySite: false));
    }

    [Fact]
    public void CaptureWordsAndReports()
    {
        Assert.Equal("", SoundRules.Using(CaptureKind.None));
        Assert.Equal("Using your microphone", SoundRules.Using(CaptureKind.Microphone));
        Assert.Equal("Using your camera and microphone", SoundRules.Using(CaptureKind.Camera | CaptureKind.Microphone));
        Assert.Equal("Using your camera, microphone and screen", SoundRules.Using(CaptureKind.Camera | CaptureKind.Microphone | CaptureKind.Screen));
        Assert.Equal(CaptureKind.Microphone | CaptureKind.Screen, SoundRules.FromReport(true, false, true));
        Assert.Equal(CaptureKind.None, SoundRules.FromReport(false, false, false));
    }

    [Fact]
    public void TabCaptureJoinsItsFramesAndClears()
    {
        var tab = new BrowserTab();
        var frame = new object();
        tab.SetCapture(null, CaptureKind.Microphone);
        tab.SetCapture(frame, CaptureKind.Camera);
        Assert.Equal(CaptureKind.Microphone | CaptureKind.Camera, tab.Capturing);
        Assert.True(tab.InCall); // a call is never put to sleep
        tab.SetCapture(null, CaptureKind.None);
        Assert.Equal(CaptureKind.Camera, tab.Capturing);
        tab.ClearCapture(frame); // the frame went away
        Assert.Equal(CaptureKind.None, tab.Capturing);
        tab.SetCapture(frame, CaptureKind.Screen);
        tab.ClearCapture(); // a new page
        Assert.Equal(CaptureKind.None, tab.Capturing);
    }

    [Fact]
    public void TrayOffersUnmuteForAMutedTab()
    {
        Assert.Equal(["Open browser", "Mini mode", null, "Pause \"Song\"", "Unmute", null, "Quit Spectra"], CloseRules.Menu("Song", true, muted: true));
        Assert.DoesNotContain(CloseRules.Unmute, CloseRules.Menu("Song", true, muted: false));
        Assert.DoesNotContain(CloseRules.Unmute, CloseRules.Menu(null, false, muted: true)); // nothing playing: nothing to unmute
        Assert.Equal("Spectra\nmuted: Song", CloseRules.Tip("Song", muted: true));
    }

    [Fact]
    public void SiteMuteIsRememberedAndForgotten()
    {
        Assert.False(new SitePrefs { Muted = true }.IsEmpty);
        Assert.True(new SitePrefs().IsEmpty);
    }
}
