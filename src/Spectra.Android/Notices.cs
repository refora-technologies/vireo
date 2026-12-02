using Android.App;
using Android.Content;

namespace Spectra.Mobile;

/// <summary>Notification channels: download progress (quiet), finished downloads, and sound playing in the background.</summary>
public static class Notices
{
    public const string Progress = "downloads";
    public const string Done = "downloads-done";
    public const string Media = "media";
    public const int ProgressId = 1;
    public const int MediaId = 2;

    public static void CreateChannels(Context c)
    {
        var nm = (NotificationManager)c.GetSystemService(Context.NotificationService)!;
        nm.CreateNotificationChannel(new NotificationChannel(Progress, "Downloads in progress", NotificationImportance.Low) { Description = "Progress of running downloads" });
        nm.CreateNotificationChannel(new NotificationChannel(Done, "Finished downloads", NotificationImportance.Default) { Description = "A download has finished or needs you" });
        nm.CreateNotificationChannel(new NotificationChannel(Media, "Playing in the background", NotificationImportance.Low) { Description = "Sound from a page while Spectra is in the background" });
    }

    public static PendingIntent OpenApp(Context c, string? action = null, int code = 0)
    {
        var intent = new Intent(c, typeof(BrowserActivity)).SetAction(action ?? Intent.ActionMain).AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(c, code, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }
}
