using Android.Runtime;
using Vireo.Downloads;
using Vireo.Services;
using AApplication = Android.App.Application;

namespace Vireo.Mobile;

/// <summary>
/// What every screen shares: settings, history and bookmarks, the download engine, the blocker and the video-ad rules.
/// Made once per process. The filter-building process (":filters") gets none of it: it only builds lists.
/// </summary>
[Application(Name = "com.reforatech.vireo.VireoApp")]
public sealed class VireoApp : AApplication
{
    public static VireoApp Instance { get; private set; } = null!;

    public string Profile { get; private set; } = "";
    private Task<Settings> _settings = null!;
    /// <summary>Read on another thread from the first moment (the first JSON read costs ~0.4 s); the screen waits only if it gets there first.</summary>
    public Settings Settings => _settings.Result;
    // Read on other threads while the screen is being made (opening is faster); whoever needs one first waits for it.
    private Task<Library> _library = null!;
    private Task<DownloadEngine> _downloads = null!;
    private Task<YouTubeRulesStore> _rules = null!;
    public Library Library => _library.Result;
    public DownloadEngine Downloads => _downloads.Result;
    public YouTubeRulesStore Rules => _rules.Result;
    public bool IsMainProcess { get; private set; }
    /// <summary>The browser screen while it exists (for things only it knows, such as downloads waiting for Wi-Fi).</summary>
    public BrowserActivity? Activity { get; set; }

    /// <summary>Private tabs' downloads: a list kept in memory only (the files themselves are saved as usual).</summary>
    public DownloadEngine? PrivateDownloads { get; private set; }
    public DownloadEngine PrivateEngine
    {
        get
        {
            if (PrivateDownloads is { } e) return e;
            var engine = new DownloadEngine(null, new DownloadOptions()) { OnlineCheck = () => Online };
            Copy(Downloads.Options, engine.Options);
            return PrivateDownloads = engine;
        }
    }

    public IEnumerable<DownloadItem> AllDownloads() => Downloads.Items.Concat(PrivateDownloads?.Items ?? []);
    public DownloadEngine EngineOf(DownloadItem item) => PrivateDownloads is { } p && p.Items.Contains(item) ? p : Downloads;

    private static void Copy(DownloadOptions from, DownloadOptions to)
    {
        to.AutoConnections = from.AutoConnections; to.Connections = from.Connections; to.MaxActive = from.MaxActive;
        to.SpeedLimitKBps = from.SpeedLimitKBps; to.Folder = from.Folder; to.SortByType = from.SortByType;
    }

    /// <summary>Where downloads are saved: the phone's Download folder, in a Vireo folder of its own.</summary>
    public static string DownloadRoot => Path.Combine(Android.OS.Environment.GetExternalStoragePublicDirectory(Android.OS.Environment.DirectoryDownloads)!.AbsolutePath, "Vireo");

    public VireoApp(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate()
    {
        base.OnCreate();
        Instance = this;
        IsMainProcess = !ProcessNameNow().Contains(':');
        if (!IsMainProcess) return;

        Startup.Mark("app");
        Crash.Install(FilesDir!.AbsolutePath);
        Startup.Mark("crash log");
        Profile = Path.Combine(FilesDir!.AbsolutePath, "profile");
        Directory.CreateDirectory(Profile);
        var profileFolder = Profile;
        _settings = Task.Run(() =>
        {
            var loaded = Settings.Load(profileFolder);
            FirstRunDefaults(loaded);
            Startup.Mark("settings read");
            return loaded;
        });
        var profile = Profile;
        _library = Task.Run(() => new Library(profile));
        _rules = Task.Run(() =>
        {
            var rulesFile = CopyAsset("rules/youtube.json", Path.Combine(profile, "builtin-rules", "youtube.json"));
            return new YouTubeRulesStore(Path.Combine(profile, "rules"), YouTubeRulesStore.BuiltInKey(), rulesFile);
        });
        _downloads = Task.Run(() =>
        {
            Directory.CreateDirectory(DownloadRoot);
            var engine = new DownloadEngine(Path.Combine(profile, "downloads"), new DownloadOptions()) { OnlineCheck = () => Online };
            ApplyOptions(engine.Options);
            return engine;
        });
        _ = _settings.ContinueWith(t => t.Result.Changed += ApplyDownloadOptions, TaskScheduler.Default);
        Startup.Mark("started readers");
        WatchNetwork();
        NoteLastExit();

        Notices.CreateChannels(this);
        Filters.Start(this);
        Startup.Mark("filters");
    }

    // ---- The phone's network, for downloads ----

    /// <summary>The phone has a network that reaches the internet (Wi-Fi, mobile data, ethernet, a VPN).</summary>
    public bool Online { get; private set; } = true;
    private NetworkWatch? _network;

    /// <summary>
    /// Watched for the whole app, not one screen, so downloads in the background hear about it too. When the phone moves
    /// to another network (Wi-Fi to mobile data, another Wi-Fi), the downloads' connections are still on the old one and
    /// would hang until their watchdog gave up: they are moved to the new one at once. When the network goes, they wait for
    /// it, and carry on the moment it is back.
    /// </summary>
    private void WatchNetwork()
    {
        try
        {
            var cm = (Android.Net.ConnectivityManager)GetSystemService(ConnectivityService)!;
            Online = cm.ActiveNetwork is { } n && cm.GetNetworkCapabilities(n)?.HasCapability(Android.Net.NetCapability.Internet) == true;
            _network = new NetworkWatch(this);
            cm.RegisterDefaultNetworkCallback(_network);
        }
        catch (Exception e) { Online = true; Crash.Log("watching the network", e); }
    }

    /// <summary>
    /// Why the app's last run ended, as Android tells it (a crash, "not responding", low memory, the person swiping it away,
    /// the system), written to the problem log when it was not the person or an update: so a report of "the browser
    /// restarted" (one came after the internet dropped and came back) can be traced. Android 11 and later.
    /// </summary>
    private void NoteLastExit()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        try
        {
            var am = (Android.App.ActivityManager)GetSystemService(ActivityService)!;
            if (am.GetHistoricalProcessExitReasons(PackageName, 0, 1) is not { Count: > 0 } list) return;
            var last = list[0];
            // Each end is written once (the list keeps it for many runs).
            var seen = Path.Combine(FilesDir!.AbsolutePath, "last-exit.txt");
            var stamp = last.Timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (File.Exists(seen) && File.ReadAllText(seen) == stamp) return;
            File.WriteAllText(seen, stamp);
            // Android's reasons (ApplicationExitInfo.REASON_*): only the ones worth looking into are written.
            var reason = last.Reason switch
            {
                2 => "stopped by a signal", 3 => "low memory", 4 => "crash", 5 => "native crash", 6 => "not responding (ANR)",
                7 => "failed to start", 8 => "permission change", 9 => "too much resource use", 11 => "stopped from Settings",
                12 => "something it needs stopped", 13 => "other", 14 => "frozen by the system", 15 => "app state change",
                _ => null, // 1 itself, 10 the person, 16 an update: nothing to look into
            };
            if (reason is null) return;
            var when = DateTimeOffset.FromUnixTimeMilliseconds(last.Timestamp).LocalDateTime;
            Crash.Log($"the last run ended ({when:yyyy-MM-dd HH:mm:ss}): {reason}, {last.Description}, status {last.Status}, online now {Online}", null);
        }
        catch (Exception e) { Crash.Log("reading why the last run ended", e); }
    }

    private void ForEachEngine(Action<DownloadEngine> act)
    {
        try { act(Downloads); if (PrivateDownloads is { } p) act(p); }
        catch (Exception e) { Crash.Log("network change for downloads", e); }
    }

    private sealed class NetworkWatch(VireoApp app) : Android.Net.ConnectivityManager.NetworkCallback
    {
        private long _current;

        public override void OnAvailable(Android.Net.Network network)
        {
            var handle = network.NetworkHandle;
            var was = Interlocked.Exchange(ref _current, handle);
            app.Online = true;
            if (was != 0 && was != handle) app.ForEachEngine(e => e.NetworkChanged()); // moved straight to another network
            else app.ForEachEngine(e => e.NetworkAvailable());
        }

        public override void OnLost(Android.Net.Network network)
        {
            var handle = network.NetworkHandle;
            if (Interlocked.CompareExchange(ref _current, 0, handle) != handle) return; // not the one in use
            app.Online = false;
            app.ForEachEngine(e => e.NetworkChanged()); // its connections are dead: wait for the next network instead
        }
    }

    /// <summary>Phones have no mouse to hover with: the Download button on players is always shown.</summary>
    private static void FirstRunDefaults(Settings settings)
    {
        var changed = settings.IsNew;
        if (settings.DownloadButtonMode == "hover") { settings.DownloadButtonMode = "always"; changed = true; }
        // The Download button on video players starts off on the phone (the bar offers the found video already).
        if (settings.PhoneDefaults < 1) { settings.PageDownloadButtons = false; settings.PhoneDefaults = 1; changed = true; }
        // 1.3.0 named the setting anew (desktop turns it off once for everyone). On the phone it was already off unless
        // you turned it on, so a "on" saved under the old name is kept.
        if (settings.PhoneDefaults < 2)
        {
            if (!settings.IsNew && settings.Path is { } file && WasOn(file, "ShowDownloadButtons")) settings.PageDownloadButtons = true;
            settings.PhoneDefaults = 2;
            changed = true;
        }
        // The shared settings fill in a desktop-style default (a Downloads folder in the profile), which on a phone is
        // inside the app where nobody can see it: anything outside the phone's shared storage becomes Download/Vireo.
        var shared = Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath;
        if (!settings.DownloadFolder.StartsWith(shared, StringComparison.Ordinal)) { settings.DownloadFolder = DownloadRoot; changed = true; }
        if (changed) settings.Commit(); // written only when something changed: not on every start
    }

    /// <summary>A switch saved under an older name in the settings file.</summary>
    private static bool WasOn(string file, string name)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch { return false; }
    }

    public void ApplyDownloadOptions() => ApplyOptions(Downloads.Options);

    private void ApplyOptions(DownloadOptions o)
    {
        var s = Settings;
        o.AutoConnections = s.DownloadConnections == 0;
        o.Connections = s.DownloadConnections == 0 ? Settings.AutoConnectionsUpTo : s.DownloadConnections;
        o.MaxActive = s.MaxActiveDownloads;
        o.SpeedLimitKBps = s.SpeedLimitKBps;
        o.Folder = s.DownloadFolder.Length > 0 ? s.DownloadFolder : DownloadRoot;
        o.SortByType = s.SortByType;
    }

    /// <summary>Copies a file out of the app package (once per version) and gives its path.</summary>
    public string CopyAsset(string name, string to)
    {
        try
        {
            var stamp = to + ".version";
            var version = PackageManager!.GetPackageInfo(PackageName!, 0)!.LongVersionCode.ToString() + "/" + new FileInfo(PackageCodePath!).LastWriteTimeUtc.Ticks;
            if (File.Exists(to) && File.Exists(stamp) && File.ReadAllText(stamp) == version) return to;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using (var input = Assets!.Open(name))
            using (var output = File.Create(to)) input.CopyTo(output);
            File.WriteAllText(stamp, version);
        }
        catch (Exception e) { Crash.Log("copying " + name, e); }
        return to;
    }

    public string ReadAsset(string name)
    {
        try
        {
            using var stream = Assets!.Open(name);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch { return ""; }
    }

    private static string ProcessNameNow()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) return AApplication.ProcessName ?? "";
        try { return File.ReadAllText("/proc/self/cmdline").TrimEnd('\0'); } catch { return ""; }
    }
}

/// <summary>How long starting takes, step by step, in the phone's log (tag VireoStart): to keep opening fast.</summary>
public static class Startup
{
    private static readonly long s_t0 = Android.OS.SystemClock.ElapsedRealtime();
    public static void Mark(string step)
    {
        var since = OperatingSystem.IsAndroidVersionAtLeast(24) ? Android.OS.SystemClock.ElapsedRealtime() - Android.OS.Process.StartElapsedRealtime : Android.OS.SystemClock.ElapsedRealtime() - s_t0;
        Android.Util.Log.Info("VireoStart", $"{since,6} ms  {step}");
    }
}

/// <summary>Errors are written to a log in the app's own folder instead of closing the app; Settings can share it.</summary>
public static class Crash
{
    private static string s_path = "";
    public static string LogPath => s_path;

    public static void Install(string folder)
    {
        s_path = Path.Combine(folder, "crash.log");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log("unhandled", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log("background task", e.Exception); e.SetObserved(); };
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => { Log("unhandled (Android)", e.Exception); };
    }

    public static void Log(string where, Exception? error)
    {
        try
        {
            if (s_path.Length == 0) return;
            if (File.Exists(s_path) && new FileInfo(s_path).Length > 512 * 1024) File.Delete(s_path);
            File.AppendAllText(s_path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {error?.GetType().Name}: {error?.Message}\n{error}\n\n");
        }
        catch { /* nowhere to write: nothing more to do */ }
    }
}
