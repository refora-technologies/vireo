using Spectra.Models;

namespace Spectra.Services;

/// <summary>The small mark on a tab about sound: recording (microphone, camera, screen) comes first, then muted, then playing.</summary>
public enum TabSound { None, Playing, Muted, Recording }

/// <summary>Per-tab sound: the tab's mark, "Mute site", and the words for what a page is recording. Pure, so it can be tested.</summary>
public static class SoundRules
{
    public static TabSound Mark(bool playing, bool muted, CaptureKind capture) =>
        capture != CaptureKind.None ? TabSound.Recording : muted ? TabSound.Muted : playing ? TabSound.Playing : TabSound.None;

    /// <summary>
    /// A tab arrives on a page: a muted site mutes it (and remembers that the site did), a tab muted only by its last site is
    /// unmuted when it leaves, and a tab muted by hand stays as it is.
    /// </summary>
    public static (bool Muted, bool BySite) OnPage(bool siteMuted, bool muted, bool bySite) =>
        siteMuted ? (true, bySite || !muted)
        : bySite ? (false, false)
        : (muted, false);

    /// <summary>"microphone", "camera and microphone", "screen": what the page uses now, in words.</summary>
    public static string Words(CaptureKind c)
    {
        var parts = new List<string>();
        if (c.HasFlag(CaptureKind.Camera)) parts.Add("camera");
        if (c.HasFlag(CaptureKind.Microphone)) parts.Add("microphone");
        if (c.HasFlag(CaptureKind.Screen)) parts.Add("screen");
        return parts.Count switch
        {
            0 => "",
            1 => parts[0],
            2 => $"{parts[0]} and {parts[1]}",
            _ => $"{parts[0]}, {parts[1]} and {parts[2]}",
        };
    }

    /// <summary>The tab's tooltip line for what it records ("Using your camera and microphone").</summary>
    public static string Using(CaptureKind c) => c == CaptureKind.None ? "" : $"Using your {Words(c)}";

    /// <summary>Reads what capture.js reports: {a: mic, v: camera, s: screen}.</summary>
    public static CaptureKind FromReport(bool audio, bool video, bool screen) =>
        (audio ? CaptureKind.Microphone : 0) | (video ? CaptureKind.Camera : 0) | (screen ? CaptureKind.Screen : 0);
}
