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
}
