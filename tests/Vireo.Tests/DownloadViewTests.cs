using Vireo.Downloads;
using Xunit;

namespace Vireo.Tests;

// The downloads list's words and figures, the same in the browser's panel and the tray window.
public class DownloadViewTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 18, 41, 0);
    private const long MB = 1024 * 1024;

    private static DownloadItem Item(DownloadState state, long total = 24 * MB, string name = "report.pdf", DateTime? created = null, DateTime? completed = null, string? error = null) =>
        new() { Url = "https://www.files.example.net/x/" + name, FileName = name, Folder = @"C:\Downloads", State = state, Total = total, Error = error, CreatedAt = created ?? Now.AddMinutes(-5), CompletedAt = completed };

    [Fact]
    public void Days_are_said_once_in_the_heading_and_rows_say_only_the_time()
    {
        Assert.Equal("Today", DownloadView.DayName(Now.Date, Now.Date));
        Assert.Equal("Yesterday", DownloadView.DayName(Now.Date.AddDays(-1), Now.Date));
        Assert.Equal("Monday 7 December", DownloadView.DayName(new DateTime(2026, 12, 7), Now.Date));
        Assert.Equal("7 December 2025", DownloadView.DayName(new DateTime(2025, 12, 7), Now.Date));
        var done = DownloadView.Row(Item(DownloadState.Completed, completed: new DateTime(2026, 12, 7, 20, 48, 0)), null, Now);
        Assert.Equal("Monday 7 December", done.Group);
        Assert.Equal("24.0 MB · 20:48 · files.example.net", done.Figures);
        Assert.DoesNotContain("Dec", done.Figures);
    }

    [Fact]
    public void Running_waiting_paused_and_failed_are_now_and_come_first_in_that_order()
    {
        var done = Item(DownloadState.Completed, completed: Now.AddMinutes(-1));
        var failed = Item(DownloadState.Failed, error: "The disk is full.");
        var paused = Item(DownloadState.Paused);
        var live = Item(DownloadState.Downloading, created: Now.AddHours(-3));
        var waiting = Item(DownloadState.Queued);
        var order = DownloadView.Order(new[] { done, failed, paused, live, waiting }.Select(i => (i, (ProfileTag?)null)), Now).Select(x => x.Item).ToList();
        Assert.Equal([live, waiting, paused, failed, done], order);
        Assert.All(order.Take(4), i => Assert.Equal("Now", DownloadView.GroupOf(i, Now)));
    }

    [Fact]
    public void A_moved_file_stays_in_its_day_greyed_not_in_now()
    {
        var gone = Item(DownloadState.Failed, error: DownloadEngine.MissingFile, completed: Now.AddDays(-1).AddHours(-2));
        var row = DownloadView.Row(gone, null, Now);
        Assert.Equal("missing", row.Kind);
        Assert.Equal("Yesterday", row.Group);
        Assert.Equal("Moved or deleted", row.Word);
    }

    [Fact]
    public void Sizes_use_one_unit_for_both_figures()
    {
        Assert.Equal("0.63 / 1.78 GB", DownloadView.Sizes(640 * MB, 1820 * MB));
        Assert.Equal("165 / 248 MB", DownloadView.Sizes(165 * MB, 248 * MB));
        Assert.Equal("9.5 / 24.0 MB", DownloadView.Sizes((long)(9.5 * MB), 24 * MB));
        Assert.Equal("300 / 600 KB", DownloadView.Sizes(300 * 1024, 600 * 1024));
    }

    [Theory]
    [InlineData(3, "5 s left")]
    [InlineData(22, "20 s left")]
    [InlineData(59, "55 s left")]
    [InlineData(130, "2 min left")]
    [InlineData(3600, "1 h left")]
    [InlineData(4200, "1 h 10 min left")]
    public void Time_left_is_short_and_round(int seconds, string said) => Assert.Equal(said, DownloadView.Left(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void A_running_download_keeps_its_time_left_apart_so_it_is_never_cut()
    {
        var live = Item(DownloadState.Downloading, total: 100 * MB);
        live.Segments.Add(new Segment { Start = 0, End = 100 * MB - 1, Done = 40 * MB });
        live.Speed = 2 * MB;
        var row = DownloadView.Row(live, null, Now);
        Assert.Equal("40 / 100 MB · 2.0 MB/s", row.Figures);
        Assert.Equal("30 s left", row.Right);
        Assert.Equal(0.4, row.Share, 2);
    }

    [Fact]
    public void The_summary_speaks_of_the_downloads_not_of_connections()
    {
        var a = Item(DownloadState.Downloading, total: 100 * MB);
        a.Segments.Add(new Segment { Start = 0, End = 100 * MB - 1, Done = 40 * MB });
        a.Speed = 1 * MB;
        a.ActiveConnections = 8;
        var b = Item(DownloadState.Downloading, total: 10 * MB);
        b.Segments.Add(new Segment { Start = 0, End = 10 * MB - 1, Done = 5 * MB });
        b.Speed = 1 * MB;
        var s = DownloadView.Summary([a, b]);
        Assert.True(s.Active);
        Assert.Equal(("2.0", "MB/s"), (s.Num, s.Unit));
        Assert.Equal("2 downloading", s.Count);
        Assert.Equal("all done in about 1 min", s.Done);
        Assert.DoesNotContain("connection", s.Count + s.Done);
        Assert.False(DownloadView.Summary([Item(DownloadState.Completed)]).Active); // nothing running: no speed at all
    }

    [Theory]
    [InlineData("The server refused the download. Open the page again and retry.", "The server refused it: the link may have expired")]
    [InlineData("Could not reach the server. Check the connection and retry.", "Could not reach the server")]
    [InlineData("The disk is full.", "The disk is full")]
    [InlineData("The server answered 503.", "The server answered 503")]
    [InlineData(null, "It stopped")]
    public void A_failed_download_says_why_in_a_few_words(string? error, string said) => Assert.Equal(said, DownloadView.Reason(error));

    [Fact]
    public void After_a_restart_the_stopped_downloads_are_counted_across_profiles()
    {
        var p = Item(DownloadState.Paused); p.StoppedByClose = true;
        var w = Item(DownloadState.Paused); w.StoppedByClose = true;
        var mine = Item(DownloadState.Paused); // paused by the person: not counted
        var note = DownloadView.Restarted([(p, new ProfileTag("Personal", "#3DDBB9")), (w, new ProfileTag("Work", "#E0A458")), (mine, null)]);
        Assert.NotNull(note);
        Assert.Equal("2 downloads were stopped", note!.Title);
        Assert.Contains("in Personal and Work", note.Detail);
        Assert.Null(DownloadView.Restarted([(mine, null)]));
    }
}
