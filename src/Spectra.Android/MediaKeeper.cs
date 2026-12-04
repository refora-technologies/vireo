using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AService = Android.App.Service;

namespace Spectra.Mobile;

/// <summary>
/// Sound from a page keeps playing with the screen off or Spectra in the background (music, a podcast, a talk): while it
/// plays and Spectra is not on screen, a "playing" notification with Pause / Play keeps the app alive (an Android foreground
/// service for media). It goes when the sound stops or Spectra is opened again.
/// </summary>
[Service(Name = "com.reforatech.spectra.MediaKeeper", Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class MediaKeeper : AService
{
    private static MediaKeeper? s_running;
    public static string Title { get; set; } = "";
    public static bool Paused { get; set; }
    public static Action<bool>? Control { get; set; }

    public override IBinder? OnBind(Intent? intent) => null;

    public static void Start(Context c, string title)
    {
        Title = title;
        Paused = false;
        try { c.StartForegroundService(new Intent(c, typeof(MediaKeeper))); }
        catch (Exception e) { Crash.Log("background play", e); }
    }

    public static void Stop(Context c)
    {
        if (s_running is null) return;
        try { c.StopService(new Intent(c, typeof(MediaKeeper))); } catch { }
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        s_running = this;
        switch (intent?.Action)
        {
            case "pause": Paused = true; Control?.Invoke(false); break;
            case "play": Paused = false; Control?.Invoke(true); break;
            case "stop": Control?.Invoke(false); StopSelf(); return StartCommandResult.NotSticky;
        }
        var n = Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(Notices.MediaId, n, ForegroundService.TypeMediaPlayback);
        else StartForeground(Notices.MediaId, n);
        return StartCommandResult.NotSticky;
    }

    private Notification Build()
    {
        PendingIntent Act(string action, int code) => PendingIntent.GetService(this, code, new Intent(this, typeof(MediaKeeper)).SetAction(action), PendingIntentFlags.Immutable)!;
        var toggle = Paused
            ? new Notification.Action.Builder(null as Android.Graphics.Drawables.Icon, "Play", Act("play", 11)).Build()
            : new Notification.Action.Builder(null as Android.Graphics.Drawables.Icon, "Pause", Act("pause", 12)).Build();
        return new Notification.Builder(this, Notices.Media)
            .SetSmallIcon(Resource.Drawable.ic_stat_download)
            .SetContentTitle(Title.Length > 0 ? Title : "Playing in Spectra")
            .SetContentText(Paused ? "Paused" : "Playing in the background")
            .SetContentIntent(Notices.OpenApp(this, null, 13))
            .AddAction(toggle)
            .AddAction(new Notification.Action.Builder(null as Android.Graphics.Drawables.Icon, "Stop", Act("stop", 14)).Build())
            .SetOngoing(!Paused)
            .SetCategory(Notification.CategoryTransport)
            .SetVisibility(NotificationVisibility.Public)
            .Build()!;
    }

    public override void OnDestroy()
    {
        s_running = null;
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy();
    }
}
