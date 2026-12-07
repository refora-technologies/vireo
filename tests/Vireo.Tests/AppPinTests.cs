using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

// A taskbar pin keeps the icon path it was made with. When an app's icon is drawn again under a new name, its pins are
// pointed at the new file (the old one is gone: the pin would show a blank page). Only the app's own pins are touched.
// Everything happens in a folder of the test's own, never in Windows' real pins.
public class AppPinTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vireo-pin-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string[] _was = Shell.PinFolders;

    public AppPinTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "implicit", "a1"));
        Shell.PinFolders = [_dir];
    }

    public void Dispose()
    {
        Shell.PinFolders = _was;
        try { Directory.Delete(_dir, true); } catch { /* left for the temp cleaner */ }
    }

    private string Pin(string name, string appId, string icon)
    {
        var path = Path.Combine(_dir, name);
        Shell.CreateShortcut(path, Environment.ProcessPath!, "--app=x", icon, appId, "test");
        return path;
    }

    private static string IconOf(string lnk)
    {
        // The icon path sits in the shortcut as UTF-16 text, at an even or an odd byte (it depends on the paths before it).
        var bytes = File.ReadAllBytes(lnk);
        foreach (var start in new[] { 0, 1 })
        {
            var text = System.Text.Encoding.Unicode.GetString(bytes, start, bytes.Length - start);
            var at = text.IndexOf(".ico", StringComparison.OrdinalIgnoreCase);
            if (at >= 0) return text[..(at + 4)][(text.LastIndexOf('\0', at) + 1)..];
        }
        // Or only as single-byte text (as some Windows versions keep a path in its environment form).
        var plain = System.Text.Encoding.Latin1.GetString(bytes);
        var end = plain.LastIndexOf(".ico", StringComparison.OrdinalIgnoreCase);
        return end < 0 ? "" : plain[..(end + 4)][(plain.LastIndexOf('\0', end) + 1)..];
    }

    [Fact]
    public void The_apps_pin_follows_its_new_icon()
    {
        var old = Path.Combine(_dir, "youtube.16df7fa5.ico");
        var now = Path.Combine(_dir, "youtube.389ad662.ico");
        var pin = Pin(Path.Combine("implicit", "a1", "YouTube.lnk"), "Vireo.App.youtube", old);
        Assert.Equal(1, Shell.RepointPins("Vireo.App.youtube", now));
        Assert.EndsWith("youtube.389ad662.ico", IconOf(pin));
        Assert.Equal(0, Shell.RepointPins("Vireo.App.youtube", now)); // already right: nothing written
    }

    [Fact]
    public void Other_pins_are_left_alone()
    {
        var other = Pin("Gmail.lnk", "Vireo.App.gmail", Path.Combine(_dir, "gmail.11111111.ico"));
        var plain = Pin("Something.lnk", "Some.Other.Program", Path.Combine(_dir, "thing.ico"));
        Assert.Equal(0, Shell.RepointPins("Vireo.App.youtube", Path.Combine(_dir, "youtube.389ad662.ico")));
        Assert.EndsWith("gmail.11111111.ico", IconOf(other));
        Assert.EndsWith("thing.ico", IconOf(plain));
    }
}
