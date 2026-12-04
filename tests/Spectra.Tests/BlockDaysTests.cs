using System.IO;
using System.Globalization;
using System.Reflection;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

/// <summary>The start page's week: this week's ads and trackers apart, and last week's total for the comparison.</summary>
// Both count into the same week (BlockDays), so they take turns.
[Collection("BlockDays")]
public class BlockDaysTests
{
    [Fact]
    public void Week_kinds_split_this_week_and_total_the_week_before()
    {
        var folder = Path.Combine(Path.GetTempPath(), "spectra-blockdays-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        var old = BlockDays.Folder;
        try
        {
            string Key(int daysAgo) => DateTime.Today.AddDays(-daysAgo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            // Today and five days ago are this week; eight and thirteen days ago are last week; twenty is neither.
            var days = new Dictionary<string, BlockDays.Day>
            {
                [Key(0)] = new(10, 4), [Key(5)] = new(3, 1), [Key(8)] = new(7, 2), [Key(13)] = new(1, 0), [Key(20)] = new(50, 50),
            };
            File.WriteAllText(Path.Combine(folder, "blocked-days.json"), System.Text.Json.JsonSerializer.Serialize(days));
            BlockDays.Folder = folder;
            Reload();

            var (ads, trackers, last) = BlockDays.WeekKinds();
            Assert.Equal(13, ads);
            Assert.Equal(5, trackers);
            Assert.Equal(10, last);
            Assert.Equal(ads + trackers, BlockDays.Week().Sum());

            BlockDays.Add(tracker: true);
            Assert.Equal((13, 6, 10), BlockDays.WeekKinds());
        }
        finally
        {
            BlockDays.Folder = old;
            Reload();
            try { Directory.Delete(folder, true); } catch { /* a temp folder */ }
        }
    }

    /// <summary>The counts are read once and kept; the test makes them be read again from its own folder.</summary>
    private static void Reload() =>
        typeof(BlockDays).GetField("s_days", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, null);
}
