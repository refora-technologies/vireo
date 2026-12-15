using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class SessionTests
{
    [Theory]
    [InlineData("https://example.com/a", true)]
    [InlineData("http://127.0.0.1:8080/", true)]
    [InlineData("file:///C:/docs/a.pdf", true)]
    [InlineData("about:blank", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("view-source:https://example.com", false)]
    [InlineData("data:text/html,hi", false)]
    public void Only_real_pages_are_brought_back(string? url, bool expected) => Assert.Equal(expected, SessionStore.Restorable(url));

    [Fact]
    public void The_active_tab_is_followed_even_when_other_tabs_are_left_out()
    {
        var state = SessionStore.Snapshot(
        [
            ("about:blank", "", false),
            ("https://a.test/", "A", true),
            ("", "Start", false),
            ("https://b.test/", "B", false),
        ], active: 3);
        Assert.Equal(["https://a.test/", "https://b.test/"], state.Tabs.Select(t => t.Url));
        Assert.Equal(1, state.Active);
        Assert.True(state.Tabs[0].Pinned);
    }

    [Fact]
    public void An_active_tab_that_is_not_kept_falls_back_to_the_first()
    {
        var state = SessionStore.Snapshot([("https://a.test/", "A", false), ("about:blank", "", false)], active: 1);
        Assert.Equal(0, state.Active);
    }

    [Fact]
    public void A_huge_session_is_capped()
    {
        var state = SessionStore.Snapshot(Enumerable.Range(0, SessionStore.MaxTabs + 500).Select(i => ($"https://x.test/{i}", "", false)), 0);
        Assert.Equal(SessionStore.MaxTabs, state.Tabs.Count);
    }

    [Fact]
    public void A_session_survives_a_round_trip_through_the_disk()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-session-" + Guid.NewGuid().ToString("N")[..8], "session.json");
        try
        {
            var state = SessionStore.Snapshot([("https://a.test/", "Ä title", true), ("https://b.test/", "B", false)], 1);
            SessionStore.Save(path, state);
            var loaded = SessionStore.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal(state.Tabs, loaded!.Tabs);
            Assert.Equal(1, loaded.Active);
            Assert.False(File.Exists(path + ".tmp"));
            SessionStore.Delete(path);
            Assert.Null(SessionStore.Load(path));
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { /* gone */ } }
    }

    [Fact]
    public void A_damaged_or_hostile_file_gives_no_session_instead_of_a_crash()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-bad-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            File.WriteAllText(path, "{ not json");
            Assert.Null(SessionStore.Load(path));
            File.WriteAllText(path, """{"Tabs":[{"Url":"javascript:alert(1)","Title":"x","Pinned":false},{"Url":"https://ok.test/","Title":"ok","Pinned":false}],"Active":99}""");
            var loaded = SessionStore.Load(path);
            Assert.Equal(["https://ok.test/"], loaded!.Tabs.Select(t => t.Url)); // a script address is never restored
            Assert.Equal(0, loaded.Active);
        }
        finally { File.Delete(path); }
    }

    // ---- Nothing lost ----

    private static string NewPath() => Path.Combine(Path.GetTempPath(), "vireo-session-" + Guid.NewGuid().ToString("N")[..8], "session.json");
    private static void Clean(string path) { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { /* gone */ } }
    private static SessionState Tabs(int n, string site = "a") =>
        SessionStore.Snapshot(Enumerable.Range(0, n).Select(i => ($"https://{site}.test/{i}", $"Tab {i}", false)), 0);

    [Fact]
    public void Many_windows_with_many_tabs_all_come_back()
    {
        var path = NewPath();
        try
        {
            var more = Enumerable.Range(0, 20).Select(w => new SessionWindow(Tabs(150, "w" + w).Tabs, 3)).ToList();
            SessionStore.Save(path, Tabs(300) with { More = more });
            var loaded = SessionStore.Load(path)!;
            Assert.Equal(300 + 20 * 150, loaded.TabCount);
            Assert.Equal(21, loaded.WindowCount);
        }
        finally { Clean(path); }
    }

    [Fact]
    public void A_damaged_session_is_kept_aside_and_the_step_back_is_used()
    {
        var path = NewPath();
        try
        {
            SessionStore.Save(path, Tabs(4));
            SessionStore.Save(path, Tabs(5)); // the 4-tab one becomes the step back
            File.WriteAllText(path, "{ damaged by a power cut");
            var loaded = SessionStore.Load(path);
            Assert.Equal(4, loaded!.TabCount);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "session.json.damaged-*"));
        }
        finally { Clean(path); }
    }

    [Fact]
    public void With_both_files_gone_bad_the_newest_earlier_session_is_used()
    {
        var path = NewPath();
        try
        {
            SessionStore.KeepAtStart(path, Tabs(7) with { Saved = DateTime.UtcNow.AddHours(-1) });
            File.WriteAllText(path, "x");
            File.WriteAllText(path + ".bak", "y");
            Assert.Equal(7, SessionStore.Load(path)!.TabCount);
        }
        finally { Clean(path); }
    }

    [Fact]
    public void The_session_found_at_start_is_kept_before_anything_saves_over_it()
    {
        var path = NewPath();
        try
        {
            SessionStore.Save(path, Tabs(12));
            var found = SessionStore.Load(path);
            SessionStore.KeepAtStart(path, found);
            SessionStore.Save(path, Tabs(1)); // an old copy saved over the newer one, or a mistake
            var earlier = SessionStore.Backups(path, count: true);
            Assert.Contains(earlier, b => b.Tabs == 12);
            Assert.Equal(12, SessionStore.LoadBackup(earlier.First(b => b.Tabs == 12).Path)!.TabCount);
        }
        finally { Clean(path); }
    }

    [Fact]
    public void Closing_most_tabs_at_once_keeps_what_was_there()
    {
        var path = NewPath();
        try
        {
            SessionStore.Save(path, Tabs(20) with { Saved = DateTime.UtcNow.AddMinutes(-1) });
            SessionStore.Save(path, Tabs(2));
            Assert.Contains(SessionStore.Backups(path, count: true), b => b.Tabs == 20);
            Assert.True(SessionStore.Shrinks(20, 2));
            Assert.False(SessionStore.Shrinks(20, 15));
            Assert.False(SessionStore.Shrinks(2, 0)); // one or two tabs: nothing worth keeping twice
        }
        finally { Clean(path); }
    }

    [Fact]
    public void Earlier_sessions_keep_the_last_five_and_one_a_day_for_a_week()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        var times = new List<DateTime>();
        for (var d = 0; d < 10; d++) for (var h = 0; h < 3; h++) times.Add(now.AddDays(-d).AddHours(-h * 2));
        var keep = SessionStore.Keep(times, now);
        foreach (var t in times.OrderByDescending(t => t).Take(5)) Assert.Contains(t, keep);
        Assert.DoesNotContain(now.AddDays(-9), keep); // older than a week, not among the last five
        Assert.True(keep.Count <= 5 + 7);
    }

    [Fact]
    public void Closed_windows_and_back_and_forward_come_back_after_a_restart()
    {
        var path = NewPath();
        try
        {
            var tab = new SessionTab("https://c.test/", "C", false, Muted: true,
                Back: [new NavStep("https://b.test/", "B"), new NavStep("https://a.test/", "A"), new NavStep("javascript:alert(1)", "x")],
                Forward: [new NavStep("https://d.test/", "D")]);
            var window = new SessionWindow(Tabs(3, "w").Tabs, 1);
            var state = SessionStore.Snapshot([tab], 0) with
            {
                Closed = [new ClosedEntry("https://w.test/1", "Tab 1", window, DateTime.UtcNow), new ClosedEntry("https://x.test/", "X")],
            };
            SessionStore.Save(path, state);
            var loaded = SessionStore.Load(path)!;
            var t = loaded.Tabs[0];
            Assert.True(t.Muted);
            Assert.Equal(["https://b.test/", "https://a.test/"], t.Back!.Select(s => s.Url)); // a script address is never kept
            Assert.Equal("https://d.test/", t.Forward![0].Url);
            Assert.Equal(3, loaded.Closed![0].Window!.Tabs.Count);
            Assert.Null(loaded.Closed[1].Window);
        }
        finally { Clean(path); }
    }

    [Fact]
    public void A_start_fresh_session_says_so()
    {
        var path = NewPath();
        try
        {
            SessionStore.Save(path, Tabs(3) with { Fresh = true });
            Assert.True(SessionStore.Load(path)!.Fresh);
            SessionStore.Delete(path);
            Assert.False(Directory.Exists(SessionStore.BackupFolder(path)));
            Assert.Null(SessionStore.Load(path));
        }
        finally { Clean(path); }
    }

    [Fact]
    public void A_session_is_written_locked()
    {
        var path = NewPath();
        try
        {
            var vault = Vault.ForTests(new byte[32]);
            SessionStore.Save(path, Tabs(2), vault);
            Assert.True(Vault.IsLocked(File.ReadAllBytes(path)));
            Assert.Equal(2, SessionStore.Load(path, vault)!.TabCount);
        }
        finally { Clean(path); }
    }

    // ---- Back and Forward kept by Vireo (NavTrail) ----

    private static NavStep S(string x) => new($"https://{x}.test/", x.ToUpperInvariant());

    [Fact]
    public void The_trail_follows_the_engine_and_leaves_out_the_start_page()
    {
        var trail = new NavTrail();
        trail.FromEngine([new NavStep("https://vireo.test/newtab.html", ""), S("a"), S("b"), S("c")], 3);
        Assert.Equal(["https://b.test/", "https://a.test/"], trail.Back()!.Select(s => s.Url));
        Assert.Null(trail.Forward());
        trail.FromEngine([new NavStep("https://vireo.test/newtab.html", ""), S("a"), S("b"), S("c")], 1);
        Assert.Equal(["https://b.test/", "https://c.test/"], trail.Forward()!.Select(s => s.Url));
    }

    [Fact]
    public void After_a_restart_back_goes_past_the_engine_in_place_and_forward_comes_back()
    {
        var trail = new NavTrail();
        trail.Restore("https://c.test/", "C", [S("b"), S("a")], null);
        trail.FromEngine([S("c")], 0); // the woken tab: the engine knows only this page
        Assert.True(trail.CanBackBeyond);
        Assert.Equal("https://b.test/", trail.StepBack()!.Url);
        trail.FromEngine([S("b")], 0); // moved in place: still one page in the engine
        Assert.Equal(["https://a.test/"], trail.Back()!.Select(s => s.Url));
        Assert.Equal(["https://c.test/"], trail.Forward()!.Select(s => s.Url));
        Assert.True(trail.CanForwardBeyond);
        Assert.Equal("https://c.test/", trail.StepForward()!.Url);
        trail.FromEngine([S("b"), S("c")], 1); // Forward opened as a new step
        Assert.Equal(["https://b.test/", "https://a.test/"], trail.Back()!.Select(s => s.Url));
        Assert.Null(trail.Forward());
    }

    [Fact]
    public void A_new_page_drops_the_remembered_forward_pages()
    {
        var trail = new NavTrail();
        trail.Restore("https://b.test/", "B", [S("a")], [S("c")]);
        trail.FromEngine([S("b")], 0);
        trail.FromEngine([S("b"), S("x")], 1); // a link clicked
        Assert.Null(trail.Forward());
        Assert.Equal(["https://b.test/", "https://a.test/"], trail.Back()!.Select(s => s.Url));
    }

    [Fact]
    public void A_tab_put_to_sleep_keeps_its_back_and_forward()
    {
        var trail = new NavTrail();
        trail.FromEngine([S("a"), S("b"), S("c"), S("d")], 2);
        trail.Detach(); // asleep: its engine is gone
        trail.FromEngine([S("c")], 0); // woken
        Assert.Equal(["https://b.test/", "https://a.test/"], trail.Back()!.Select(s => s.Url));
        Assert.Equal(["https://d.test/"], trail.Forward()!.Select(s => s.Url));
        Assert.True(trail.CanBackBeyond);
    }

    [Fact]
    public void The_engines_answer_is_read()
    {
        var trail = new NavTrail();
        Assert.True(trail.FromEngineJson("""{"currentIndex":1,"entries":[{"id":1,"url":"https://a.test/","title":"A"},{"id":2,"url":"https://b.test/","title":"B"}]}"""));
        Assert.Equal("A", trail.Back()![0].Title);
        Assert.False(trail.FromEngineJson("not json"));
    }
}
