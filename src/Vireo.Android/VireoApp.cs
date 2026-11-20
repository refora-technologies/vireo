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
    public Settings Settings { get; private set; } = null!;
    public Library Library { get; private set; } = null!;
    public DownloadEngine Downloads { get; private set; } = null!;
    public YouTubeRulesStore Rules { get; private set; } = null!;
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
            var engine = new DownloadEngine(null, new DownloadOptions());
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

        Crash.Install(FilesDir!.AbsolutePath);
        Profile = Path.Combine(FilesDir!.AbsolutePath, "profile");
        Directory.CreateDirectory(Profile);
        Settings = Settings.Load(Profile);
        FirstRunDefaults();
        Library = new Library(Profile);

        var rulesFile = CopyAsset("rules/youtube.json", Path.Combine(Profile, "builtin-rules", "youtube.json"));
        Rules = new YouTubeRulesStore(Path.Combine(Profile, "rules"), YouTubeRulesStore.BuiltInKey(), rulesFile);

        Directory.CreateDirectory(DownloadRoot);
        Downloads = new DownloadEngine(Path.Combine(Profile, "downloads"), new DownloadOptions());
        ApplyDownloadOptions();
        Settings.Changed += ApplyDownloadOptions;

        Notices.CreateChannels(this);
        Filters.Start(this);
    }

    /// <summary>Phones have no mouse to hover with: the Download button on players is always shown.</summary>
    private void FirstRunDefaults()
    {
        if (Settings.DownloadButtonMode == "hover") Settings.DownloadButtonMode = "always";
        // The shared settings fill in a desktop-style default (a Downloads folder in the profile), which on a phone is
        // inside the app where nobody can see it: anything outside the phone's shared storage becomes Download/Vireo.
        var shared = Android.OS.Environment.ExternalStorageDirectory!.AbsolutePath;
        if (!Settings.DownloadFolder.StartsWith(shared, StringComparison.Ordinal)) Settings.DownloadFolder = DownloadRoot;
        Settings.Commit();
    }

    public void ApplyDownloadOptions()
    {
        var o = Downloads.Options;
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
