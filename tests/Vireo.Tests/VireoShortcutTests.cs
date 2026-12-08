using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// The taskbar draws a pinned Vireo from its shortcut, not from the window: with the Grey colours Vireo's own shortcuts
// (pins, Start menu, desktop) are pointed at the black-and-white bird, and back at the exe's teal one with Teal. Only
// shortcuts that start Vireo itself, with nothing after it and no id of their own, are touched. Everything happens in a
// folder of the test's own, never in Windows' real pins, Start menu or desktop.
public class VireoShortcutTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vireo-shortcut-tests-" + Guid.NewGuid().ToString("N"));
    private readonly (string, bool)[] _was = Shell.VireoShortcutFolders;
    private static string Exe => Environment.ProcessPath!;

    public VireoShortcutTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "pins", "TaskBar"));
        Shell.VireoShortcutFolders = [(Path.Combine(_dir, "pins"), true), (_dir, false)];
    }

    public void Dispose()
    {
        Shell.VireoShortcutFolders = _was;
        try { Directory.Delete(_dir, true); } catch { /* left for the temp cleaner */ }
    }

    private string Link(string name, string args, string appId, string icon)
    {
        var path = Path.Combine(_dir, name);
        Shell.CreateShortcut(path, Exe, args, icon, appId, "test");
        return path;
    }

    private static string IconOf(string lnk)
    {
        var bytes = File.ReadAllBytes(lnk);
        foreach (var ext in new[] { ".ico", ".exe" })
            foreach (var start in new[] { 0, 1 })
            {
                var text = System.Text.Encoding.Unicode.GetString(bytes, start, bytes.Length - start);
                var at = text.LastIndexOf(ext, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) return text[..(at + 4)][(text.LastIndexOf('\0', at) + 1)..];
            }
        return "";
    }

    [Fact]
    public void Grey_points_Vireos_own_shortcuts_at_the_grey_bird_and_Teal_points_them_back()
    {
        var grey = Path.Combine(_dir, "vireo-grey.ico");
        var pin = Link(Path.Combine("pins", "TaskBar", "Vireo.lnk"), "", "", Exe);
        var start = Link("Vireo.lnk", "", "", Exe);
        Assert.Equal(2, Shell.RepointVireoShortcuts(Exe, grey));
        Assert.EndsWith("vireo-grey.ico", IconOf(pin));
        Assert.EndsWith("vireo-grey.ico", IconOf(start));
        Assert.Equal(0, Shell.RepointVireoShortcuts(Exe, grey)); // already right: nothing written
        Assert.Equal(2, Shell.RepointVireoShortcuts(Exe, Exe));
        Assert.Equal(Path.GetFileName(Exe), Path.GetFileName(IconOf(pin)), ignoreCase: true);
    }

    [Fact]
    public void Apps_profiles_and_the_downloader_keep_their_own_icons()
    {
        var app = Link("Gmail.lnk", "--app=gmail", "Vireo.App.gmail", Path.Combine(_dir, "gmail.ico"));
        var downloads = Link("Vireo Downloads.lnk", "--downloads", "", Path.Combine(_dir, "downloads.ico"));
        var named = Link("Vireo Work.lnk", "", "Vireo.Profile.work", Path.Combine(_dir, "work.ico"));
        Assert.Equal(0, Shell.RepointVireoShortcuts(Exe, Path.Combine(_dir, "vireo-grey.ico")));
        Assert.EndsWith("gmail.ico", IconOf(app));
        Assert.EndsWith("downloads.ico", IconOf(downloads));
        Assert.EndsWith("work.ico", IconOf(named));
    }
}
