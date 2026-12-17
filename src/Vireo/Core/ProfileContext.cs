using System.IO;
using Microsoft.Web.WebView2.Core;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo.Core;

/// <summary>
/// One profile inside the one Vireo: everything that is its own (settings, history and bookmarks, downloads, the page engine
/// over its own folder, the places remembered in pages, habits, what it learned, its installed apps). All profiles live in
/// one process; each keeps its own folder, so sign-ins, cookies and history never cross over. A profile costs nothing until
/// something of it opens: its engine starts with its first window and goes when its last one closes.
/// </summary>
internal sealed class ProfileContext
{
    private static readonly Dictionary<string, ProfileContext> s_loaded = [];
    private static bool s_syncing;

    private ProfileContext(string id)
    {
        Id = id;
        Folder = FolderFor(id);
        Apps = new WebAppStore(this);
    }

    /// <summary>The profile's id ("" for the first one, the profile Vireo always had).</summary>
    public string Id { get; }

    /// <summary>Its own folder: settings, history, the engine's data (cookies, sign-ins), downloads list, apps.</summary>
    public string Folder { get; }

    /// <summary>Its name and colour as the list has them now.</summary>
    public Profile Info => Profiles.Find(Id);

    public bool IsDefault => Id.Length == 0;

    /// <summary>The folder a profile keeps its data in. The first one keeps the folder Vireo always used (tests point it elsewhere with VIREO_DATA).</summary>
    public static string FolderFor(string id) =>
        id.Length > 0 ? Profiles.FolderOf(id) : Environment.GetEnvironmentVariable("VIREO_DATA") is { Length: > 0 } data ? data : Profiles.FolderOf("");

    /// <summary>The profile Vireo always had (it holds the settings that belong to Vireo as a whole).</summary>
    public static ProfileContext Default => Get("");

    /// <summary>A profile's context, made the first time it is asked for (an unknown or invalid id is the default profile).</summary>
    public static ProfileContext Get(string? id)
    {
        id ??= "";
        if (id.Length > 0 && !Profiles.ValidId(id)) id = "";
        if (s_loaded.TryGetValue(id, out var c)) return c;
        c = new ProfileContext(id);
        s_loaded[id] = c;
        return c;
    }

    /// <summary>The profiles that have been opened in this run.</summary>
    public static IReadOnlyCollection<ProfileContext> Loaded => s_loaded.Values;

    /// <summary>A removed profile's context goes (nothing of it may be open: its windows were closed first).</summary>
    public static void Forget(string id)
    {
        if (id.Length == 0 || !s_loaded.TryGetValue(id, out var c)) return;
        c.Library?.Dispose();
        c.Library = null;
        c.Downloads?.Dispose();
        c.Downloads = null;
        s_loaded.Remove(id);
    }

    /// <summary>For tests: forgets every context (their stores must be closed first).</summary>
    internal static void ForgetAllForTest() => s_loaded.Clear();

    // ---- Settings ----

    private Settings? _settings;

    /// <summary>
    /// The profile's settings. The ones that belong to Vireo as a whole (the look, shortcuts, closing, updates, memory
    /// saver, the downloader by the clock: see <see cref="Settings.AppWide"/>) are kept the same in every profile: a change
    /// in one is copied to the others, and a profile opened later takes them from the default profile.
    /// </summary>
    public Settings Settings
    {
        get
        {
            if (_settings is not null) return _settings;
            var s = Settings.Load(Folder);
            if (!IsDefault) s.TakeAppWideFrom(Default.Settings);
            s.Changed += () => SpreadAppWide(this);
            return _settings = s;
        }
    }

    /// <summary>The settings are loaded already (without loading them).</summary>
    public bool HasSettings => _settings is not null;

    /// <summary>A profile's settings changed: the app-wide ones go to every other open profile (saved there too).</summary>
    private static void SpreadAppWide(ProfileContext from)
    {
        if (s_syncing || from._settings is not { } source) return;
        s_syncing = true;
        try
        {
            foreach (var other in s_loaded.Values)
            {
                if (other == from || other._settings is not { } target || !target.DiffersAppWide(source)) continue;
                target.TakeAppWideFrom(source);
                target.Commit();
            }
        }
        finally { s_syncing = false; }
    }

    // ---- What the profile keeps (made when first needed) ----

    /// <summary>History and bookmarks (open while a window of the profile is).</summary>
    public Library? Library { get; set; }

    /// <summary>The download engine (its list and folder are the profile's own).</summary>
    public DownloadEngine? Downloads { get; set; }

    /// <summary>The page engine over the profile's folder (null while nothing of the profile is open).</summary>
    public Task<CoreWebView2Environment>? Env { get; set; }

    /// <summary>The engine's main process, and the wait for an old engine to finish closing before a new one starts.</summary>
    public int EnginePid { get; set; }
    public Task EngineGone { get; set; } = Task.CompletedTask;

    private Vault? _vault;
    private bool _vaultTried;
    /// <summary>
    /// The lock for the profile's private files (history, habits, the session, places). Null only when Windows' data
    /// protection is not working at all: then the files stay plain rather than the browser not starting.
    /// </summary>
    public Vault? Vault
    {
        get
        {
            if (_vaultTried) return _vault;
            _vaultTried = true;
            try { _vault = Vault.Open(Folder); }
            catch { /* left plain; the browser still starts */ }
            if (_vault is not null) Vault.MoveToVaultNames(Folder);
            return _vault;
        }
    }

    /// <summary>The path of one of the profile's private files (<see cref="Vault.PrivateFiles"/>), by its plain name.</summary>
    public string PrivatePath(string plainName) => Path.Combine(Folder, Vault.NameFor(plainName, Vault));

    private PlaceMemory? _places;
    /// <summary>Where you were in pages (scroll, video time).</summary>
    public PlaceMemory Places => _places ??= new PlaceMemory(PrivatePath("places.json"), Vault);
    public bool HasPlaces => _places is not null;

    private Habits? _habits;
    public Habits Habits => _habits ??= Habits.Load(Folder, Vault);
    public void ForgetHabitsObject() => _habits = null;

    private UseMemory? _learned;
    public UseMemory Learned => _learned ??= new UseMemory(Path.Combine(Folder, "learned.json"));

    /// <summary>Recently closed tabs and windows of all the profile's windows, newest first (saved with the session).</summary>
    public List<Services.ClosedEntry> Closed { get; } = [];

    /// <summary>
    /// Quitting closes the windows one by one; the session saved as the first of them closed (with every window in it) is
    /// the one that counts, not one written later by a window left over.
    /// </summary>
    public bool SessionKeptForQuit { get; set; }

    /// <summary>The session read at start (once), and whether it was read.</summary>
    public SessionState? StartSession { get; set; }
    public bool StartSessionRead { get; set; }

    /// <summary>The installed apps (sites as apps) of this profile.</summary>
    public WebAppStore Apps { get; }

    /// <summary>The path of the marker that says the profile's windows are open (a crash leaves it behind).</summary>
    public string RunningMarker => Path.Combine(Folder, "running");

    public override string ToString() => Id.Length == 0 ? "(default)" : Id;
}
