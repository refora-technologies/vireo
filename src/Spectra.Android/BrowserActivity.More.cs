using Android.Content.PM;
using Android.Net;
using System.Security.Cryptography;
using Spectra.Downloads;
using Spectra.Services;
using Checksum = Spectra.Services.Checksum;

namespace Spectra.Mobile;

public sealed partial class BrowserActivity
{
    // ---- A site asks for the camera, the microphone or the location: Spectra asks you, then Android asks for its permission ----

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
            var marks = BookmarksFile.Read(reader.ReadToEnd());
            var (added, _) = App.Library.Import(marks, []);
            Say(added == 0 ? "No new bookmarks in that file" : $"{added} bookmarks added");
        }
        catch (Exception e) { Crash.Log("importing bookmarks", e); Say("That file could not be read"); }
    }
}

/// <summary>Spectra's own page when a site can't be reached; "Try again" loads the same address.</summary>
public static class ErrorPage
{
    public static string Html(string title, string text, string url)
    {
        static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
        return $$"""
            <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{E(title)}}</title>
            <style>
              :root { color-scheme: dark; --bg: #0A0D0C; --s2: #1E2321; --text: #EEF3F1; --muted: #9FAAA6; }
              @media (prefers-color-scheme: light) { :root { color-scheme: light; --bg: #F1F4F2; --s2: #E4EAE7; --text: #101614; --muted: #56625D; } }
              body { margin: 0; background: var(--bg); color: var(--text); font: 16px/24px system-ui, sans-serif; min-height: 90vh; padding: 64px 16px 24px; box-sizing: border-box; }
              .box { max-width: 420px; }
              h1 { font-size: 28px; line-height: 36px; font-weight: 600; margin: 16px 0 8px; } p { color: var(--muted); margin: 0 0 16px; font-size: 16px; }
              .u { color: var(--muted); font: 500 12px/16px ui-monospace, monospace; word-break: break-all; margin-bottom: 24px; }
              button { border: 0; border-radius: 12px; height: 48px; padding: 0 20px; background: var(--text); color: var(--bg); font-weight: 600; font-size: 15px; }
              svg { width: 32px; height: 32px; fill: var(--muted); }
            </style></head><body><div class="box">
            <svg viewBox="0 -960 960 960"><path d="M440-280h80v-240h-80v240Zm40-320q17 0 28.5-11.5T520-640q0-17-11.5-28.5T480-680q-17 0-28.5 11.5T440-640q0 17 11.5 28.5T480-600Zm0 520q-83 0-156-31.5T197-197q-54-54-85.5-127T80-480q0-83 31.5-156T197-763q54-54 127-85.5T480-880q83 0 156 31.5T763-763q54 54 85.5 127T880-480q0 83-31.5 156T763-197q-54 54-127 85.5T480-80Z"/></svg>
            <h1>{{E(title)}}</h1><p>{{E(text)}}</p><div class="u">{{E(url)}}</div>
            <button onclick="location.reload()">Try again</button>
            </div></body></html>
            """;
    }
}
