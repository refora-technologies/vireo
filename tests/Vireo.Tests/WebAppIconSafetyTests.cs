using System.Net;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>Icons a site offers ("Install this site as an app") come only from public addresses, and only real pictures are read.</summary>
public class WebAppIconSafetyTests
{
    [Theory]
    [InlineData("127.0.0.1")] [InlineData("10.0.0.5")] [InlineData("172.16.3.4")] [InlineData("172.31.255.1")] [InlineData("192.168.1.1")]
    [InlineData("169.254.10.10")] [InlineData("100.64.0.1")] [InlineData("0.0.0.0")] [InlineData("224.0.0.1")]
    [InlineData("::1")] [InlineData("fe80::1")] [InlineData("fd00::1")] [InlineData("::ffff:192.168.0.1")]
    public void This_computer_and_the_home_network_are_never_reached(string address) =>
        Assert.True(WebApps.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")] [InlineData("172.32.0.1")] [InlineData("100.128.0.1")] [InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_allowed(string address) =>
        Assert.False(WebApps.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public void Only_picture_files_reach_the_decoder()
    {
        static byte[] Head(params byte[] start) => [.. start, .. new byte[16]];
        Assert.True(WebApps.IsPicture(Head(0x89, 0x50, 0x4E, 0x47)));       // PNG
        Assert.True(WebApps.IsPicture(Head(0, 0, 1, 0)));                     // ICO
        Assert.True(WebApps.IsPicture(Head(0xFF, 0xD8, 0xFF)));               // JPEG
        Assert.True(WebApps.IsPicture(Head((byte)'G', (byte)'I', (byte)'F'))); // GIF
        Assert.False(WebApps.IsPicture(Head((byte)'<', (byte)'h', (byte)'t', (byte)'m', (byte)'l'))); // a page, not a picture
        Assert.False(WebApps.IsPicture(Head((byte)'M', (byte)'Z')));          // a program
        Assert.False(WebApps.IsPicture([0x89, 0x50]));                        // too short
    }

    [Theory]
    [InlineData("Mail", "Mail.lnk")]
    [InlineData(@"..\..\Startup\evil", "....Startupevil.lnk")]
    [InlineData("CON", "App CON.lnk")]
    [InlineData("nul.txt", "App nul.txt.lnk")]
    [InlineData("  ...  ", "Web app.lnk")]
    [InlineData("Tab\tName\u0007", "TabName.lnk")]
    public void Shortcut_names_from_sites_stay_plain_file_names(string siteName, string expected) =>
        Assert.Equal(expected, WebApps.ShortcutName(new WebApp("x", siteName, "https://example.com/")));

    [Fact]
    public void A_very_long_site_name_is_cut_short() =>
        Assert.True(WebApps.ShortcutName(new WebApp("x", new string('a', 500), "https://example.com/")).Length <= 64);
}
