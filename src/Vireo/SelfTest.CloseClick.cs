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
        await RunCloseOtherTabStepsAsync();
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
            var p = other.PointToScreen(new System.Windows.Point(xAt[0], xAt[1]));
            await RealClickAt(p.X, p.Y);
            Check("one click on a tab's close button in a window behind closes the tab", await WaitFor(() => other.AllTabs.Count == tabs - 1, 2500), $"{tabs} -> {other.AllTabs.Count}");
        }
        else Check("the tab's close button is found", false);
        w.Activate();
        await WaitFor(() => w.IsActive, 2000);
        await Task.Delay(300);
        var box = await other.ShellQueryAsync<double[]>("(() => { const r = document.getElementById('close').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; })()");
        if (box is not { Length: 2 }) { Check("the close button is found", false); other.Close(); return; }
        var c = other.PointToScreen(new System.Windows.Point(box[0], box[1]));
        await RealClickAt(c.X, c.Y);
        var closed = await WaitFor(() => !MainWindow.EveryWindow.Contains(other), 2500);
        Check("one click on the close button of a window behind closes it", closed);
        if (!closed) other.Close();
        Native.MoveWindow(w.Handle, was);
        w.WindowState = restored;
        w.Activate();
    }

    /// <summary>
    /// A tab that is not the one shown closes with one click on its close button (as in other browsers): the click is not
    /// spent on showing it first, and the shown tab stays shown. With a few tabs, and with enough that the strip hides the
    /// buttons of tabs not shown until the pointer is over them. Pressed for real, through Windows' input.
    /// </summary>
    private async Task RunCloseOtherTabStepsAsync()
    {
        w.Activate();
        await WaitFor(() => w.IsActive, 2000);
        foreach (var (count, kind) in new[] { (3, "a few tabs"), (12, "a crowded strip") })
        {
            var opened = new List<Models.BrowserTab>();
            for (var i = 0; i < count; i++) opened.Add(await w.OpenTabAsync($"{baseUrl}/plain.html?close{i}"));
            await Task.Delay(1200); // the strip has glided to the new tab
            var shown = w.Active;
            // The tab just before the shown one: in view without moving the strip (the user clicks what they see).
            var target = opened[^1] == shown ? opened[^2] : opened[^1];
            var before = w.AllTabs.Count;
            var xAt = await w.ShellQueryAsync<double[]>($"(() => {{ const t = document.querySelector('#tabs .tab[data-id=\"{MainWindow.TabId(target)}\"]'); const r = t?.querySelector('.x')?.getBoundingClientRect(); return r && r.width ? [r.left + r.width / 2, r.top + r.height / 2] : null; }})()");
            await w.ShellQueryAsync<bool>("(() => { window.__down = ''; addEventListener('pointerdown', ev => { const h = document.elementFromPoint(ev.clientX, ev.clientY); window.__down = (ev.target.className || ev.target.tagName) + ' at ' + Math.round(ev.clientX) + ',' + Math.round(ev.clientY) + ' under ' + (h && (h.className || h.tagName)); }, { capture: true, once: true }); return true; })()");
            if (xAt is not { Length: 2 }) { Check($"{kind}: the close button of a tab not shown is found", false); }
            else
            {
                await Task.Delay(300);
                var at = w.PointToScreen(new System.Windows.Point(xAt[0], xAt[1]));
                await RealClickAt(at.X, at.Y);
                var gone = await WaitFor(() => !w.AllTabs.Contains(target), 2500);
                Check($"{kind}: one click on the close button of a tab not shown closes it", gone, $"{before} -> {w.AllTabs.Count}; aimed at {xAt[0]:0},{xAt[1]:0}, pressed {await w.ShellQueryAsync<string>("window.__down")}");
                Check($"{kind}: and the tab that was shown stays shown", w.Active == shown);
            }
            foreach (var t in opened) if (w.AllTabs.Contains(t)) await w.CloseTabAsync(t, remember: false);
            await Task.Delay(500);
        }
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
