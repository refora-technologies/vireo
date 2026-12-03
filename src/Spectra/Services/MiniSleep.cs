namespace Spectra.Services;

/// <summary>What happens to one tab when Spectra goes to mini mode or the tray with "Save memory in mini mode" on.</summary>
public enum MiniSleepAction
{
    /// <summary>Left exactly as it is.</summary>
    None,
    /// <summary>The window's active tab: kept alive (it comes back at once), with the engine asked to use less memory.</summary>
    LowerMemory,
    /// <summary>Frozen (a tab with no page address to reload, such as the start page).</summary>
    Suspend,
    /// <summary>Freed: its title and icon stay, the page reloads when the tab is opened.</summary>
    Discard,
}

/// <param name="IsActive">The tab on screen in its window.</param>
/// <param name="InAppWindow">The tab is an app window's (app windows are never put to sleep).</param>
/// <param name="InCall">The page is using the camera or microphone.</param>
/// <param name="Downloading">The page has a download running in the engine.</param>
public readonly record struct MiniTabFacts(bool IsActive, bool InAppWindow, TabLife Life, TabFacts Tab, bool InCall = false, bool Downloading = false);

/// <summary>
/// "Save memory in mini mode" (off by default): while the browser is put away (mini mode or the tray) its background tabs
/// sleep. Never the active tab of a window, a tab playing sound, in a call, downloading, still loading or pinned, nor an app
/// window's. Pure, so it is easy to test.
/// </summary>
public static class MiniSleep
{
    public static MiniSleepAction Decide(bool enabled, MiniTabFacts f)
    {
        if (!enabled || f.InAppWindow) return MiniSleepAction.None;
        if (f.IsActive) return MiniSleepAction.LowerMemory;
        if (f.Life is TabLife.Discarded or TabLife.Active) return MiniSleepAction.None;
        if (f.Tab.IsPlayingAudio || f.Tab.IsLoading || f.Tab.IsPinned || f.InCall || f.Downloading) return MiniSleepAction.None;
        if (f.Tab.HasAddress) return MiniSleepAction.Discard;
        return f.Life == TabLife.Background ? MiniSleepAction.Suspend : MiniSleepAction.None;
    }
}
