using System;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    public void Seven_styles_black_island_first_and_by_default_as_an_island()
    {
        Assert.Equal(7, NowPlayingStyles.All.Length);
        Assert.Equal("A", NowPlayingStyles.All[0].Key);
        Assert.Equal("A", new Settings().AppsNowPlayingStyle);
        Assert.Equal("island", new Settings().AppsNowPlaying);
        Assert.Contains(nameof(Settings.AppsNowPlayingStyle), Settings.AppWide);
    }

    [Theory]
    [InlineData("C", "C")]
    [InlineData("c", "C")]
    [InlineData(" B ", "B")]
    [InlineData("Z", "A")]
    [InlineData("", "A")]
    [InlineData(null, "A")]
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
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        var css = Read("nowplaying.css");
        foreach (var (key, name, bars, about) in NowPlayingStyles.All)
        {
            // the same name and the same words about it as Settings
            var quoted = about.Contains('\'') ? $"\"{about}\"" : $"'{about}'";
            Assert.Contains($"    {key}: {{ name: '{name}', about: {quoted}, html:", js);
            if (key != "F") Assert.Contains($".npx.s-{key} ", css);
            // a style whose open card has bars carries a bars canvas in its card
            var html = Block(js, key);
            Assert.Equal(bars, html.Contains("bars("));
        }
    }

    [Fact]
    public void Every_player_has_play_previous_next_seek_and_the_sound_button()
    {
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        foreach (var (key, _, _, _) in NowPlayingStyles.All)
        {
            var html = Block(js, key);
            foreach (var part in new[] { "PP(", "PREV(", "NEXT(", "data-seek", "MUTE", "data-t" }) Assert.Contains(part, html);
        }
    }

    [Fact]
    public void Both_ways_it_shows_say_the_same_in_Settings_and_Apps()
    {
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        Assert.Equal(["island", "open"], NowPlayingStyles.Looks.Select(l => l.Key));
        foreach (var (key, _, about) in NowPlayingStyles.Looks) Assert.Contains($"{key}: '{about}'", js);
        Assert.All(NowPlayingStyles.All, s => Assert.False(string.IsNullOrWhiteSpace(s.About)));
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
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        Assert.Contains("getElementById('secNp')", js);
        Assert.Contains("nowPlayingStyle: style", js);
        Assert.Contains("role', 'radiogroup'", js);
    }
}

/// <summary>The players fit the narrowest Apps window (small icons: about 288 px), and Black island's pill keeps its title.</summary>
public class NowPlayingFitTests
{
    private static string Css => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.css"));

    [Fact]
    public void The_player_measures_its_own_width()
    {
        Assert.Contains(".npx { container-type: inline-size;", Css);
        Assert.Contains("@container (max-width: 330px)", Css);
    }

    [Fact]
    public void Every_player_has_a_narrow_layout()
    {
        var narrow = Css[Css.IndexOf("@container (max-width: 330px)", StringComparison.Ordinal)..];
        foreach (var (key, _, _, _) in NowPlayingStyles.All) Assert.Contains($".npx.s-{key} ", narrow);
    }

    [Fact]
    public void Black_islands_pill_shows_the_title()
    {
        Assert.DoesNotContain(".npx.s-A .npx-pill .pt { display: none", Css);
        Assert.DoesNotContain(".npx.s-A { --pw: 132px; }", Css);
    }

    [Fact]
    public void The_style_tiles_wrap_on_a_narrow_window()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "widget.css"));
        Assert.Contains(".np-styles { display: grid; grid-template-columns: repeat(auto-fill, minmax(92px, 1fr));", css);
    }
}

/// <summary>Settings' list of choices with a line each (Ui.Picks, drawn by Shell/kit.js).</summary>
public class PicksControlTests
{
    [Fact]
    public void Picks_carry_title_and_words_and_answer_the_picked_value()
    {
        var ui = new Ui();
        string? picked = null;
        var node = ui.Picks<string>([("Island", "A pill", "island"), ("Always open", "Always there", "open")], "open", v => picked = v);
        var json = JsonSerializer.Serialize(node);
        Assert.Contains("\"picks\"", json);
        Assert.Contains("Always there", json);
        Assert.Contains("\"value\":1", json);
        var id = System.Text.RegularExpressions.Regex.Match(json, "\"id\":\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEqual("", id);
        Assert.True(ui.Answer(id!, JsonDocument.Parse("0").RootElement));
        Assert.Equal("island", picked);
    }

    [Fact]
    public void An_older_settings_file_starts_once_from_black_island_as_an_island_then_keeps_a_new_choice()
    {
        using var box = new Sandbox();
        File.WriteAllText(Path.Combine(box.Root, "settings.json"), """{"Version":7,"AppsNowPlayingStyle":"F","AppsNowPlaying":"open"}""");
        var s = Settings.Load(box.Root);
        Assert.Equal("A", s.AppsNowPlayingStyle);
        Assert.Equal("island", s.AppsNowPlaying);
        s.AppsNowPlayingStyle = "C";
        s.AppsNowPlaying = "open";
        s.Commit();
        var again = Settings.Load(box.Root); // waits for the write on its way
        Assert.Equal("C", again.AppsNowPlayingStyle);
        Assert.Equal("open", again.AppsNowPlaying);
    }

    [Fact]
    public void Every_player_draws_its_bars_small_at_the_ends_and_strong_in_the_middle()
    {
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        Assert.Contains("const bell = ", js);
        Assert.Contains("bell * rough", js);
        Assert.DoesNotContain("stair", js); // the old falling stairs are gone
    }

    [Fact]
    public void Apps_options_tiles_show_each_real_player_made_small()
    {
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        Assert.Contains("append(mini(b.dataset.s))", js); // each tile holds a copy of its player
        Assert.Contains("<div class=\"npx-card\">${STYLES[k].html}</div>", js); // built from the same markup as the real one
        Assert.Contains("m.inert = true", js); // only a picture: nothing in it can be clicked or focused
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "widget.css"));
        Assert.DoesNotContain(".np-styles span", css); // no tile rule reaches into the players' own parts
    }

    [Fact]
    public void The_islands_card_is_made_ready_before_it_is_first_opened()
    {
        var js = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.js"));
        Assert.Contains("if (on && !now) warm();", js); // at the latest while the pointer rests
        Assert.Contains("im.decode()", js);             // the picture is not decoded in the first frames of the opening
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", "nowplaying.css"));
        Assert.Contains(".npx:not(.open-look) .npx-card { will-change: clip-path, opacity; }", css);
        Assert.Contains(".npx.warm:not(.on) .npx-card", css); // prepared only while it is closed
    }
}
