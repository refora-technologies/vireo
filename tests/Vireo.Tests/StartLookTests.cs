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
}
