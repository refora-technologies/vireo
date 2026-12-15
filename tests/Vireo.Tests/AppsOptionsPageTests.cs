using System;
using System.IO;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// Apps' options as decided (2026-12-14): a page that slides in inside the same window with Back, never a panel that makes
/// the window taller; no ring around the profile picture; Now playing's look offered there. Read from the page's own files.
/// </summary>
public class AppsOptionsPageTests
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "prism", name));

    [Fact]
    public void Options_are_a_page_with_Back_and_a_title()
    {
        var html = Read("widget.html");
        var at = html.IndexOf("id=\"prefs\"", StringComparison.Ordinal);
        Assert.True(at > 0);
        var head = html.IndexOf("class=\"op-head\"", at, StringComparison.Ordinal);
        Assert.True(head > at && head - at < 200, "the page's header is its first child");
        Assert.Contains("id=\"btnPrefsBack\"", html);
        Assert.Contains(">Options<", html);
    }

    [Fact]
    public void The_page_fills_the_window_and_scrolls()
    {
        var css = Read("widget.css");
        var rule = css[css.IndexOf("\n.prefs {", StringComparison.Ordinal)..];
        rule = rule[..rule.IndexOf('}')];
        Assert.Contains("position: fixed", rule);
        Assert.Contains("inset: 0", rule);
        Assert.Contains("overflow-y: auto", rule);
        Assert.DoesNotContain("width: 250px", rule);
    }

    [Fact]
    public void Opening_options_never_makes_the_window_taller()
    {
        var js = Read("widget.js");
        Assert.DoesNotContain("prefs.offsetTop + prefs.offsetHeight", js);
        Assert.Contains("if (!prefs.hidden && lastHeight) height = lastHeight", js);
        Assert.Contains("$('#btnPrefsBack').addEventListener('click'", js);
    }

    [Fact]
    public void No_ring_around_the_profile_picture()
    {
        var css = Read("widget.css");
        Assert.DoesNotContain(".avatar::before {", css);
        Assert.DoesNotContain("conic-gradient(from var(--a", css);
        Assert.DoesNotContain("body.multi .avatar::before", css);
    }

    [Fact]
    public void The_page_offers_the_Now_playing_look()
    {
        var js = Read("nowplaying.js");
        Assert.Contains("segNp", js);
        Assert.Contains("Always open", js);
        Assert.Contains("nowPlayingLook", js);
        Assert.Contains("nowplaying.js", Read("widget.html"));
    }
}
