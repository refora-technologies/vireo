using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vireo.Host;

/// <summary>
/// How a profile shows on the taskbar: Vireo's bird with a dot of the profile's colour and its initial (the window's icon and
/// a pinned button's), and the same dot as the button's overlay, so two profiles' windows are told apart at a glance.
/// </summary>
internal static class Taskbar
{
    /// <summary>The profile's dot: a circle of its colour with its initial, <paramref name="size"/> pixels across.</summary>
    public static BitmapSource Dot(string color, string initial, int size = 64)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) DrawDot(dc, color, initial, new Point(size / 2.0, size / 2.0), size / 2.0);
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Vireo's bird with the profile's dot at its lower right (256 px).</summary>
    public static BitmapSource Badged(ImageSource bird, string color, string initial)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            // A clean gap around the dot (the bird is cut away there), so the two never blur into each other when small.
            var around = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, 256, 256)), new EllipseGeometry(new Point(188, 188), 76, 76));
            dc.PushClip(around);
            dc.DrawImage(bird, new Rect(0, 0, 256, 256));
            dc.Pop();
            DrawDot(dc, color, initial, new Point(188, 188), 64);
        }
        var bmp = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>The largest picture in an icon file (the first one is often the smallest, and blurs when stretched).</summary>
    public static BitmapSource Largest(string icoPath)
    {
        var decoder = BitmapDecoder.Create(new Uri(icoPath), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
    }

    private static void DrawDot(DrawingContext dc, string color, string initial, Point at, double radius)
    {
        Color fill;
        try { fill = (Color)ColorConverter.ConvertFromString(color); } catch { fill = Color.FromRgb(0x7A, 0xA2, 0xFF); }
        dc.DrawEllipse(new SolidColorBrush(fill), null, at, radius, radius);
        var letter = initial.Length > 0 ? initial[..1].ToUpperInvariant() : "?";
        var text = new FormattedText(letter, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            radius * 1.15, new SolidColorBrush(Color.FromRgb(0x0A, 0x0D, 0x0C)), 1.0);
        dc.DrawText(text, new Point(at.X - text.Width / 2, at.Y - text.Height / 2));
    }

    /// <summary>
    /// The profile's icon file (for its taskbar button and pins), written once per name and colour into
    /// <paramref name="folder"/>; older ones are removed. Null when it could not be written.
    /// </summary>
    public static string? IconFile(string folder, string profileId, string color, string name, string birdPath)
    {
        try
        {
            var stamp = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{color}|{name}|3")))[..8].ToLowerInvariant();
            var key = profileId.Length == 0 ? "default" : profileId;
            var path = Path.Combine(folder, $"{key}.{stamp}.ico");
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, Services.WebApps.Ico(Badged(Largest(birdPath), color, name)));
            foreach (var old in Directory.EnumerateFiles(folder, key + ".*.ico").Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
                try { File.Delete(old); } catch { /* in use: next time */ }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or UriFormatException) { return null; }
    }

    // ---- The overlay on the taskbar button ----

    private static ITaskbarList3? s_list;

    /// <summary>Puts <paramref name="overlay"/> on the window's taskbar button (null takes it off).</summary>
    public static void SetOverlay(IntPtr hwnd, ImageSource? overlay, string? description)
    {
        if (hwnd == IntPtr.Zero) return;
        var icon = IntPtr.Zero;
        try
        {
            if (s_list is null)
            {
                s_list = (ITaskbarList3)new TaskbarListClass();
                s_list.HrInit();
            }
            if (overlay is not null) icon = IconHandle.From(overlay, 32);
            s_list.SetOverlayIcon(hwnd, icon, description);
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { /* no overlay: the window still says its profile */ }
        finally { IconHandle.Destroy(icon); }
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    private class TaskbarListClass { }

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int flags);
        void RegisterTab(IntPtr tab, IntPtr mdi);
        void UnregisterTab(IntPtr tab);
        void SetTabOrder(IntPtr tab, IntPtr insertBefore);
        void SetTabActive(IntPtr tab, IntPtr mdi, uint reserved);
        void ThumbBarAddButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarUpdateButtons(IntPtr hwnd, uint count, IntPtr buttons);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr imageList);
        void SetOverlayIcon(IntPtr hwnd, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string? description);
    }
}
