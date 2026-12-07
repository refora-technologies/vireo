using Vireo.Services;
using Xunit;
using static Vireo.Services.BarIntent;

namespace Vireo.Tests;

// The hidden top bar of an app window, read from how the pointer moves. The moves are minimum-jerk paths (the shape real
// hand movements follow) sampled every 4 ms with a little jitter, against a page like a video site's: its search box starts
// 12 DIPs down (10 DIPs of free space above it), its avatar 16 down (14 free), its category buttons 76 down.
public class BarIntentTests
{
    private const double SearchGap = 10, AvatarGap = 14;

    /// <summary>A move from y0 to y1 over ms; the screen's top edge stops it at 0. Then it rests for 300 ms.</summary>
    private static List<Sample> Move(double y0, double y1, double ms, int seed, double jitter = 1.5, double report = 4)
    {
        var rnd = new Random(seed);
        var s = new List<Sample>();
        for (double t = 0; t <= ms + 300; t += 4)
        {
            var u = Math.Min(1, Math.Floor(t / report) * report / ms); // the mouse reports every `report` ms, read every 4
            var k = 10 * Math.Pow(u, 3) - 15 * Math.Pow(u, 4) + 6 * Math.Pow(u, 5);
            s.Add(new Sample(t, 500, Math.Max(0, y0 + (y1 - y0) * k + (u < 1 ? (rnd.NextDouble() - .5) * jitter : 0))));
        }
        return s;
    }

    /// <summary>When the bar would come (ms from the start), as the window decides: the edge on contact unless going down,
    /// or the watcher's reasons. Null: it never comes.</summary>
    private static (double At, string Why)? FirstReveal(List<Sample> path, double gap)
    {
        var watch = new Watch();
        for (var i = 1; i < path.Count; i++)
        {
            var now = path[i].T;
            var seen = path.GetRange(0, i + 1).Where(p => now - p.T <= 120).ToList();
            if (path[i].Y <= 3 && !MovingDown(seen, now)) return (now, "edge");
            if (watch.Wants(seen, now, gap) is { } why) return (now, why);
        }
        return null;
    }

    private static double Arrival(List<Sample> path, double y1) => path.First(p => p.Y <= Math.Max(y1, 0) + 1).T;

    [Theory]
    [InlineData(600, 32, 300)]  // the search box, an ordinary move
    [InlineData(600, 32, 160)]  // the search box, a very fast move (the flick of build e4bbf3c took these)
    [InlineData(400, 32, 600)]  // the search box, slowly
    public void A_move_to_the_search_box_never_brings_the_bar(double y0, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++) Assert.Null(FirstReveal(Move(y0, y1, ms, seed), SearchGap));
    }

    [Theory]
    [InlineData(500, 30, 250)]
    [InlineData(500, 24, 160)]
    public void A_move_to_the_avatar_never_brings_the_bar(double y0, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++) Assert.Null(FirstReveal(Move(y0, y1, ms, seed), AvatarGap));
    }

    [Fact]
    public void A_move_to_a_category_button_lower_down_never_brings_the_bar()
    {
        for (var seed = 0; seed < 40; seed++) Assert.Null(FirstReveal(Move(600, 92, 300, seed), SearchGap));
    }

    [Theory]
    [InlineData(500, 5, 400)]
    [InlineData(300, 5, 900)]   // drifting up slowly
    [InlineData(200, 7, 250)]
    public void Moving_up_into_the_free_space_above_the_search_box_brings_it_within_70_ms(double y0, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var path = Move(y0, y1, ms, seed);
            var r = FirstReveal(path, SearchGap);
            Assert.NotNull(r);
            Assert.True(r!.Value.At - Arrival(path, y1) <= 70, $"seed {seed}: {r.Value.At - Arrival(path, y1)} ms after arrival ({r.Value.Why})");
        }
    }

    [Theory]
    [InlineData(600, 32, 300)]
    [InlineData(600, 32, 160)]
    [InlineData(500, 24, 200)]
    public void A_125_Hz_mouse_read_every_4_ms_moving_to_a_top_button_never_brings_the_bar(double y0, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var path = Move(y0, y1, ms, seed, report: 8).Select(p => p with { Y = Math.Round(p.Y) }).ToList();
            Assert.Null(FirstReveal(path, SearchGap));
        }
    }

    [Theory]
    [InlineData(500, -60, 250)]
    [InlineData(600, -120, 180)]
    [InlineData(300, -30, 450)]
    public void Thrown_at_the_top_it_comes_no_later_than_the_pointer_gets_there(double y0, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var path = Move(y0, y1, ms, seed);
            var r = FirstReveal(path, SearchGap);
            Assert.NotNull(r);
            Assert.True(r!.Value.At <= Arrival(path, y1), $"seed {seed}: {r.Value.At - Arrival(path, y1)} ms late");
        }
    }

    [Fact]
    public void Resting_in_the_free_space_without_moving_up_brings_it_after_60_ms_and_going_down_through_it_does_not()
    {
        // Arrived sideways: still for a while at 6 DIPs down.
        var still = Enumerable.Range(0, 40).Select(i => new Sample(i * 4, 300 + i, 6)).ToList();
        var r = FirstReveal(still, SearchGap);
        Assert.NotNull(r);
        Assert.InRange(r!.Value.At, GapRestMs, GapRestMs + 8);

        // Coming down from above the window (a window placed lower on the screen) through the free space: nothing.
        var down = Enumerable.Range(0, 30).Select(i => new Sample(i * 4, 500, 4 + i * 1.2)).ToList();
        Assert.Null(new Watch().Wants(down, down[^1].T, 60));
    }

    // A site's own top bar, 56 DIPs deep, as measured: free to 56 everywhere but over its buttons, where it is free only
    // above them (the logo from the top, the search box from 8, the avatar from 12).
    private static double SiteDepth(double x) => x switch
    {
        >= 16 and < 140 => 0,      // the logo
        >= 400 and < 1000 => 8,    // the search box
        >= 1180 and < 1230 => 12,  // the avatar
        _ => 56,
    };

    /// <summary>A move from (x0, y0) to (x1, y1) over ms, then a rest of 300 ms; the top edge stops it at 0.</summary>
    private static List<Sample> Move2(double x0, double y0, double x1, double y1, double ms, int seed)
    {
        var rnd = new Random(seed);
        var s = new List<Sample>();
        for (double t = 0; t <= ms + 300; t += 4)
        {
            var u = Math.Min(1, t / ms);
            var k = 10 * Math.Pow(u, 3) - 15 * Math.Pow(u, 4) + 6 * Math.Pow(u, 5);
            var j = u < 1 ? (rnd.NextDouble() - .5) * 1.5 : 0;
            s.Add(new Sample(t, x0 + (x1 - x0) * k + j, Math.Max(0, y0 + (y1 - y0) * k + j)));
        }
        return s;
    }

    private static (double At, string Why)? FirstRevealOnSite(List<Sample> path)
    {
        var watch = new Watch();
        for (var i = 1; i < path.Count; i++)
        {
            var now = path[i].T;
            var seen = path.GetRange(0, i + 1).Where(p => now - p.T <= 120).ToList();
            if (path[i].Y <= 3 && !MovingDown(seen, now)) return (now, "edge");
            if (watch.Wants(seen, now, SiteDepth) is { } why) return (now, why);
        }
        return null;
    }

    [Theory]
    [InlineData(700, 400, 1205, 30, 300)]  // the avatar, from the page's middle, through the free space beside it
    [InlineData(1100, 300, 1205, 28, 220)] // the avatar, fast, from below left
    [InlineData(300, 400, 600, 30, 300)]   // the search box, from lower left, through the space between it and the logo
    [InlineData(1300, 350, 1205, 30, 260)] // the avatar, from below right
    public void Moving_up_through_the_free_space_on_the_way_to_a_button_never_brings_the_bar(double x0, double y0, double x1, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++) Assert.Null(FirstRevealOnSite(Move2(x0, y0, x1, y1, ms, seed)));
    }

    [Theory]
    [InlineData(300, 400, 300, 20, 350)]   // straight up into the space between the logo and the search box
    [InlineData(1100, 400, 1110, 30, 300)] // between the search box and the avatar
    [InlineData(250, 300, 330, 25, 300)]   // up and a little sideways, still clear of the buttons
    public void Moving_up_into_the_space_between_a_sites_buttons_brings_it_on_arrival(double x0, double y0, double x1, double y1, double ms)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var path = Move2(x0, y0, x1, y1, ms, seed);
            var r = FirstRevealOnSite(path);
            Assert.NotNull(r);
            Assert.Equal("gap", r!.Value.Why);
            Assert.True(r.Value.At - path.First(p => p.Y <= y1 + 1).T <= 70, $"seed {seed}: {r.Value.At} ms");
        }
    }

    [Fact]
    public void Where_the_page_was_not_measured_only_the_edge_counts()
    {
        for (var seed = 0; seed < 10; seed++) Assert.Null(FirstReveal(Move(500, 5, 400, seed), 0));
        for (var seed = 0; seed < 10; seed++) Assert.Null(FirstReveal(Move(300, 6, 900, seed), 0));
    }

    [Fact]
    public void The_free_space_is_read_per_column_taking_the_shallower_neighbour()
    {
        var gap = ReadGap("{\"s\":12,\"d\":[24,24,9,24,24]}")!;
        Assert.Equal(24, gap.DepthAt(2));
        Assert.Equal(9, gap.DepthAt(13));   // beside the shallow column
        Assert.Equal(9, gap.DepthAt(30));
        Assert.Equal(0, gap.DepthAt(200));  // past the measured width
        Assert.Null(ReadGap("null"));
        Assert.Null(ReadGap("\"text\""));
    }
}
