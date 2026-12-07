using System.IO;
using Vireo.Blocking;
using Xunit;

namespace Vireo.Tests;

/// <summary>The compact engine: a saved engine reads back the same, freezing changes no answer, and the quick checks
/// that run before a regular expression never skip an address the expression would match.</summary>
public class FilterStoreTests
{
    private const string Page = "https://news.example.com/story";

    private const string Mixed = """
        ! a bit of everything the engine reads
        ||ads.example.net^
        ||tracker.example.org^
        /banner/*/ad.$image
        ||cdn.example.com/ads/$script,third-party
        @@||cdn.example.com/ads/allowed.js
        /^https?:\/\/ad[0-9]+\.example\.io\//
        /track\.gif\?id=[0-9]+$/
        /b/s/beacon
        ||popup.example.biz^$popup
        ||shop.example.co.uk/promo^$domain=news.example.com|~sport.example.com
        ##.ad-banner
        news.example.com##.sponsored-box
        example.com#@#.ad-banner
        ###top-ad
        ##div[data-ad-slot]
        """;

    private static readonly (string Url, ResourceType Type)[] Requests =
    [
        ("https://ads.example.net/x.js", ResourceType.Script),
        ("https://sub.tracker.example.org/p", ResourceType.Image),
        ("https://img.example.com/banner/big/ad.png", ResourceType.Image),
        ("https://img.example.com/banner/big/ad.png", ResourceType.Script),
        ("https://cdn.example.com/ads/x.js", ResourceType.Script),
        ("https://cdn.example.com/ads/allowed.js", ResourceType.Script),
        ("https://ad42.example.io/serve", ResourceType.Script),
        ("https://adx.example.io/serve", ResourceType.Script),
        ("https://stats.example.com/track.gif?id=17", ResourceType.Image),
        ("https://stats.example.com/track.gif?id=17&x=1", ResourceType.Image),
        ("https://m.example.com/b/s/beacons/1", ResourceType.XmlHttpRequest),
        ("https://popup.example.biz/", ResourceType.Popup),
        ("https://popup.example.biz/", ResourceType.Script),
        ("https://shop.example.co.uk/promo", ResourceType.Script),
        ("https://news.example.com/plain.js", ResourceType.Script),
    ];

    private static FilterEngine Built()
    {
        var e = new FilterEngine();
        e.AddList(Mixed);
        return e;
    }

    [Fact]
    public void A_saved_engine_reads_back_with_the_same_answers()
    {
        var built = Built();
        var expected = Requests.Select(r => built.Check(r.Url, Page, r.Type)).ToList();
        using var file = new MemoryStream();
        built.Save(file);
        file.Position = 0;
        var loaded = FilterEngine.Load(file);

        Assert.NotNull(loaded);
        Assert.Equal(built.RuleCount, loaded!.RuleCount);
        Assert.Equal(built.BlockedHostCount, loaded.BlockedHostCount);
        Assert.Equal(built.CosmeticCount, loaded.CosmeticCount);
        for (var i = 0; i < Requests.Length; i++)
        {
            var got = loaded.Check(Requests[i].Url, Page, Requests[i].Type);
            Assert.True(expected[i].Block == got.Block && expected[i].Category == got.Category, $"{Requests[i].Url} ({Requests[i].Type})");
        }
        foreach (var host in new[] { "news.example.com", "www.example.com", "other.test" })
        {
            Assert.Equal(built.CosmeticCss(host), loaded.CosmeticCss(host));
            Assert.Equal(built.CssForNames(["ad-banner", "sponsored-box"], ["top-ad"], host), loaded.CssForNames(["ad-banner", "sponsored-box"], ["top-ad"], host));
        }
    }

    [Fact]
    public void The_mixed_list_blocks_what_it_says()
    {
        var e = Built();
        bool Blocked(string url, ResourceType type, string page = Page) => e.Check(url, page, type).Block;
        Assert.True(Blocked("https://ads.example.net/x.js", ResourceType.Script));
        Assert.True(Blocked("https://img.example.com/banner/big/ad.png", ResourceType.Image));
        Assert.False(Blocked("https://img.example.com/banner/big/ad.png", ResourceType.Script)); // $image only
        Assert.True(Blocked("https://cdn.example.com/ads/x.js", ResourceType.Script, "https://blog.other.test/"));
        Assert.False(Blocked("https://cdn.example.com/ads/x.js", ResourceType.Script)); // $third-party: the page is on the same site
        Assert.False(Blocked("https://cdn.example.com/ads/allowed.js", ResourceType.Script, "https://blog.other.test/")); // the exception
        Blocked("https://ad42.example.io/serve", ResourceType.Script); // warm: a cold first match may pass its time limit on a busy machine
        Assert.True(Blocked("https://ad42.example.io/serve", ResourceType.Script)); // a regular expression
        Assert.False(Blocked("https://adx.example.io/serve", ResourceType.Script));
        Assert.True(Blocked("https://stats.example.com/track.gif?id=17", ResourceType.Image)); // ends with "$"
        Assert.False(Blocked("https://stats.example.com/track.gif?id=17&x=1", ResourceType.Image));
        Assert.True(Blocked("https://m.example.com/b/s/beacons/1", ResourceType.XmlHttpRequest)); // no whole word to index it by
        Assert.True(Blocked("https://popup.example.biz/", ResourceType.Popup));
        Assert.True(Blocked("https://shop.example.co.uk/promo", ResourceType.Script)); // domain= the page's site
        Assert.False(Blocked("https://news.example.com/plain.js", ResourceType.Script));
    }

    [Fact]
    public void A_file_from_another_version_or_a_damaged_one_is_refused()
    {
        Assert.Null(FilterEngine.Load(new MemoryStream([1, 2, 3, 4])));
        using var file = new MemoryStream();
        Built().Save(file);
        var cut = file.ToArray()[..(int)(file.Length / 2)];
        Assert.Null(FilterEngine.Load(new MemoryStream(cut)));
    }

    [Fact]
    public void Freezing_changes_no_answer_and_lists_can_still_be_added_after_it()
    {
        var e = Built();
        var before = Requests.Select(r => e.Check(r.Url, Page, r.Type).Block).ToList();
        var hosts = e.BlockedHostCount;
        e.Freeze();
        Assert.Equal(before, Requests.Select(r => e.Check(r.Url, Page, r.Type).Block).ToList());
        Assert.Equal(hosts, e.BlockedHostCount);

        e.AddList("||late.example.net^\n||ads.example.net^"); // one new host, one already there
        Assert.Equal(hosts + 1, e.BlockedHostCount);
        Assert.True(e.Check("https://late.example.net/a.js", Page, ResourceType.Script).Block);
        Assert.True(e.Check("https://ads.example.net/a.js", Page, ResourceType.Script).Block);
        e.Freeze();
        Assert.True(e.Check("https://late.example.net/a.js", Page, ResourceType.Script).Block);
        Assert.Equal(hosts + 1, e.BlockedHostCount);
    }

    [Theory]
    [InlineData(@"62.76.25.2(7|8)", "62 76 25 2", null, null)]             // unescaped dots: any character, so short pieces
    [InlineData(@"^(a|c)\.[0-9a-f]{56}\.com$", ". .com", null, ".com")]  // must end with ".com"
    [InlineData(@"^https?:\/\/s3\.amazonaws\.com\/x", "http ://s3.amazonaws.com/x", "http", null)]
    [InlineData(@"ads|tracking", "", null, null)]                         // a top-level "|": nothing is always needed
    [InlineData(@"abc\d{2}def", "abc def", null, null)]
    [InlineData(@"ab{0,3}cd", "a cd", null, null)]                        // "b" may be left out
    [InlineData(@"ab*cd", "a cd", null, null)]
    [InlineData(@"abc+def", "abc def", null, null)]                       // "c" needed once, may repeat
    [InlineData(@"x\x41yz", "x yz", null, null)]                         // an escape code is not plain text
    [InlineData(@"(foo)bar[0-9]baz", "bar baz", null, null)]
    [InlineData(@"a{2}bcd", "a bcd", null, null)]                         // the digits of "{2}" are not text
    [InlineData(@"ABC/Def", "abc/def", null, null)]                       // lower case for a rule that ignores case
    [InlineData(@"\.(gif|png)#x", ". #x", null, null)]
    public void A_regular_expression_needs_the_right_pieces(string pattern, string pieces, string? prefix, string? suffix)
    {
        var (got, gotPrefix, gotSuffix) = FilterEngine.RegexNeeds(pattern, matchCase: false);
        Assert.Equal(pieces, string.Join(' ', got));
        Assert.Equal(prefix, gotPrefix);
        Assert.Equal(suffix, gotSuffix);
    }

    [Theory]
    [InlineData(@"^https?:\/\/ad[0-9]+\.example\.io\/", "https://ad42.example.io/serve")]
    [InlineData(@"62.76.25.2(7|8)", "http://62.76.25.27/x")]
    [InlineData(@"^(a|c)\.[0-9a-f]{4}\.com$", "c.09af.com")]
    [InlineData(@"abc+def", "xxabcccdefxx")]
    [InlineData(@"ab{0,3}cd", "xacdx")]
    [InlineData(@"track\.gif\?id=[0-9]+$", "https://s.test/track.gif?id=9")]
    public void Every_address_an_expression_matches_has_what_it_needs(string pattern, string url)
    {
        // The quick checks may only rule out addresses the expression cannot match.
        Assert.Matches(new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase), url);
        var (pieces, prefix, suffix) = FilterEngine.RegexNeeds(pattern, matchCase: false);
        var lower = url.ToLowerInvariant();
        Assert.All(pieces, p => Assert.Contains(p, lower));
        if (prefix is not null) Assert.StartsWith(prefix, lower);
        if (suffix is not null) Assert.EndsWith(suffix, lower);
    }
}
