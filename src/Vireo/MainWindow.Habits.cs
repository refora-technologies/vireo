using Vireo.Services;

namespace Vireo;

// GoogleAP's "remembers what you do", in Vireo: the sites you open by hour and day, and which usually comes next, become a
// quiet "Suggested for now" row on the start page with the reason for each ("You usually open this around 9 PM").
public partial class MainWindow
{
    /// <summary>This window's profile's habits.</summary>
    private Habits HabitsNow => Profile.Habits;

    /// <summary>A page opened in a normal window (private windows teach nothing; RecordVisit already checks).</summary>
    private void LearnHabit(string url, string title)
    {
        if (_private) return;
        if (HabitsNow.Record(url, title, DateTime.Now)) HabitsNow.Save();
    }

    /// <summary>What to suggest on the start page now: up to four sites, none already open in this window.</summary>
    private List<object> HabitSuggestions()
    {
        if (_private) return [];
        var open = _tabs.Select(t => Habits.HostOf(t.Url)).Where(h => h.Length > 0);
        // "Next after": the tab you came from (the last one looked at before this start page), else the last site of all.
        var from = _tabs.Where(t => t != Active && !t.IsStartPage).OrderByDescending(t => t.HiddenSince ?? DateTime.MinValue)
            .Select(t => Habits.HostOf(t.Url)).FirstOrDefault(h => h.Length > 0) ?? HabitsNow.LastHost;
        return HabitsNow.Predict(from, open, DateTime.Now, 4)
            .Select(s => (object)new { title = s.Title, url = s.Url, host = s.Host, reason = s.Reason, icon = SiteIcons.DataUri(s.Url) })
            .ToList();
    }

    /// <summary>Forgets every habit (with "Clear what Vireo learned" and with clearing history).</summary>
    internal static void ForgetHabits()
    {
        foreach (var p in Core.ProfileContext.Loaded) p.Habits.Clear();
        foreach (var w in s_windows) w._homeSuggestKey = "";
    }
}
