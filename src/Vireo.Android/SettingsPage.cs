using System.Text.Json;
using Android.Content;
using Android.Webkit;
using Vireo.Services;

namespace Vireo.Mobile;

/// <summary>The Settings page (assets/web/settings.html): what it shows, and the changes it may make.</summary>
public static class SettingsPage
{
    public static object Data()
    {
        var s = VireoApp.Instance.Settings;
        var info = VireoApp.Instance.PackageManager!.GetPackageInfo(VireoApp.Instance.PackageName!, 0)!;
        return new
        {
            t = "settings",
            blockAds = s.BlockAds, communityLists = s.UseCommunityLists, blockPopups = s.BlockPopups,
            httpsOnly = s.HttpsOnly, stripTracking = s.StripTrackingParams, clearOnExit = s.ClearDataOnExit,
            search = s.SearchTemplate, suggestions = s.SearchSuggestions, restoreTabs = s.RestoreTabs,
            connections = s.DownloadConnections, maxActive = s.MaxActiveDownloads, sortByType = s.SortByType, speedLimit = s.SpeedLimitKBps, wifiOnly = s.WifiOnly,
            downloadButtons = s.PageDownloadButtons, sleepTabs = s.SleepHiddenTabs, bgPlay = s.BackgroundPlay, rememberPlaces = s.RememberPlaces, orderByUse = s.OrderByUse,
            cookieNotices = s.HideCookieNotices, annoyances = s.HideAnnoyances, darkPages = s.DarkPages, look = s.Look, shredMotion = s.ShredMotion, startWith = !s.RestoreTabs ? "fresh" : s.OpenWith == "new" ? "new" : "last", textZoom = s.TextZoom,
            allowSites = s.AdAllowSites,
            engines = SearchEngines.All.Select(e => new { name = e.Name, template = e.Template }),
            filters = Filters.Describe(), folder = "Download/Vireo",
            version = info.VersionName, privateSupported = PrivateProfile.Supported, update = Updater.PageState(VireoApp.Instance), autoUpdate = s.AutoUpdate,
        };
    }

    public static void Apply(BrowserActivity owner, string key, JsonElement v)
    {
        var s = VireoApp.Instance.Settings;
        bool B() => v.ValueKind == JsonValueKind.True;
        int I(int min, int max) => Math.Clamp(v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0, min, max);
        switch (key)
        {
            case "blockAds": s.BlockAds = B(); break;
            case "communityLists": s.UseCommunityLists = B(); _ = Task.Run(Filters.Reload); if (s.UseCommunityLists) Filters.EnsureFresh(owner); break;
            case "blockPopups": s.BlockPopups = B(); break;
            case "httpsOnly": s.HttpsOnly = B(); break;
            case "stripTracking": s.StripTrackingParams = B(); break;
            case "clearOnExit": s.ClearDataOnExit = B(); break;
            case "suggestions": s.SearchSuggestions = B(); break;
            case "restoreTabs": s.RestoreTabs = B(); break;
            case "sortByType": s.SortByType = B(); break;
            case "wifiOnly": s.WifiOnly = B(); owner.ApplyWifiOnly(); break;
            case "cookieNotices": s.HideCookieNotices = B(); s.Commit(); Filters.EnsureFresh(owner, rebuild: true); break;
            case "annoyances": s.HideAnnoyances = B(); s.Commit(); Filters.EnsureFresh(owner, rebuild: true); break;
            case "darkPages": s.DarkPages = B(); s.Commit(); owner.ApplyPageLook(); break;
            case "startWith":
                var w = v.GetString() ?? "last";
                s.RestoreTabs = w != "fresh";
                s.OpenWith = w == "new" ? "new" : "last";
                break;
            case "look":
                var look = v.GetString() ?? "system";
                if (look is "system" or "light" or "dark" or "black") { s.Look = look; s.Commit(); Ui.TellSystem(owner); owner.ApplyLook(); }
                break;
            case "shredMotion":
                var motion = v.GetString() ?? "bubble";
                if (ShredMotion.Kinds.Contains(motion)) { s.ShredMotion = motion; s.Commit(); }
                break;
            case "textZoom": s.TextZoom = I(60, 200); s.Commit(); owner.ApplyPageLook(); break;
            case "downloadButtons": s.PageDownloadButtons = B(); break;
            case "autoUpdate": s.AutoUpdate = B(); s.Commit(); if (s.AutoUpdate) _ = Updater.CheckAsync(owner, now: true); break;
            case "sleepTabs": s.SleepHiddenTabs = B(); break;
            case "rememberPlaces": s.RememberPlaces = B(); break;
            case "orderByUse": s.OrderByUse = B(); break;
            case "bgPlay": s.BackgroundPlay = B(); s.Commit(); owner.BackgroundPlayChanged(); break;
            case "connections": s.DownloadConnections = I(0, 16); break;
            case "maxActive": s.MaxActiveDownloads = I(1, 6); break;
            case "speedLimit": s.SpeedLimitKBps = I(0, 1_000_000); break;
            case "search":
                var template = v.GetString() ?? "";
                if (SearchEngines.All.Any(e => e.Template == template)) s.SearchTemplate = template;
                break;
            case "allowRemove":
                s.AdAllowSites.Remove(v.GetString() ?? "");
                break;
            default: return;
        }
        s.Commit();
    }

    public static void Act(BrowserActivity owner, string action)
    {
        switch (action)
        {
            case "update-lists": Filters.EnsureFresh(owner, force: true); owner.Say("Updating the filter lists…"); break;
            case "clear-history": VireoApp.Instance.Library.ClearHistory(); BrowserActivity.ForgetLearned(); SiteIcons.Clear(); owner.Say("History cleared"); break;
            case "clear-learned": BrowserActivity.ForgetLearned(); owner.Say("Vireo forgot what it learned"); break;
            case "clear-cookies":
                CookieManager.Instance?.RemoveAllCookies(null);
                WebStorage.Instance?.DeleteAllData();
                owner.Say("Cookies and site data cleared");
                break;
            case "clear-cache": owner.ClearCache(); owner.Say("Cache cleared"); break;
            case "default-browser": owner.AskDefaultBrowser(); break;
            case "import": owner.ImportBookmarks(); break;
            case "update": _ = Updater.CheckAsync(owner, now: true); if (!Updater.Enabled(owner)) owner.Say(owner.PackageName == "com.reforatech.vireo" ? "Turn on Check for updates first" : "This test build does not update itself"); break;
            case "update-download": _ = Updater.DownloadAsync(owner); break;
            case "release-notes": owner.ShowReleaseNotes(); break; // this version's, the phone's part only (GitHub's page has both)
            case "welcome-done": owner.Navigate(PageAssets.Start); break;
            case "share-log": owner.ShareLog(); break;
            case "licenses": owner.Open("https://github.com/refora-technologies/vireo/blob/main/THIRD-PARTY-NOTICES.txt"); break;
            case "source": owner.Open("https://github.com/refora-technologies/vireo"); break;
        }
    }
}
