using System.Windows.Threading;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// "Suggested for now": the sites you open by hour and day, and which usually comes next, become a quiet row on the start
// page with the reason for each ("You usually open this around 9 PM"). Learned only from real use, kept on this computer,
// locked with the profile (Services/Habits, Services/Vault).
public partial class MainWindow
{
    /// <summary>This window's profile's habits.</summary>
    private Habits HabitsNow => Profile.Habits;

    /// <summary>How long a site must be in front before the visit counts (a page passed through teaches nothing).</summary>
    private const int DwellSeconds = 10;

    private (BrowserTab Tab, string Url, string Title, int Seconds)? _habitPending;
    private DispatcherTimer? _habitTimer;

    /// <summary>The search engine's own site: searching is not a habit to suggest.</summary>
    private string SearchHost => Habits.HostOf(_settings.SearchTemplate.Replace("{0}", "x"));

    /// <summary>
    /// A site was opened, or its tab came to the front again. It counts once it has been in front about 10 seconds (while
    /// the window is the one in use, or it plays); going to another site or closing the tab first, it never counts.
    /// Private windows teach nothing.
    /// </summary>
    private void LearnHabit(BrowserTab tab, string url, string title)
    {
        if (_private || IsApp || !_settings.SuggestSites || !_settings.LearnHabits || !HabitsNow.Learnable(url, SearchHost)) return;
        // A tab loading behind does not take the wait from the one being read (it starts its own when it comes to the front).
        if (tab != Active) return;
        // Pages of the same site in the same tab carry on the same wait (a site is the habit, not a page).
        var seconds = _habitPending is { } p && p.Tab == tab && Habits.HostOf(p.Url) == Habits.HostOf(url) ? p.Seconds : 0;
        _habitPending = (tab, url, title, seconds);
        _habitTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => DwellTick(), Dispatcher);
        _habitTimer.Start();
    }

    private void DwellTick()
    {
        if (_habitPending is not { } p) { _habitTimer?.Stop(); return; }
        // Closed, or gone to another site: this visit never counted.
        if (!_tabs.Contains(p.Tab) || Habits.HostOf(p.Tab.Url) != Habits.HostOf(p.Url)) { _habitPending = null; _habitTimer?.Stop(); return; }
        // Only time in front counts (a tab opened behind, a window under others, waits).
        if (p.Tab != Active || WindowState == System.Windows.WindowState.Minimized || !(IsActive || p.Tab.IsPlayingAudio)) return;
        if (p.Seconds + 1 < DwellSeconds) { _habitPending = p with { Seconds = p.Seconds + 1 }; return; }
        _habitPending = null;
        _habitTimer?.Stop();
        var title = p.Tab.Url == p.Url && p.Tab.Title.Length > 0 ? p.Tab.Title : p.Title;
        if (HabitsNow.Record(p.Url, title, DateTime.Now, SearchHost)) HabitsNow.Save();
    }

    /// <summary>For the self-test: the visit waiting to count, and making it count now.</summary>
    internal string? HabitWaitingFor => _habitPending?.Url;
    internal int HabitSecondsForTest => _habitPending?.Seconds ?? -1;
    internal int HabitSuggestionCountForTest => HabitSuggestions(null).Count;
    internal void CountHabitNow() { if (_habitPending is { } p) _habitPending = p with { Seconds = DwellSeconds }; DwellTick(); }

    // ---- Suggesting ----

    /// <summary>The row shown on the current start page: it stays as it is while that page is on screen (no shuffling).</summary>
    private (BrowserTab? Tab, List<object> Row)? _shownSuggestions;

    /// <summary>A new start page, or the person changed what is suggested: the row is worked out again.</summary>
    private void ForgetShownSuggestions()
    {
        _shownSuggestions = null;
        _homeSuggestKey = "";
    }

    /// <summary>
    /// What to suggest on the start page now: up to four sites, none already open in any of the profile's windows, each with
    /// why. The same row while the same start page is on screen.
    /// </summary>
    private List<object> HabitSuggestions(BrowserTab? page)
    {
        if (_private || !_settings.SuggestSites) return [];
        if (page is not null && _shownSuggestions is { } shown && shown.Tab == page) return shown.Row;
        var open = s_windows.Concat(s_apps).Where(w => w.Profile == Profile).SelectMany(w => w._tabs)
            .Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0).ToList();
        // "Next after": the tab you came from (the last one looked at before this start page), else the last site of all.
        var from = _tabs.Where(t => t != Active && !t.IsStartPage).OrderByDescending(t => t.HiddenSince ?? DateTime.MinValue)
            .Select(t => Habits.HostOf(t.Url)).FirstOrDefault(h => h.Length > 0) ?? HabitsNow.LastHost;
        var row = HabitsNow.Predict(from, open, DateTime.Now, 4)
            .Select(s => (object)new { title = s.Title, url = s.Url, host = s.Host, reason = s.Reason, times = s.Times, icon = SiteIcons.DataUri(s.Url) })
            .ToList();
        if (page is not null) _shownSuggestions = (page, row);
        return row;
    }

    /// <summary>Forgets every habit (with "Clear what Vireo learned" and with clearing history).</summary>
    internal static void ForgetHabits()
    {
        foreach (var p in Core.ProfileContext.Loaded) p.Habits.Clear();
        foreach (var w in s_windows) { w._habitPending = null; w.ForgetShownSuggestions(); }
    }
}
