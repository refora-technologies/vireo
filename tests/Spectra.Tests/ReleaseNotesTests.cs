using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class ReleaseNotesTests
{
    private const string Sample = """
        # Spectra 1.3.0

        Spectra gets a new look.

        ### A new look

        - Light, dark, or the same as **Windows**. The window is flat:
          the tab you are on joins the toolbar.
        - Press `Ctrl+K` for [one box](https://example.com) for everything.

        ## Installation

        - Download SpectraSetup.exe
        """;

    [Fact]
    public void Drops_the_title_and_everything_from_installation_on()
    {
        var blocks = ReleaseNotes.Parse(Sample);
        Assert.Equal(ReleaseNotes.Kind.Paragraph, blocks[0].Kind);
        Assert.Equal("Spectra gets a new look.", blocks[0].Text);
        Assert.DoesNotContain(blocks, b => b.Text.Contains("1.3.0") || b.Text.Contains("SpectraSetup"));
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
    public void Html_is_escaped_and_only_spectras_own_tags()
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

    [Fact]
    public void Highlights_can_put_a_section_first_or_leave_one_out()
    {
        var notes = ReleaseNotes.Parse("### Look\n- L1\n- L2\n### On the phone\n- P1\n- P2\n### Shred\n- S1");
        Assert.Equal(["P1", "P2", "S1"], ReleaseNotes.Highlights(notes, 3, first: ["On the phone", "Shred"]));
        Assert.Equal(["L1", "S1", "L2"], ReleaseNotes.Highlights(notes, 3, skip: ["On the phone"]));
    }

    [Fact]
    public void Nothing_gives_nothing() => Assert.Empty(ReleaseNotes.Parse(null));
}
