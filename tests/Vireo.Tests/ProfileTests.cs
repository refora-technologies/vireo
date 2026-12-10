using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class ProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vireo-profiles-" + Guid.NewGuid().ToString("N"));
    public ProfileTests() => Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", _root);
    public void Dispose() { Environment.SetEnvironmentVariable("VIREO_PROFILES_ROOT", null); try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Profiles_are_listed_with_the_default_first_and_get_safe_folder_names()
    {
        Assert.Single(Profiles.All());
        var work = Profiles.Add("Work / Office ✨");
        var work2 = Profiles.Add("Work / Office ✨");
        Assert.True(Profiles.ValidId(work.Id));
        Assert.NotEqual(work.Id, work2.Id);
        Assert.Equal(["", work.Id, work2.Id], Profiles.All().Select(p => p.Id));
        Assert.Equal(Path.Combine(_root, "profiles", work.Id), Profiles.FolderOf(work.Id));
        Assert.Equal(Path.Combine(_root, "profile"), Profiles.FolderOf(""));
        Profiles.Update(work with { Name = "Job", Color = "#7AA2FF" });
        Assert.Equal("Job", Profiles.Find(work.Id).Name);
        Directory.CreateDirectory(Profiles.FolderOf(work2.Id));
        Assert.True(Profiles.Remove(work2.Id));
        Assert.DoesNotContain(Profiles.All(), p => p.Id == work2.Id);
        Assert.True(Directory.Exists(Profiles.FolderOf(work2.Id))); // kept for Bring back
        Assert.False(Profiles.Remove(""));      // the default one stays
        Assert.False(Profiles.Remove("../x"));  // nothing outside the profiles folder
    }

    // Removing is not deleting at once: for 7 days the profile can be brought back with everything in it.
    [Fact]
    public void A_removed_profile_can_be_brought_back_for_7_days_then_its_data_goes()
    {
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var work = Profiles.Add("Work", Profiles.Colors[1]);
        var home = Profiles.Add("Home");
        Directory.CreateDirectory(Profiles.FolderOf(work.Id));
        File.WriteAllText(Path.Combine(Profiles.FolderOf(work.Id), "Cookies"), "x");
        Directory.CreateDirectory(Profiles.FolderOf(home.Id));

        Assert.True(Profiles.Remove(work.Id, t0));
        Assert.True(Profiles.Remove(home.Id, t0.AddDays(5)));
        Assert.Equal([work.Id, home.Id], Profiles.RemovedList(t0.AddDays(1)).Select(r => r.Profile.Id));
        Assert.Equal(t0.AddDays(7), Profiles.RemovedList(t0).Single(r => r.Profile.Id == work.Id).Until);
        // A new profile with the same name does not take the kept folder.
        Assert.NotEqual(work.Id, Profiles.Add("Work").Id);

        Assert.True(Profiles.BringBack(work.Id, t0.AddDays(6)));
        Assert.Contains(Profiles.All(), p => p == work);
        Assert.Equal("x", File.ReadAllText(Path.Combine(Profiles.FolderOf(work.Id), "Cookies")));
        Assert.False(Profiles.BringBack(work.Id, t0.AddDays(6))); // already back

        // Day 8: Home (removed on day 5) is still kept; nothing listed is ever purged.
        Assert.Equal(0, Profiles.Purge(t0.AddDays(8)));
        Assert.True(Directory.Exists(Profiles.FolderOf(home.Id)));
        Assert.True(Directory.Exists(Profiles.FolderOf(work.Id)));
        // Day 13: Home's 7 days are over: it cannot come back, and its data is deleted.
        Assert.False(Profiles.BringBack(home.Id, t0.AddDays(13)));
        Assert.Equal(1, Profiles.Purge(t0.AddDays(13)));
        Assert.False(Directory.Exists(Profiles.FolderOf(home.Id)));
        Assert.Empty(Profiles.RemovedList(t0.AddDays(13)));
    }

    // Site rules: matched on the site's registrable name, so every part of company.com follows the rule.
    [Fact]
    public void A_site_rule_covers_the_whole_site_and_goes_with_its_profile()
    {
        var rules = new Vireo.Core.SiteRules(_root);
        string[] ids = ["", "work", "home"];
        rules.Set("https://mail.company.com/inbox", "work");
        rules.Set("vendor.co.uk", "home");
        Assert.Equal("work", rules.ProfileFor("https://board.company.com/x", ids));
        Assert.Equal("work", rules.ProfileFor("http://company.com", ids));
        Assert.Equal("home", rules.ProfileFor("https://docs.vendor.co.uk/a", ids));
        Assert.Null(rules.ProfileFor("https://othercompany.com", ids));
        Assert.Null(rules.ProfileFor("mailto:a@company.com", ids));
        Assert.Null(rules.ProfileFor("https://company.com", ["", "home"])); // Work is gone: no rule
        // Kept on disk, and a removed profile's rules go with it.
        Assert.Equal(["company.com"], new Vireo.Core.SiteRules(_root).SitesOf("work"));
        rules.ForgetProfile("work");
        Assert.Null(new Vireo.Core.SiteRules(_root).ProfileFor("https://company.com", ids));
        rules.Set("vendor.co.uk", null);
        Assert.Empty(new Vireo.Core.SiteRules(_root).All);
    }

    // Where a link from another program opens: named profile, site rule, installed app, the chooser, or the one used last.
    [Fact]
    public void A_link_from_outside_goes_by_name_rule_app_or_asks()
    {
        var rules = new Vireo.Core.SiteRules(_root);
        rules.Set("company.com", "work");
        string[] two = ["", "work"];
        string? NoApp(string _) => null;
        string? MailApp(string l) => l.Contains("mail.example") ? "work" : null;
        var R = Vireo.Core.LinkRouter.Decide;
        Assert.Equal((Vireo.Core.LinkRoute.OnlyProfile, ""), R("https://company.com", null, [""], rules, NoApp, true, ""));
        Assert.Equal((Vireo.Core.LinkRoute.Named, ""), R("https://company.com", "", two, rules, NoApp, true, "work"));
        Assert.Equal((Vireo.Core.LinkRoute.Rule, "work"), R("https://a.company.com", null, two, rules, NoApp, true, ""));
        Assert.Equal((Vireo.Core.LinkRoute.App, "work"), R("https://mail.example/x", null, two, rules, MailApp, true, ""));
        Assert.Equal((Vireo.Core.LinkRoute.Ask, null), R("https://news.example", null, two, rules, NoApp, true, ""));
        Assert.Equal((Vireo.Core.LinkRoute.LastUsed, "work"), R("https://news.example", null, two, rules, NoApp, false, "work"));
        Assert.Equal((Vireo.Core.LinkRoute.LastUsed, ""), R("https://news.example", null, two, rules, NoApp, false, "gone"));
        Assert.Equal((Vireo.Core.LinkRoute.LastUsed, "work"), R("", null, two, rules, NoApp, true, "work")); // no link: no question
    }

    [Fact]
    public void The_command_line_picks_the_profile_and_ignores_bad_names()
    {
        Assert.Equal("work", App.ProfileFrom(["Vireo.exe", "--profile", "work", "https://a.example"]));
        Assert.Equal("", App.ProfileFrom(["Vireo.exe", "--profile", "..\\..\\Windows"]));
        Assert.Equal("", App.ProfileFrom(["Vireo.exe", "https://a.example"]));
        Assert.Equal(["--profile", "work", "https://a.example"], Profiles.Arguments("work", "https://a.example"));
        Assert.Empty(Profiles.Arguments(""));
    }

    // Every profile runs in one Vireo: a second start hands over its request with the profile it names.
    [Fact]
    public void A_second_start_says_which_profile_it_is_for()
    {
        Assert.Equal((null, "https://a.example"), App.ProfileOf(App.ForProfile("", "https://a.example")));
        Assert.Equal(("work", "https://a.example"), App.ProfileOf(App.ForProfile("work", "https://a.example")));
        Assert.Equal(("work", ""), App.ProfileOf(App.ForProfile("work", "")));
        // "--profile -" (the jump list's "Open as Personal"): the first profile, said outright.
        Assert.Equal(("", "https://a.example"), App.ProfileOf(App.ForProfile("", "https://a.example", named: true)));
        Assert.Equal(("work", App.WidgetRequest), App.ProfileOf(App.ForProfile("work", App.WidgetRequest)));
        // A made-up profile name is not taken as one.
        Assert.Equal((null, "x"), App.ProfileOf(App.ProfileRequest + "..\\Windows|x"));
        // An address that merely looks like a request keeps its own text.
        Assert.Equal((null, "vireo:profile:no-bar"), App.ProfileOf("vireo:profile:no-bar"));
    }

    // The settings of Vireo as a whole are the same in every profile; everything else is the profile's own.
    [Fact]
    public void App_wide_settings_follow_and_a_profiles_own_stay()
    {
        var props = typeof(Settings).GetProperties().Where(p => p.CanWrite && p.CanRead && p.GetSetMethod() is not null).ToDictionary(p => p.Name);
        foreach (var name in Settings.AppWide) Assert.True(props.ContainsKey(name), $"{name} is not a setting");
        Assert.Equal(Settings.AppWide.Length, Settings.AppWide.Distinct().Count());

        // Every app-wide setting changed in one profile is copied by TakeAppWideFrom, and noticed by DiffersAppWide.
        var a = new Settings();
        foreach (var name in Settings.AppWide)
        {
            var b = new Settings();
            var p = props[name];
            p.SetValue(b, Different(p.PropertyType, p.GetValue(b)));
            Assert.True(a.DiffersAppWide(b), $"{name} is not compared");
            var c = new Settings();
            c.TakeAppWideFrom(b);
            Assert.False(c.DiffersAppWide(b), $"{name} is not copied");
        }

        // A profile's own settings are never touched by the copy.
        var mine = new Settings { SearchTemplate = "https://mine.example/?q={0}", BlockAds = false, DownloadFolder = "D:\\Mine" };
        var theirs = new Settings { Look = "black", AutoUpdate = false, SearchTemplate = "https://theirs.example/?q={0}", BlockAds = true, DownloadFolder = "D:\\Theirs" };
        mine.TakeAppWideFrom(theirs);
        Assert.Equal("black", mine.Look);
        Assert.False(mine.AutoUpdate);
        Assert.Equal("https://mine.example/?q={0}", mine.SearchTemplate);
        Assert.False(mine.BlockAds);
        Assert.Equal("D:\\Mine", mine.DownloadFolder);
    }

    private static object? Different(Type t, object? now) => t switch
    {
        _ when t == typeof(bool) => !(bool)now!,
        _ when t == typeof(int) => (int)now! + 7,
        _ when t == typeof(string) => (string?)now + "-other",
        _ when t == typeof(Dictionary<string, string[]>) => new Dictionary<string, string[]> { ["newtab"] = ["Ctrl+Shift+Y"] },
        _ when t == typeof(List<string>) => new List<string> { "mail.example.com" },
        _ => throw new InvalidOperationException($"No different value for {t.Name}"),
    };
}
