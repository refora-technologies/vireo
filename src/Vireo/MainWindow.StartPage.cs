using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The start page's look and its own parts (Customize on the page, his pick from the prototype, 2026-12-14): the background (a
// picture Vireo draws that follows the time of day, a plain one, or your own picture), clock and date, greeting, search,
// shortcuts (your sites or the ones you visit most), the sections in the order chosen (Jump back in, Suggested for now,
// Continue where you left off, Recent downloads, the week's line), and Now playing at the bottom left.
public partial class MainWindow
{
    private const int MaxPictureBytes = 4 * 1024 * 1024;
    private string _homePictureKey = "";
    private string _homeExtrasKey = "";
    /// <summary>Downloads taken off the start page's list (only off the list: the files stay).</summary>
    private static readonly HashSet<string> s_homeHiddenDownloads = [];

    private string PicturePath => Path.Combine(Profile.Folder, "start-picture.jpg");

    /// <summary>What the start page needs beyond its sections: its look, and the parts that change (sent when they change).</summary>
    private object? StartExtras(bool fresh)
    {
        if (_private) return null;
        var look = _settings.StartPage.Clean();
        var most = look.Shortcuts && look.ShortcutsFrom == "most" ? MostVisited(8) : null;
        var dl = look.Off.Contains("dl") ? [] : RecentDownloads(4);
        var np = look.NowPlaying ? NowPlayingForHome() : null;
        // The picture only travels when it changed (or a page has just opened): it is the heavy part.
        string? picture = null;
        var pictureKey = "";
        if (look.Background == "picture")
        {
            try { pictureKey = File.Exists(PicturePath) ? File.GetLastWriteTimeUtc(PicturePath).Ticks.ToString() : ""; } catch { /* unreadable: none */ }
            if (fresh || pictureKey != _homePictureKey)
                picture = pictureKey.Length > 0 && ReadPicture() is { } bytes ? "data:image/jpeg;base64," + Convert.ToBase64String(bytes) : "";
        }
        _homePictureKey = pictureKey;
        var extras = new
        {
            look = new
            {
                bg = look.Background, follow = look.FollowTime, time = look.Time, dim = look.Dim, clock = look.Clock, h24 = look.Clock24,
                greet = look.Greeting, search = look.Search, shortcuts = look.Shortcuts, from = look.ShortcutsFrom, play = look.NowPlaying,
                secs = look.Sections.Select(k => new object[] { k, !look.Off.Contains(k) }).ToArray(),
                hasPicture = pictureKey.Length > 0,
            },
            most, dl, np,
        };
        var key = JsonSerializer.Serialize(extras);
        if (!fresh && key == _homeExtrasKey && picture is null) return new { same = true };
        _homeExtrasKey = key;
        return new { extras.look, extras.most, extras.dl, extras.np, picture };
    }

    private byte[]? ReadPicture()
    {
        try
        {
            var info = new FileInfo(PicturePath);
            return info.Exists && info.Length is > 0 and <= MaxPictureBytes ? File.ReadAllBytes(PicturePath) : null;
        }
        catch { return null; }
    }

    /// <summary>The sites visited most these last weeks (one per site, not sensitive ones, not hidden ones, not this computer's own).</summary>
    private List<object>? _mostVisited;
    private DateTime _mostVisitedAt;

    private List<object> MostVisited(int count)
    {
        // Worked out at most once a minute (the page is told what it shows every second).
        if (_mostVisited is { } known && DateTime.UtcNow - _mostVisitedAt < TimeSpan.FromMinutes(1)) return known;
        _mostVisitedAt = DateTime.UtcNow;
        return _mostVisited = WorkOutMostVisited(count);
    }

    private List<object> WorkOutMostVisited(int count)
    {
        var since = DateTime.UtcNow.AddDays(-45);
        var sites = new Dictionary<string, (double Score, string Url, string Title)>();
        foreach (var h in _library.History)
        {
            if (!Uri.TryCreate(h.Url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.IsLoopback || u.HostNameType != UriHostNameType.Dns) continue;
            var host = SleepHost(h.Url);
            if (host.Length == 0 || !host.Contains('.') || SensitiveSites.Is(host) || _settings.HiddenSites.Contains(host)) continue;
            var lastVisit = h.LastVisit.Kind == DateTimeKind.Utc ? h.LastVisit : h.LastVisit.ToUniversalTime();
            var weight = lastVisit >= since ? 1.0 : 0.25; // older visits count less
            var score = h.Visits * weight;
            sites[host] = sites.TryGetValue(host, out var s) ? (s.Score + score, s.Url, s.Title) : (score, $"{u.Scheme}://{u.Host}/", host);
        }
        return [.. sites.OrderByDescending(x => x.Value.Score).Take(count)
            .Select(x => (object)new { title = x.Key, url = x.Value.Url, icon = SiteIcons.DataUri(x.Value.Url) })];
    }

    /// <summary>Downloads finished today, newest first (not ones taken off the list, and only while the file is still there).</summary>
    private List<object> RecentDownloads(int count)
    {
        var today = DateTime.Today;
        return [.. Downloads.Items
            .Where(i => i.State == DownloadState.Completed && i.Parent is null && i.CompletedAt is { } at && at.ToLocalTime().Date == today && !s_homeHiddenDownloads.Contains(i.Id))
            .OrderByDescending(i => i.CompletedAt)
            .Where(i => { try { return File.Exists(i.FinalPath); } catch { return false; } })
            .Take(count)
            .Select(i => (object)new
            {
                id = i.Id, name = i.FileName,
                meta = string.Join(" · ", new[] { i.Total > 0 ? Format.Bytes(i.Total) : null, i.CompletedAt!.Value.ToLocalTime().ToString("t") }.Where(x => x is not null)),
                icon = FileIcons.DataUrl(FileIcons.KeyOf(i.FinalPath)),
            })];
    }

    /// <summary>What plays now (a tab of any window, or an app window), for the card at the bottom left.</summary>
    private static object? NowPlayingForHome()
    {
        if (NowPlaying() is not { } now) return null;
        var tab = now.Tab;
        var site = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? SiteName(u) : "";
        AskPageMedia(tab);
        // What the page says it plays (its own title, artist and picture, as Windows' media panel shows them); only what
        // it said for the address it is on now (a new song or video asks again).
        var m = tab.PageMedia.Url == tab.Url ? tab.PageMedia : default;
        var title = string.IsNullOrWhiteSpace(m.Title) ? tab.DisplayTitle : m.Title;
        return new { title, artist = m.Artist ?? "", art = m.Art ?? "", site, icon = IconUrl(tab.Favicon), playing = now.Playing };
    }

    /// <summary>Asks the playing page what it plays, quietly (never counted as a click there), at most every 3 seconds.</summary>
    private static void AskPageMedia(BrowserTab tab)
    {
        if (tab.PageMediaAsking || (DateTime.UtcNow - tab.PageMediaAt < TimeSpan.FromSeconds(3) && tab.PageMedia.Url == tab.Url)) return;
        if (tab.View?.CoreWebView2 is not { } core) return;
        tab.PageMediaAsking = true;
        var url = tab.Url;
        _ = Ask();
        async Task Ask()
        {
            try
            {
                using var doc = JsonDocument.Parse(await EvaluateQuietlyAsync(core, NowPlayingScript));
                var r = doc.RootElement;
                string S(string n, int max) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String
                    ? (v.GetString() ?? "") is var t && t.Length > max ? t[..max] : v.GetString() ?? "" : "";
                var art = S("art", 4096);
                if (!art.StartsWith("https:", StringComparison.OrdinalIgnoreCase) && !art.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) art = "";
                tab.PageMedia = (S("t", 200), S("a", 120), art, url);
            }
            catch { tab.PageMedia = ("", "", "", url); /* the page went away or cannot say */ }
            finally { tab.PageMediaAt = DateTime.UtcNow; tab.PageMediaAsking = false; }
        }
    }

    /// <summary>The start page's own messages for its look and its parts. False: not one of them.</summary>
    private bool HandleStartMessage(CoreWebView2 core, JsonElement root, string type)
    {
        switch (type)
        {
            case "start-look":
                // Customize changed something: kept (made sound first), and every start page shows it.
                if (_private || !root.TryGetProperty("look", out var l) || l.ValueKind != JsonValueKind.Object) return true;
                var look = _settings.StartPage;
                string Text(string name, string was) => l.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? was : was;
                bool Flag(string name, bool was) => l.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : was;
                look.Background = Text("bg", look.Background);
                look.FollowTime = Flag("follow", look.FollowTime);
                look.Time = Text("time", look.Time);
                if (l.TryGetProperty("dim", out var dim) && dim.TryGetInt32(out var d)) look.Dim = d;
                look.Clock = Flag("clock", look.Clock);
                look.Clock24 = Flag("h24", look.Clock24);
                look.Greeting = Flag("greet", look.Greeting);
                look.Search = Flag("search", look.Search);
                look.Shortcuts = Flag("shortcuts", look.Shortcuts);
                look.ShortcutsFrom = Text("from", look.ShortcutsFrom);
                look.NowPlaying = Flag("play", look.NowPlaying);
                if (l.TryGetProperty("secs", out var secs) && secs.ValueKind == JsonValueKind.Array)
                {
                    var order = new List<string>();
                    var off = new List<string>();
                    foreach (var s in secs.EnumerateArray().Take(16))
                    {
                        if (s.ValueKind != JsonValueKind.Array || s.GetArrayLength() != 2 || s[0].ValueKind != JsonValueKind.String) continue;
                        var k = s[0].GetString() ?? "";
                        order.Add(k);
                        if (s[1].ValueKind == JsonValueKind.False) off.Add(k);
                    }
                    look.Sections = order;
                    look.Off = off;
                }
                _settings.StartPage = look.Clean();
                _settings.Commit();
                foreach (var w in s_windows.Where(w => w.Profile == Profile)) { w._homeExtrasKey = ""; w.SendHome(); }
                return true;
            case "start-reset":
                if (_private) return true;
                _settings.StartPage = new StartLook();
                _settings.Commit();
                foreach (var w in s_windows.Where(w => w.Profile == Profile)) { w._homeExtrasKey = ""; w.SendHome(); }
                return true;
            case "start-picture":
                // Your own picture (made smaller and turned into a JPEG by the page): kept in the profile's folder, never sent anywhere.
                if (_private) return true;
                var data = root.TryGetProperty("data", out var dd) && dd.ValueKind == JsonValueKind.String ? dd.GetString() ?? "" : "";
                const string prefix = "data:image/jpeg;base64,";
                byte[] bytes;
                try { bytes = data.StartsWith(prefix, StringComparison.Ordinal) && data.Length < MaxPictureBytes * 4 / 3 + 64 ? Convert.FromBase64String(data[prefix.Length..]) : []; }
                catch (FormatException) { bytes = []; }
                // A JPEG starts FF D8 FF: anything else is refused.
                if (bytes.Length < 3 || bytes.Length > MaxPictureBytes || bytes[0] != 0xFF || bytes[1] != 0xD8 || bytes[2] != 0xFF)
                {
                    ShowToast("That picture could not be used", "Try a JPEG or PNG picture.", null, isError: true);
                    return true;
                }
                try
                {
                    // Written whole, then put in place (a picture half-written is never shown).
                    var tmp = PicturePath + ".tmp";
                    File.WriteAllBytes(tmp, bytes);
                    File.Move(tmp, PicturePath, overwrite: true);
                    _settings.StartPage.Background = "picture";
                    _settings.Commit();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowToast("That picture could not be kept", e.Message, null, isError: true); return true; }
                foreach (var w in s_windows.Where(w => w.Profile == Profile)) { w._homeExtrasKey = ""; w._homePictureKey = ""; w.SendHome(); }
                return true;
            case "home-np":
                switch (root.TryGetProperty("a", out var na) ? na.GetString() : null)
                {
                    case "show": ShowNowPlaying(); break;
                    case "toggle": ToggleNowPlaying(); break;
                }
                _homeExtrasKey = "";
                _ = Dispatcher.BeginInvoke(() => SendHome(), System.Windows.Threading.DispatcherPriority.Background);
                return true;
            case "home-dl":
                var id = root.TryGetProperty("id", out var di) && di.ValueKind == JsonValueKind.String ? di.GetString() : null;
                var item = id is null ? null : Downloads.Items.FirstOrDefault(i => i.Id == id);
                switch (root.TryGetProperty("a", out var da) ? da.GetString() : null)
                {
                    case "open" when item is not null: DownloadActions.Open(item); break;
                    case "folder" when item is not null: DownloadActions.ShowInFolder(item); break;
                    case "hide" when id is not null: s_homeHiddenDownloads.Add(id); _homeExtrasKey = ""; SendHome(core); break;
                    case "all": ShowDownloads(); break;
                }
                return true;
        }
        return false;
    }
}
