using System;
using System.IO;
using Xunit;

namespace Vireo.Tests;

// The side tab list folding to a rail and opening (2026-12-16): the page is resized once, when the movement is over, and the
// list opened by resting on the rail closes when the pointer leaves it.
public class SideListFoldTests
{
    private static string Src(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "src", "Vireo"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine([dir!, "src", "Vireo", .. parts]));
    }

    [Fact]
    public void Nothing_animates_the_lists_width_so_the_page_is_not_resized_at_every_frame()
    {
        var css = Src("Shell", "browser.css");
        Assert.DoesNotContain("transition: width", css[css.IndexOf("#side-tabs { position: relative", StringComparison.Ordinal)..][..300]);
    }

    [Fact]
    public void The_interface_is_silent_while_the_list_moves_and_says_the_layout_once_at_the_end()
    {
        Assert.Contains("if (paused) return;", Src("Shell", "layout.js"));
        var side = Src("Shell", "side.js");
        Assert.Contains("pause(true);", side);
        Assert.Contains("if (finish && t.page) pause(false);", side);
        Assert.Contains("SettleFold(); // the interface is silent", Src("Host", "BrowserFrame.cs"));
    }

    [Fact]
    public void Opened_over_the_page_the_list_takes_the_rails_room_and_its_gap_so_the_page_stays()
    {
        var css = Src("Shell", "browser.css");
        Assert.Contains("margin-right: calc(64px - var(--side-w, 248px))", css); // 56 px and the 8 px beside it
        Assert.Contains("margin-left: calc(64px - var(--side-w, 248px))", css);
    }

    [Fact]
    public void A_button_that_was_only_clicked_does_not_hold_the_list_open()
    {
        var side = Src("Shell", "side.js");
        Assert.Contains("document.hasFocus() && !!side.querySelector(':focus-visible')", side);
        Assert.DoesNotContain("side.contains(document.activeElement)", side);
    }
}
