using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Vireo.Mobile;

/// <summary>
/// Keeps Vireo up to date, as desktop Vireo does, from the same GitHub release (both apps share one version). It checks when
/// Vireo opens and when it comes back after a day; a newer version is only announced (a dot on the menu, a line above the
/// dock, its notes in Settings > About). Nothing downloads until you press Download; the package is then checked against its
/// published SHA-256 and handed to Android, which asks you to confirm and refuses anything not signed with Vireo's key.
/// Preview builds never update themselves.
/// </summary>
public static class Updater
{
    public const string Latest = "https://api.github.com/repos/refora-technologies/vireo/releases/latest";
    public const string ReleasesPage = "https://github.com/refora-technologies/vireo/releases";
    /// <summary>One package per kind of processor: 64-bit ARM (nearly every phone) and 32-bit ARM (some cheap ones).</summary>
    public static string Asset => Android.OS.Build.SupportedAbis?.FirstOrDefault()?.StartsWith("arm64") != false ? "Vireo-Android.apk" : "Vireo-Android-32bit.apk";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static DateTime s_checked = DateTime.MinValue;

    public enum Stage { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }
    public static Stage State { get; private set; } = Stage.Idle;
    public static Version? LatestVersion { get; private set; }
    public static string Notes { get; private set; } = "";
    public static long Size { get; private set; }
    public static int Progress { get; private set; }
    public static string? Error { get; private set; }
    public static DateTime? LastChecked { get; private set; }
    private static string? s_apk, s_sum, s_file;
    /// <summary>Something changed (on any thread): the dot, the line above the dock and Settings follow it.</summary>
    public static event Action? Changed;

    private static void Set(Stage stage, string? error = null) { State = stage; Error = error; Changed?.Invoke(); }

    public static bool Enabled(Context c) => (c.PackageName == "com.reforatech.vireo" || TestFeed(c) is not null) && VireoApp.Instance.Settings.AutoUpdate;

    /// <summary>
    /// Preview builds only: an address in update-feed.txt in the app's own files folder (put there by a test) stands in for
    /// GitHub, to see the whole update path. The real app never reads it.
    /// </summary>
    private static string? TestFeed(Context c)
    {
        if (c.PackageName == "com.reforatech.vireo") return null;
        try
        {
            var file = Path.Combine(c.GetExternalFilesDir(null)?.AbsolutePath ?? "", "update-feed.txt");
            return File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } url && url.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) ? url : null;
        }
        catch { return null; }
    }

    public static Version Current(Context c) => Parse(c.PackageManager!.GetPackageInfo(c.PackageName!, 0)!.VersionName) ?? new Version(0, 0);

    public static string Label(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}";

    /// <summary>"v1.2.3" or "1.2.3" (anything after a dash ignored).</summary>
    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V').Split('-', '+')[0];
        return Version.TryParse(t, out var v) ? v : null;
    }

    /// <summary>A version is out and waiting for you (the dot shows).</summary>
    public static bool Waiting => State is Stage.Available or Stage.Downloading or Stage.Ready;

    /// <summary>Asks GitHub once a day (or now, from Settings). Only finds out: downloading is <see cref="DownloadAsync"/>.</summary>
    public static async Task CheckAsync(BrowserActivity owner, bool now = false)
    {
        if (!Enabled(owner) || State is Stage.Checking or Stage.Downloading) return;
        if (!now && (DateTime.Now - s_checked < TimeSpan.FromHours(24) || State is Stage.Available or Stage.Ready)) return;
        s_checked = DateTime.Now;
        Set(Stage.Checking);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, TestFeed(owner) ?? Latest);
            req.Headers.UserAgent.ParseAdd("Vireo-Android-updater");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) { Set(Stage.Failed, "GitHub did not answer"); return; }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            LastChecked = DateTime.Now;
            if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) { Set(Stage.UpToDate); return; }
            var version = Parse(root.GetProperty("tag_name").GetString());
            string? apk = null, sum = null;
            long size = 0;
            foreach (var a in root.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString();
                var url = a.GetProperty("browser_download_url").GetString();
                if (name == Asset) { apk = url; size = a.TryGetProperty("size", out var z) ? z.GetInt64() : 0; }
                else if (name == Asset + ".sha256") sum = url;
            }
            if (version is null || version <= Current(owner) || apk is null || sum is null)
            {
                Set(Stage.UpToDate);
                if (now) owner.Say("Vireo is up to date");
                return;
            }
            LatestVersion = version;
            Notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
            Size = size;
            s_apk = apk;
            s_sum = sum;
            Set(Stage.Available);
        }
        catch (Exception e) { Crash.Log("checking for updates", e); Set(Stage.Failed, "Could not check"); }
    }

    /// <summary>Downloads the waiting version (you pressed Download), checks it, and hands it to Android.</summary>
    public static async Task DownloadAsync(BrowserActivity owner)
    {
        if (State is Stage.Ready && s_file is not null) { owner.RunOnUiThread(() => Install(owner, s_file)); return; }
        if (State != Stage.Available || s_apk is null || s_sum is null) return;
        Progress = 0;
        Set(Stage.Downloading);
        try
        {
            var expected = (await Http.GetStringAsync(s_sum)).Trim().Split(' ', '\t')[0].ToLowerInvariant();
            var file = Path.Combine(owner.CacheDir!.AbsolutePath, "update.apk");
            using (var res = await Http.GetAsync(s_apk, HttpCompletionOption.ResponseHeadersRead))
            {
                res.EnsureSuccessStatusCode();
                var total = res.Content.Headers.ContentLength ?? Size;
                await using var s = await res.Content.ReadAsStreamAsync();
                await using var f = File.Create(file);
                var buffer = new byte[81920];
                long got = 0;
                int n, shown = -1;
                while ((n = await s.ReadAsync(buffer)) > 0)
                {
                    await f.WriteAsync(buffer.AsMemory(0, n));
                    got += n;
                    var pct = total > 0 ? (int)(got * 100 / total) : 0;
                    if (pct != shown) { shown = pct; Progress = pct; Changed?.Invoke(); }
                }
            }
            string actual;
            await using (var f = File.OpenRead(file)) actual = Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
            if (actual != expected)
            {
                File.Delete(file);
                Crash.Log("update", new InvalidDataException($"checksum {actual} is not the published {expected}"));
                Set(Stage.Available, "The download did not match its checksum. Try again.");
                return;
            }
            s_file = file;
            Set(Stage.Ready);
            owner.RunOnUiThread(() => Install(owner, file));
        }
        catch (Exception e) { Crash.Log("downloading the update", e); Set(Stage.Available, "The download stopped. Try again."); }
    }

    /// <summary>What Settings > About shows.</summary>
    public static object PageState(Context c) => new
    {
        state = State.ToString().ToLowerInvariant(),
        current = c.PackageManager!.GetPackageInfo(c.PackageName!, 0)!.VersionName,
        latest = LatestVersion is { } v ? Label(v) : null,
        notes = Waiting ? Vireo.Services.ReleaseNotes.ToHtml(Vireo.Services.ReleaseNotes.Parse(Notes, Vireo.Services.ReleaseNotes.Platform.Phone)) : "", // the phone's part only
        size = Size > 0 ? Vireo.Services.Format.Bytes(Size) : "",
        progress = Progress,
        error = Error,
        checkedAt = LastChecked is { } at ? (at.Date == DateTime.Today ? $"today at {at:HH:mm}" : at.ToString("d MMM 'at' HH:mm")) : null,
        enabled = Enabled(c),
        preview = c.PackageName != "com.reforatech.vireo" && TestFeed(c) is null,
    };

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
