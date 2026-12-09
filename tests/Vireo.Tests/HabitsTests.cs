using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class HabitsTests
{
    private static readonly DateTime Monday9pm = new(2026, 11, 30, 21, 0, 0);

    [Fact]
    public void The_same_sitting_on_a_site_counts_once()
    {
        var h = new Habits();
        Assert.True(h.Record("https://www.youtube.com/watch?v=1", "One - YouTube", Monday9pm));
        Assert.False(h.Record("https://www.youtube.com/watch?v=2", "Two - YouTube", Monday9pm.AddMinutes(10)));
        Assert.True(h.Record("https://www.youtube.com/", "YouTube", Monday9pm.AddHours(2)));
        Assert.Equal(2, h.Sites["youtube.com"].Total);
    }

    [Fact]
    public void A_site_opened_at_this_hour_on_several_days_is_suggested_with_the_reason()
    {
        var h = new Habits();
        for (var d = 0; d < 4; d++) h.Record("https://mail.google.com/", "Inbox - Gmail", Monday9pm.AddDays(-7 * d - 1));
        var top = h.Predict("", [], Monday9pm).First();
        Assert.Equal("mail.google.com", top.Host);
        Assert.Equal("You usually open this around 9 PM", top.Reason);
    }

    [Fact]
    public void What_usually_comes_next_is_learned_and_explained()
    {
        var h = new Habits();
        var t = Monday9pm.AddDays(-10).AddHours(-12);
        for (var i = 0; i < 3; i++)
        {
            h.Record("https://github.com/", "GitHub", t);
            h.Record("https://stackoverflow.com/", "Stack Overflow", t.AddMinutes(5));
            t = t.AddDays(1);
        }
        Assert.Equal(3, h.Next["github.com"]["stackoverflow.com"]);
        var s = h.Predict("github.com", ["github.com"], Monday9pm.AddHours(-12));
        Assert.Equal("stackoverflow.com", s[0].Host);
        Assert.Equal("Usually next after GitHub", s[0].Reason);
    }

    [Fact]
    public void Sites_already_open_and_one_off_old_visits_are_not_suggested()
    {
        var h = new Habits();
        h.Record("https://news.example/", "News", Monday9pm.AddDays(-3)); // once, days ago: not a habit
        for (var i = 0; i < 3; i++) h.Record("https://youtube.com/", "YouTube", Monday9pm.AddDays(-i - 1));
        Assert.Empty(h.Predict("", ["www.youtube.com"], Monday9pm));
    }

    [Fact]
    public void Clearing_forgets_everything_and_survives_loading()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-habits-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            var h = Habits.Load(folder);
            h.Record("https://youtube.com/", "YouTube", Monday9pm);
            h.Clear();
            Assert.Empty(h.Sites);
            Assert.Empty(h.Next);
            Assert.Equal("", h.LastHost);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Only_web_pages_count()
    {
        var h = new Habits();
        Assert.False(h.Record("file:///C:/x.pdf", "x", Monday9pm));
        Assert.False(h.Record("about:blank", "", Monday9pm));
        Assert.Empty(h.Sites);
    }

    [Fact]
    public void A_suggestion_opens_the_site_and_is_named_as_a_site()
    {
        var h = new Habits();
        for (var d = 0; d < 3; d++) h.Record("https://www.bing.com/search?q=tidal+pools", "tidal pools - Search", Monday9pm.AddDays(-7 * d - 1));
        for (var d = 0; d < 3; d++) h.Record("https://www.amazon.com/", "Amazon.com. Spend less. Smile more.", Monday9pm.AddDays(-7 * d - 1).AddMinutes(30));
        for (var d = 0; d < 3; d++) h.Record("http://127.0.0.1:4173/plain.html?close10", "127.0.0.1:4173/plain.html?close10", Monday9pm.AddDays(-7 * d - 1).AddMinutes(50));
        var all = h.Predict("", [], Monday9pm);
        Assert.Equal("https://www.bing.com/", all.Single(s => s.Host == "bing.com").Url);
        Assert.Equal("bing.com", all.Single(s => s.Host == "bing.com").Title);
        Assert.Equal("amazon.com", all.Single(s => s.Host == "amazon.com").Title);
        Assert.Equal("127.0.0.1", all.Single(s => s.Host == "127.0.0.1").Title);
        Assert.Equal("http://127.0.0.1:4173/", all.Single(s => s.Host == "127.0.0.1").Url);
    }
}
