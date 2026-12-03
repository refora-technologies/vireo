using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class BrowserBasicsTests
{
    [Fact]
    public void A_ctrl_or_middle_click_opens_the_next_window_behind_once()
    {
        var clicks = new BackgroundClicks();
        clicks.Note(1000, shift: false);
        Assert.True(clicks.TakeBackground(1200, userInitiated: true));
        Assert.False(clicks.TakeBackground(1300, userInitiated: true)); // used up
    }

    [Fact]
    public void Ctrl_shift_click_a_late_window_or_one_nobody_clicked_for_opens_in_front()
    {
        var clicks = new BackgroundClicks();
        clicks.Note(1000, shift: true);
        Assert.False(clicks.TakeBackground(1100, true));
        clicks.Note(1000, shift: false);
        Assert.False(clicks.TakeBackground(1000 + BackgroundClicks.WindowMs + 1, true));
        clicks.Note(1000, shift: false);
        Assert.False(clicks.TakeBackground(1100, userInitiated: false));
        Assert.False(new BackgroundClicks().TakeBackground(5, true));
    }

    private const string History = """
        {"currentIndex":2,"entries":[
          {"id":1,"url":"https://a.test/","title":"A"},
          {"id":4,"url":"https://b.test/","title":""},
          {"id":7,"url":"https://c.test/","title":"C"},
          {"id":9,"url":"https://d.test/","title":"D"}]}
        """;

    [Fact]
    public void The_back_list_is_nearest_first_and_untitled_pages_show_their_address()
    {
        var back = NavigationHistory.Steps(History, back: true);
        Assert.Equal([4, 1], back.Select(s => s.Id));
        Assert.Equal("https://b.test/", back[0].Title);
        var forward = NavigationHistory.Steps(History, back: false);
        Assert.Equal("D", Assert.Single(forward).Title);
    }

    [Fact]
    public void The_list_is_capped_and_a_strange_answer_gives_none()
    {
        Assert.Single(NavigationHistory.Steps(History, back: true, max: 1));
        Assert.Empty(NavigationHistory.Steps("not json", back: true));
        Assert.Empty(NavigationHistory.Steps("{}", back: false));
    }

    [Theory]
    [InlineData("start", "always")]
    [InlineData("off", "always")]
    [InlineData("always", "off")]
    public void Ctrl_shift_b_turns_the_bookmarks_bar_on_or_off(string from, string to) => Assert.Equal(to, BookmarksBarMode.ToggledBookmarksBar(from));
}
