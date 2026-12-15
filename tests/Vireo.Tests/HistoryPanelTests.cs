using System.IO;
using System.Security.Cryptography;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// The History panel's parts: sessions kept by hand, sittings, removing a sitting (and undoing it), the start page's
/// "Never" undone, how a site's habit is described, and the small words ("3 min ago", "Yesterday", a file's kind).
/// </summary>
public class HistoryPanelTests
{
    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vireo-hist-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static SessionState TwoWindows() => new(
        [new SessionTab("https://a.example/", "A", false), new SessionTab("https://b.example/x", "B", false)], 1,
        [new SessionWindow([new SessionTab("https://c.example/", "C", false)], 0, new WindowPlace(10, 10, 900, 700))],
        Place: new WindowPlace(0, 0, 1000, 800), Closed: [new ClosedEntry("https://gone.example/", "Gone")], Mini: true);

    [Fact]
    public void A_session_kept_by_hand_has_its_name_and_tabs_and_none_of_the_rest()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            var kept = SessionStore.SaveNamed(path, TwoWindows(), "  Trip research  ", vault);
            Assert.NotNull(kept);
            Assert.True(Vault.IsLocked(File.ReadAllBytes(kept!.Path)));
            var list = SessionStore.SavedSessions(path, vault);
            var s = Assert.Single(list);
            Assert.Equal("Trip research", s.Name);
            Assert.Equal(3, s.State.TabCount);
            Assert.Equal(2, s.State.WindowCount);
            Assert.Null(s.State.Closed); // what was recently closed is not part of it
            Assert.False(s.State.Mini);
            Assert.Null(s.State.More![0].Place); // it opens next to what is open, not on top of it
            Assert.Equal(["https://a.example/", "https://b.example/x", "https://c.example/"], s.State.Windows().SelectMany(w => w.Tabs).Select(t => t.Url));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void A_kept_session_can_be_renamed_and_removed_and_its_name_is_cut_to_size()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            var kept = SessionStore.SaveNamed(path, TwoWindows(), new string('x', 200))!;
            Assert.Equal(SessionStore.MaxName, kept.Name.Length);
            Assert.True(SessionStore.RenameSaved(kept.Path, "Work"));
            Assert.False(SessionStore.RenameSaved(kept.Path, "   ")); // an empty name is not a name
            Assert.Equal("Work", SessionStore.SavedSessions(path).Single().Name);
            Assert.True(SessionStore.DeleteSession(path, kept.Path));
            Assert.Empty(SessionStore.SavedSessions(path));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Removing_a_session_never_touches_a_file_outside_the_session_folders()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            var other = Path.Combine(folder, "bookmarks.json");
            File.WriteAllText(other, "{}");
            Assert.False(SessionStore.DeleteSession(path, other));
            Assert.False(SessionStore.DeleteSession(path, Path.Combine(SessionStore.SavedFolder(path), "..", "bookmarks.json")));
            Assert.True(File.Exists(other));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Kept_sessions_stay_when_history_is_cleared_and_when_earlier_sessions_come_and_go()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            SessionStore.SaveNamed(path, TwoWindows(), "Keep me");
            for (var i = 0; i < 12; i++) SessionStore.KeepAtStart(path, TwoWindows() with { Saved = DateTime.UtcNow.AddMinutes(-i - 1) });
            SessionStore.ForgetBackupsSince(path, null);
            Assert.Empty(SessionStore.Backups(path));
            Assert.Equal("Keep me", SessionStore.SavedSessions(path).Single().Name);
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void An_empty_session_is_not_kept()
    {
        var folder = NewFolder();
        try { Assert.Null(SessionStore.SaveNamed(Path.Combine(folder, "session.json"), new SessionState([], 0), "Nothing")); }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    private static VisitEntry V(string url, DateTime at, string tab = "t1") => new(url, url, at, "link", tab);

    [Fact]
    public void Visits_close_in_time_make_one_sitting_and_a_gap_or_a_new_day_starts_another()
    {
        var d = new DateTime(2026, 12, 14, 9, 0, 0);
        var visits = new[]
        {
            V("https://a.example/", d), V("https://a.example/", d.AddMinutes(1)), // loaded again: one visit
            V("https://b.example/", d.AddMinutes(20), "t2"), // another tab, no long gap: the same sitting
            V("https://c.example/", d.AddMinutes(60)), // 40 minutes later: a new one
            V("https://d.example/", new DateTime(2026, 12, 14, 23, 50, 0)),
            V("https://e.example/", new DateTime(2026, 12, 15, 0, 5, 0)), // after midnight: a new day, a new sitting
        };
        var s = MainWindow.Sittings(visits);
        Assert.Equal(4, s.Count);
        Assert.Equal(["https://e.example/"], s[0].Visits.Select(v => v.Url)); // newest first
        Assert.Equal(["https://a.example/", "https://b.example/"], s[3].Visits.Select(v => v.Url));
        Assert.Equal(d.AddMinutes(20), s[3].End);
        Assert.Equal(d.AddMinutes(1), s[3].Visits[0].At); // the later of the two loads
    }

    [Fact]
    public void Removing_a_sitting_takes_its_visits_and_the_pages_left_with_none_and_undo_puts_them_back()
    {
        var folder = NewFolder();
        try
        {
            using var library = new Library(folder, Vault.ForTests(RandomNumberGenerator.GetBytes(32)));
            var now = DateTime.Now;
            void Add(string url, DateTime at) { library.Visit(url, url, at); library.LogVisit(url, url, "link", "t1", at); }
            Add("https://keep.example/", now.AddHours(-3));
            Add("https://both.example/", now.AddHours(-3).AddMinutes(1));
            Add("https://only.example/", now.AddMinutes(-10));
            Add("https://both.example/", now.AddMinutes(-9));
            for (var i = 0; i < 100 && library.Visits(now.AddDays(-1)).Count < 4; i++) Thread.Sleep(20);
            var gone = library.RemoveVisits(v => v.At >= now.AddMinutes(-15));
            Assert.Equal(2, gone.Count);
            Assert.Equal(2, library.Visits(now.AddDays(-1)).Count);
            var pages = library.History.Select(h => h.Url).ToList();
            Assert.DoesNotContain("https://only.example/", pages); // no visit left: the page goes
            Assert.Contains("https://both.example/", pages); // visited earlier too: it stays
            library.PutBackVisits(gone);
            for (var i = 0; i < 100 && library.Visits(now.AddDays(-1)).Count < 4; i++) Thread.Sleep(20);
            Assert.Equal(4, library.Visits(now.AddDays(-1)).Count);
            Assert.Contains("https://only.example/", library.History.Select(h => h.Url));
            Assert.True(library.History.First(h => h.Url == "https://both.example/").LastVisit >= now.AddMinutes(-9).AddSeconds(-1)); // the latest visit stays the latest
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Never_suggest_undone_brings_the_site_back_with_what_was_known()
    {
        var h = new Habits();
        var t = new DateTime(2026, 12, 14, 9, 0, 0);
        for (var i = 0; i < 6; i++) h.Record("https://news.example/", "News", t.AddDays(-i));
        var before = h.Copy("www.news.example");
        Assert.NotNull(before);
        h.NeverSuggest("news.example");
        Assert.False(h.Sites.ContainsKey("news.example"));
        h.PutBack("news.example", before);
        Assert.DoesNotContain("news.example", h.Never);
        Assert.Equal(6, h.Sites["news.example"].Total, 3);
        Assert.Contains(h.Predict("", [], t.AddDays(1)), s => s.Host == "news.example");
    }

    [Fact]
    public void A_copy_is_its_own_and_not_the_live_one()
    {
        var h = new Habits();
        h.Record("https://a.example/", "A", new DateTime(2026, 12, 14, 9, 0, 0));
        var copy = h.Copy("a.example")!;
        copy.Hours[9] = 99;
        Assert.NotEqual(99, h.Sites["a.example"].Hours[9]);
        Assert.Null(h.Copy("missing.example"));
    }

    [Fact]
    public void A_habit_is_described_by_its_hour_its_day_or_how_often()
    {
        var hour = new HabitSite { Total = 6 };
        hour.Hours[21] = 5;
        hour.Days[1] = 1; hour.Days[2] = 1; hour.Days[3] = 1; hour.Days[4] = 1; hour.Days[5] = 2;
        Assert.Equal("Usually around 9 PM", Habits.Describe(hour));
        var day = new HabitSite { Total = 6 };
        for (var i = 0; i < 6; i++) day.Hours[i * 4] = 1;
        day.Days[1] = 4; day.Days[3] = 2;
        Assert.Equal("Often on Mondays", Habits.Describe(day));
        var spread = new HabitSite { Total = 2 };
        spread.Hours[3] = 1; spread.Hours[15] = 1; spread.Days[0] = 1; spread.Days[4] = 1;
        Assert.Equal("Now and then", Habits.Describe(spread));
    }

    [Fact]
    public void What_was_learned_is_listed_most_used_first()
    {
        var h = new Habits();
        var t = new DateTime(2026, 12, 14, 9, 0, 0);
        h.Record("https://once.example/", "", t);
        for (var i = 0; i < 4; i++) h.Record("https://often.example/", "", t.AddDays(-i - 1));
        Assert.Equal(["often.example", "once.example"], h.Learned().Select(x => x.Host));
    }

    [Theory]
    [InlineData(0.2, "just now")]
    [InlineData(3, "3 min ago")]
    [InlineData(150, "2 h ago")]
    [InlineData(30 * 60, "yesterday")]
    [InlineData(4 * 24 * 60, "4 days ago")]
    public void How_long_ago_reads(double minutes, string expected)
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, MainWindow.Ago(now.AddMinutes(-minutes), now));
    }

    [Fact]
    public void Days_are_named_today_yesterday_this_week_and_then_by_date()
    {
        var today = new DateTime(2026, 12, 15); // a Tuesday
        Assert.Equal("Today", MainWindow.DayName(today.AddHours(9), today));
        Assert.Equal("Yesterday", MainWindow.DayName(today.AddDays(-1).AddHours(23), today));
        Assert.Equal(today.AddDays(-3).ToString("dddd"), MainWindow.DayName(today.AddDays(-3), today));
        Assert.Equal(today.AddDays(-9).ToString("dddd, d MMMM"), MainWindow.DayName(today.AddDays(-9), today));
    }

    [Theory]
    [InlineData("https://drive.example/files/Quarterly%20report.pdf", "pdf")]
    [InlineData("https://photos.example/holiday%20photo%202026.JPG?w=1200", "img")]
    [InlineData("https://docs.example/notes.txt", "doc")]
    [InlineData("https://example.com/", null)]
    [InlineData("https://example.com/watch?v=1", null)]
    [InlineData("not an address", null)]
    public void A_file_opened_straight_is_known_by_its_kind(string url, string? kind) => Assert.Equal(kind, MainWindow.FileKind(url));

    [Theory]
    [InlineData("https://drive.example/files/Quarterly%20report.pdf", "drive.example/files/Quarterly report.pdf", "Quarterly report.pdf")] // the engine's title for a file: its address
    [InlineData("http://127.0.0.1:8080/files/Quarterly%20report.pdf", "127.0.0.1:8080/files/Quarterly report.pdf", "Quarterly report.pdf")]
    [InlineData("https://photos.example/holiday%20photo.jpg?w=1200", "", "holiday photo.jpg")]
    [InlineData("https://photos.example/holiday%20photo.jpg", "https://photos.example/holiday%20photo.jpg", "holiday photo.jpg")]
    [InlineData("https://news.example/story", "A real headline", "A real headline")]
    [InlineData("https://www.news.example/", "", "news.example")]
    public void A_closed_page_reads_by_its_title_or_else_its_file_name(string url, string title, string expected) =>
        Assert.Equal(expected, MainWindow.ReadableTitle(url, title));
}
