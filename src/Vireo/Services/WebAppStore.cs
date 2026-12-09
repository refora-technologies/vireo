using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Vireo.Core;

namespace Vireo.Services;

/// <summary>
/// One profile's installed apps: apps.json and the icons in its folder, the taskbar icons in its own icon folder, and the
/// Windows identity of its apps ("Vireo.App.&lt;id&gt;", with the profile for any but the first). The pure helpers (icons
/// from a site, drawing them) are in <see cref="WebApps"/>.
/// </summary>
internal sealed class WebAppStore
{
    private readonly ProfileContext _profile;
    private readonly object _lock = new();

    public WebAppStore(ProfileContext profile) => _profile = profile;

    private string Folder => Path.Combine(_profile.Folder, "apps");
    private string ListPath => Path.Combine(Folder, "apps.json");
    public string PngPath(string id) => Path.Combine(Folder, id + ".png");
    /// <summary>
    /// The app's current .ico. Its name carries a short hash of its content ("gmail.1a2b3c4d.ico"): Explorer caches taskbar
    /// and shortcut icons by path (a miss included, for as long as Explorer runs), so a new picture must get a new path or
    /// the taskbar keeps showing the old, or a blank, icon. Ids are [a-z0-9-], so the dot cannot clash with another app.
    /// </summary>
    public string IcoPath(string id)
    {
        try
        {
            if (Directory.Exists(IconFolder) && new DirectoryInfo(IconFolder).GetFiles(id + ".*.ico").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() is { } f)
                return f.FullName;
        }
        catch { /* falls back to the old name */ }
        return LegacyIcoPath(id);
    }

    /// <summary>
    /// Where the taskbar icons live: outside AppData. Windows 11's taskbar draws a blank page for a relaunch icon (the icon a
    /// window's button and its pin show) that sits in a new file under %LOCALAPPDATA% or %APPDATA% (Temp aside), while the
    /// same file elsewhere in the user's folder shows. So: a hidden ".vireo" folder in the user's folder, per profile.
    /// </summary>
    private string IconFolder
    {
        get
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return home.Length == 0 ? Folder : Path.Combine(home, ".vireo", "app-icons", _profile.Id.Length > 0 ? _profile.Id : "default");
        }
    }

    private void EnsureIconFolder()
    {
        Directory.CreateDirectory(IconFolder);
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vireo");
            if (Directory.Exists(root)) { var d = new DirectoryInfo(root); if (!d.Attributes.HasFlag(FileAttributes.Hidden)) d.Attributes |= FileAttributes.Hidden; }
        }
        catch { /* shown: harmless */ }
    }

    /// <summary>The name used before icons were versioned ("gmail.ico").</summary>
    private string LegacyIcoPath(string id) => Path.Combine(Folder, id + ".ico");

    public string AppUserModelId(string id) => "Vireo.App." + (_profile.Id.Length > 0 ? _profile.Id + "." : "") + id;

    public List<WebApp> All()
    {
        lock (_lock)
        {
            // A damaged list is kept aside (SafeFile) before installing an app saves a list of one over it.
            return [.. SafeFile.Read(ListPath, t => JsonSerializer.Deserialize<List<WebApp>>(t), () => []).Select(a => a with { Profile = _profile.Id })];
        }
    }

    public WebApp? Find(string id) => All().FirstOrDefault(a => a.Id == id);


    public WebApp? ForLink(string link) => WebApps.ForLink(link, All());

    public void Save(WebApp app)
    {
        lock (_lock)
        {
            var list = All().Where(a => a.Id != app.Id).ToList();
            list.Add(app);
            Write(list);
        }
    }

    /// <summary>Only the entry goes (no shortcuts or icons are touched): for the self-test's own apps.</summary>
    internal void Forget(string id) { lock (_lock) Write(All().Where(a => a.Id != id).ToList()); }

    private void Write(List<WebApp> list)
    {
        Directory.CreateDirectory(Folder);
        var tmp = ListPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, ListPath, true);
    }

    /// <summary>A short, file-safe id from the name ("YouTube Music" → "youtube-music"), unique among the installed apps.</summary>
    public string NewId(string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0) slug = "app";
        if (slug.Length > 32) slug = slug[..32].Trim('-');
        var taken = All().Select(a => a.Id).ToHashSet();
        var id = slug;
        for (var n = 2; taken.Contains(id); n++) id = $"{slug}-{n}";
        return id;
    }

    /// <summary>Writes the app's icon files (PNG + multi-size ICO) from a picture.</summary>
    public void WriteIcons(string id, BitmapSource picture)
    {
        Directory.CreateDirectory(Folder);
        // Edge to edge, as other browsers draw installed apps on the taskbar: a picture's empty margin is cut off first.
        picture = WebApps.Trimmed(picture);
        var big = WebApps.Scaled(picture, 256);
        using (var f = File.Create(PngPath(id))) { var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(big)); e.Save(f); }
        WriteIco(id, WebApps.Ico(picture));
        try { File.WriteAllText(EdgeToEdgeMark(id), ""); } catch { /* drawn again next time */ }
        // Pinned on the taskbar: the pin follows the new icon (its old file is gone).
        Shell.RepointPins(AppUserModelId(id), IcoPath(id));
        // An installed app's shortcuts point at the icon by path: they follow the new one.
        if (Find(id) is { Installed: true } app) RefreshShortcuts(app);
    }

    /// <summary>Writes the .ico under a name made from its content, and removes the app's older ones.</summary>
    private void WriteIco(string id, byte[] ico)
    {
        EnsureIconFolder();
        var path = Path.Combine(IconFolder, $"{id}.{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ico))[..8].ToLowerInvariant()}.ico");
        if (!File.Exists(path)) File.WriteAllBytes(path, ico);
        else File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        foreach (var old in OldIcos(id).Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(old); } catch { /* in use: removed next time */ }
    }

    private IEnumerable<string> OldIcos(string id)
    {
        var found = new List<string>();
        foreach (var dir in new[] { IconFolder, Folder }.Distinct())
            try { if (Directory.Exists(dir)) found.AddRange(Directory.GetFiles(dir, id + ".*.ico")); } catch { }
        return found.Append(LegacyIcoPath(id)).Where(File.Exists);
    }

    private void RefreshShortcuts(WebApp app)
    {
        try
        {
            if (File.Exists(StartMenuShortcut(app))) MakeShortcut(app, StartMenuShortcut(app));
            if (app.Desktop && File.Exists(DesktopShortcut(app))) MakeShortcut(app, DesktopShortcut(app));
        }
        catch { /* the old shortcut stays */ }
    }

    /// <summary>The window and taskbar icon for an app, made the first time from <paramref name="png"/> if it has none yet.</summary>
    public string EnsureIcons(string id, string? png)
    {
        var have = File.Exists(PngPath(id)) && File.Exists(IcoPath(id)) && IcoPath(id) != LegacyIcoPath(id);
        // Icons drawn before they were edge to edge (with the picture's empty margin): drawn again once, from their picture.
        if (have && !File.Exists(EdgeToEdgeMark(id)) && (png is null || !File.Exists(png)))
            try { if (WebApps.Load(File.ReadAllBytes(PngPath(id))) is { } own) { WriteIcons(id, own); return IcoPath(id); } } catch { /* the old icon stays */ }
        if (have && !File.Exists(EdgeToEdgeMark(id))) have = false;
        // A newer picture in the catalogue (Vireo updated its Google app icons) replaces the one written before.
        var stale = have && png is not null && File.Exists(png) && File.GetLastWriteTimeUtc(png) > File.GetLastWriteTimeUtc(PngPath(id));
        if (have && !stale) return IcoPath(id);
        if (png is not null && File.Exists(png) && WebApps.Load(File.ReadAllBytes(png)) is { } pic) WriteIcons(id, pic);
        // Icons written by an older Vireo ("gmail.ico", or versioned inside AppData): the same picture, moved to the icon folder.
        else if (!have && File.Exists(PngPath(id)) && OldIcos(id).FirstOrDefault() is { } old)
            try { WriteIco(id, File.ReadAllBytes(old)); } catch { /* the old file keeps working */ }
        return IcoPath(id);
    }

    // ---- Shortcuts (Start menu, desktop) ----

    private string StartMenuFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Vireo installed apps");
    public string StartMenuShortcut(WebApp app) => Path.Combine(StartMenuFolder, WebApps.ShortcutName(app));
    public string DesktopShortcut(WebApp app) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), WebApps.ShortcutName(app));

    /// <summary>Installs: icons, Start menu shortcut (and desktop, if asked), all carrying the app's taskbar identity.</summary>
    public WebApp Install(WebApp app, BitmapSource icon)
    {
        WriteIcons(app.Id, icon);
        var installed = app with { Installed = true };
        Directory.CreateDirectory(StartMenuFolder);
        MakeShortcut(installed, StartMenuShortcut(installed));
        if (installed.Desktop) MakeShortcut(installed, DesktopShortcut(installed));
        Save(installed);
        return installed;
    }

    /// <summary>Removes the shortcuts Vireo made for the app, its icons and its entry.</summary>
    public void Uninstall(WebApp app)
    {
        foreach (var path in new[] { StartMenuShortcut(app), DesktopShortcut(app) })
            try { if (File.Exists(path)) File.Delete(path); } catch { /* in use: left */ }
        try { if (Directory.Exists(StartMenuFolder) && !Directory.EnumerateFileSystemEntries(StartMenuFolder).Any()) Directory.Delete(StartMenuFolder); } catch { }
        lock (_lock) Write(All().Where(a => a.Id != app.Id).ToList());
        foreach (var path in OldIcos(app.Id).Append(PngPath(app.Id)).ToList())
            try { File.Delete(path); } catch { }
    }

    /// <summary>The profile was removed: its apps' Start menu and desktop shortcuts go (they come back with Bring back).</summary>
    public void HideShortcuts()
    {
        foreach (var app in All().Where(a => a.Installed))
            foreach (var path in new[] { StartMenuShortcut(app), DesktopShortcut(app) })
                try { if (File.Exists(path)) File.Delete(path); } catch { /* in use: left */ }
    }

    /// <summary>The profile was brought back: its installed apps' shortcuts are made again.</summary>
    public void RestoreShortcuts()
    {
        foreach (var app in All().Where(a => a.Installed))
            try
            {
                Directory.CreateDirectory(StartMenuFolder);
                MakeShortcut(app, StartMenuShortcut(app));
                if (app.Desktop) MakeShortcut(app, DesktopShortcut(app));
            }
            catch { /* the app still opens from Apps */ }
    }

    public string Arguments(string id) => (_profile.Id.Length > 0 ? $"--profile {_profile.Id} " : "") + $"--app={id}";

    private void MakeShortcut(WebApp app, string path)
    {
        if (Environment.ProcessPath is not { } exe) return;
        Shell.CreateShortcut(path, exe, Arguments(app.Id), IcoPath(app.Id), AppUserModelId(app.Id), app.Name);
    }

    /// <summary>Written once an app's icons are drawn edge to edge (icons from before are drawn again, once).</summary>
    private string EdgeToEdgeMark(string id) => Path.Combine(Folder, id + ".edge");
}
