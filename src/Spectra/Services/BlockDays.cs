using System.IO;
using System.Text.Json;

namespace Spectra.Services;

/// <summary>
/// Ads and trackers blocked each day, for the start page's week (the phone's BlockStats): kept in the profile, counted in
/// memory and written now and then (never on every block). Private windows add nothing. Five weeks are kept.
/// </summary>
public static class BlockDays
{
    public sealed record Day(int Ads, int Trackers);
    private static readonly object s_gate = new();
    private static Dictionary<string, Day>? s_days;
    private static bool s_dirty;

    /// <summary>The profile folder (set once at start).</summary>
    public static string Folder { get; set; } = "";
    private static string FilePath => Path.Combine(Folder, "blocked-days.json");
    private static string Key(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static Dictionary<string, Day> Days()
    {
        if (s_days is not null) return s_days;
        try { s_days = Folder.Length > 0 && File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Day>>(File.ReadAllText(FilePath)) : null; }
        catch { s_days = null; }
        return s_days ??= [];
    }

    public static void Add(bool tracker)
    {
        lock (s_gate)
        {
            var days = Days();
            var key = Key(DateTime.Today);
            var d = days.TryGetValue(key, out var x) ? x : new Day(0, 0);
            days[key] = tracker ? d with { Trackers = d.Trackers + 1 } : d with { Ads = d.Ads + 1 };
            s_dirty = true;
        }
    }

    /// <summary>The last seven days, oldest first (today last): ads plus trackers each day.</summary>
    public static int[] Week()
    {
        lock (s_gate)
        {
            var days = Days();
            return [.. Enumerable.Range(0, 7).Select(i => days.TryGetValue(Key(DateTime.Today.AddDays(i - 6)), out var d) ? d.Ads + d.Trackers : 0)];
        }
    }

    /// <summary>The last seven days' ads and trackers apart (for the week's split), and the seven days before them in all.</summary>
    public static (int Ads, int Trackers, int LastWeek) WeekKinds()
    {
        lock (s_gate)
        {
            var days = Days();
            int ads = 0, trackers = 0, last = 0;
            for (var i = 0; i < 14; i++)
            {
                if (!days.TryGetValue(Key(DateTime.Today.AddDays(-i)), out var d)) continue;
                if (i < 7) { ads += d.Ads; trackers += d.Trackers; } else last += d.Ads + d.Trackers;
            }
            return (ads, trackers, last);
        }
    }

    public static (int Ads, int Trackers) Today()
    {
        lock (s_gate) return Days().TryGetValue(Key(DateTime.Today), out var d) ? (d.Ads, d.Trackers) : (0, 0);
    }

    public static void Save()
    {
        lock (s_gate)
        {
            if (!s_dirty || s_days is null || Folder.Length == 0) return;
            s_dirty = false;
            var oldest = Key(DateTime.Today.AddDays(-35));
            foreach (var old in s_days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) s_days.Remove(old);
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(s_days)); } catch { s_dirty = true; }
        }
    }

    /// <summary>Clearing history takes the counts too.</summary>
    public static void Clear()
    {
        lock (s_gate) { s_days = []; s_dirty = false; try { if (Folder.Length > 0) File.Delete(FilePath); } catch { } }
    }
}
