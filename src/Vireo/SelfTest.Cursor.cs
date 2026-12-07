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

    /// <summary>
    /// The pointer over a page that hides it while still (as a video player does) comes back the moment it moves. Moves the
    /// real pointer over the test window (on the test screen), then puts it back where it was.
    /// </summary>
    private async Task RunCursorStepsAsync()
    {
        var tab = await w.OpenTabAsync(baseUrl + "/pages/cursor.html");
        await WaitFor(() => !tab.IsLoading);
        w.Activate();
        await Task.Delay(400);
        Host.Win32.GetCursorPos(out var was);
        try
        {
            WindowRectOf(w.Handle, out var r);
            int x = (r.Left + r.Right) / 2, y = r.Top + (r.Bottom - r.Top) * 3 / 5;
            SetCursorPos(x, y);
            await Task.Delay(150);
            SetCursorPos(x + 4, y);
            await Task.Delay(1400); // still: the page hides it
            var hidden = CursorNowShown() == IntPtr.Zero;
            var back = new List<bool>();
            for (var i = 0; i < 4; i++)
            {
                // A hand moving: a few small steps a frame apart (the engine settles the pointer's shape on the moves after
                // the page shows it again).
                for (var k = 0; k < 6; k++) { SetCursorPos(x + 10 + i * 30 + k * 3, y + 3 + (k & 1)); await Task.Delay(16); }
                await Task.Delay(60);
                back.Add(CursorNowShown() != IntPtr.Zero);
                await Task.Delay(1300);
            }
            Check("a page can hide the pointer while it is still", hidden);
            var hiddenAgain = CursorNowShown() == IntPtr.Zero;
            Check("and it comes back each time the pointer moves", back.All(b => b), string.Join(" ", back));
            Check("and the page can hide it again once it is still", hiddenAgain);
        }
        finally { SetCursorPos(was.X, was.Y); }
        await w.CloseTabAsync(tab);
    }
}
