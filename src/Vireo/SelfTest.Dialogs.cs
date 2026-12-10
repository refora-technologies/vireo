using System.Windows;
using System.Windows.Interop;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// Vireo's questions ("Clear all history?") and the Shred dialog dim the browser window and ask in its middle. They are
    /// owned by a 1 px stand-in window (MainWindow.Dialogs.cs), so they must measure the browser window itself: measuring the
    /// stand-in made them 1 px wide, there but never seen (the Clear buttons in Settings seemed to do nothing).
    /// </summary>
    private async Task RunDialogStepsAsync()
    {
        var browser = Native.RectOf(w.Handle);
        bool Covers((int X, int Y, int Width, int Height) d) =>
            Math.Abs(d.X - browser.X) <= 2 && Math.Abs(d.Y - browser.Y) <= 2 && Math.Abs(d.Width - browser.Width) <= 2 && Math.Abs(d.Height - browser.Height) <= 2;

        var ask = Controls.AskDialog.ShowForTest(w.DialogOwner, "Clear all history?", "Every page this profile visited is forgotten.", "Clear history");
        await Task.Delay(500);
        var a = Native.RectOf(new WindowInteropHelper(ask).Handle);
        Check("a question covers the browser window (it is seen)", Covers(a), $"question {a}, browser {browser}");
        await Shot("dialog-ask");
        ask.Close();
        await Task.Delay(200);

        var shred = Controls.ShredDialog.ShowForTest(w.DialogOwner, w.Settings);
        await Task.Delay(500);
        var s = Native.RectOf(new WindowInteropHelper(shred).Handle);
        Check("the Shred dialog covers the browser window", Covers(s), $"shred {s}, browser {browser}");
        shred.Close();
        await Task.Delay(200);

        // The tray icon's menu: what Vireo is doing, never a fixed list of apps.
        var tray = MainWindow.TrayMenuLabelsForTest();
        var words = string.Join(" | ", tray.Select(l => l ?? "—"));
        Check("the tray menu lists no fixed apps", !tray.Any(l => l is not null && l.StartsWith("Open ") && l != "Open browser") && tray.Contains("Open browser") && tray.Contains("Quit Vireo"), words);
    }
}
