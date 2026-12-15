using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// The Island's bars in Apps come from these band levels (Services/SoundMeter.cs).
public class SoundBandsTests
{
    private static float[] Sine(double hz, double amp, int rate = 48000)
    {
        var s = new float[SoundBands.Size];
        for (var i = 0; i < s.Length; i++) s[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / rate));
        return s;
    }

    private static int BandOf(double hz) => Enumerable.Range(0, SoundBands.Count).First(b => SoundBands.Edge(b + 1) > hz);

    [Fact]
    public void Bands_run_from_40_hz_to_14_khz()
    {
        Assert.Equal(40, SoundBands.Edge(0), 3);
        Assert.Equal(14000, SoundBands.Edge(SoundBands.Count), 3);
        for (var b = 0; b < SoundBands.Count; b++) Assert.True(SoundBands.Edge(b + 1) > SoundBands.Edge(b));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(440)]
    [InlineData(2500)]
    [InlineData(9000)]
    public void A_tone_is_loudest_in_its_own_band(double hz)
    {
        var bands = SoundBands.Analyse(Sine(hz, .5), 48000);
        Assert.Equal(SoundBands.Count, bands.Length);
        var loudest = Array.IndexOf(bands, bands.Max());
        Assert.InRange(loudest, BandOf(hz) - 1, BandOf(hz) + 1);
    }

    [Fact]
    public void Silence_is_silent_and_louder_reads_louder()
    {
        Assert.All(SoundBands.Analyse(new float[SoundBands.Size], 48000), v => Assert.Equal(SoundBands.Silent, v));
        var quiet = SoundBands.Analyse(Sine(440, .1), 48000)[BandOf(440)];
        var loud = SoundBands.Analyse(Sine(440, .4), 48000)[BandOf(440)];
        Assert.InRange(loud - quiet, 11, 13); // four times the amplitude: 12 dB
    }

    [Fact]
    public void Fewer_samples_are_padded_and_any_rate_works()
    {
        var bands = SoundBands.Analyse(Sine(1000, .5, 44100).AsSpan(0, 900), 44100);
        Assert.InRange(Array.IndexOf(bands, bands.Max()), BandOf(1000) - 1, BandOf(1000) + 1);
    }

    [Fact]
    public void Now_playing_in_apps_is_the_island_by_default()
    {
        Assert.Equal("island", new Settings().AppsNowPlaying);
        Assert.Contains(nameof(Settings.AppsNowPlaying), Settings.AppWide);
    }
}
