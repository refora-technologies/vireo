using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vireo.Services;

/// <summary>
/// Each file's own icon, as File Explorer shows it: by type (".zip", ".pdf"), or the file's own for programs (an installer
/// carries its maker's icon). Kept once per type, at the screen's icon size (32 at 100%, 48 at 150%), so a downloads row shows
/// a sharp icon at 32 points. For the browser's panel the same picture goes as a PNG data address.
/// </summary>
public static class FileIcons
{
    private static readonly Dictionary<string, BitmapSource?> s_icons = [];
    private static readonly Dictionary<string, string> s_data = [];

    /// <summary>The key a row's icon is kept under: the file itself for programs and shortcuts that exist, else its type.</summary>
    public static string KeyOf(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".exe" or ".msi" or ".lnk" or ".ico" && File.Exists(path)) return path;
        return ext.Length is > 1 and < 12 ? ext : ".file";
    }

    /// <summary>The icon for a key from <see cref="KeyOf"/> (null if Windows has none to give).</summary>
    public static BitmapSource? Icon(string key)
    {
        lock (s_icons) return IconLocked(key);
    }

    private static BitmapSource? IconLocked(string key)
    {
        if (s_icons.TryGetValue(key, out var known)) return known;
        BitmapSource? image = null;
        var byType = key.StartsWith('.');
        var info = new SHFILEINFO();
        var flags = SHGFI_ICON | SHGFI_LARGEICON | (byType ? SHGFI_USEFILEATTRIBUTES : 0);
        try
        {
            if (SHGetFileInfo(byType ? "x" + key : key, FILE_ATTRIBUTE_NORMAL, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags) != IntPtr.Zero && info.hIcon != IntPtr.Zero)
            {
                image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
            }
        }
        catch { /* no icon: the row draws a plain page */ }
        finally { if (info.hIcon != IntPtr.Zero) DestroyIcon(info.hIcon); }
        if (s_icons.Count > 400) s_icons.Clear();
        return s_icons[key] = image;
    }

    /// <summary>The same icon as a "data:image/png;base64,..." address ("" if there is none).</summary>
    public static string DataUrl(string key)
    {
        lock (s_data) if (s_data.TryGetValue(key, out var known)) return known;
        var url = "";
        if (Icon(key) is { } image)
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var ms = new MemoryStream();
            png.Save(ms);
            url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
        }
        lock (s_data)
        {
            if (s_data.Count > 400) s_data.Clear();
            return s_data[key] = url;
        }
    }

    private const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0, SHGFI_USEFILEATTRIBUTES = 0x10, FILE_ATTRIBUTE_NORMAL = 0x80;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
}
