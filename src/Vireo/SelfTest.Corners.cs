namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>
    /// The colour at the page's top-left corner (1 px in) and well inside it, from the window's own pixels: curved, the corner
    /// is the toolbar's colour (#1E2321) and the inside is the page's.
    /// </summary>
    private static (bool Curved, string Said) PageCorner(MainWindow win)
    {
        var page = win.PageScreenRect();
        var s = win.Scale;
        using var picture = Native.CaptureOwnWindows(win.Handle);
        Native.TryWindowRect(win.Handle, out var wr);
        System.Drawing.Color At(double dx, double dy)
        {
            var x = (int)Math.Round(page.Left * s - wr.Left + dx);
            var y = (int)Math.Round(page.Top * s - wr.Top + dy);
            return x >= 0 && y >= 0 && x < picture.Width && y < picture.Height ? picture.GetPixel(x, y) : System.Drawing.Color.Black;
        }
        var corner = At(1, 1);
        var inside = At(40 * s, 40 * s);
        static bool Bar(System.Drawing.Color a) => Math.Abs(a.R - 0x1E) <= 8 && Math.Abs(a.G - 0x23) <= 8 && Math.Abs(a.B - 0x21) <= 8;
        return (Bar(corner) && !Bar(inside), $"corner {corner.R},{corner.G},{corner.B}; inside {inside.R},{inside.G},{inside.B}");
    }
}
