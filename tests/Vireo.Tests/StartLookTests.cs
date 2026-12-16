using System;
using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class StartLookTests
{
    [Fact]
    public void Anything_unknown_goes_back_to_its_default()
    {
        var look = new StartLook { Background = "neon", Time = "noon", Dim = 400, ShortcutsFrom = "friends" }.Clean();
        Assert.Equal("ridge", look.Background);
        Assert.Equal("evening", look.Time);
        Assert.Equal(60, look.Dim);
        Assert.Equal("own", look.ShortcutsFrom);
    }

    [Fact]
    public void Every_section_is_there_once_in_the_order_chosen()
    {
        var look = new StartLook { Sections = ["week", "jump", "week", "made-up"], Off = ["dl", "dl", "nope"] }.Clean();
        Assert.Equal(["week", "jump", "suggest", "cont", "dl"], look.Sections);
        Assert.Equal(["dl"], look.Off);
    }

    [Fact]
    public void Missing_lists_are_read_as_empty()
    {
        var look = new StartLook { Sections = null!, Off = null! }.Clean();
        Assert.Equal(StartLook.AllSections, look.Sections);
        Assert.Empty(look.Off);
    }

    [Fact]
    public void Recent_downloads_starts_off_and_an_older_settings_file_turns_it_off_once()
    {
        Assert.Equal(["dl"], new StartLook().Off);
        using var box = new Sandbox();
        File.WriteAllText(Path.Combine(box.Root, "settings.json"), """{"Version":8,"StartPage":{"Off":[]}}""");
        var s = Settings.Load(box.Root);
        Assert.Contains("dl", s.StartPage.Off);
        s.StartPage.Off.Remove("dl"); // turned back on in Customize: kept
        s.Commit();
        Assert.DoesNotContain("dl", Settings.Load(box.Root).StartPage.Off);
    }

    [Fact]
    public void A_section_switched_off_is_hidden_even_the_week_line()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "startpage.css"));
        Assert.Contains(".sp-sec[data-sec=\"week\"].off { display: none; }", css.Replace(".sp-sec.off, ", ""));
        Assert.True(css.LastIndexOf(".sp-sec[data-sec=\"week\"].off", StringComparison.Ordinal) > css.IndexOf(".sp-sec[data-sec=\"week\"] { display: flex", StringComparison.Ordinal));
    }
}
