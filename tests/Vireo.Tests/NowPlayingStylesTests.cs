using System;
using System.IO;
using System.Linq;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>Now playing's seven players: one list for Settings, Apps' options and the page that draws them.</summary>
public class NowPlayingStylesTests
{
    /// <summary>One player's card in nowplaying.js: from its key to the next player's (or the end of the list).</summary>
    private static string Block(string js, string key)
    {
        var start = js.IndexOf($"    {key}: {{ name:", StringComparison.Ordinal);
        Assert.True(start > 0, key);
        var next = NowPlayingStyles.All.Select(s => js.IndexOf($"    {s.Key}: {{ name:", StringComparison.Ordinal)).Where(i => i > start)
            .DefaultIfEmpty(js.IndexOf("  };", start, StringComparison.Ordinal)).Min();
        return js[start..next];
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", name));

    [Fact]
    public void Seven_styles_glass_first_and_by_default()
    {
        Assert.Equal(7, NowPlayingStyles.All.Length);
        Assert.Equal("F", NowPlayingStyles.All[0].Key);
        Assert.Equal("F", new Settings().AppsNowPlayingStyle);
        Assert.Contains(nameof(Settings.AppsNowPlayingStyle), Settings.AppWide);
    }

    [Theory]
    [InlineData("C", "C")]
    [InlineData("c", "C")]
    [InlineData(" B ", "B")]
    [InlineData("Z", "F")]
    [InlineData("", "F")]
    [InlineData(null, "F")]
    public void A_sent_or_saved_style_is_made_safe(string? given, string expected) => Assert.Equal(expected, NowPlayingStyles.Clean(given));

    [Fact]
    public void The_sound_is_measured_only_when_bars_show()
    {
        foreach (var s in NowPlayingStyles.All) Assert.True(NowPlayingStyles.ShowsBars(s.Key, "island")); // the pill always has bars
        Assert.False(NowPlayingStyles.ShowsBars("F", "open"));
        Assert.False(NowPlayingStyles.ShowsBars("I", "open"));
        Assert.False(NowPlayingStyles.ShowsBars("B", "open"));
        Assert.True(NowPlayingStyles.ShowsBars("A", "open"));
        Assert.True(NowPlayingStyles.ShowsBars("D", "open"));
    }

    [Fact]
    public void The_page_draws_every_style_by_the_same_name()
    {
        var js = Read("nowplaying.js");
        var css = Read("nowplaying.css");
        foreach (var (key, name, bars) in NowPlayingStyles.All)
        {
            Assert.Contains($"    {key}: {{ name: '{name}', html:", js);
            if (key != "F") Assert.Contains($".npx.s-{key} ", css);
            // a style whose open card has bars carries a bars canvas in its card
            var html = Block(js, key);
            Assert.Equal(bars, html.Contains("bars("));
        }
    }

    [Fact]
    public void Every_player_has_play_previous_next_seek_and_the_sound_button()
    {
        var js = Read("nowplaying.js");
        foreach (var (key, _, _) in NowPlayingStyles.All)
        {
            var html = Block(js, key);
            foreach (var part in new[] { "PP(", "PREV(", "NEXT(", "data-seek", "MUTE", "data-t" }) Assert.Contains(part, html);
        }
    }

    [Fact]
    public void Apps_options_are_in_sections_with_the_style_picker_first()
    {
        var html = Read("widget.html");
        var np = html.IndexOf(">Now playing</h2>", StringComparison.Ordinal);
        var apps = html.IndexOf(">Apps</h2>", StringComparison.Ordinal);
        var win = html.IndexOf(">Window</h2>", StringComparison.Ordinal);
        var browser = html.IndexOf(">Browser</h2>", StringComparison.Ordinal);
        Assert.True(np > 0 && np < apps && apps < win && win < browser);
        // each setting sits in its own section
        Assert.True(html.IndexOf("id=\"segSize\"", StringComparison.Ordinal) is var size && size > apps && size < win);
        Assert.True(html.IndexOf("id=\"swTray\"", StringComparison.Ordinal) is var tray && tray > win && tray < browser);
        Assert.True(html.IndexOf("id=\"btnQuit\"", StringComparison.Ordinal) > browser);
        var js = Read("nowplaying.js");
        Assert.Contains("getElementById('secNp')", js);
        Assert.Contains("nowPlayingStyle: style", js);
        Assert.Contains("role', 'radiogroup'", js);
    }
}
