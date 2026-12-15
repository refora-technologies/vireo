using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// The bars' levels without the microphone: measured in the playing page (PageLevels), else read from the volume mixer's
/// meter (SoundMeter). Process loopback capture, which Windows counts as recording, is gone.
/// </summary>
public class NowPlayingLevelsTests
{
    private static string Src
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "Vireo"))) d = d.Parent;
            return Path.Combine(d!.FullName, "src", "Vireo");
        }
    }

    [Fact]
    public void Nothing_records_sound_any_more()
    {
        foreach (var file in Directory.EnumerateFiles(Src, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)))
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains("Process_Loopback") || text.Contains("ActivateAudioInterfaceAsync") || text.Contains("IAudioCaptureClient"), file);
        }
        Assert.DoesNotContain("getUserMedia", PageLevels.Start);
    }

    [Fact]
    public void The_page_copies_the_media_sound_and_sends_only_levels()
    {
        Assert.Contains("captureStream", PageLevels.Start);
        Assert.Contains("createAnalyser", PageLevels.Start);
        Assert.Contains("t: 'lv', b: out", PageLevels.Start);
        Assert.DoesNotContain("ctx.destination", PageLevels.Start); // only analysed, never played a second time
        Assert.Contains("V.until = Date.now() + 5000", PageLevels.Start); // stops by itself when no longer asked
    }

    [Theory]
    [InlineData("\"on\"", "on")]
    [InlineData("\"blocked\"", "blocked")]
    [InlineData("\"silent\"", "silent")]
    [InlineData("null", "failed")]
    [InlineData("\"<script>\"", "failed")]
    [InlineData(null, "failed")]
    public void The_page_answer_is_one_of_the_known_ones(string? json, string expected) => Assert.Equal(expected, PageLevels.Answer(json));

    [Fact]
    public void A_levels_message_must_be_24_numbers_kept_between_silence_and_full()
    {
        var ok = PageLevels.Clean(JsonDocument.Parse("[" + string.Join(",", Enumerable.Range(0, 24).Select(i => i == 3 ? "-500" : i == 4 ? "12" : "-40.5")) + "]").RootElement);
        Assert.NotNull(ok);
        Assert.Equal(SoundBands.Silent, ok![3]);
        Assert.Equal(0f, ok[4]);
        Assert.Equal(-40.5f, ok[0]);
        Assert.Null(PageLevels.Clean(JsonDocument.Parse("[1,2,3]").RootElement));
        Assert.Null(PageLevels.Clean(JsonDocument.Parse("\"x\"").RootElement));
        Assert.Null(PageLevels.Clean(JsonDocument.Parse("[" + string.Join(",", Enumerable.Repeat("\"a\"", 24)) + "]").RootElement));
    }

    [Fact]
    public void Pages_are_heard_only_from_the_top_frame()
    {
        var blocking = File.ReadAllText(Path.Combine(Src, "MainWindow.Blocking.cs"));
        Assert.Contains("if (type == \"lv\") { if (frame is null) Controls.PrismWidget.FromPage(tab, root); return; }", blocking);
    }

    [Fact]
    public void The_mixer_meter_spreads_loudness_lows_slow_highs_quick()
    {
        var smooth = Enumerable.Repeat(SoundBands.Silent, SoundBands.Count).ToArray();
        var first = SoundMeter.Spread(.5f, smooth);
        Assert.All(first, v => Assert.Equal(20 * MathF.Log10(.5f), v, 3)); // the first reading sets them all
        var next = SoundMeter.Spread(.05f, smooth);
        Assert.True(next[^1] < next[0]); // the highs follow a drop faster than the lows
        Assert.All(SoundMeter.Spread(0, Enumerable.Repeat(SoundBands.Silent, 24).ToArray()), v => Assert.Equal(SoundBands.Silent, v));
    }

    [Fact]
    public void The_mixer_meter_follows_the_engine_and_every_process_it_started()
    {
        var parentOf = new Dictionary<uint, uint> { [10] = 1, [11] = 10, [12] = 11, [20] = 2, [13] = 13 };
        Assert.Equal(new HashSet<uint> { 10, 11, 12 }, SoundMeter.Descendants(10, parentOf));
        Assert.Equal(new HashSet<uint> { 99 }, SoundMeter.Descendants(99, parentOf));
    }
}
