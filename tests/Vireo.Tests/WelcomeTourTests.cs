using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Vireo.Tests;

// The first-run tour (2026-12-16): sections for Vireo Downloads and Apps, with their choices, on the computer only.
public class WelcomeTourTests
{
    private static string Src(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Vireo"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine([dir!, "src", "Vireo", .. parts]));
    }

    [Fact]
    public void The_computer_gets_the_two_programs_and_the_phone_keeps_its_own_downloads()
    {
        var page = Src("Assets", "welcome.html");
        Assert.Contains("data-k=\"vdl\" data-only=\"pc\"", page);
        Assert.Contains("data-k=\"apps\" data-only=\"pc\"", page);
        Assert.Contains("data-k=\"downloads\" data-only=\"phone\"", page);
    }

    [Fact]
    public void Every_choice_on_the_page_is_one_vireo_acts_on()
    {
        var page = Src("Assets", "welcome.html");
        var host = Src("MainWindow.Welcome.cs");
        var asked = Regex.Matches(page, "data-(?:opt|seg)=\"([a-z]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Equal(7, asked.Count); // manager, offer, torrents, keys, home, player, startup
        foreach (var k in asked)
        {
            Assert.Contains($"case \"{k}\":", host);  // done when chosen
            Assert.Matches($@"\b{k} = ", host);       // and said to the page as it is now
        }
    }

    [Fact]
    public void Only_someone_who_never_saw_a_welcome_gets_it()
    {
        Assert.Contains("internal bool WelcomeIsDue => _settings.WelcomeSeen <= 0;", Src("MainWindow.Welcome.cs"));
    }
}
