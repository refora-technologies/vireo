using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// Links from other programs (Vireo as the default browser) that belong to an installed app open in that app's window.
public class AppLinkTests
{
    private static readonly WebApp[] Apps =
    [
        new("video", "Video", "https://www.video.example/") { Installed = true },
        new("mail", "Mail", "https://mail.example.com/mail/u/0/") { Installed = true },
        new("docs", "Docs", "https://office.example.com/") { Installed = true },
        new("sheets", "Sheets", "https://office.example.com/sheets/start") { Installed = true },
        new("meet", "Meet", "https://meet.example.com") { Installed = false }, // one of the Apps popup's own apps, opened as an app
    ];

    private static string? Id(string link) => WebApps.ForLink(link, Apps)?.Id;

    [Theory]
    [InlineData("https://www.video.example/watch?v=abc", "video")]
    [InlineData("https://video.example/watch?v=abc", "video")]   // with or without www.
    [InlineData("http://www.video.example/", "video")]
    [InlineData("\"https://www.video.example/shorts/x\"", "video")] // as Windows passes it, in quotes
    [InlineData("https://mail.example.com/mail/u/0/#inbox/123", "mail")]
    [InlineData("https://mail.example.com/mail/u/0", "mail")]     // its folder without the last slash
    [InlineData("https://office.example.com/sheets/d/1", "sheets")] // the deeper folder wins
    [InlineData("https://office.example.com/doc/1", "docs")]
    [InlineData("https://meet.example.com/rno-nybv-nup", "meet")] // a popup app (not installed as a site) takes its links too
    public void Opens_in_the_app_it_belongs_to(string link, string app) => Assert.Equal(app, Id(link));

    [Theory]
    [InlineData("https://music.video.example/")]        // another site of the same company
    [InlineData("https://mail.example.com/mail/u/1/")]  // outside the app's folder
    [InlineData("https://example.com/")]
    [InlineData("https://www.video.example:8443/")]     // another port
    [InlineData("ftp://www.video.example/")]
    [InlineData("C:\\some\\file.html")]
    [InlineData("not a link")]
    [InlineData("")]
    public void Stays_in_the_browser(string link) => Assert.Null(Id(link));

    [Theory]
    [InlineData("https://m.video.example/watch?v=abc", "video")] // a phone's link: the mobile site is the same site
    [InlineData("https://m.mail.example.com/mail/u/0/x", "mail")] // also of a subdomain
    [InlineData("https://m.example/", null)]                     // a site that is itself called m
    public void A_mobile_address_is_the_same_site(string link, string? app) => Assert.Equal(app, Id(link));

    [Theory]
    [InlineData("https://youtu.be/abc_DEF-12", "https://www.youtube.com/watch?v=abc_DEF-12")]
    [InlineData("https://youtu.be/abc?t=42", "https://www.youtube.com/watch?v=abc&t=42")]
    [InlineData("https://m.youtube.com/watch?v=abc", "https://www.youtube.com/watch?v=abc")]
    [InlineData("\"https://www.youtube.com/watch?v=abc\"", "https://www.youtube.com/watch?v=abc")]
    [InlineData("https://youtu.be/", "https://youtu.be/")]          // no video: left as it is
    [InlineData("https://example.com/a", "https://example.com/a")]
    public void Short_and_mobile_video_links_become_the_usual_address(string link, string expected) => Assert.Equal(expected, WebApps.Canonical(link));

    [Fact]
    public void A_short_video_link_opens_in_the_video_app()
    {
        WebApp[] apps = [new("youtube", "YouTube", "https://www.youtube.com")];
        Assert.Equal("youtube", WebApps.ForLink("https://youtu.be/abc", apps)?.Id);
        Assert.Equal("youtube", WebApps.ForLink("https://m.youtube.com/watch?v=abc", apps)?.Id);
    }
}
