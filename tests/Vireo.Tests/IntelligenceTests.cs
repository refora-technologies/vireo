using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>Browser intelligence: frecency ranking, finishing a site's name, sums, duplicate and stale tabs, app offers, learned use.</summary>
public class IntelligenceTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);

    [Fact]
    public void Frecency_favours_recent_use_over_old_heavy_use()
    {
        var thisWeek = Frecency.Score(10, Now.AddDays(-2), Now);
        var lastYear = Frecency.Score(50, Now.AddDays(-300), Now);
        Assert.True(thisWeek > lastYear, $"{thisWeek} vs {lastYear}");
        Assert.True(Frecency.Score(20, Now, Now) > Frecency.Score(2, Now, Now), "more visits count more");
        Assert.Equal(0, Frecency.Score(0, Now, Now));
    }

    [Fact]
    public void A_site_is_the_same_with_or_without_www()
    {
        Assert.Equal("youtube.com", Frecency.Site("WWW.YouTube.com"));
        Assert.Equal("youtube.com", Frecency.SiteOf("https://www.youtube.com/watch?v=1"));
        Assert.Null(Frecency.SiteOf("file:///c:/a.txt"));
    }

    [Fact]
    public void Suggestions_rank_by_frecency_and_the_site_typed()
    {
        using var lib = new Library(null);
        for (var i = 0; i < 12; i++) lib.Visit("https://news.test/today", "News today", DateTime.Now.AddHours(-i));
        lib.Visit("https://newsletter.test/", "Old letter", DateTime.Now.AddDays(-200));
        lib.Visit("https://example.test/news", "Some news", DateTime.Now);
        var hits = lib.Search("news");
        Assert.Equal("https://news.test/today", hits[0].Url); // often and lately, and the site's own name
        Assert.Equal("https://example.test/news", hits[^1].Url); // only a word in the address
    }

    [Fact]
    public void Site_use_adds_up_all_pages_of_a_site()
    {
        using var lib = new Library(null);
        lib.Visit("https://www.youtube.com/watch?v=1", "a");
        lib.Visit("https://youtube.com/watch?v=2", "b");
        lib.Visit("https://youtube.com/watch?v=2", "b");
        lib.Visit("https://other.test/", "c");
        var use = lib.SiteUse(DateTime.Now);
        Assert.Equal(3, use["youtube.com"].Visits);
        Assert.True(use["youtube.com"].Score > use["other.test"].Score);
    }

    [Theory]
    [InlineData("yout", "youtube.com")]
    [InlineData("YouT", "YouTube.com")]
    [InlineData("www.you", "www.youtube.com")]
    public void The_top_site_name_is_finished_after_what_was_typed(string typed, string expected)
    {
        Assert.Equal(expected, Omni.InlineCompletion(typed, ["https://www.youtube.com/watch?v=1", "https://yourbank.test/"]));
    }

    [Theory]
    [InlineData("y")]            // one letter is too little
    [InlineData("you tube")]     // a search
    [InlineData("youtube.com/")] // an address with a path
    [InlineData("tube")]         // the middle of a name
    [InlineData("youtube.com")]  // already whole
    public void Nothing_is_finished_when_it_would_get_in_the_way(string typed)
    {
        Assert.Null(Omni.InlineCompletion(typed, ["https://www.youtube.com/"]));
    }

    [Theory]
    [InlineData("12*4+2", 50)]
    [InlineData("=(3+4)/2", 3.5)]
    [InlineData("2^10", 1024)]
    [InlineData("2^3^2", 512)]
    [InlineData("7 x 6", 42)]
    [InlineData("10 - 3", 7)]
    [InlineData("=10-3", 7)]
    [InlineData("-2*-3", 6)]
    [InlineData("1.5 + 1.25", 2.75)]
    public void Sums_are_answered(string text, double expected)
    {
        Assert.True(Omni.TryCalculate(text, out var v));
        Assert.Equal(expected, v, 9);
    }

    [Theory]
    [InlineData("2026-12-03")]   // a date
    [InlineData("555-1234")]     // a phone number
    [InlineData("42")]           // just a number
    [InlineData("-5")]
    [InlineData("c++ tutorial")] // a search
    [InlineData("1/0")]          // no finite answer
    [InlineData("(2+3")]         // unfinished
    [InlineData("box 2*3")]
    public void Ordinary_searches_never_turn_into_sums(string text)
    {
        Assert.False(Omni.TryCalculate(text, out _));
    }

    [Fact]
    public void Answers_are_written_plainly()
    {
        Assert.Equal("0.333333333", Omni.FormatNumber(1.0 / 3));
        Assert.Equal("1,024", Omni.FormatNumber(1024));
        Assert.Equal("0.3", Omni.FormatNumber(0.1 + 0.2));
    }

    private sealed record T(string Url, bool Active = false, bool Pinned = false);

    [Fact]
    public void Duplicate_tabs_keep_the_one_on_screen_and_never_offer_pinned_ones()
    {
        var a1 = new T("https://a.test/x");
        var a2 = new T("https://a.test/x#part", Active: true);
        var a3 = new T("https://a.test/x/");
        var b1 = new T("https://b.test/", Pinned: true);
        var b2 = new T("https://b.test/");
        var c = new T("https://c.test/");
        var extra = TabSense.Duplicates([a1, a2, a3, b1, b2, c], t => t.Url, t => t.Active, t => t.Pinned);
        Assert.Contains(a1, extra);
        Assert.Contains(a3, extra);
        Assert.DoesNotContain(a2, extra); // the one on screen stays
        Assert.Contains(b2, extra);
        Assert.DoesNotContain(b1, extra); // the pinned one stays
        Assert.DoesNotContain(c, extra);
    }

    [Fact]
    public void Only_tabs_left_alone_for_days_are_stale()
    {
        Assert.True(TabSense.IsStale(Now.AddDays(-4), Now, active: false, pinned: false, playing: false));
        Assert.False(TabSense.IsStale(Now.AddHours(-30), Now, false, false, false));
        Assert.False(TabSense.IsStale(Now.AddDays(-9), Now, active: true, false, false));
        Assert.False(TabSense.IsStale(Now.AddDays(-9), Now, false, pinned: true, false));
        Assert.False(TabSense.IsStale(Now.AddDays(-9), Now, false, false, playing: true));
    }

    [Fact]
    public void An_app_is_offered_once_after_real_visits()
    {
        Assert.False(AppSense.ShouldOffer(AppSense.OfferAfterVisits - 1, false, false, false));
        Assert.True(AppSense.ShouldOffer(AppSense.OfferAfterVisits, false, false, false));
        Assert.False(AppSense.ShouldOffer(50, alreadyOffered: true, false, false));
        Assert.False(AppSense.ShouldOffer(50, false, installed: true, false));
        Assert.False(AppSense.ShouldOffer(50, false, false, appWindowOpen: true));
    }

    [Theory]
    [InlineData("you", "YouTube", false, true)]
    [InlineData("yo", "YouTube", false, false)] // the catalogue needs three letters
    [InlineData("yo", "YouTube", true, true)]   // an installed app two
    [InlineData("tube", "YouTube", false, false)]
    [InlineData("goo", "Gmail", false, false)]
    [InlineData("Lens", "Google Lens", false, false)] // a later word does not count ("link" is not Family Link)
    [InlineData("Goo", "Google Lens", false, true)]
    public void Apps_match_the_start_of_their_name(string typed, string name, bool installed, bool matches)
    {
        Assert.Equal(matches, AppSense.NameMatches(typed, name, installed));
    }

    [Fact]
    public void Use_is_learned_kept_and_cleared()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "tmp", Guid.NewGuid().ToString("N"), "learned.json");
        var m = new UseMemory(path);
        Assert.Equal(0, m.Score("app:youtube", DateTime.UtcNow));
        m.Note("app:youtube");
        m.Note("app:youtube");
        m.Note("app:gmail");
        m.MarkOffered("www.youtube.com");
        var again = new UseMemory(path);
        Assert.Equal(2, again.Find("app:youtube")!.Count);
        Assert.True(again.Score("app:youtube", DateTime.UtcNow) > again.Score("app:gmail", DateTime.UtcNow));
        Assert.True(again.WasOffered("youtube.com"));
        again.Clear();
        Assert.True(new UseMemory(path).IsEmpty);
    }

    [Fact]
    public void A_tab_remembers_when_it_was_last_looked_at_across_restarts()
    {
        var seen = new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
        var json = System.Text.Json.JsonSerializer.Serialize(new SessionTab("https://a.test/", "A", false, Seen: seen));
        Assert.Equal(seen, System.Text.Json.JsonSerializer.Deserialize<SessionTab>(json)!.Seen);
        // An older session file without it still reads.
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<SessionTab>("{\"Url\":\"https://a.test/\",\"Title\":\"A\",\"Pinned\":false}")!.Seen);
    }
}
