namespace Vireo.Services;

/// <summary>Settings, Tabs and memory, "Tab sleeping": the one choice.</summary>
public enum SleepMode
{
    /// <summary>Pause by how much a tab is used; free tabs only when Windows runs low (the default).</summary>
    Automatic,
    /// <summary>Pause after a minute; free sooner when memory is tight.</summary>
    SaveMore,
    /// <summary>Nothing pauses; tabs are freed only when Windows is nearly out of memory.</summary>
    Off,
}

/// <summary>How much memory Windows has left, as the policy sees it.</summary>
public enum MemoryState { Plenty, Low, Critical }

/// <summary>What the policy knows about one hidden tab.</summary>
/// <param name="Life">Where it stands now.</param>
/// <param name="HiddenFor">How long since it was last on screen.</param>
/// <param name="Shown">How many times it has been brought on screen (how often you come back to it).</param>
/// <param name="Playing">Playing sound, or did a moment ago.</param>
/// <param name="Loading">Still loading or sending.</param>
/// <param name="HasAddress">A page that can be loaded again (not the start page or a blank one).</param>
/// <param name="Pinned">Pinned by the person.</param>
/// <param name="Calling">Using the camera, microphone or screen sharing.</param>
/// <param name="KeptAwake">Its site is on "Never sleep these sites".</param>
/// <param name="Notifier">Mail, chat or a calendar: paused sometimes, never freed while memory is only low.</param>
public readonly record struct SleepTab(TabLife Life, TimeSpan HiddenFor, int Shown, bool Playing, bool Loading, bool HasAddress,
    bool Pinned = false, bool Calling = false, bool KeptAwake = false, bool Notifier = false);

/// <summary>
/// Smarter tab sleeping. Two steps, as before: pausing (frozen: no processor time, back at once) and freeing (the page goes
/// and loads again when you return). Pausing happens by how much you use a tab: one you seldom come back to pauses after a
/// minute, one you keep returning to after 5 to 15, so switching back stays instant. Freeing never happens by the clock:
/// only when Windows runs low on memory, one tab at a time, the least used first. Tabs playing sound, in a call, loading,
/// pinned or kept awake are never touched (and unsent text is checked by the window before freeing). Pure, for the tests.
/// </summary>
public static class TabSleepPolicy
{
    public static SleepMode ModeOf(string? setting) => setting switch { "more" => SleepMode.SaveMore, "off" => SleepMode.Off, _ => SleepMode.Automatic };
    public static string SettingOf(SleepMode mode) => mode switch { SleepMode.SaveMore => "more", SleepMode.Off => "off", _ => "auto" };

    /// <summary>Never paused or freed, whatever happens.</summary>
    public static bool Protected(SleepTab t) => t.Playing || t.Loading || t.Pinned || t.Calling || t.KeptAwake;

    /// <summary>How long a hidden tab stays awake: sooner the less it is used (null: it is never paused).</summary>
    public static TimeSpan? PauseAfter(SleepTab t, SleepMode mode, bool batterySaver = false)
    {
        if (mode == SleepMode.Off) return null;
        // Battery saver counts as a reason to pause sooner.
        if (mode == SleepMode.SaveMore || batterySaver) return TimeSpan.FromMinutes(t.Shown >= 6 ? 5 : 1);
        return TimeSpan.FromMinutes(t.Shown switch { <= 1 => 1, <= 5 => 5, _ => 15 });
    }

    /// <summary>Whether this hidden tab is paused now.</summary>
    public static bool ShouldPause(SleepTab t, SleepMode mode, bool batterySaver = false) =>
        t.Life == TabLife.Background && !Protected(t) && PauseAfter(t, mode, batterySaver) is { } after && t.HiddenFor >= after;

    /// <summary>Whether this tab may be freed with memory as it is.</summary>
    public static bool MayFree(SleepTab t, MemoryState memory, SleepMode mode) =>
        t.Life is TabLife.Background or TabLife.Suspended && t.HasAddress && !Protected(t)
        && (memory == MemoryState.Critical || (memory == MemoryState.Low && mode != SleepMode.Off && !t.Notifier));

    /// <summary>How much a tab is worth keeping: how often you come back to it, less the time since you saw it.</summary>
    public static double Value(SleepTab t) => t.Shown - t.HiddenFor.TotalMinutes / 30 + (t.Notifier ? 10 : 0);

    /// <summary>The one tab to free next (the least used), or null: plenty of memory, or nothing that may go.</summary>
    public static int? NextToFree(IReadOnlyList<SleepTab> tabs, MemoryState memory, SleepMode mode)
    {
        if (memory == MemoryState.Plenty) return null;
        int? best = null;
        for (var i = 0; i < tabs.Count; i++)
            if (MayFree(tabs[i], memory, mode) && (best is not { } b || Value(tabs[i]) < Value(tabs[b]))) best = i;
        return best;
    }

    /// <summary>
    /// What Windows' free memory means: low under 1.5 GB or 15% (2.5 GB or 25% when saving more), nearly out under 700 MB or 6%.
    /// </summary>
    public static MemoryState Memory(long availableBytes, long totalBytes, SleepMode mode)
    {
        if (availableBytes <= 0 || totalBytes <= 0) return MemoryState.Plenty; // not known: nothing is freed on a guess
        const long Mb = 1024 * 1024;
        var share = (double)availableBytes / totalBytes;
        if (availableBytes < 700 * Mb || share < 0.06) return MemoryState.Critical;
        var more = mode == SleepMode.SaveMore;
        if (availableBytes < (more ? 2560 : 1536) * Mb || share < (more ? 0.25 : 0.15)) return MemoryState.Low;
        return MemoryState.Plenty;
    }

    /// <summary>Mail, chat and calendars: they bring news while hidden, so they are not freed while memory is only low.</summary>
    public static bool IsNotifier(string host)
    {
        host = host.ToLowerInvariant();
        return host is "mail.google.com" or "calendar.google.com" or "chat.google.com" or "outlook.live.com" or "outlook.office.com"
            or "outlook.office365.com" or "web.whatsapp.com" or "web.telegram.org" or "discord.com" or "app.slack.com"
            or "teams.microsoft.com" or "teams.live.com" or "www.messenger.com" or "messenger.com" or "mail.yahoo.com" or "mail.proton.me";
    }
}
