namespace Vireo.Services;

/// <summary>
/// Sites that say something private about a person (adult, dating, health, money, gambling). "Suggested for now" never
/// learns or shows them: a start page can be seen by anyone passing by. They stay in history, where only a search finds
/// them (Chrome hides such history from its own suggestions the same way).
/// Matching is by whole site names and by words that only such sites use, never by short fragments ("essex.ac.uk" is not
/// adult, "riverbank.org" is not a bank: "bank" counts only as a whole word of the name).
/// </summary>
public static class SensitiveSites
{
    private static readonly HashSet<string> Domains = new(StringComparer.OrdinalIgnoreCase)
    {
        // dating
        "tinder.com", "bumble.com", "hinge.co", "grindr.com", "okcupid.com", "match.com", "pof.com", "badoo.com", "ashleymadison.com",
        "feeld.co", "her.app", "zoosk.com", "eharmony.com", "plentyoffish.com",
        // health
        "webmd.com", "healthline.com", "mayoclinic.org", "drugs.com", "plannedparenthood.org", "betterhelp.com", "talkspace.com",
        "patient.info", "goodrx.com", "medlineplus.gov", "psychologytoday.com", "mychart.com",
        // money
        "paypal.com", "chase.com", "wellsfargo.com", "citi.com", "americanexpress.com", "capitalone.com", "revolut.com", "wise.com",
        "monzo.com", "n26.com", "schwab.com", "fidelity.com", "vanguard.com", "coinbase.com", "binance.com", "kraken.com",
        "robinhood.com", "etrade.com", "hsbc.com", "barclays.co.uk", "santander.com", "klarna.com", "venmo.com", "cash.app",
        // gambling
        "bet365.com", "williamhill.com", "betfair.com", "draftkings.com", "fanduel.com", "pokerstars.com", "stake.com",
        // adult
        "onlyfans.com", "fansly.com", "chaturbate.com", "xvideos.com", "xhamster.com", "pornhub.com", "redtube.com", "youporn.com",
        "xnxx.com", "brazzers.com", "stripchat.com", "livejasmin.com",
    };

    /// <summary>Words that, as a whole part of a site's name, mark it ("bank.example", "casino-royal.example").</summary>
    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        "bank", "banking", "onlinebanking", "netbanking", "ebanking", "casino", "poker", "betting", "bet", "dating", "porn", "xxx",
        "nsfw", "hentai", "adult", "escort", "pharmacy", "clinic", "hospital", "therapy", "mychart",
    };

    /// <summary>Fragments that only such sites carry, found anywhere in a part of the name.</summary>
    private static readonly string[] Fragments = ["porn", "xxx", "hentai", "onlyfans", "camgirl", "xvideo", "xhamster"];

    public static bool Is(string host)
    {
        if (string.IsNullOrEmpty(host)) return false;
        host = (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host).ToLowerInvariant();
        // The site and every site it is part of ("app.chase.com" is chase.com).
        for (var h = host; h.Contains('.'); h = h[(h.IndexOf('.') + 1)..])
            if (Domains.Contains(h)) return true;
        foreach (var label in host.Split('.'))
        {
            foreach (var word in label.Split('-')) if (Words.Contains(word)) return true;
            foreach (var f in Fragments) if (label.Contains(f, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
