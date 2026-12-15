using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Vireo.Services;

/// <summary>
/// The two marks by the clock (his pick, 2026-12-14): Apps (four tiles, one in Vireo's teal) and Downloads (an arrow; while
/// downloads run, a ring around it fills with their progress and a small count says how many). Drawn here at exactly the
/// size the notification area uses, in white on a dark taskbar and near-black on a light one.
/// </summary>
internal static class TrayMarks
{
    private static readonly Color Teal = Color.FromRgb(0x3D, 0xDB, 0xB9);
    private static readonly Color TealOnLight = Color.FromRgb(0x08, 0x70, 0x5C);

    /// <summary>The taskbar is light (Windows' own "app and system" choice; read only).</summary>
    internal static bool LightTaskbar()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    private static (Color Ink, Color Accent) Colours()
    {
        var light = LightTaskbar();
        return light ? (Color.FromRgb(0x1A, 0x1A, 0x1A), TealOnLight) : (Colors.White, Teal);
    }

    /// <summary>Apps: four rounded tiles, the top right one in teal.</summary>
    internal static IntPtr Apps(int px) => Make(px, DrawApps);

    private static void DrawApps(DrawingContext dc, double s)
    {
        var (ink, accent) = Colours();
        var gap = s * 0.12;
        var tile = (s - gap) / 2 - s * 0.06;
        var r = Math.Max(1, tile * 0.28);
        var o = (s - (tile * 2 + gap)) / 2;
        var inkBrush = new SolidColorBrush(ink);
        dc.DrawRoundedRectangle(inkBrush, null, new Rect(o, o, tile, tile), r, r);
        dc.DrawRoundedRectangle(new SolidColorBrush(accent), null, new Rect(o + tile + gap, o, tile, tile), r, r);
        dc.DrawRoundedRectangle(inkBrush, null, new Rect(o, o + tile + gap, tile, tile), r, r);
        dc.DrawRoundedRectangle(inkBrush, null, new Rect(o + tile + gap, o + tile + gap, tile, tile), r, r);
    }

    /// <summary>
    /// Downloads: an arrow over a line. With <paramref name="progress"/> (0 to 1) a ring fills around it; with
    /// <paramref name="count"/> above 1 (and room for it) a small teal badge says how many.
    /// </summary>
    internal static IntPtr Downloads(int px, double? progress, int count) => Make(px, (dc, s) => DrawDownloads(dc, s, progress, count));

    private static void DrawDownloads(DrawingContext dc, double s, double? progress, int count)
    {
        var (ink, accent) = Colours();
        var inkBrush = new SolidColorBrush(ink);
        var c = s / 2;
        var ring = progress is not null;
        var scale = ring ? 0.62 : 1.0; // the arrow sits inside the ring when there is one
        var w = Math.Max(1.2, s * (ring ? 0.085 : 0.1));
        var pen = new Pen(inkBrush, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        Point P(double x, double y) => new(c + (x - 0.5) * s * scale, c + (y - 0.5) * s * scale);
        dc.DrawLine(pen, P(0.5, 0.12), P(0.5, 0.64));
        var chevron = new StreamGeometry();
        using (var g = chevron.Open())
        {
            g.BeginFigure(P(0.26, 0.42), false, false);
            g.LineTo(P(0.5, 0.66), true, true);
            g.LineTo(P(0.74, 0.42), true, true);
        }
        dc.DrawGeometry(null, pen, chevron);
        dc.DrawLine(pen, P(0.2, 0.88), P(0.8, 0.88));
        if (progress is { } p)
        {
            var rw = Math.Max(1.4, s * 0.1);
            var radius = c - rw / 2 - s * 0.01;
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x55, ink.R, ink.G, ink.B)), rw), new Point(c, c), radius, radius);
            var share = Math.Clamp(p, 0, 1);
            if (share >= 0.999) dc.DrawEllipse(null, new Pen(new SolidColorBrush(accent), rw), new Point(c, c), radius, radius);
            else if (share > 0.005)
            {
                var angle = share * 2 * Math.PI;
                var start = new Point(c, c - radius);
                var end = new Point(c + radius * Math.Sin(angle), c - radius * Math.Cos(angle));
                var arc = new StreamGeometry();
                using (var g = arc.Open())
                {
                    g.BeginFigure(start, false, false);
                    g.ArcTo(end, new Size(radius, radius), 0, share > 0.5, SweepDirection.Clockwise, true, false);
                }
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(accent), rw) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, arc);
            }
        }
        if (count > 1 && s >= 20)
        {
            var b = s * 0.46;
            var rect = new Rect(s - b, s - b, b, b);
            dc.DrawEllipse(new SolidColorBrush(accent), null, new Point(rect.X + b / 2, rect.Y + b / 2), b / 2, b / 2);
            var text = new FormattedText(count > 9 ? "9+" : count.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), b * (count > 9 ? 0.5 : 0.7),
                new SolidColorBrush(Color.FromRgb(0x04, 0x24, 0x1D)), 1.0);
            dc.DrawText(text, new Point(rect.X + (b - text.Width) / 2, rect.Y + (b - text.Height) / 2));
        }
    }

    /// <summary>
    /// A mark as a picture for a window's own icon (the Downloads window's taskbar button): drawn at a few sizes, in the
    /// taskbar's colours, nothing behind it.
    /// </summary>
    internal static BitmapSource Picture(bool downloads, int px = 64)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            if (downloads) DrawDownloads(dc, px, null, 0);
            else DrawApps(dc, px);
        }
        var bitmap = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    // ---- Drawing into an icon handle (no extra libraries) ----

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo { public bool IsIcon; public int HotX, HotY; public IntPtr Mask, Colour; }

    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int w, int h, uint planes, uint bits, byte[]? data);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

    private static IntPtr Make(int px, Action<DrawingContext, double> draw)
    {
        px = Math.Clamp(px, 16, 64);
        try
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) draw(dc, px);
            var bitmap = new RenderTargetBitmap(px, px, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[px * px * 4];
            bitmap.CopyPixels(pixels, px * 4, 0);
            // Icons take straight (not premultiplied) alpha.
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a is 0 or 255) continue;
                pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / a);
                pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / a);
                pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / a);
            }
            var colour = CreateBitmap(px, px, 1, 32, pixels);
            var mask = CreateBitmap(px, px, 1, 1, new byte[(px + 15) / 16 * 2 * px]);
            try
            {
                var info = new IconInfo { IsIcon = true, Mask = mask, Colour = colour };
                return CreateIconIndirect(ref info);
            }
            finally
            {
                DeleteObject(colour);
                DeleteObject(mask);
            }
        }
        catch { return IntPtr.Zero; }
    }
}
