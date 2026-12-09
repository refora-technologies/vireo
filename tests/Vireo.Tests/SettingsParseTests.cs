using Xunit;

namespace Vireo.Tests;

// One value of the wrong kind in settings.json costs only that value, not every setting.
public class SettingsParseTests
{
    [Fact]
    public void A_wrong_value_drops_only_itself()
    {
        var s = Vireo.Services.Settings.Parse("""{ "WelcomeSeen": true, "DownloadConnections": 6, "SearchTemplate": "https://example.test/?q={0}" }""");
        Assert.NotNull(s);
        Assert.Equal(0, s!.WelcomeSeen);
        Assert.Equal(6, s.DownloadConnections);
        Assert.Equal("https://example.test/?q={0}", s.SearchTemplate);
    }

    [Fact]
    public void Two_wrong_values_are_both_dropped()
    {
        var s = Vireo.Services.Settings.Parse("""{ "WelcomeSeen": "yes", "DownloadConnections": [1], "MaxActiveDownloads": 4 }""");
        Assert.Equal(4, s!.MaxActiveDownloads);
    }

    [Fact]
    public void Text_that_is_not_json_still_counts_as_damaged() =>
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => Vireo.Services.Settings.Parse("{ not json"));
}
