using System.IO;
using Vireo.Models;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class TabGroupTests
{
    [Fact]
    public void A_groups_tabs_stand_together_where_its_first_tab_is()
    {
        var g = new TabGroup();
        var a = new BrowserTab { Url = "https://a.test/" };
        var b = new BrowserTab { Url = "https://b.test/", Group = g };
        var c = new BrowserTab { Url = "https://c.test/" };
        var d = new BrowserTab { Url = "https://d.test/", Group = g };
        var row = TabGroup.Together(new[] { a, b, c, d }, t => t.Group);
        Assert.Equal(new[] { a, b, d, c }, row);
    }

    [Fact]
    public void A_row_already_in_order_is_left_as_it_is()
    {
        var g = new TabGroup();
        var tabs = new[] { new BrowserTab(), new BrowserTab { Group = g }, new BrowserTab { Group = g }, new BrowserTab() };
        Assert.Equal(tabs, TabGroup.Together(tabs, t => t.Group));
    }

    [Theory]
    [InlineData("  Work  ", "Work")]
    [InlineData("", "Group")]
    [InlineData(null, "Group")]
    [InlineData("two\nlines", "two lines")]
    public void A_name_is_cleaned(string? typed, string expected) => Assert.Equal(expected, TabGroup.CleanName(typed));

    [Fact]
    public void A_long_name_is_cut()
    {
        Assert.Equal(TabGroup.MaxName, TabGroup.CleanName(new string('x', 200)).Length);
    }

    [Fact]
    public void Only_the_six_colours_are_taken()
    {
        Assert.Equal("#B39DFF", TabGroup.CleanColor("#b39dff"));
        Assert.Equal(TabGroup.Colors[0].Hex, TabGroup.CleanColor("#00FF00")); // green is the tab you are on: never a group's
        Assert.Equal(TabGroup.Colors[0].Hex, TabGroup.CleanColor(null));
        Assert.DoesNotContain(TabGroup.Colors, c => c.Name is "Teal" or "Green");
    }

    [Fact]
    public void A_new_group_gets_a_colour_no_other_group_has()
    {
        var others = new[] { new TabGroup { Color = TabGroup.Colors[0].Hex }, new TabGroup { Color = TabGroup.Colors[1].Hex } };
        Assert.Equal(TabGroup.Colors[2].Hex, TabGroup.FreeColor(others));
        var all = TabGroup.Colors.Select(c => new TabGroup { Color = c.Hex }).Append(new TabGroup { Color = TabGroup.Colors[0].Hex });
        Assert.Equal(TabGroup.Colors[1].Hex, TabGroup.FreeColor(all)); // all taken: the least used, first in the list
    }

    [Fact]
    public void Groups_without_tabs_and_tabs_naming_no_group_are_dropped()
    {
        var tabs = new List<SessionTab>
        {
            new("https://a.test/", "A", false, Group: "g1"),
            new("https://b.test/", "B", false, Group: "nope"),
            new("https://c.test/", "C", true, Group: "g1"), // pinned: in no group
        };
        var (kept, groups) = SessionStore.KeepGroups(tabs, [new SessionGroup("g1", "Work", "#7AA7FF"), new SessionGroup("g2", "Empty", "#B39DFF")]);
        Assert.Equal(["g1", null, null], kept.Select(t => t.Group));
        Assert.Equal(["g1"], groups!.Select(g => g.Id));
    }

    [Fact]
    public void A_hostile_group_is_made_sound()
    {
        var g = SessionStore.CleanGroup(new SessionGroup("g1", new string('n', 500), "url(javascript:x)"));
        Assert.NotNull(g);
        Assert.Equal(SessionStore.MaxGroupName, g!.Name.Length);
        Assert.Equal("#7AA7FF", g.Color);
        Assert.Null(SessionStore.CleanGroup(new SessionGroup("", "x", "#7AA7FF")));
    }

    [Fact]
    public void Groups_survive_the_disk()
    {
        var path = Path.Combine(Path.GetTempPath(), "vireo-groups-" + Guid.NewGuid().ToString("N")[..8], "session.json");
        try
        {
            var state = SessionStore.Snapshot(
                [new SessionTab("https://a.test/", "A", false, Group: "g1"), new SessionTab("https://b.test/", "B", false, Group: "g1"), new SessionTab("https://c.test/", "C", false)],
                0, groups: [new SessionGroup("g1", "Reading", "#F48FB1", Folded: true)]);
            SessionStore.Save(path, state);
            var loaded = SessionStore.Load(path);
            Assert.NotNull(loaded);
            var g = Assert.Single(loaded!.Groups!);
            Assert.Equal(("g1", "Reading", "#F48FB1", true), (g.Id, g.Name, g.Color, g.Folded));
            Assert.Equal(["g1", "g1", null], loaded.Tabs.Select(t => t.Group));
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { /* gone */ } }
    }

    [Fact]
    public void Folded_tabs_are_passed_over_when_the_tab_on_screen_closes()
    {
        var folded = new TabGroup { Folded = true };
        var row = new List<BrowserTab> { new() { Url = "https://a.test/" }, new() { Url = "https://b.test/", Group = folded }, new() { Url = "https://c.test/" } };
        // Closing the last one: its left neighbour is folded away, so the one before that.
        Assert.Equal(0, MainWindow.NextAfterClose(row, 2, t => t.Group is { Folded: true }));
        // Closing the first: the folded one on its right is passed over too (index once the first is gone).
        Assert.Equal(1, MainWindow.NextAfterClose(row, 0, t => t.Group is { Folded: true }));
    }
}
