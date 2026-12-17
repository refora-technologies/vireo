using System.Runtime.InteropServices;

namespace Vireo;

internal sealed partial class SelfTest
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size; public int Flags; public IntPtr Cursor; public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool WindowRectOf(IntPtr hwnd, out Host.Win32.RECT r);

    private static IntPtr CursorNowShown()
    {
        var i = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return GetCursorInfo(ref i) && (i.Flags & 1) != 0 ? i.Cursor : IntPtr.Zero;
    }

    private bool IsChildOfTest(IntPtr window) => GetAncestor(window, 2 /* GA_ROOT */) == w.Handle;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    /// <summary>
    /// The pointer over a page that hides it while still (as a video player does) comes back the moment it moves. Moves the
    /// real pointer over the test window (on the test screen), then puts it back where it was.
    /// </summary>
    private async Task RunCursorStepsAsync()
    {
        // The pointer already rests over the window when the page opens under it, as after clicking a link to a video.
        WindowRectOf(w.Handle, out var at);
        Host.Win32.GetCursorPos(out var before);
        SetCursorPos((at.Left + at.Right) / 2 + 60, at.Top + (at.Bottom - at.Top) / 2);
        await Task.Delay(500);
        var tab = await w.OpenTabAsync(baseUrl + "/pages/cursor.html");
        await WaitFor(() => !tab.IsLoading);
        w.Activate();
        await Task.Delay(400);
        Host.Win32.GetCursorPos(out var was);
        try
        {
            WindowRectOf(w.Handle, out var r);
            int x = (r.Left + r.Right) / 2, y = r.Top + (r.Bottom - r.Top) * 3 / 5;
            await w.EvalAsync(tab, "(() => { window.__moves = 0; addEventListener('mousemove', () => window.__moves++, true); })()");
            SetCursorPos(x, y);
            await Task.Delay(150);
            SetCursorPos(x + 4, y);
            await Task.Delay(1400); // still: the page hides it
            var hidden = CursorNowShown() == IntPtr.Zero;
            // Why not, when it did not: a hand on the mouse, or another window lying over this one.
            Host.Win32.GetCursorPos(out var still);
            var top = Host.Win32.WindowFromPoint(still);
            var why = $"{(still.X == x + 4 && still.Y == y ? "pointer still" : $"pointer moved by ({still.X - x - 4}, {still.Y - y})")}, {(top == w.Handle || IsChildOfTest(top) ? "over the test window" : "another window over it")}, engine says {(tab.View?.Composition?.Cursor == IntPtr.Zero ? "none" : "a pointer")}, page {await w.EvalAsync(tab, "document.getElementById('player').className + ', ' + window.__moves + ' moves seen, ' + document.visibilityState + (document.hasFocus() ? ', focused' : ', not focused')")}, page at {await w.EvalAsync(tab, "screenX + ',' + screenY")} for the engine and {r.Left},{r.Top} for Windows, pointer was {was.X},{was.Y}, window {(w.IsActive ? "in front" : "behind")}";
            var back = new List<bool>();
            var backAfter = new List<int>();
            for (var i = 0; i < 4; i++)
            {
                // A hand moving: a few small steps a frame apart (the engine settles the pointer's shape on the moves after
                // the page shows it again).
                for (var k = 0; k < 6; k++) { SetCursorPos(x + 10 + i * 30 + k * 3, y + 3 + (k & 1)); await Task.Delay(16); }
                // Back within half a second of the hand stopping, as a person sees it (a slow computer takes a moment).
                var shownAfter = -1;
                for (var waited = 0; waited <= 500; waited += 20)
                {
                    if (CursorNowShown() != IntPtr.Zero) { shownAfter = waited; break; }
                    await Task.Delay(20);
                }
                back.Add(shownAfter >= 0);
                backAfter.Add(shownAfter);
                await Task.Delay(1300);
            }
            Check("a page can hide the pointer while it is still", hidden, why);
            var hiddenAgain = CursorNowShown() == IntPtr.Zero;
            Check("and it comes back each time the pointer moves", back.All(b => b), string.Join(" ", backAfter.Select(ms => ms < 0 ? "never" : $"{ms} ms")));
            Check("and the page can hide it again once it is still", hiddenAgain);
        }
        finally { SetCursorPos(before.X, before.Y); }
        await w.CloseTabAsync(tab);
    }
}
