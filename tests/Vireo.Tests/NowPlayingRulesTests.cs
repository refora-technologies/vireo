using Vireo.Services;
using Xunit;
using static Vireo.Services.NowPlayingRules;

namespace Vireo.Tests;

// Apps' Now playing shows videos and music, never a call or a meeting, nor a page's other sounds.
public class NowPlayingRulesTests
{
    [Theory]
    [InlineData("https://meet.google.com/abc-defg-hij")]
    [InlineData("https://teams.microsoft.com/v2/")]
    [InlineData("https://us02web.zoom.us/wc/123/join")]
    [InlineData("https://acme.webex.com/meet/someone")]
    [InlineData("https://app.slack.com/huddle/T1/C1")]
    [InlineData("https://discord.com/channels/1/2")]
    public void Call_sites_are_never_shown(string url)
    {
        Assert.True(IsCallSite(url));
        Assert.False(MayShow(url, recording: false, Sound.Media, TimeSpan.Zero));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=abc")]
    [InlineData("https://open.spotify.com/")]
    [InlineData("https://notzoom.us/")]           // only the site itself, not one ending in the same letters
    [InlineData("https://www.google.com/search?q=meet")]
    [InlineData("not a link")]
    public void Other_sites_are_not_call_sites(string url) => Assert.False(IsCallSite(url));

    [Fact]
    public void A_page_that_records_is_never_shown() =>
        Assert.False(MayShow("https://video.example/", recording: true, Sound.Media, TimeSpan.Zero));

    [Theory]
    [InlineData(null, true)]            // not asked yet: asked now
    [InlineData(Sound.Media, true)]
    [InlineData(Sound.Framed, true)]    // a video embedded from another site
    [InlineData(Sound.Call, false)]
    [InlineData(Sound.Other, false)]    // a game's sound
    public void What_the_page_said_decides(Sound? kind, bool shown) =>
        Assert.Equal(shown, MayShow("https://video.example/", recording: false, kind, TimeSpan.FromSeconds(1)));

    [Fact]
    public void A_page_passed_over_is_asked_again_after_a_while() =>
        Assert.True(MayShow("https://video.example/", recording: false, Sound.Other, Recheck));

    [Theory]
    [InlineData("media", Sound.Media)]
    [InlineData("frame", Sound.Framed)]
    [InlineData("call", Sound.Call)]
    [InlineData("other", Sound.Other)]
    public void Kinds_read(string said, Sound kind) => Assert.Equal(kind, Parse(said));

    [Fact]
    public void Unknown_kinds_are_not_guessed() => Assert.Null(Parse("music"));
}
