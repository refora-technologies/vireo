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
        Assert.Equal(3, h.Next["github.com"]["stackoverflow.com"], 0.1); // faded a little over the two days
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
        var all = h.Predict("", [], Monday9pm);
        Assert.Equal("https://www.bing.com/", all.Single(s => s.Host == "bing.com").Url);
        Assert.Equal("bing.com", all.Single(s => s.Host == "bing.com").Title);
        Assert.Equal("amazon.com", all.Single(s => s.Host == "amazon.com").Title);
    }

    // ---- What is never learned ----

    [Theory]
    [InlineData("http://127.0.0.1:4173/plain.html")]   // a numeric address
    [InlineData("http://localhost:3000/")]
    [InlineData("http://router/")]                       // a computer on the network
    [InlineData("https://nas.local/")]
    [InlineData("https://wiki.corp/")]
    [InlineData("https://accounts.google.com/v3/signin")] // sign-in steps
    [InlineData("https://example.com/login")]
    [InlineData("https://shop.example/checkout?cart=1")]
    [InlineData("https://example.com/oauth2/authorize")]
    [InlineData("https://cdn.example.com/photos/holiday%20photo.jpg")] // a file or picture opened on its own
    [InlineData("https://example.com/report.pdf")]
    [InlineData("https://example.com/setup.exe")]
    [InlineData("https://www.pornhub.com/")]            // sensitive sites
    [InlineData("https://online-banking.example.com/")]
    [InlineData("https://www.match.com/")]
    public void Pages_that_are_not_habits_are_never_learned(string url)
    {
        var h = new Habits();
        for (var d = 0; d < 5; d++) h.Record(url, "Something", Monday9pm.AddDays(-d - 1));
        Assert.Empty(h.Sites);
        Assert.Empty(h.Predict("", [], Monday9pm));
    }

    [Fact]
    public void The_search_engine_itself_is_not_a_habit()
    {
        var h = new Habits();
        for (var d = 0; d < 5; d++) h.Record("https://www.bing.com/search?q=x", "x - Search", Monday9pm.AddDays(-d - 1), searchHost: "www.bing.com");
        Assert.Empty(h.Sites);
    }

    [Fact]
    public void Only_a_short_site_name_is_kept_never_a_long_title()
    {
        var h = new Habits();
        h.Record("https://mail.example.com/", "Inbox (3) - someone.private.name@example.com - Example Mail for work and home", Monday9pm);
        Assert.DoesNotContain("someone", h.Sites["mail.example.com"].Title);
        Assert.True(h.Sites["mail.example.com"].Title.Length <= 40);
        Assert.Equal("https://mail.example.com/", h.Sites["mail.example.com"].Url);
    }

    // ---- How sure, and how long ----

    [Fact]
    public void One_visit_is_not_enough_to_suggest()
    {
        var h = new Habits();
        h.Record("https://news.example/", "News", Monday9pm.AddHours(-1));
        Assert.Empty(h.Predict("", [], Monday9pm));
    }

    [Fact]
    public void Old_habits_fade_and_new_ones_take_over()
    {
        var h = new Habits();
        var long_ago = Monday9pm.AddDays(-120);
        for (var d = 0; d < 6; d++) h.Record("https://old.example/", "Old", long_ago.AddDays(-7 * d));
        for (var d = 0; d < 3; d++) h.Record("https://new.example/", "New", Monday9pm.AddDays(-7 * d - 7));
        h.Fade(Monday9pm);
        Assert.True(h.Sites.GetValueOrDefault("old.example") is not { Total: >= 0.5 }); // faded to almost nothing, or gone
        var top = h.Predict("", [], Monday9pm);
        Assert.Equal("new.example", top[0].Host);
        Assert.DoesNotContain(top, s => s.Host == "old.example");
    }

    [Fact]
    public void Fading_away_entirely_forgets_the_site()
    {
        var h = new Habits();
        h.Record("https://once.example/", "Once", Monday9pm.AddDays(-400));
        h.Fade(Monday9pm);
        Assert.False(h.Sites.ContainsKey("once.example"));
    }

    // ---- The person's say ----

    [Fact]
    public void Not_today_hides_a_site_until_the_next_morning()
    {
        var h = new Habits();
        for (var d = 0; d < 4; d++) h.Record("https://mail.google.com/", "Gmail", Monday9pm.AddDays(-7 * d - 1));
        h.Snooze("mail.google.com", Monday9pm);
        Assert.Empty(h.Predict("", [], Monday9pm.AddHours(1)));
        Assert.NotEmpty(h.Predict("", [], Monday9pm.AddDays(1).Date.AddHours(21)));
    }

    [Fact]
    public void Never_suggest_forgets_the_site_and_does_not_learn_it_again()
    {
        var h = new Habits();
        for (var d = 0; d < 4; d++) h.Record("https://www.example.org/", "Example", Monday9pm.AddDays(-d - 1));
        h.NeverSuggest("www.example.org");
        Assert.False(h.Sites.ContainsKey("example.org"));
        for (var d = 0; d < 4; d++) h.Record("https://example.org/", "Example", Monday9pm.AddHours(-d * 3));
        Assert.False(h.Sites.ContainsKey("example.org"));
        h.Allow("example.org");
        Assert.True(h.Record("https://example.org/", "Example", Monday9pm));
    }

    [Fact]
    public void Habits_are_written_locked_and_read_back()
    {
        var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vireo-habits-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        try
        {
            var vault = Vault.ForTests(new byte[32]);
            var h = Habits.Load(folder, vault);
            for (var d = 0; d < 3; d++) h.Record("https://mail.google.com/", "Gmail", Monday9pm.AddDays(-d - 1));
            h.Save();
            var path = System.IO.Path.Combine(folder, "habits.vault.json");
            // Written off the caller's thread: waited for (up to 5 s; a full test run keeps the machine busy).
            byte[] bytes = [];
            for (var i = 0; i < 250; i++)
            {
                try { if (System.IO.File.Exists(path) && (bytes = System.IO.File.ReadAllBytes(path)).Length > 0 && Vault.IsLocked(bytes)) break; }
                catch (System.IO.IOException) { /* still being written */ }
                Thread.Sleep(20);
            }
            Assert.True(Vault.IsLocked(bytes));
            Assert.DoesNotContain("mail.google.com", System.Text.Encoding.UTF8.GetString(bytes));
            Assert.Equal(3, Habits.Load(folder, vault).Sites["mail.google.com"].Total, 0.1);
        }
        finally { try { System.IO.Directory.Delete(folder, true); } catch { } }
    }
}
