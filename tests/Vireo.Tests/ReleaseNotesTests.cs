using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class ReleaseNotesTests
{
    private const string Sample = """
        # Vireo 1.3.0

        Vireo gets a new look.

        ### A new look

        - Light, dark, or the same as **Windows**. The window is flat:
          the tab you are on joins the toolbar.
        - Press `Ctrl+K` for [one box](https://example.com) for everything.

        ## Installation

        - Download VireoSetup.exe
        """;

    [Fact]
    public void Drops_the_title_and_everything_from_installation_on()
    {
        var blocks = ReleaseNotes.Parse(Sample);
        Assert.Equal(ReleaseNotes.Kind.Paragraph, blocks[0].Kind);
        Assert.Equal("Vireo gets a new look.", blocks[0].Text);
        Assert.DoesNotContain(blocks, b => b.Text.Contains("1.3.0") || b.Text.Contains("VireoSetup"));
        Assert.Equal(4, blocks.Count);
    }

    [Fact]
    public void Reads_headings_points_bold_code_and_link_words()
    {
        var blocks = ReleaseNotes.Parse(Sample);
        Assert.Equal(ReleaseNotes.Kind.Heading, blocks[1].Kind);
        Assert.Equal("Light, dark, or the same as Windows. The window is flat: the tab you are on joins the toolbar.", blocks[2].Text);
        Assert.Contains(blocks[2].Spans, s => s.Bold && s.Text == "Windows");
        Assert.Contains(blocks[3].Spans, s => s.Code && s.Text == "Ctrl+K");
        Assert.Equal("Press Ctrl+K for one box for everything.", blocks[3].Text);
    }

    [Fact]
    public void Html_is_escaped_and_only_vireos_own_tags()
    {
        var html = ReleaseNotes.ToHtml(ReleaseNotes.Parse("- <script>alert(1)</script> **<b>**"));
        Assert.Equal("<ul><li>&lt;script&gt;alert(1)&lt;/script&gt; <b>&lt;b&gt;</b></li></ul>", html);
    }

    [Fact]
    public void Highlights_are_the_first_points()
    {
        Assert.Equal(["One", "Two"], ReleaseNotes.Highlights(ReleaseNotes.Parse("- One\n- Two\n- Three"), 2));
    }

    [Fact]
    public void Highlights_take_one_point_from_each_section_first()
    {
        Assert.Equal(["A1", "B1", "A2"], ReleaseNotes.Highlights(ReleaseNotes.Parse("### A\n- A1\n- A2\n### B\n- B1"), 3));
    }

    private const string Mixed = """
        <!-- for: desktop -->
        Desktop intro.

        <!-- for: phone -->
        Phone intro.

        <!-- for: desktop -->
        ### Look
        - L1
        - L2
        ### On the phone
        - P1
        - P2
        <!-- for: both -->
        ### Shred
        - S1
        <!-- for: desktop -->
        ### Fixes
        - F1
        """;

    private static string Words(IEnumerable<ReleaseNotes.Block> blocks) => string.Join("|", blocks.Select(b => b.Text));

    [Fact]
    public void Each_app_reads_only_its_own_part()
    {
        Assert.Equal("Desktop intro.|Look|L1|L2|Shred|S1|Fixes|F1", Words(ReleaseNotes.Parse(Mixed, ReleaseNotes.Platform.Desktop)));
        // On the phone the "On the phone" heading says nothing, so it goes; its points stay.
        Assert.Equal("Phone intro.|P1|P2|Shred|S1", Words(ReleaseNotes.Parse(Mixed, ReleaseNotes.Platform.Phone)));
    }

    [Fact]
    public void Everything_shows_when_no_app_is_named_and_comments_never_do()
    {
        var all = Words(ReleaseNotes.Parse(Mixed));
        Assert.Equal("Desktop intro.|Phone intro.|Look|L1|L2|On the phone|P1|P2|Shred|S1|Fixes|F1", all);
        Assert.DoesNotContain("<!--", all);
    }

    [Fact]
    public void Unmarked_notes_are_both_but_the_phone_section_stays_the_phones()
    {
        const string old = "Intro.\n### Look\n- L1\n### On the phone\n- P1\n### Fixes\n- F1";
        Assert.Equal("Intro.|Look|L1|Fixes|F1", Words(ReleaseNotes.Parse(old, ReleaseNotes.Platform.Desktop)));
        Assert.Equal("Intro.|Look|L1|P1|Fixes|F1", Words(ReleaseNotes.Parse(old, ReleaseNotes.Platform.Phone)));
    }

    [Fact]
    public void Highlights_come_from_the_apps_own_part()
    {
        Assert.Equal(["L1", "S1", "F1"], ReleaseNotes.Highlights(ReleaseNotes.Parse(Mixed, ReleaseNotes.Platform.Desktop), 3));
        Assert.Equal(["P1", "S1", "P2"], ReleaseNotes.Highlights(ReleaseNotes.Parse(Mixed, ReleaseNotes.Platform.Phone), 3));
    }

    [Fact]
    public void The_real_notes_keep_the_phone_out_of_the_desktop_and_the_other_way()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "release-notes", "1.3.0.md");
        Assert.True(File.Exists(file), file);
        var md = File.ReadAllText(file);
        var desktop = Words(ReleaseNotes.Parse(md, ReleaseNotes.Platform.Desktop));
        var phone = Words(ReleaseNotes.Parse(md, ReleaseNotes.Platform.Phone));
        Assert.DoesNotContain("Floating video", desktop);
        Assert.DoesNotContain("Vireo on Android", desktop);
        Assert.Contains("Floating video", phone);
        Assert.DoesNotContain("Apps (Alt+G)", phone);
        Assert.DoesNotContain("Ctrl+", phone);
    }

    [Fact]
    public void Nothing_gives_nothing() => Assert.Empty(ReleaseNotes.Parse(null));
}
