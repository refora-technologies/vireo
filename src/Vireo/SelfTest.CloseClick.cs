using System.Runtime.InteropServices;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// A window that is not in front closes with one click on its close button (as in other programs): the click is not
    /// spent on bringing it forward first. Pressed for real, through Windows' input.
    /// </summary>
    private async Task RunCloseClickStepsAsync()
    {
        var other = w.OpenWindow();
        await other.Ready;
        await other.OpenTabAsync($"{baseUrl}/plain.html");
        await Task.Delay(800);
        // Side by side on this window's screen: the other one's close button in plain sight, this one in front.
        var was = Native.PixelBounds(w.Handle);
        var screen = Services.WindowMemory.ScreenFor(was, Native.Screens()) ?? Native.Screens()[0];
        var work = screen.Work;
        var restored = w.WindowState;
        w.WindowState = System.Windows.WindowState.Normal;
        other.WindowState = System.Windows.WindowState.Normal;
        Native.MoveWindow(w.Handle, new Services.PixelRect(work.X, work.Y + work.Height / 3, work.Width / 2, work.Height * 2 / 3));
        Native.MoveWindow(other.Handle, new Services.PixelRect(work.X + work.Width / 2, work.Y, work.Width / 2, work.Height * 2 / 3));
        await Task.Delay(500);
        w.Activate();
        await WaitFor(() => w.IsActive, 2000);
        await Task.Delay(300);
        Check("the other window is not in front", !other.IsActive);

        // A tab's close button in that window: one click closes the tab.
        var tabs = other.AllTabs.Count;
        var xAt = await other.ShellQueryAsync<double[]>("(() => { const r = document.querySelector('#tabs .tab.active .x')?.getBoundingClientRect(); return r ? [r.left + r.width / 2, r.top + r.height / 2] : null; })()");
        if (xAt is { Length: 2 })
        {
            var b = Native.PixelBounds(other.Handle);
            await RealClickAt(b.X + xAt[0] * other.ScaleForTest, b.Y + xAt[1] * other.ScaleForTest);
            Check("one click on a tab's close button in a window behind closes the tab", await WaitFor(() => other.AllTabs.Count == tabs - 1, 2500), $"{tabs} -> {other.AllTabs.Count}");
        }
        else Check("the tab's close button is found", false);
        w.Activate();
        await WaitFor(() => w.IsActive, 2000);
        await Task.Delay(300);
        var box = await other.ShellQueryAsync<double[]>("(() => { const r = document.getElementById('close').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; })()");
        if (box is not { Length: 2 }) { Check("the close button is found", false); other.Close(); return; }
        var at = Native.PixelBounds(other.Handle);
        var x = at.X + box[0] * other.ScaleForTest;
        var y = at.Y + box[1] * other.ScaleForTest;
        await RealClickAt(x, y);
        var closed = await WaitFor(() => !MainWindow.EveryWindow.Contains(other), 2500);
        Check("one click on the close button of a window behind closes it", closed);
        if (!closed) other.Close();
        Native.MoveWindow(w.Handle, was);
        w.WindowState = restored;
        w.Activate();
    }

    private static async Task RealClickAt(double x, double y)
    {
        PointerTo(x, y);
        await Task.Delay(250);
        SendMouse(1, [new MouseInput { Type = 0, Flags = 0x0002 }], Marshal.SizeOf<MouseInput>()); // left down
        await Task.Delay(60);
        SendMouse(1, [new MouseInput { Type = 0, Flags = 0x0004 }], Marshal.SizeOf<MouseInput>()); // left up
    }
}
