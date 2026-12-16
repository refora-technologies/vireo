using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vireo.Services;

/// <summary>A site that runs as an app of its own: its own window (no tabs), its own taskbar button and icon.</summary>
public sealed record WebApp(string Id, string Name, string Url)
{
    /// <summary>Installed: it has Start menu (and maybe desktop) shortcuts. Google apps opened from the widget run without installing.</summary>
    public bool Installed { get; init; }
    public bool Desktop { get; init; }
    /// <summary>Where its window was (screen units), and whether it was maximized: it comes back there (Prism's window memory).</summary>
    public double[]? Bounds { get; init; }
    public bool Maximized { get; init; }
    /// <summary>Where its window was in screen pixels, with its screen and scaling (as browser windows are remembered): it comes back
    /// on the same screen, or centred on the main one when that screen is gone. Null in apps.json written before this existed.</summary>
    public WindowPlace? Place { get; init; }
    /// <summary>Open when Vireo last closed: it comes back with the browser (Prism's session memory).</summary>
    public bool WasOpen { get; init; }
    /// <summary>The profile the app belongs to (its sign-ins); known from where it is kept, never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string Profile { get; init; } = "";

    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";
}

/// <summary>
/// Installed apps, kept per profile in apps.json with their icons (PNG for the window, ICO for the taskbar and shortcuts).
/// Each app gets a Windows app identity ("Vireo.App.&lt;id&gt;") so its windows group under its own taskbar button and can be pinned;
/// pinned or from a shortcut it starts with "Vireo.exe --app=&lt;id&gt;".
/// </summary>
public static class WebApps
{
    private static readonly object s_lock = new();
    /// <summary>
    /// Icons a site offers are fetched only from public addresses: every connection (redirects too) is checked as it is made,
    /// so a page cannot make Vireo reach this computer or the home network (a router's page, say).
    /// </summary>
    private static readonly HttpClient Http = new(new System.Net.Http.SocketsHttpHandler
    {
        ConnectCallback = async (context, token) =>
        {
            var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
            var target = addresses.FirstOrDefault(a => !IsPrivate(a)) ?? throw new HttpRequestException("Not a public address");
            var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(target, context.DnsEndPoint.Port, token); return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true); }
            catch { socket.Dispose(); throw; }
        },
        MaxAutomaticRedirections = 3,
    }) { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>This computer, the local network, link-local and other non-public addresses.</summary>
    internal static bool IsPrivate(System.Net.IPAddress a)
    {
        if (System.Net.IPAddress.IsLoopback(a)) return true;
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = a.GetAddressBytes();
            return b[0] is 0 or 10 or 127 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] >= 224;
        }
        return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6Multicast || a.Equals(System.Net.IPAddress.IPv6None)
            || (a.GetAddressBytes()[0] & 0xFE) == 0xFC; // unique local fc00::/7
    }

    /// <summary>The most an icon may weigh.</summary>
    private const int MaxIconBytes = 1_000_000;

    /// <summary>
    /// The app a link from another program belongs to, as other browsers do for installed apps: the same site (with or without
    /// "www.") and, on it, within the folder the app starts in (its start address up to the last "/"). Where two apps could
    /// take it, the one with the deeper folder does. The apps are the ones in apps.json: sites installed as apps, and the
    /// Apps popup's own apps once they have been opened as apps (Meet, Gmail...); popup apps never opened take no links.
    /// </summary>
    public static WebApp? ForLink(string link, IEnumerable<WebApp> apps)
    {
        if (!Uri.TryCreate(Canonical(link), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        WebApp? best = null;
        var bestDepth = -1;
        foreach (var app in apps)
        {
            if (!Uri.TryCreate(app.Url, UriKind.Absolute, out var home) || home.Scheme is not ("http" or "https")) continue;
            if (!SameSite(u, home)) continue;
            var start = home.AbsolutePath;
            var folder = start[..(start.LastIndexOf('/') + 1)];
            if (folder.Length == 0) folder = "/";
            if (!u.AbsolutePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                && !(u.AbsolutePath + "/").Equals(folder, StringComparison.OrdinalIgnoreCase)) continue;
            if (folder.Length > bestDepth) { best = app; bestDepth = folder.Length; }
        }
        return best;

        static bool SameSite(Uri a, Uri b) =>
            Bare(a.Host).Equals(Bare(b.Host), StringComparison.OrdinalIgnoreCase) && (a.IsDefaultPort && b.IsDefaultPort || a.Port == b.Port);
        // "www." and a mobile "m." are the same site (m.youtube.com, m.facebook.com).
        static string Bare(string host) =>
            host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host.StartsWith("m.", StringComparison.OrdinalIgnoreCase) && host.Count(c => c == '.') >= 2 ? host[2..] : host;
    }

    /// <summary>
    /// A link as its app should open it: YouTube's short links (youtu.be/ID) and its mobile site become the usual
    /// www.youtube.com address (a link shared from a phone or a chat app is usually one of those), the rest unchanged.
    /// </summary>
    public static string Canonical(string link)
    {
        var text = link.Trim().Trim('"');
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return text;
        var host = u.Host.ToLowerInvariant();
        if (host is "youtu.be" or "www.youtu.be")
        {
            var id = u.AbsolutePath.Trim('/');
            if (id.Length is > 0 and < 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                return "https://www.youtube.com/watch?v=" + id + (u.Query.Length > 1 ? "&" + u.Query[1..] : "") + u.Fragment;
            return text;
        }
        if (host == "m.youtube.com") return new UriBuilder(u) { Host = "www.youtube.com" }.Uri.AbsoluteUri;
        return text;
    }

    /// <summary>
    /// A file name from the name a site gives itself: no path or control characters, no names Windows keeps for devices
    /// (CON, NUL, COM1...), no trailing dots, and short enough for any folder.
    /// </summary>
    internal static string ShortcutName(WebApp app)
    {
        var name = Regex.Replace(app.Name ?? "", @"[\\/:*?""<>|\p{C}]", "").Trim().TrimEnd('.', ' ');
        if (name.Length > 60) name = name[..60].TrimEnd('.', ' ');
        if (name.Length == 0) name = "Web app";
        if (Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$", RegexOptions.IgnoreCase)) name = "App " + name;
        return name + ".lnk";
    }

    // ---- Icons: the best picture a site offers ----

    /// <summary>
    /// The page's best icon: the web app manifest's largest, then apple-touch-icon, then the largest declared icon, then
    /// /favicon.ico. <paramref name="candidates"/> come from the page (see <see cref="IconScript"/>), largest first.
    /// </summary>
    /// <remarks>
    /// <paramref name="viaPage"/> fetches an address from inside the page (its cookies, its passed bot check): many sites
    /// refuse any request that does not come from a browser that has opened them (403), so a fetch of Vireo's own got
    /// nothing and the app was given a letter. The page's answer goes through the same checks (picture bytes, size).
    /// </remarks>
    public static async Task<BitmapSource?> BestIconAsync(IEnumerable<string> candidates, Func<string, Task<byte[]?>>? viaPage = null)
    {
        foreach (var url in candidates.Take(12))
        {
            // Secure web addresses only (the page's own icons are https on any site worth installing).
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) continue;
            if (viaPage is not null)
            {
                try
                {
                    if (await viaPage(u.AbsoluteUri) is { Length: > 0 and <= MaxIconBytes } got && IsPicture(got) && Load(got) is { } fromPage && fromPage.PixelWidth >= 32)
                        return fromPage;
                }
                catch { /* Vireo's own fetch below */ }
            }
            try
            {
                using var reply = await Http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead);
                if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentLength > MaxIconBytes) continue;
                await using var stream = await reply.Content.ReadAsStreamAsync();
                var bytes = new byte[MaxIconBytes + 1];
                var read = 0;
                for (int n; read < bytes.Length && (n = await stream.ReadAsync(bytes.AsMemory(read))) > 0;) read += n;
                if (read == 0 || read > MaxIconBytes) continue;
                Array.Resize(ref bytes, read);
                if (IsPicture(bytes) && Load(bytes) is { } pic && pic.PixelWidth >= 32) return pic;
            }
            catch { /* the next one */ }
        }
        return null;
    }

    /// <summary>Runs in the page: icon addresses, best first (manifest icons by size, apple-touch-icon, declared icons, /favicon.ico).</summary>
    public const string IconScript = """
        (async () => {
          const out = [];
          const size = (s) => Math.max(0, ...String(s || '').split(/\s+/).map((x) => parseInt(x, 10) || (x === 'any' ? 512 : 0)));
          try {
            const m = document.querySelector('link[rel="manifest"]');
            if (m) {
              const j = await (await fetch(m.href, { credentials: 'include' })).json();
              (j.icons || []).filter((i) => !/svg/.test(i.type || i.src)).sort((a, b) => size(b.sizes) - size(a.sizes))
                .forEach((i) => out.push(new URL(i.src, m.href).href));
            }
          } catch {}
          document.querySelectorAll('link[rel~="apple-touch-icon"]').forEach((l) => out.push(l.href));
          [...document.querySelectorAll('link[rel~="icon"]')].filter((l) => !/svg/.test(l.type || l.href))
            .sort((a, b) => size(b.sizes) - size(a.sizes)).forEach((l) => out.push(l.href));
          out.push(location.origin + '/favicon.ico');
          return [...new Set(out)];
        })()
        """;

    /// <summary>A picture from PNG/ICO/JPEG/GIF/BMP/WebP bytes (the largest frame of an ICO), or null.</summary>
    /// <summary>PNG, ICO, JPEG, GIF, BMP or WebP by their first bytes: nothing else reaches the picture decoders.</summary>
    internal static bool IsPicture(byte[] b) =>
        b.Length > 12 && ((b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) || (b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0)
            || (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F') || (b[0] == 'B' && b[1] == 'M')
            || (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P'));

    public static BitmapSource? Load(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            return frame;
        }
        catch { return null; }
    }

    /// <summary>When a site offers no usable icon: a rounded tile with its first letter, in Vireo's greys.</summary>
    public static BitmapSource LetterIcon(string name)
    {
        var letter = name.Trim().Length > 0 ? name.Trim()[..1].ToUpperInvariant() : "?";
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bg = new LinearGradientBrush(Color.FromRgb(0xF2, 0xF2, 0xF2), Color.FromRgb(0xB8, 0xB8, 0xB8), 45);
            dc.DrawRoundedRectangle(bg, null, new Rect(8, 8, 240, 240), 56, 56);
            var text = new FormattedText(letter, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 140,
                new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x14)), 1.0);
            dc.DrawText(text, new Point(128 - text.Width / 2, 128 - text.Height / 2));
        }
        var bmp = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }


    /// <summary>The picture without its empty (see-through) margin, so its shape fills the icon; the same picture when it
    /// has none, or nothing but margin.</summary>
    internal static BitmapSource Trimmed(BitmapSource src)
    {
        var bgra = src.Format == PixelFormats.Bgra32 || src.Format == PixelFormats.Pbgra32 ? src : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        if (w < 8 || h < 8) return src;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        int left = w, top = h, right = -1, bottom = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] > 16)
                {
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
        if (right < left || bottom < top) return src; // nothing to see: left as it is
        var cw = right - left + 1;
        var ch = bottom - top + 1;
        if (cw >= w - 1 && ch >= h - 1) return src; // no margin
        var cut = new CroppedBitmap(bgra, new System.Windows.Int32Rect(left, top, cw, ch));
        cut.Freeze();
        return cut;
    }

    internal static BitmapSource Scaled(BitmapSource src, int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            // Fit inside the square, keeping its shape (a wide logo stays wide, centred).
            var scale = Math.Min((double)size / src.PixelWidth, (double)size / src.PixelHeight);
            double w = src.PixelWidth * scale, h = src.PixelHeight * scale;
            dc.DrawImage(src, new Rect((size - w) / 2, (size - h) / 2, w, h));
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>An .ico with PNG frames at the sizes Windows asks for (taskbar and Start at every scaling, Explorer).</summary>
    internal static byte[] Ico(BitmapSource src)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
        var pngs = sizes.Select(s =>
        {
            using var ms = new MemoryStream();
            var e = new PngBitmapEncoder();
            e.Frames.Add(BitmapFrame.Create(Scaled(src, s)));
            e.Save(ms);
            return ms.ToArray();
        }).ToList();
        using var o = new MemoryStream();
        using var w = new BinaryWriter(o);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
        return o.ToArray();
    }
}

/// <summary>Windows shell: shortcuts and per-window app identity, so each app has its own taskbar button and can be pinned.</summary>
internal static class Shell
{
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cch, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant pv);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey(Guid fmtid, uint pid) { public Guid FormatId = fmtid; public uint PropertyId = pid; }

    // A PROPVARIANT is 24 bytes on x64 (16 on x86): PropVariantClear and the store read and write all of it, so a smaller
    // struct lets them run past it.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant : IDisposable
    {
        [FieldOffset(0)] private ushort _vt;
        [FieldOffset(8)] private IntPtr _ptr;
        public static PropVariant FromString(string s) => new() { _vt = 31 /* VT_LPWSTR */, _ptr = Marshal.StringToCoTaskMemUni(s) };
        public static PropVariant Empty => new();
        public string? AsString => _vt == 31 && _ptr != IntPtr.Zero ? Marshal.PtrToStringUni(_ptr) : null;
        public void Dispose() => PropVariantClear(ref this);
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant pvar);

    // ---- A jump list for one taskbar identity (a profile's own group): what its right-click offers ----

    [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);
        void BeginList(out uint pcMinSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string pszCategory, [MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void AppendKnownCategory(int category);
        void AddUserTasks([MarshalAs(UnmanagedType.Interface)] IObjectArray poa);
        void CommitList();
        void GetRemovedDestinations(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string pszAppID);
        void AbortList();
    }

    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6")]
    private class DestinationList;

    [ComImport, Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint pcObjects);
        void GetAt(uint uiIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    }

    [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        void GetCount(out uint pcObjects);
        void GetAt(uint uiIndex, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void AddObject([MarshalAs(UnmanagedType.Interface)] object pvObject);
        void AddFromArray([MarshalAs(UnmanagedType.Interface)] IObjectArray poaSource);
        void RemoveObjectAt(uint uiIndex);
        void Clear();
    }

    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a")]
    private class EnumerableObjectCollection;

    private static readonly PropertyKey TitleKey = new(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2);

    /// <summary>
    /// The right-click list of the taskbar group <paramref name="appId"/>: its tasks (title, arguments, icon), in order. Only
    /// Vireo's own groups are given one.
    /// </summary>
    public static bool SetJumpList(string appId, IReadOnlyList<(string Title, string Arguments, string Icon)> tasks)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            var list = (ICustomDestinationList)new DestinationList();
            list.SetAppID(appId);
            var iid = typeof(IObjectArray).GUID;
            list.BeginList(out _, ref iid, out _);
            var items = (IObjectCollection)new EnumerableObjectCollection();
            foreach (var (title, args, icon) in tasks)
            {
                var link = (IShellLinkW)new ShellLink();
                link.SetPath(exe);
                link.SetArguments(args);
                link.SetIconLocation(icon, 0);
                link.SetDescription(title);
                var store = (IPropertyStore)link;
                var key = TitleKey;
                var v = PropVariant.FromString(title);
                try { store.SetValue(ref key, ref v); store.Commit(); } finally { v.Dispose(); }
                items.AddObject(link);
            }
            list.AddUserTasks((IObjectArray)items);
            list.CommitList();
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { return false; }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern void SHChangeNotify(int eventId, uint flags, string? item1, IntPtr item2);

    /// <summary>
    /// Where Windows keeps taskbar pins: what the person pinned, and the shortcuts Windows makes for a pinned window (it
    /// copies the window's relaunch icon path into them). The self-test and unit tests point this at a folder of their own.
    /// </summary>
    internal static string[] PinFolders = DefaultPinFolders();

    private static string[] DefaultPinFolders()
    {
        var pinned = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned");
        return [Path.Combine(pinned, "TaskBar"), Path.Combine(pinned, "ImplicitAppShortcuts")];
    }

    /// <summary>
    /// An app's taskbar pins point at <paramref name="icon"/>. A pin keeps the icon path it was made with: when the app's icon
    /// is drawn again under a new name and the old file goes, the pin shows a blank page.
    /// Only shortcuts that carry this app's own id are touched. Returns how many were changed.
    /// </summary>
    public static int RepointPins(string appId, string icon)
    {
        var changed = 0;
        foreach (var dir in PinFolders)
        {
            string[] files;
            try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.lnk", SearchOption.AllDirectories) : []; }
            catch { continue; }
            foreach (var file in files)
            {
                IShellLinkW? link = null;
                try
                {
                    link = (IShellLinkW)new ShellLink();
                    ((IPersistFile)link).Load(file, 2 /* STGM_READWRITE */);
                    var key = Key(PidId);
                    ((IPropertyStore)link).GetValue(ref key, out var v);
                    string? id;
                    try { id = v.AsString; } finally { v.Dispose(); }
                    if (!string.Equals(id, appId, StringComparison.Ordinal)) continue;
                    var now = new System.Text.StringBuilder(1024);
                    link.GetIconLocation(now, now.Capacity, out _);
                    if (string.Equals(now.ToString(), icon, StringComparison.OrdinalIgnoreCase)) continue;
                    link.SetIconLocation(icon, 0);
                    ((IPersistFile)link).Save(file, true);
                    SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, file, IntPtr.Zero);
                    changed++;
                }
                catch { /* not a shortcut Vireo can read or write: left as it is */ }
                finally { if (link is not null) Marshal.ReleaseComObject(link); }
            }
        }
        // The taskbar draws pins from its own cache: told that icons changed, it draws them again.
        if (changed > 0) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, null, IntPtr.Zero);
        return changed;
    }
    /// <summary>
    /// Where Vireo's own shortcuts are: the taskbar pins, the Start menu and the desktop. The self-test and unit tests point
    /// this at a folder of their own.
    /// </summary>
    internal static (string Dir, bool Deep)[] VireoShortcutFolders = DefaultVireoShortcutFolders();

    private static (string, bool)[] DefaultVireoShortcutFolders() =>
        [.. DefaultPinFolders().Select(d => (d, true)), (Environment.GetFolderPath(Environment.SpecialFolder.Programs), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), false)];

    /// <summary>
    /// Vireo's own shortcuts show <paramref name="icon"/>: the teal bird (the exe's own icon) or, with the Grey colours, the
    /// black-and-white one, so a pinned Vireo on the taskbar changes with the colours. The taskbar draws a pinned button
    /// from its shortcut, not from the window. Only shortcuts that start this Vireo.exe with nothing after it (not an app,
    /// a profile or the downloader) and carry no id of their own are touched. Returns how many were changed.
    /// </summary>
    public static int RepointVireoShortcuts(string exe, string icon)
    {
        var changed = 0;
        foreach (var (dir, deep) in VireoShortcutFolders)
        {
            string[] files;
            try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.lnk", deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly) : []; }
            catch { continue; }
            foreach (var file in files)
            {
                IShellLinkW? link = null;
                try
                {
                    link = (IShellLinkW)new ShellLink();
                    ((IPersistFile)link).Load(file, 2 /* STGM_READWRITE */);
                    var text = new System.Text.StringBuilder(1024);
                    link.GetPath(text, text.Capacity, IntPtr.Zero, 0);
                    if (!string.Equals(Path.GetFullPath(text.ToString()), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase)) continue;
                    text.Clear(); link.GetArguments(text, text.Capacity);
                    if (text.ToString().Trim().Length > 0) continue;
                    var key = Key(PidId);
                    ((IPropertyStore)link).GetValue(ref key, out var v);
                    string? id;
                    try { id = v.AsString; } finally { v.Dispose(); }
                    if (!string.IsNullOrEmpty(id)) continue;
                    text.Clear(); link.GetIconLocation(text, text.Capacity, out var index);
                    if (string.Equals(text.ToString(), icon, StringComparison.OrdinalIgnoreCase) && index == 0) continue;
                    link.SetIconLocation(icon, 0);
                    ((IPersistFile)link).Save(file, true);
                    SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005 /* SHCNF_PATHW */, file, IntPtr.Zero);
                    changed++;
                }
                catch { /* not a shortcut Vireo can read or write: left as it is */ }
                finally { if (link is not null) Marshal.ReleaseComObject(link); }
            }
        }
        if (changed > 0) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, null, IntPtr.Zero);
        return changed;
    }
    [DllImport("shell32.dll")] private static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static PropertyKey Key(uint pid) => new(AppUserModel, pid);
    private const uint PidRelaunchCommand = 2, PidRelaunchIcon = 3, PidRelaunchName = 4, PidId = 5, PidPreventPinning = 9;

    public static void CreateShortcut(string path, string target, string args, string icon, string appId, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments(args);
            link.SetWorkingDirectory(Path.GetDirectoryName(target)!);
            link.SetIconLocation(icon, 0);
            link.SetDescription(description);
            var store = (IPropertyStore)link;
            var key = Key(PidId);
            var v = PropVariant.FromString(appId);
            try { store.SetValue(ref key, ref v); store.Commit(); } finally { v.Dispose(); }
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    /// <summary>
    /// Gives a window its own taskbar identity: its own button (not grouped with the browser), its own icon, and — pinned —
    /// what starts it again. Passing null puts the window back with Vireo.
    /// </summary>
    public static void SetWindowIdentity(IntPtr hwnd, string? appId, string? relaunch = null, string? name = null, string? icon = null)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var store) != 0) return;
        try
        {
            void Set(uint pid, string? value)
            {
                var key = Key(pid);
                var v = value is null ? PropVariant.Empty : PropVariant.FromString(value);
                try { store.SetValue(ref key, ref v); } finally { v.Dispose(); }
            }
            // The relaunch details first: Windows reads them when the identity is set.
            if (appId is not null)
            {
                Set(PidRelaunchCommand, relaunch);
                Set(PidRelaunchName, name);
                Set(PidRelaunchIcon, icon);
            }
            Set(PidId, appId);
            store.Commit();
        }
        catch { /* the window keeps Vireo's own button */ }
        finally { Marshal.ReleaseComObject(store); }
    }
}
