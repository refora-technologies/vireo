using System.IO;
using Vireo.Models;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// Which tab takes over when the one on screen closes (always one right beside it), and a new tab in front when Vireo closed
/// is the tab it opens on next time.
/// </summary>
public class TabPlaceTests
{
    private static List<BrowserTab> Row(int n) => [.. Enumerable.Range(0, n).Select(i => new BrowserTab { Url = $"https://t{i}.test/" })];

    [Fact]
    public void Closing_a_tab_shows_the_one_to_its_right()
    {
        var row = Row(5);
        Assert.Equal(2, MainWindow.NextAfterClose(row, 2)); // the old index 3, now in its place
        Assert.Equal(0, MainWindow.NextAfterClose(row, 0));
    }

    [Fact]
    public void Closing_the_last_tab_shows_the_one_to_its_left()
    {
        var row = Row(4);
        Assert.Equal(2, MainWindow.NextAfterClose(row, 3));
    }

    [Fact]
    public void Closing_the_only_tab_has_no_next()
    {
        Assert.Equal(-1, MainWindow.NextAfterClose(Row(1), 0));
        Assert.Equal(-1, MainWindow.NextAfterClose(Row(3), 7));
    }

    [Fact]
    public void A_tab_a_page_opened_goes_back_towards_that_page_at_the_end_of_its_run()
    {
        // [A, L1, L2, B]: L1 and L2 were opened from A.
        var row = Row(4);
        row[1].OpenedFrom = row[0];
        row[2].OpenedFrom = row[0];
        // Closing L2 (the last A opened): back to L1 beside it, not on to B.
        Assert.Equal(1, MainWindow.NextAfterClose(row, 2));
        // Closing L1: L2 (also from A) is beside it on the right.
        Assert.Equal(1, MainWindow.NextAfterClose(row, 1));
    }

    [Fact]
    public void A_tab_whose_page_is_gone_goes_to_its_right()
    {
        var row = Row(3);
        row[1].OpenedFrom = new BrowserTab { Url = "https://closed.test/" };
        Assert.Equal(1, MainWindow.NextAfterClose(row, 1));
    }

    [Fact]
    public void The_result_is_always_beside_the_closed_tab()
    {
        var row = Row(6);
        row[3].OpenedFrom = row[0];
        for (var i = 0; i < row.Count; i++)
        {
            var next = MainWindow.NextAfterClose(row, i);
            Assert.InRange(next, i - 1, i); // the old left one keeps its place; the old right one moves into the closed one's
        }
    }

    [Fact]
    public void A_new_tab_in_front_keeps_its_place_in_the_session()
    {
        var state = SessionStore.Snapshot(
        [
            new SessionTab("https://a.test/", "A", false),
            new SessionTab("", "New tab", false),
            new SessionTab("https://b.test/", "B", false),
        ], active: 1, activeIsStart: true);
        Assert.Equal(["https://a.test/", "https://b.test/"], state.Tabs.Select(t => t.Url));
        Assert.Equal(1, state.StartAt);
    }

    [Fact]
    public void A_new_tab_at_the_end_is_kept_after_the_pages()
    {
        var state = SessionStore.Snapshot([new SessionTab("https://a.test/", "A", false), new SessionTab("", "", false)], active: 1, activeIsStart: true);
        Assert.Equal(1, state.StartAt);
        Assert.Equal(0, state.Active);
    }

    [Fact]
    public void A_page_in_front_keeps_no_start_place()
    {
        var state = SessionStore.Snapshot([new SessionTab("https://a.test/", "A", false), new SessionTab("", "", false)], active: 0);
        Assert.Null(state.StartAt);
        Assert.Equal(0, state.Active);
    }

    [Fact]
    public void A_new_tab_alone_keeps_nothing()
    {
        var state = SessionStore.Snapshot([new SessionTab("", "", false)], active: 0, activeIsStart: true);
        Assert.Empty(state.Tabs);
        Assert.Null(state.StartAt);
    }

    [Theory]
    [InlineData(0, 3, 0)]
    [InlineData(3, 3, 3)]
    [InlineData(4, 3, null)]
    [InlineData(-1, 3, null)]
    [InlineData(0, 0, null)]
    [InlineData(null, 3, null)]
    public void A_start_place_must_fit_the_tabs(int? at, int tabs, int? expected) => Assert.Equal(expected, SessionStore.StartPlace(at, tabs));

    [Fact]
    public void The_start_place_survives_the_disk_for_every_window()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-startat-" + Guid.NewGuid().ToString("N")[..8], "session.json");
        try
        {
            var tabs = new List<SessionTab> { new("https://a.test/", "A", false), new("https://b.test/", "B", false) };
            var state = new SessionState(tabs, 0, More: [new SessionWindow(tabs, 1, StartAt: 2)], StartAt: 1);
            SessionStore.Save(path, state);
            var loaded = SessionStore.Load(path);
            Assert.NotNull(loaded);
            Assert.Equal(1, loaded!.StartAt);
            Assert.Equal(2, loaded.More![0].StartAt);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { /* gone */ } }
    }
}
