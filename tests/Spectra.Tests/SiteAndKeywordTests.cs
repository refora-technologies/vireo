using System.IO;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class KeywordSearchTests
{
    [Fact]
    public void A_keyword_searches_its_engine_and_other_text_works_as_before()
    {
        var s = new Settings();
        Assert.Equal("https://en.wikipedia.org/wiki/Special:Search?search=fjord%20norway", SearchEngines.Resolve("w fjord norway", s));
        Assert.Equal("https://duckduckgo.com/?q=cats", SearchEngines.Resolve("D cats", s));
        Assert.Equal("https://example.com", SearchEngines.Resolve("example.com", s));
        Assert.Equal(string.Format(s.SearchTemplate, "w"), SearchEngines.Resolve("w", s));                       // a lone word is a search
        Assert.Equal(string.Format(s.SearchTemplate, "window%20cleaner"), SearchEngines.Resolve("window cleaner", s)); // not a keyword
        Assert.Null(SearchEngines.KeywordOf("w ", s));
    }

    [Fact]
    public void An_engine_the_person_adds_is_checked_and_wins_its_keyword()
    {
        var s = new Settings();
        var (bad, problem) = SearchEngines.Make("Docs", "https://docs.test/find", "dd", s);
        Assert.Null(bad);
        Assert.Contains("%s", problem);
        Assert.NotNull(SearchEngines.Make("Docs", "ftp://docs.test/?q=%s", "dd", s).Problem);
        Assert.NotNull(SearchEngines.Make("Docs", "https://docs.test/?q=%s", "two words", s).Problem);
        Assert.NotNull(SearchEngines.Make("Docs", "https://docs.test/?q=%s", "g", s).Problem); // Google's
        var (docs, none) = SearchEngines.Make("Docs", "https://docs.test/{x}/?q=%s", "DD", s);
        Assert.Null(none);
        s.CustomEngines.Add(docs!);
        Assert.Equal("https://docs.test/{x}/?q=a%26b", SearchEngines.Resolve("dd a&b", s));
        Assert.Equal("Docs", SearchEngines.For(docs!.Template, s)?.Name);
        Assert.Null(SearchEngines.SuggestUrl(docs.Template, "x")); // no suggestions from an engine Spectra does not know
    }
}

public class SiteSettingsTests
{
    [Fact]
    public void Choices_are_kept_per_site_and_subdomains_follow_their_site()
    {
        var s = new Settings();
        Assert.Equal("example.com", SiteSettings.KeyOf("https://www.Example.com/a"));
        Assert.Equal("", SiteSettings.KeyOf("file:///C:/x.html"));
        SiteSettings.Change(s, "https://www.example.com/", p => p with { Camera = SitePermission.Allow, TextZoom = 130 });
        Assert.Equal(SitePermission.Allow, SiteSettings.For(s, "https://m.example.com/page").Camera);
        Assert.Equal(130, SiteSettings.For(s, "https://example.com/").TextZoom);
        Assert.Equal(SitePermission.Ask, SiteSettings.For(s, "https://other.test/").Camera);
        // Setting everything back to normal forgets the site.
        SiteSettings.Change(s, "https://example.com/", p => p with { Camera = SitePermission.Ask, TextZoom = null });
        Assert.Empty(s.Sites);
    }

    [Fact]
    public void Site_settings_list_every_site_with_a_choice_and_forget_all_of_it()
    {
        var s = new Settings();
        s.AdAllowSites.Add("ads.test");
        s.SiteZoom["www.zoom.test"] = 1.25;
        SiteSettings.Change(s, "https://perm.test/", p => p with { Location = SitePermission.Block });
        Assert.Equal(["ads.test", "perm.test", "zoom.test"], SiteSettings.Known(s));
        SiteSettings.Forget(s, "zoom.test");
        SiteSettings.Forget(s, "ads.test");
        Assert.Equal(["perm.test"], SiteSettings.Known(s));
    }

    [Fact]
    public void Site_choices_survive_a_restart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "spectra-sites-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = Settings.Load(dir);
            SiteSettings.Change(s, "https://maps.test/", p => p with { Location = SitePermission.Allow, Popups = false });
            s.Commit();
            var again = Settings.Load(dir);
            Assert.Equal(SitePermission.Allow, SiteSettings.For(again, "https://maps.test/x").Location);
            Assert.False(SiteSettings.For(again, "https://maps.test/x").Popups);
            Assert.Contains("\"Allow\"", File.ReadAllText(Path.Combine(dir, "settings.json"))); // readable words, not numbers
        }
        finally { Directory.Delete(dir, true); }
    }
}
