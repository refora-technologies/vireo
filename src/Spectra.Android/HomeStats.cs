using System.Text.Json;
using Android.Graphics;

namespace Spectra.Mobile;

/// <summary>
/// What the start page counts: ads and trackers blocked each day, for the last weeks (kept in the profile; private tabs
/// add nothing). Counted in memory and written now and then, never on every block.
/// </summary>
public static class BlockStats
{
    private sealed record Day(int Ads, int Trackers);
    private static readonly object s_gate = new();
    private static Dictionary<string, Day>? s_days;
    private static bool s_dirty;

    private static string FilePath => System.IO.Path.Combine(SpectraApp.Instance.Profile, "blocked-days.json");
    private static string Key(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static Dictionary<string, Day> Days()
    {
        if (s_days is not null) return s_days;
        try { s_days = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, Day>>(File.ReadAllText(FilePath)) : null; }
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
            return Enumerable.Range(0, 7).Select(i => days.TryGetValue(Key(DateTime.Today.AddDays(i - 6)), out var d) ? d.Ads + d.Trackers : 0).ToArray();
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
            if (!s_dirty || s_days is null) return;
            s_dirty = false;
            // Five weeks are plenty for a week's chart.
            var oldest = Key(DateTime.Today.AddDays(-35));
            foreach (var old in s_days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) s_days.Remove(old);
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(s_days)); } catch { s_dirty = true; }
        }
    }

    /// <summary>"Clear history" and "forget everything" take the counts too.</summary>
    public static void Clear()
    {
        lock (s_gate) { s_days = []; s_dirty = false; try { File.Delete(FilePath); } catch { } }
    }
}

/// <summary>
/// Site icons for the start page's shortcuts: kept from the pages you visit (never asked of the network for the start
/// page), one small PNG per site in the profile, served to the start page at https://spectra.test/icon/(site).png.
/// </summary>
public static class SiteIcons
{
    private static string Folder => System.IO.Path.Combine(SpectraApp.Instance.Profile, "icons");

    public static string Key(string host) => (host.StartsWith("www.") ? host[4..] : host).ToLowerInvariant();

    public static void Save(string host, Bitmap icon)
    {
        if (host.Length == 0 || host.Contains('/') || host.Contains("..")) return;
        var key = Key(host);
        _ = Task.Run(() =>
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var path = System.IO.Path.Combine(Folder, key + ".png");
                if (File.Exists(path) && new FileInfo(path).LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7)) return;
                using var scaled = Bitmap.CreateScaledBitmap(icon, 64, 64, true)!;
                using var f = File.Create(path);
                scaled.Compress(Bitmap.CompressFormat.Png!, 100, f);
            }
            catch { /* only a picture */ }
        });
    }

    public static byte[]? Read(string key)
    {
        if (key.Contains('/') || key.Contains("..") || key.Contains('\\')) return null;
        try { var path = System.IO.Path.Combine(Folder, key); return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch { return null; }
    }

    public static void Clear()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch { }
    }
}
