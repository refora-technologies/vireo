using Android.Content;
using Spectra.Blocking;
using AService = Android.App.Service;

namespace Spectra.Mobile;

/// <summary>
/// The blocker in use. A start reads the ready-built engine (filters.bin, about half a second on a cheap phone); until then
/// pages get Spectra's own small list. The community lists are downloaded and built at most once a day, in a process of its
/// own (FilterBuildService), so the memory that building takes is never the browser's: when it is done the new file is read.
/// </summary>
public static class Filters
{
    public const string ReadyAction = "com.reforatech.spectra.FILTERS_READY";
    private static volatile FilterEngine s_engine = new();
    private static readonly ManualResetEventSlim s_loaded = new(false);
    private static string s_builtIn = "";
    private static string s_bin = "";
    private static bool s_receiving;

    public static FilterEngine Engine => s_engine;
    public static string Describe() => $"{s_engine.RuleCount:N0} rules, {s_engine.BlockedHostCount:N0} hosts";

    public static string BinPath(Context c) => Path.Combine(c.FilesDir!.AbsolutePath, "profile", "filters.bin");
    public static string ListFolder(Context c) => Path.Combine(c.FilesDir!.AbsolutePath, "profile", "filters");

    public static void Start(SpectraApp app)
    {
        s_bin = BinPath(app);
        _ = Task.Run(() =>
        {
            s_builtIn = app.ReadAsset("spectra-core.txt");
            s_engine = FilterLists.Build(s_builtIn, []);
            Reload();
        });
    }

    /// <summary>The first page waits a moment for the full lists (normally under a second), so it is not loaded half blocked.</summary>
    public static void WaitForLists() => s_loaded.Wait(TimeSpan.FromSeconds(1.5));

    /// <summary>Reads the ready-built engine, or keeps the built-in list when community lists are off or not built yet.</summary>
    public static void Reload()
    {
        try
        {
            if (!SpectraApp.Instance.Settings.UseCommunityLists || !File.Exists(s_bin)) { s_engine = FilterLists.Build(s_builtIn, []); return; }
            using var f = File.OpenRead(s_bin);
            if (FilterEngine.Load(f) is { } loaded) s_engine = loaded;
        }
        catch (Exception e) { Crash.Log("reading the blocker", e); }
        finally
        {
            s_loaded.Set();
            Changed?.Invoke();
        }
    }

    public static event Action? Changed;

    /// <summary>Called while Spectra is on screen: builds the lists when they are missing or a day old (a background start is not allowed then).</summary>
    public static void EnsureFresh(Context context, bool force = false, bool rebuild = false)
    {
        if (!SpectraApp.Instance.Settings.UseCommunityLists) return;
        if (!s_receiving)
        {
            s_receiving = true;
            var receiver = new ReadyReceiver();
            if (OperatingSystem.IsAndroidVersionAtLeast(33)) context.ApplicationContext!.RegisterReceiver(receiver, new IntentFilter(ReadyAction), ReceiverFlags.NotExported);
            else context.ApplicationContext!.RegisterReceiver(receiver, new IntentFilter(ReadyAction));
        }
        var stale = !File.Exists(s_bin) || DateTime.Now - File.GetLastWriteTime(s_bin) > TimeSpan.FromDays(1);
        if (!stale && !force && !rebuild) return;
        var s = SpectraApp.Instance.Settings;
        try { context.StartService(new Intent(context, typeof(FilterBuildService)).PutExtra("force", force).PutExtra("cookies", s.HideCookieNotices).PutExtra("annoyances", s.HideAnnoyances)); }
        catch (Exception e) { Crash.Log("starting the list update", e); }
    }

    private sealed class ReadyReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent) => Task.Run(Reload);
    }
}

/// <summary>
/// Downloads the community lists (when older than a day) and builds the blocker into filters.bin, in a process of its own
/// that ends when it is done. The browser then reads the file.
/// </summary>
[Service(Name = "com.reforatech.spectra.FilterBuildService", Process = ":filters", Exported = false)]
public sealed class FilterBuildService : AService
{
    private static int s_running;

    public override Android.OS.IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (Interlocked.Exchange(ref s_running, 1) == 1) return StartCommandResult.NotSticky;
        var force = intent?.GetBooleanExtra("force", false) ?? false;
        _ = Task.Run(async () =>
        {
            try
            {
                var lists = new FilterLists(Filters.ListFolder(this));
                if (force || lists.NeedsUpdate(TimeSpan.FromDays(1))) await lists.UpdateAsync();
                string builtIn;
                using (var s = Assets!.Open("spectra-core.txt"))
                using (var r = new StreamReader(s)) builtIn = await r.ReadToEndAsync();
                var engine = FilterLists.Build(builtIn, lists.LoadCached());
                // The phone's extra lists: cookie notices (on unless switched off) and other nags (when switched on).
                foreach (var extra in ExtraLists.Wanted(intent?.GetBooleanExtra("cookies", true) ?? true, intent?.GetBooleanExtra("annoyances", false) ?? false))
                    if (await ExtraLists.GetAsync(Filters.ListFolder(this), extra, force) is { } text) engine.AddList(text, 0);
                engine.Freeze();
                var bin = Filters.BinPath(this);
                var tmp = bin + ".tmp";
                using (var f = File.Create(tmp)) engine.Save(f);
                File.Move(tmp, bin, overwrite: true);
                SendBroadcast(new Intent(Filters.ReadyAction).SetPackage(PackageName));
            }
            catch (Exception e) { Android.Util.Log.Warn("Spectra", "list update failed: " + e.Message); }
            finally
            {
                StopSelf();
                // The memory building took goes back to the phone at once.
                Android.OS.Process.KillProcess(Android.OS.Process.MyPid());
            }
        });
        return StartCommandResult.NotSticky;
    }
}
