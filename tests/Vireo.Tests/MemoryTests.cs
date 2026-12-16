using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>Remembering windows (screen, size, state), where you were in pages, and per-page places.</summary>
public class MemoryTests
{
    private static readonly ScreenInfo Main = new(@"\\.\DISPLAY1", new(0, 0, 2560, 1440), new(0, 0, 2560, 1392), 144, true);
    private static readonly ScreenInfo Side = new(@"\\.\DISPLAY2", new(2560, 0, 1920, 1080), new(2560, 0, 1920, 1040), 96, false);

    [Fact]
    public void An_app_window_knows_its_profile_before_its_place_is_looked_up()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Vireo"))) dir = Path.GetDirectoryName(dir);
        var code = File.ReadAllText(Path.Combine(dir!, "src", "Vireo", "MainWindow.Privacy.cs"));
        var set = code.IndexOf("Profile = Core.ProfileContext.Get(app.Profile);", StringComparison.Ordinal);
        Assert.InRange(set, 1, code.IndexOf("            JoinWindows();", StringComparison.Ordinal));
    }

    [Fact]
    public void A_window_snapped_to_a_side_comes_back_exactly_there_border_and_all()
    {
        // The invisible border of a snapped window lies 7 px past the screen's edge on three sides.
        var w = Side.Work;
        var place = new WindowPlace(w.X - 7, w.Y, w.Width / 2 + 14, w.Height + 7, "normal", "\\\\.\\DISPLAY99", Side.Bounds.ToArray(), Side.Dpi); // (Windows had renamed the screen)
        var (rect, screen) = WindowMemory.Fit(place, [Main, Side]);
        Assert.Equal(new PixelRect(place.X, place.Y, place.Width, place.Height), rect);
        Assert.Equal(Side.Name, screen.Name);
    }

    [Fact]
    public void A_maximized_window_sent_to_another_screen_belongs_there()
    {
        var left = new PixelRect(Main.Work.X + 60, Main.Work.Y + 40, 900, 600);
        var r = WindowMemory.OnScreen(left, Side, [Main, Side]);
        Assert.Equal(Side.Name, WindowMemory.ScreenFor(r, [Main, Side])!.Name);
        Assert.Equal(left, WindowMemory.OnScreen(left, Main, [Main, Side]));
    }

    [Fact]
    public void A_screen_that_goes_away_does_not_take_the_windows_place_with_it()
    {
        var home = new WindowPlace(Side.Work.X + 100, Side.Work.Y + 50, 1000, 700, "normal", Side.Name, Side.Bounds.ToArray(), Side.Dpi);
        var pushed = new WindowPlace(40, 40, 1000, 700, "normal", Main.Name, Main.Bounds.ToArray(), Main.Dpi);
        Assert.Same(home, WindowMemory.ToRemember(pushed, home, [Main], movedByHand: false)); // Windows put it there
        Assert.Same(pushed, WindowMemory.ToRemember(pushed, home, [Main], movedByHand: true)); // the person did
        Assert.Same(pushed, WindowMemory.ToRemember(pushed, home, [Main, Side], movedByHand: false)); // its screen is there: it was moved
        Assert.Same(home, WindowMemory.ToRemember(null, home, [Main, Side], movedByHand: false));
    }

    [Fact]
    public void A_window_comes_back_on_its_own_screen_where_it_was()
    {
        var place = new WindowPlace(2700, 100, 1200, 800, "normal", Side.Name, Side.Bounds.ToArray(), 96);
        var (rect, screen) = WindowMemory.Fit(place, [Main, Side]);
        Assert.Equal(Side, screen);
        Assert.Equal(new PixelRect(2700, 100, 1200, 800), rect);
    }

    [Fact]
    public void A_screen_that_is_gone_sends_the_window_to_the_main_screen_same_size_fully_visible()
    {
        var place = new WindowPlace(2700, 100, 1200, 800, "maximized", Side.Name, Side.Bounds.ToArray(), 144);
        var (rect, screen) = WindowMemory.Fit(place, [Main]);
        Assert.Equal(Main, screen);
        Assert.Equal(1200, rect.Width);
        Assert.Equal(800, rect.Height);
        Assert.True(rect.X >= Main.Work.X && rect.Right <= Main.Work.Right && rect.Y >= Main.Work.Y && rect.Bottom <= Main.Work.Bottom);
    }

    [Fact]
    public void A_screen_whose_scaling_changed_keeps_the_window_looking_the_same_size()
    {
        // Saved at 96 dpi; the same screen is now at 144 dpi (150%): the window takes 1.5 times the pixels.
        var now = Side with { Dpi = 144 };
        var place = new WindowPlace(2600, 40, 1000, 600, "normal", Side.Name, Side.Bounds.ToArray(), 96);
        var (rect, _) = WindowMemory.Fit(place, [Main, now]);
        Assert.Equal(1500, rect.Width);
        Assert.Equal(900, rect.Height);
        Assert.True(rect.Right <= now.Work.Right && rect.Bottom <= now.Work.Bottom);
    }

    [Fact]
    public void A_window_too_big_for_its_screen_now_is_shrunk_to_fit()
    {
        var place = new WindowPlace(-50, -50, 5000, 3000, "normal", Main.Name, Main.Bounds.ToArray(), 144);
        var (rect, _) = WindowMemory.Fit(place, [Main]);
        Assert.Equal(Main.Work, rect);
    }

    [Fact]
    public void Screens_that_swapped_names_are_told_apart_by_their_place()
    {
        // DISPLAY1 and DISPLAY2 swapped names after a restart: the window follows its screen's place, not its name.
        var swappedMain = Main with { Name = Side.Name };
        var swappedSide = Side with { Name = Main.Name };
        var place = new WindowPlace(2700, 100, 1200, 800, "normal", Side.Name, Side.Bounds.ToArray(), 96);
        var (_, screen) = WindowMemory.Fit(place, [swappedMain, swappedSide]);
        Assert.Equal(swappedSide, screen);
    }

    [Fact]
    public void The_whole_session_survives_the_disk_with_places_scroll_video_and_mini_mode()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-mem-" + Guid.NewGuid().ToString("N")[..8], "session.json");
        try
        {
            var state = SessionStore.Snapshot([new SessionTab("https://a.test/", "A", false, Scroll: 1234, Video: 61.5, Playing: true), new SessionTab("https://b.test/", "B", true)], 0)
                with
                {
                    Place = new WindowPlace(10, 20, 1300, 900, "maximized", Main.Name, Main.Bounds.ToArray(), 144),
                    Look = new WindowLook("Downloads"),
                    Mini = true,
                    Closed = [new ClosedEntry("https://c.test/", "C")],
                    More = [new SessionWindow([new SessionTab("https://d.test/", "D", false)], 0, new WindowPlace(2600, 0, 800, 600, "normal", Side.Name, Side.Bounds.ToArray(), 96))],
                };
            SessionStore.Save(path, state);
            var loaded = SessionStore.Load(path)!;
            Assert.Equal(state.Tabs, loaded.Tabs);
            Assert.Equal(1234, loaded.Tabs[0].Scroll);
            Assert.Equal(61.5, loaded.Tabs[0].Video);
            Assert.True(loaded.Tabs[0].Playing);
            Assert.Equal("maximized", loaded.Place!.State);
            Assert.Equal(Main.Bounds.ToArray(), loaded.Place.MonitorRect);
            Assert.Equal("Downloads", loaded.Look!.Panel);
            Assert.True(loaded.Mini);
            Assert.Equal("https://c.test/", Assert.Single(loaded.Closed!).Url);
            Assert.Equal(2600, loaded.More![0].Place!.X);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { /* gone */ } }
    }

    [Fact]
    public void An_older_session_file_without_the_new_parts_still_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-old-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            File.WriteAllText(path, """{"Tabs":[{"Url":"https://www.youtube.com/","Title":"YouTube","Pinned":false}],"Active":0,"More":null}""");
            var loaded = SessionStore.Load(path)!;
            Assert.Equal("https://www.youtube.com/", loaded.Tabs[0].Url);
            Assert.Equal(0, loaded.Tabs[0].Scroll);
            Assert.Null(loaded.Place);
            Assert.False(loaded.Mini);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Nonsense_from_a_page_or_a_damaged_file_is_not_used()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-bad-place-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            File.WriteAllText(path, """{"Tabs":[{"Url":"https://a.test/","Title":"A","Pinned":false,"Scroll":-5,"Video":1e300}],"Active":0,"Place":{"X":0,"Y":0,"Width":3,"Height":2,"State":"weird"}}""");
            var loaded = SessionStore.Load(path)!;
            Assert.Equal(0, loaded.Tabs[0].Scroll);
            Assert.True(loaded.Tabs[0].Video <= 7 * 24 * 3600);
            Assert.Null(loaded.Place); // a 3 by 2 pixel window is not a place
            Assert.Equal("normal", SessionStore.Valid(new WindowPlace(0, 0, 800, 600, "weird"))!.State);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void A_video_is_remembered_until_it_is_nearly_finished_and_one_video_is_one_place()
    {
        var places = new PlaceMemory(null);
        places.Note("https://www.youtube.com/watch?v=abc123DEF45&t=3", "Song", 0, 75, 300, article: false);
        var found = places.Find("https://www.youtube.com/watch?v=abc123DEF45&list=x");
        Assert.NotNull(found);
        Assert.Equal(75, found!.Video);
        places.Note("https://www.youtube.com/watch?v=abc123DEF45", "Song", 0, 295, 300, article: false); // watched to the end
        Assert.Null(places.Find("https://www.youtube.com/watch?v=abc123DEF45"));
    }

    [Fact]
    public void Only_articles_keep_a_reading_spot_and_places_survive_the_disk()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-places-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            var places = new PlaceMemory(path);
            places.Note("https://news.test/story#top", "Story", 2400, 0, 0, article: true);
            places.Note("https://shop.test/list", "Shop", 2400, 0, 0, article: false);
            Assert.Equal(2400, places.Find("https://news.test/story")!.Scroll);
            Assert.Null(places.Find("https://shop.test/list"));
            places.SaveIfChanged();
            var again = new PlaceMemory(path);
            Assert.Equal("Story", again.Find("https://news.test/story")!.Title);
            Assert.Single(again.Recent(10));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Places_are_capped()
    {
        var places = new PlaceMemory(null);
        for (var i = 0; i < PlaceMemory.MaxPlaces + 50; i++) places.Note($"https://n.test/{i}", "", 1000, 0, 0, article: true);
        Assert.Equal(PlaceMemory.MaxPlaces, places.Recent(10_000).Count);
    }
}
