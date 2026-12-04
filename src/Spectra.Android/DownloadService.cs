using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Spectra.Downloads;
using Spectra.Services;
using AService = Android.App.Service;

namespace Spectra.Mobile;

/// <summary>
/// Keeps downloads going with Spectra closed or the screen off: while anything downloads, a progress notification holds the
/// app open (an Android foreground service); when nothing does, it goes. Finished downloads get a notification that opens
/// the file. Android 15 allows this kind of service six hours a day: when that runs out the downloads pause (they carry on
/// from where they stopped) and a notification says so.
/// </summary>
[Service(Name = "com.reforatech.spectra.DownloadService", Exported = false, ForegroundServiceType = ForegroundService.TypeDataSync)]
public sealed class BackgroundDownloads : AService
{
    private static BackgroundDownloads? s_running;
    private Timer? _timer;
    private bool _foreground;
    private readonly HashSet<string> _announced = [];
    private DownloadEngine? _watchingPrivate;

    public override IBinder? OnBind(Intent? intent) => null;

    /// <summary>Starts the service if anything is downloading (from a screen of Spectra: a background start is not allowed).</summary>
    public static void Kick(Context context)
    {
        if (s_running is not null) { s_running.Update(); return; }
        if (!SpectraApp.Instance.AllDownloads().Any(Busy)) return;
        try { context.StartForegroundService(new Intent(context, typeof(BackgroundDownloads))); }
        catch (Exception e) { Crash.Log("starting the download service", e); }
    }

    /// <summary>Downloading, queued, or paused only until the internet is back (that carries on by itself, so the service stays).</summary>
    private static bool Busy(DownloadItem i) => i.State is DownloadState.Downloading or DownloadState.Queued
        || (i.State == DownloadState.Paused && SpectraApp.Instance.EngineOf(i).WaitingForNetwork(i));

    public override void OnCreate()
    {
        base.OnCreate();
        s_running = this;
        var app = SpectraApp.Instance;
        foreach (var i in app.AllDownloads().Where(i => i.State == DownloadState.Completed)) _announced.Add(i.Id);
        app.Downloads.ItemChanged += OnChanged;
        if (app.PrivateDownloads is { } p) { _watchingPrivate = p; p.ItemChanged += OnChanged; }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == "pause-all")
        {
            foreach (var i in SpectraApp.Instance.AllDownloads().Where(Busy).ToList()) SpectraApp.Instance.EngineOf(i).Pause(i);
        }
        if (SpectraApp.Instance.PrivateDownloads is { } p && _watchingPrivate is null) { _watchingPrivate = p; p.ItemChanged += OnChanged; }
        GoForeground();
        _timer ??= new Timer(_ => Update(), null, 1000, 1000);
        return StartCommandResult.NotSticky;
    }

    private void GoForeground()
    {
        if (_foreground) return;
        var n = Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(Notices.ProgressId, n, ForegroundService.TypeDataSync);
        else StartForeground(Notices.ProgressId, n);
        _foreground = true;
    }

    /// <summary>
    /// Called by the download engine, inside its own work: nothing here may throw, or the engine would take it for the
    /// download failing.
    /// </summary>
    private void OnChanged(DownloadItem item)
    {
        try
        {
            if (item.State == DownloadState.Completed && item.Parent is null && _announced.Add(item.Id)) Finished(item);
            else if (item.State == DownloadState.Failed && item.Parent is null && _announced.Add(item.Id + ":failed")) Failed(item);
        }
        catch (Exception e)
        {
            Android.Util.Log.Warn("Spectra", $"download notice for {item.Folder} / {item.FileName}: {e}");
            Crash.Log("download notice", e);
        }
    }

    /// <summary>
    /// Which downloads are running, kept on disk: if Android stops Spectra (or the phone restarts) in the middle, exactly
    /// these carry on when Spectra opens again. A download you paused is not in it. Private downloads are never written down.
    /// </summary>
    public static string RunningPath => Path.Combine(SpectraApp.Instance.Profile, "running-downloads.txt");
    private string _lastRunning = "";

    private void NoteRunning()
    {
        var ids = string.Join(System.Environment.NewLine, SpectraApp.Instance.Downloads.Items.Where(i => i.Parent is null && Busy(i)).Select(i => i.Id));
        if (ids == _lastRunning) return;
        _lastRunning = ids;
        try { File.WriteAllText(RunningPath, ids); } catch { }
    }

    /// <summary>Carries on the downloads that were running when Spectra last stopped (called when Spectra opens).</summary>
    public static int ResumeInterrupted()
    {
        try
        {
            if (!File.Exists(RunningPath)) return 0;
            var ids = File.ReadAllLines(RunningPath).Where(l => l.Length > 0).ToHashSet();
            var engine = SpectraApp.Instance.Downloads;
            var again = engine.Items.Where(i => ids.Contains(i.Id) && i.State == DownloadState.Paused).ToList();
            foreach (var i in again) engine.Resume(i);
            return again.Count;
        }
        catch { return 0; }
    }

    /// <summary>The progress notification, once a second; the service ends when nothing is left to do.</summary>
    private void Update()
    {
        try
        {
            NoteRunning();
            var items = SpectraApp.Instance.AllDownloads().Where(i => i.Parent is null).ToList();
            if (!items.Any(Busy))
            {
                _timer?.Dispose();
                _timer = null;
                StopForeground(StopForegroundFlags.Remove);
                _foreground = false;
                StopSelf();
                return;
            }
            Nm().Notify(Notices.ProgressId, Build());
        }
        catch (Exception e) { Crash.Log("download notification", e); }
    }

    private Notification Build()
    {
        var items = SpectraApp.Instance.AllDownloads().Where(i => i.Parent is null && Busy(i)).ToList();
        var total = items.Where(i => i.Total > 0).Sum(i => i.Total);
        var done = items.Where(i => i.Total > 0).Sum(i => i.Downloaded);
        var speed = items.Sum(i => i.Speed);
        var title = items.Count switch
        {
            0 => "Downloads",
            1 => items[0].FileName.Length > 0 ? items[0].FileName : "Downloading",
            _ => $"{items.Count} downloads",
        };
        var text = string.Join(" · ", new[] { total > 0 ? $"{Format.Bytes(done)} of {Format.Bytes(total)}" : Format.Bytes(done), Format.Speed(speed),
            speed > 1 && total > done ? Format.Eta(TimeSpan.FromSeconds((total - done) / speed)) : "" }.Where(s => s.Length > 0));
        // No network: say so, rather than a speed of nothing.
        if (!SpectraApp.Instance.Online && speed < 1) text = "Waiting for the internet · carries on by itself" + (total > 0 ? $" · {Format.Bytes(done)} of {Format.Bytes(total)}" : "");
        var pause = PendingIntent.GetService(this, 1, new Intent(this, typeof(BackgroundDownloads)).SetAction("pause-all"), PendingIntentFlags.Immutable)!;
        var b = new Notification.Builder(this, Notices.Progress)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentTitle(title)
            .SetContentText(text)
            .SetOngoing(true)
            .SetOnlyAlertOnce(true)
            .SetContentIntent(Notices.OpenApp(this, BrowserActivity.ShowDownloadsAction))
            .AddAction(new Notification.Action.Builder(null as Android.Graphics.Drawables.Icon, "Pause all", pause).Build())
            .SetCategory(Notification.CategoryProgress);
        if (total > 0) b.SetProgress(1000, (int)(done * 1000 / Math.Max(1, total)), false);
        else b.SetProgress(0, 0, true);
        return b.Build()!;
    }

    private void Finished(DownloadItem item)
    {
        var path = Path.Combine(item.Folder, item.FileName);
        Media.Scan(this, path);
        var open = PendingIntent.GetActivity(this, item.Id.GetHashCode(), Files.OpenIntent(this, path, item.ContentType), PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        var n = new Notification.Builder(this, Notices.Done)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentTitle(item.FileName)
            .SetContentText($"Downloaded · {Format.Bytes(item.Total > 0 ? item.Total : item.Downloaded)}")
            .SetAutoCancel(true)
            .SetContentIntent(open)
            .Build();
        Nm().Notify(item.Id.GetHashCode(), n);
    }

    private void Failed(DownloadItem item)
    {
        var n = new Notification.Builder(this, Notices.Done)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentTitle(item.FileName.Length > 0 ? item.FileName : "A download stopped")
            .SetContentText(item.Error ?? "The download stopped")
            .SetAutoCancel(true)
            .SetContentIntent(Notices.OpenApp(this, BrowserActivity.ShowDownloadsAction, 3))
            .Build();
        Nm().Notify(item.Id.GetHashCode(), n);
    }

    /// <summary>Android 15 and later: the day's six hours for this kind of work are used up. Pause cleanly, say so.</summary>
    public override void OnTimeout(int startId, [Android.Runtime.GeneratedEnum] ForegroundService fgsType)
    {
        foreach (var i in SpectraApp.Instance.AllDownloads().Where(Busy).ToList()) SpectraApp.Instance.EngineOf(i).Pause(i);
        var n = new Notification.Builder(this, Notices.Done)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentTitle("Downloads paused")
            .SetContentText("Android allows background downloads only so long each day. Open Spectra to carry on.")
            .SetAutoCancel(true)
            .SetContentIntent(Notices.OpenApp(this, BrowserActivity.ShowDownloadsAction, 4))
            .Build();
        Nm().Notify(5, n);
        StopForeground(StopForegroundFlags.Remove);
        _foreground = false;
        StopSelf();
    }

    public override void OnDestroy()
    {
        SpectraApp.Instance.Downloads.ItemChanged -= OnChanged;
        if (_watchingPrivate is not null) _watchingPrivate.ItemChanged -= OnChanged;
        _timer?.Dispose();
        s_running = null;
        base.OnDestroy();
    }

    private NotificationManager Nm() => (NotificationManager)GetSystemService(NotificationService)!;
}

/// <summary>Opening and sharing saved files.</summary>
public static class Files
{
    public const string Authority = ".files";

    public static Android.Net.Uri UriFor(Context c, string path) =>
        AndroidX.Core.Content.FileProvider.GetUriForFile(c, c.PackageName + Authority, new Java.IO.File(path))!;

    public static Intent OpenIntent(Context c, string path, string? contentType)
    {
        var type = MimeFor(path, contentType);
        var intent = new Intent(Intent.ActionView).SetDataAndType(UriFor(c, path), type).AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        return Intent.CreateChooser(intent, "Open with")!.AddFlags(ActivityFlags.NewTask);
    }

    public static string MimeFor(string path, string? contentType)
    {
        var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var guess = Android.Webkit.MimeTypeMap.Singleton?.GetMimeTypeFromExtension(ext);
        if (!string.IsNullOrEmpty(guess)) return guess;
        if (!string.IsNullOrEmpty(contentType) && contentType.Contains('/')) return contentType.Split(';')[0].Trim();
        return "*/*";
    }
}

/// <summary>Tells Android a new file is there, so galleries, music players and Files show it.</summary>
public static class Media
{
    public static void Scan(Context c, string path)
    {
        try { Android.Media.MediaScannerConnection.ScanFile(c, [path], null, null); } catch { /* shown on the next scan */ }
    }
}
