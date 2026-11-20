using Android.Content.PM;
using Android.Net;
using System.Security.Cryptography;
using Vireo.Downloads;
using Vireo.Services;
using Checksum = Vireo.Services.Checksum;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    // ---- A site asks for the camera, the microphone or the location: Vireo asks you, then Android asks for its permission ----

    private Action<bool>? _permissionDone;

    public void AskSitePermission(string site, string what, string[] androidPermissions, Action<bool> done)
    {
        RunOnUiThread(() => Dialogs.Confirm($"Allow {site} to {what}?", "Only this time. You can say no: the site may then not work fully.", ok =>
        {
            if (!ok) { done(false); return; }
            var missing = androidPermissions.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
            if (missing.Length == 0) { done(true); return; }
            _permissionDone?.Invoke(false);
            _permissionDone = done;
            RequestPermissions(missing, 45);
        }));
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != 45) return;
        var ok = grantResults.Length > 0 && grantResults.Any(g => g == Permission.Granted);
        _permissionDone?.Invoke(ok);
        _permissionDone = null;
    }

    // ---- Checking a downloaded file against the checksum a site publishes ----

    public void CheckChecksum(DownloadItem item)
    {
        var path = Path.Combine(item.Folder, item.FileName);
        if (!File.Exists(path)) { Say("The file is no longer there"); return; }
        Dialogs.Prompt("Check the file", "Paste the checksum the site publishes (SHA-256, SHA-1 or MD5). Leave it empty to see the file's SHA-256.", "", pasted =>
        {
            if (pasted is null) return;
            var kind = pasted.Trim().Length == 0 ? HashAlgorithmName.SHA256 : Checksum.KindOf(pasted) ?? HashAlgorithmName.SHA256;
            Say("Working out the checksum…");
            _ = Task.Run(async () =>
            {
                try
                {
                    var sum = await Checksum.OfFileAsync(path, kind);
                    RunOnUiThread(() =>
                    {
                        if (pasted.Trim().Length == 0) { Copy(sum); Dialogs.Alert($"{kind.Name} of {item.FileName}", sum + "\n\n(Copied.)", () => { }); }
                        else if (Checksum.Matches(sum, pasted)) Dialogs.Alert("The file matches", $"Its {kind.Name} is the one the site published.", () => { });
                        else Dialogs.Alert("The file does NOT match", $"Its {kind.Name} is\n{sum}\nThe file may be damaged or not the one the site meant. Download it again.", () => { });
                    });
                }
                catch (Exception e) { Say("Could not read the file: " + e.Message); }
            });
        });
    }

    // ---- Downloads only on Wi-Fi (optional): paused on mobile data, carried on when Wi-Fi is back ----

    private readonly HashSet<string> _waitingForWifi = [];
    private NetworkWatch? _network;

    private void StartNetworkWatch()
    {
        var cm = (ConnectivityManager)GetSystemService(ConnectivityService)!;
        _network = new NetworkWatch(this);
        cm.RegisterDefaultNetworkCallback(_network);
    }

    public bool OnMeteredNetwork { get; private set; }

    internal void NetworkChanged(bool metered)
    {
        OnMeteredNetwork = metered;
        RunOnUiThread(ApplyWifiOnly);
    }

    /// <summary>Pauses what downloads on mobile data when "only on Wi-Fi" is on, and carries those on when Wi-Fi is back.</summary>
    public void ApplyWifiOnly()
    {
        var engine = App.Downloads;
        if (App.Settings.WifiOnly && OnMeteredNetwork)
        {
            foreach (var i in engine.Items.Where(i => i.Parent is null && i.State is DownloadState.Downloading or DownloadState.Queued).ToList())
            {
                engine.Pause(i);
                _waitingForWifi.Add(i.Id);
            }
        }
        else if (_waitingForWifi.Count > 0)
        {
            foreach (var i in engine.Items.Where(i => _waitingForWifi.Contains(i.Id) && i.State == DownloadState.Paused).ToList()) engine.Resume(i);
            _waitingForWifi.Clear();
            BackgroundDownloads.Kick(this);
        }
    }

    public bool WaitingForWifi(DownloadItem i) => _waitingForWifi.Contains(i.Id);

    private sealed class NetworkWatch(BrowserActivity owner) : ConnectivityManager.NetworkCallback
    {
        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities) =>
            owner.NetworkChanged(!networkCapabilities.HasCapability(NetCapability.NotMetered));
    }

    // ---- Bookmarks from another browser: its exported bookmarks.html ----

    public void ImportBookmarks()
    {
        var pick = new Android.Content.Intent(Android.Content.Intent.ActionOpenDocument).AddCategory(Android.Content.Intent.CategoryOpenable).SetType("text/html");
        try { StartActivityForResult(pick, 46); } catch { Say("No app here can pick a file"); }
    }

    private void FinishImport(Android.Net.Uri uri)
    {
        try
        {
            using var stream = ContentResolver!.OpenInputStream(uri)!;
            using var reader = new StreamReader(stream);
            var marks = BookmarkFile.Read(reader.ReadToEnd());
            var (added, _) = App.Library.Import(marks, []);
            Say(added == 0 ? "No new bookmarks in that file" : $"{added} bookmarks added");
        }
        catch (Exception e) { Crash.Log("importing bookmarks", e); Say("That file could not be read"); }
    }
}

/// <summary>Vireo's own page when a site can't be reached; "Try again" loads the same address.</summary>
public static class ErrorPage
{
    public static string Html(string title, string text, string url)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(title)}}</title>
            <style>
              body { margin: 0; background: #121B19; color: #EAF2F0; font: 15px/1.5 system-ui, sans-serif; display: grid; place-items: center; min-height: 90vh; padding: 24px; box-sizing: border-box; }
              .box { max-width: 420px; }
              h1 { font-size: 21px; margin: 18px 0 8px; } p { color: #A9BAB6; margin: 0 0 18px; }
              .u { color: #8FA39E; font-size: 12.5px; word-break: break-all; margin-bottom: 22px; }
              button { border: 0; border-radius: 14px; padding: 12px 20px; background: #3DDBB9; color: #04241D; font-weight: 700; font-size: 15px; }
              svg { width: 44px; height: 44px; stroke: #3DDBB9; fill: none; stroke-width: 1.8; stroke-linecap: round; }
            </style></head><body><div class="box">
            <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 7v6M12 16.5v.5"/></svg>
            <h1>{{E(title)}}</h1><p>{{E(text)}}</p><div class="u">{{E(url)}}</div>
            <button onclick="location.reload()">Try again</button>
            </div></body></html>
            """;
    }
}

/// <summary>The bookmarks file every browser exports (the "Netscape" bookmarks.html format).</summary>
public static class BookmarkFile
{
    private static readonly System.Text.RegularExpressions.Regex Link = new(@"<A\s+[^>]*HREF=""([^""]+)""[^>]*?(?:ADD_DATE=""(\d+)"")?[^>]*>(.*?)</A>",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

    public static List<Bookmark> Read(string html)
    {
        var list = new List<Bookmark>();
        foreach (System.Text.RegularExpressions.Match m in Link.Matches(html))
        {
            var url = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
            if (!url.StartsWith("http://") && !url.StartsWith("https://")) continue;
            var title = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(m.Groups[3].Value, "<[^>]+>", "")).Trim();
            var added = long.TryParse(m.Groups[2].Value, out var s) ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : DateTime.Now;
            list.Add(new Bookmark(url, title.Length > 0 ? title : url, added));
        }
        return list;
    }
}
