using System;
using System.IO;
using System.Text.RegularExpressions;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// "What's new" as a page (2026-12-16): once after the update to the version it is about, and after the welcome.
public class WhatsNewPageTests
{
    private static string Src(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Vireo"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine([dir!, .. parts]));
    }

    [Theory]
    [InlineData("1.3.0", "", false, true)]     // no page was ever shown (an update, or a 1.3.0 from before the page)
    [InlineData("1.3.0", "1.2", false, true)]  // the page of the version before
    [InlineData("1.3.1", "1.2", false, true)]  // straight to a patch of it
    [InlineData("1.3.0", "1.3", false, false)] // seen
    [InlineData("1.3.1", "1.3", false, false)] // a patch after it: the small card
    [InlineData("1.4.0", "1.3", false, false)] // a later version it is not about
    [InlineData("1.4.0", "", false, false)]
    [InlineData("1.3.0", "", true, false)]     // someone new: after the welcome, not at the start
    public void It_comes_once_for_its_own_version(string current, string seen, bool someoneNew, bool due) =>
        Assert.Equal(due, MainWindow.WhatsNewPageIsDue(current, seen, someoneNew));

    [Fact]
    public void The_page_and_vireo_agree_on_the_version_and_its_notes_are_there()
    {
        var page = Src("src", "Vireo", "Assets", "whatsnew.html");
        Assert.Contains($"name=\"vireo-version\" content=\"{MainWindow.WhatsNewPageFor}\"", page);
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "release-notes", MainWindow.WhatsNewPageFor + ".0.md")));
    }

    [Fact]
    public void Everything_the_page_opens_is_something_vireo_opens()
    {
        var page = Src("src", "Vireo", "Assets", "whatsnew.html");
        var host = Src("src", "Vireo", "MainWindow.WhatsNew.cs");
        foreach (Match m in Regex.Matches(page, "data-open=\"([a-z]+)\"")) Assert.Contains($"case \"{m.Groups[1].Value}\":", host);
        foreach (var (key, name, _, _) in NowPlayingStyles.All) Assert.Contains($"['{key}', '{name}']", page);
    }
}
