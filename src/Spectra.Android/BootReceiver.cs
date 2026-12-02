using Android.App;
using Android.Content;

namespace Spectra.Mobile;

/// <summary>
/// After the phone restarts: if downloads were running, a notification says so and one tap carries them on. (Android does
/// not let an app start downloading in the background at start-up; opening Spectra does it.)
/// </summary>
[BroadcastReceiver(Name = "com.reforatech.spectra.BootReceiver", Exported = true, Enabled = true)]
[IntentFilter([Intent.ActionBootCompleted, "android.intent.action.QUICKBOOT_POWERON"])]
public sealed class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null) return;
        try
        {
            var path = BackgroundDownloads.RunningPath;
            if (!File.Exists(path) || File.ReadAllLines(path).All(l => l.Length == 0)) return;
            var count = File.ReadAllLines(path).Count(l => l.Length > 0);
            var n = new Notification.Builder(context, Notices.Done)
                .SetSmallIcon(Resource.Drawable.ic_stat_download)
                .SetContentTitle(count == 1 ? "A download is waiting" : $"{count} downloads are waiting")
                .SetContentText("Tap to carry on from where they stopped.")
                .SetAutoCancel(true)
                .SetContentIntent(Notices.OpenApp(context, BrowserActivity.ShowDownloadsAction, 7))
                .Build();
            ((NotificationManager)context.GetSystemService(Context.NotificationService)!).Notify(6, n);
        }
        catch (Exception e) { Crash.Log("after restart", e); }
    }
}
