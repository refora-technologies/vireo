using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Vireo.Mobile;

/// <summary>
/// Keeps Vireo up to date, the way desktop Vireo does: once a day it asks GitHub for the latest release, and when that has
/// a newer Android package (Vireo-Android.apk, with its .sha256 beside it) the package is downloaded, checked against the
/// published SHA-256, and handed to Android to install. Android always asks you to confirm; it also refuses any package
/// not signed with the same key as the installed Vireo. Preview builds do not update themselves.
/// </summary>
public static class Updater
{
    public const string Latest = "https://api.github.com/repos/refora-technologies/vireo/releases/latest";
    /// <summary>One package per kind of processor: 64-bit ARM (nearly every phone) and 32-bit ARM (some cheap ones).</summary>
    public static string Asset => Android.OS.Build.SupportedAbis?.FirstOrDefault()?.StartsWith("arm64") != false ? "Vireo-Android.apk" : "Vireo-Android-32bit.apk";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static DateTime s_checked = DateTime.MinValue;

    public static bool Enabled(Context c) => c.PackageName == "com.reforatech.vireo" && VireoApp.Instance.Settings.AutoUpdate;

    public static Version Current(Context c) => Parse(c.PackageManager!.GetPackageInfo(c.PackageName!, 0)!.VersionName) ?? new Version(0, 0);

    /// <summary>"v1.2.3" or "1.2.3" (anything after a dash ignored).</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return Version.TryParse(t, out var v) ? v : null;
    }

    public static async Task CheckAsync(BrowserActivity owner, bool now = false)
    {
        if (!Enabled(owner) || (!now && DateTime.Now - s_checked < TimeSpan.FromHours(24))) return;
        s_checked = DateTime.Now;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Latest);
            req.Headers.UserAgent.ParseAdd("Vireo-Android-updater");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return;
            var version = Parse(root.GetProperty("tag_name").GetString());
            if (version is null || version <= Current(owner)) { if (now) owner.Say("Vireo is up to date"); return; }
            string? apk = null, sum = null;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString();
                var url = a.GetProperty("browser_download_url").GetString();
                if (name == Asset) apk = url;
                else if (name == Asset + ".sha256") sum = url;
            }
            if (apk is null || sum is null) return;
            var expected = (await Http.GetStringAsync(sum)).Trim().Split(' ', '\t')[0].ToLowerInvariant();
            var file = Path.Combine(owner.CacheDir!.AbsolutePath, "update.apk");
            await using (var s = await Http.GetStreamAsync(apk))
            await using (var f = File.Create(file)) await s.CopyToAsync(f);
            string actual;
            await using (var f = File.OpenRead(file)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
            if (actual != expected) { File.Delete(file); Crash.Log("update", new InvalidDataException($"checksum {actual} is not the published {expected}")); return; }
            owner.RunOnUiThread(() => owner.Dialogs.Confirm($"Vireo {version} is ready", "Install it now? Your tabs, downloads and settings stay.", ok => { if (ok) Install(owner, file); }));
        }
        catch (Exception e) { Crash.Log("checking for updates", e); }
    }

    /// <summary>Hands the checked package to Android's installer (Android asks to confirm, and checks the signature).</summary>
    public static void Install(Context c, string apkPath)
    {
        try
        {
            var installer = c.PackageManager!.PackageInstaller;
            var p = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            p.SetAppPackageName(c.PackageName);
            var id = installer.CreateSession(p);
            using var session = installer.OpenSession(id);
            using (var input = File.OpenRead(apkPath))
            using (var output = session.OpenWrite("vireo.apk", 0, input.Length))
            {
                input.CopyTo(output);
                session.Fsync(output);
            }
            var done = PendingIntent.GetBroadcast(c, id, new Intent(c, typeof(InstallResult)), PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent)!;
            session.Commit(done.IntentSender);
        }
        catch (Exception e) { Crash.Log("installing the update", e); }
    }
}

/// <summary>Android's answer to an update: it needs you to confirm (shown at once), or it is done or failed.</summary>
[BroadcastReceiver(Name = "com.reforatech.vireo.InstallResult", Exported = false)]
public sealed class InstallResult : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus, -999);
        if (status == PackageInstallStatus.PendingUserAction && intent.GetParcelableExtra(Intent.ExtraIntent) is Intent confirm)
        {
            confirm.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(confirm);
        }
        else if (status != PackageInstallStatus.Success)
            Crash.Log("update", new InvalidOperationException(intent.GetStringExtra(PackageInstaller.ExtraStatusMessage) ?? status.ToString()));
    }
}
