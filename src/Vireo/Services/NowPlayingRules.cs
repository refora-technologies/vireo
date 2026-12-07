namespace Vireo.Services;

/// <summary>
/// What Apps' Now playing card may show: things you listen to or watch (a video, a song, a podcast), never a call or a
/// meeting, and never a page's other sounds (a game's or a notification's). A tab counts when it is not recording (the
/// microphone, the camera or the screen), is not a call site, and the page itself shows real media: a video or audio that
/// is not a live call stream, or the title it gives the system's media controls.
/// </summary>
public static class NowPlayingRules
{
    /// <summary>What the page says its sound is (the "kind" MainWindow.NowPlayingScript reads).</summary>
    public enum Sound
    {
        /// <summary>A video or audio of its own, or the page named what plays.</summary>
        Media,
        /// <summary>No media of its own, but frames that may hold some (a video embedded from another site).</summary>
        Framed,
        /// <summary>Only live call streams.</summary>
        Call,
        /// <summary>Nothing but other sounds (Web Audio: a game, a notification).</summary>
        Other,
    }

    /// <summary>Sites whose sound is a call or a meeting.</summary>
    private static readonly string[] CallSites =
    [
        "meet.google.com", "teams.microsoft.com", "teams.live.com", "teams.cloud.microsoft", "zoom.us", "zoom.com", "webex.com",
        "whereby.com", "meet.jit.si", "8x8.vc", "app.slack.com", "web.skype.com", "discord.com", "gather.town", "around.co",
        "meet.around.co", "talky.io", "jami.net", "call.whatsapp.com",
    ];

    public static bool IsCallSite(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Host.Length == 0) return false;
        var host = u.Host.TrimEnd('.');
        foreach (var site in CallSites)
            if (host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static Sound? Parse(string? kind) => kind switch
    {
        "media" => Sound.Media,
        "frame" => Sound.Framed,
        "call" => Sound.Call,
        "other" => Sound.Other,
        _ => null,
    };

    /// <summary>How long the page's "not media" answer holds before it is asked again (it may start a video later).</summary>
    public static readonly TimeSpan Recheck = TimeSpan.FromSeconds(10);

    /// <summary>Whether a playing tab may be the one shown.</summary>
    /// <param name="recording">The page records now (microphone, camera, screen).</param>
    /// <param name="kind">The page's last answer, null when not asked yet (it is asked then).</param>
    /// <param name="age">How long ago it answered.</param>
    public static bool MayShow(string url, bool recording, Sound? kind, TimeSpan age)
    {
        if (recording || IsCallSite(url)) return false;
        return kind is null or Sound.Media or Sound.Framed || age >= Recheck;
    }
}
