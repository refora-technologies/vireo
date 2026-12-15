using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Vireo.Services;

/// <summary>
/// Vireo's icon in the notification area (system tray), through Windows' own API: no extra libraries, a few kilobytes.
/// Shows a tooltip, says when it is clicked, and can show a short balloon message. Comes back if Explorer restarts.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 77; // WM_APP + 77
    private const int WmLeftButtonUp = 0x0202, WmRightButtonUp = 0x0205, BalloonHidden = 0x0403, BalloonTimedOut = 0x0404, BalloonClicked = 0x0405;
    private const int NimAdd = 0, NimModify = 1, NimDelete = 2;
    private const int NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifGuid = 0x20;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public int Flags;
        public int CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid Item;
        public IntPtr BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public int Size;
        public IntPtr Window;
        public int Id;
        public Guid Item;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconRectangle { public int Left, Top, Right, Bottom; }

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier id, out IconRectangle rect);

    /// <summary>
    /// Where the icon is on the screen, in pixels (null when Windows can't say: it is hidden in the overflow, or Explorer is
    /// restarting). Windows that open from it are placed beside it.
    /// </summary>
    public PixelRect? IconRect()
    {
        if (_disposed) return null;
        var id = new NotifyIconIdentifier { Size = Marshal.SizeOf<NotifyIconIdentifier>(), Window = _window.Handle, Id = 1, Item = _useGuid ? _guid : Guid.Empty };
        try
        {
            if (Shell_NotifyIconGetRect(ref id, out var r) != 0 || r.Right <= r.Left || r.Bottom <= r.Top) return null;
            return new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string file, int index, IntPtr[]? large, IntPtr[]? small, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, IntPtr[]? ids, uint count, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    private readonly HwndSource _window;
    private IntPtr _icon;
    private readonly int _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private string _tip;
    private bool _disposed;

    /// <summary>Clicked (either button). Raised on the window's thread.</summary>
    public event Action? Clicked;
    /// <summary>A right-click; without a handler it counts as a click.</summary>
    public event Action? RightClicked;

    /// <summary>Draws the icon at a size in pixels (null: Vireo's own mark from the exe).</summary>
    private readonly Func<int, IntPtr>? _mark;
    /// <summary>
    /// The icon's lasting identity (Windows keeps where the person put it, by the clock or in the overflow, under it). Windows
    /// ties it to the exe's path: a copy elsewhere is refused it, and then the icon goes without (as before).
    /// </summary>
    private readonly Guid _guid;
    private bool _useGuid;

    public TrayIcon(string tip, Func<int, IntPtr>? mark = null, Guid? item = null)
    {
        _tip = Short(tip, 127);
        _mark = mark;
        _guid = item ?? Guid.Empty;
        _useGuid = item is not null;
        // A message-only kind of window to receive the icon's clicks (never shown).
        _window = new HwndSource(new HwndSourceParameters("Vireo tray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(OnMessage);
        _icon = MakeIcon();
        Add();
    }

    /// <summary>The size the notification area draws icons at now (16 px at 100%, 20 at 125%, 24 at 150%, 32 at 200%).</summary>
    private static int TraySize()
    {
        try { var px = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForSystem()); return px > 0 ? px : 16; }
        catch { return 16; }
    }

    private IntPtr MakeIcon()
    {
        if (_mark is not null)
        {
            var drawn = _mark(TraySize());
            if (drawn != IntPtr.Zero) return drawn;
        }
        return LoadIcon();
    }

    /// <summary>The mark changed (a download's progress, the taskbar's colours): drawn again, in place.</summary>
    public void Redraw()
    {
        if (_disposed) return;
        var old = _icon;
        _icon = MakeIcon();
        var data = Data(NifIcon);
        Shell_NotifyIcon(NimModify, ref data);
        if (old != IntPtr.Zero && old != _icon) DestroyIcon(old);
    }

    /// <summary>
    /// Vireo's own mark (the exe's icon, from Assets/vireo.ico) at exactly the size the notification area draws at this
    /// scaling (16 px at 100%, 20 at 125%, 24 at 150%, 32 at 200%): the frame made for that size, never a shrunk larger one.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint load);

    private static IntPtr LoadIcon()
    {
        var exe = Environment.ProcessPath ?? "";
        // The grey colour theme: its black-and-white mark, from its own icon file, at the notification area's size.
        if (App.GreyMark && System.IO.File.Exists(App.IconPath))
            try
            {
                var px = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForSystem());
                var grey = LoadImage(IntPtr.Zero, App.IconPath, 1 /* IMAGE_ICON */, px, px, 0x10 /* LR_LOADFROMFILE */);
                if (grey != IntPtr.Zero) return grey;
            }
            catch { /* the exe's icon below */ }
        try
        {
            var size = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForSystem());
            var icons = new IntPtr[1];
            if (size > 0 && PrivateExtractIcons(exe, 0, size, size, icons, null, 1, 0) == 1 && icons[0] != IntPtr.Zero) return icons[0];
        }
        catch { /* older Windows: the small icon below */ }
        var small = new IntPtr[1];
        return ExtractIconEx(exe, 0, null, small, 1) > 0 ? small[0] : IntPtr.Zero;
    }

    /// <summary>The icons still in the notification area, so Vireo's exit can take them all away (no ghost icons).</summary>
    private static readonly List<TrayIcon> s_live = [];

    /// <summary>Removes every icon this process still shows (called as Vireo exits).</summary>
    public static void RemoveAll()
    {
        lock (s_live) foreach (var icon in s_live.ToList()) icon.Dispose();
    }

    /// <summary>The text shown when the pointer rests on the icon (Windows keeps up to 127 characters).</summary>
    public string Tip
    {
        get => _tip;
        set
        {
            var tip = Short(value, 127);
            if (tip == _tip) return;
            _tip = tip;
            var data = Data(NifTip);
            Shell_NotifyIcon(NimModify, ref data);
        }
    }

    /// <summary>What clicking the current notification does (null: the same as clicking the icon).</summary>
    private Action? _balloonClick;

    /// <summary>For tests: notifications are recorded but not shown (they would appear on the tester's screen).</summary>
    internal static bool SilentForTest;

    /// <summary>The last notification shown, for tests.</summary>
    public string? LastBalloon { get; private set; }

    /// <summary>
    /// A short message from the icon (Windows shows it as a notification). <paramref name="click"/> is what clicking it
    /// does; without one, a click opens the same as the icon.
    /// </summary>
    public void Balloon(string title, string text, Action? click = null)
    {
        _balloonClick = click;
        LastBalloon = title + ": " + text;
        if (SilentForTest) return;
        var data = Data(NifInfo);
        data.InfoTitle = Short(title, 63);
        data.Info = Short(text, 255);
        data.InfoFlags = 0x4 | 0x20; // the app's own icon, large
        Shell_NotifyIcon(NimModify, ref data);
    }

    /// <summary>The bird changed (teal or black-and-white): the icon by the clock follows at once.</summary>
    public void RefreshIcon() => Redraw();

    private void Add()
    {
        lock (s_live) if (!s_live.Contains(this)) s_live.Add(this);
        var data = Data(NifMessage | NifIcon | NifTip);
        // Already there (the scaling changed, Explorer kept running): the icon is updated in place.
        if (Shell_NotifyIcon(NimAdd, ref data) || Shell_NotifyIcon(NimModify, ref data) || !_useGuid) return;
        // Its identity is taken by Vireo at another path (a second copy): it goes without one.
        _useGuid = false;
        data = Data(NifMessage | NifIcon | NifTip);
        if (!Shell_NotifyIcon(NimAdd, ref data)) Shell_NotifyIcon(NimModify, ref data);
    }

    private NotifyIconData Data(int flags) => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(), Window = _window.Handle, Id = 1, Flags = flags | (_useGuid ? NifGuid : 0),
        CallbackMessage = CallbackMessage, Icon = _icon, Tip = _tip, Info = "", InfoTitle = "", Item = _useGuid ? _guid : Guid.Empty,
    };

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            var what = (int)(lParam.ToInt64() & 0xFFFF);
            if (what == BalloonClicked && _balloonClick is { } act) { _balloonClick = null; act(); handled = true; }
            else if (what == WmRightButtonUp && RightClicked is { } right) { right(); handled = true; }
            else if (what is WmLeftButtonUp or WmRightButtonUp or BalloonClicked) { Clicked?.Invoke(); handled = true; }
            else if (what is BalloonHidden or BalloonTimedOut) _balloonClick = null;
        }
        else if (msg == 0x001A /* WM_SETTINGCHANGE */ && _mark is not null)
        {
            // The taskbar turned light or dark: a drawn mark follows (white on dark, near-black on light).
            Redraw();
        }
        else if (msg == _taskbarCreated)
        {
            // Explorer restarted (or the scaling changed): the notification area is new and empty. The icon is made again at
            // the size it now draws at.
            var old = _icon;
            _icon = MakeIcon();
            if (old != IntPtr.Zero && old != _icon) DestroyIcon(old);
            Add();
        }
        return IntPtr.Zero;
    }

    // ---- The right-click menu: Windows' own popup menu (it follows the light or dark app mode, as Explorer's menus do) ----

    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint p);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] private static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#133")] private static extern bool AllowDarkModeForWindow(IntPtr hwnd, bool allow);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] private static extern void FlushMenuThemes();
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

    /// <summary>The menu's items as last shown (null: a separator), for tests.</summary>
    public IReadOnlyList<string?> LastMenu { get; private set; } = [];

    /// <summary>
    /// Shows a small menu at the pointer (null items are separators) and runs the chosen item's action. The first item is
    /// drawn bold: it is what a left click on the icon does.
    /// </summary>
    public void ShowMenu(IReadOnlyList<(string Text, Action Do)?> items, bool firstIsDefault = false)
    {
        LastMenu = items.Select(i => i?.Text).ToList();
        var hwnd = _window.Handle;
        try { SetPreferredAppMode(1 /* follow the app mode */); AllowDarkModeForWindow(hwnd, true); FlushMenuThemes(); }
        catch { /* older Windows: the light menu */ }
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            for (var i = 0; i < items.Count; i++)
                if (items[i] is { } item) AppendMenu(menu, 0 /* MF_STRING */, (nuint)(i + 1), item.Text);
                else AppendMenu(menu, 0x800 /* MF_SEPARATOR */, 0, null);
            if (firstIsDefault && items.Count > 0 && items[0] is not null) SetMenuDefaultItem(menu, 1, 0);
            GetCursorPos(out var p);
            SetForegroundWindow(hwnd); // so the menu goes away when you click elsewhere
            var chosen = TrackPopupMenuEx(menu, 0x0100 /* RETURNCMD */ | 0x0002 /* RIGHTBUTTON */ | 0x0020 /* BOTTOMALIGN */ | 0x0080 /* NONOTIFY */, p.X, p.Y, hwnd, IntPtr.Zero);
            PostMessage(hwnd, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= items.Count && items[chosen - 1] is { } pick) pick.Do();
        }
        finally { DestroyMenu(menu); }
    }

    /// <summary>For tests: as if the person clicked the notification.</summary>
    internal void ClickBalloonForTest()
    {
        if (_balloonClick is { } act) { _balloonClick = null; act(); }
        else Clicked?.Invoke();
    }

    private static string Short(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (s_live) s_live.Remove(this);
        var data = Data(0);
        Shell_NotifyIcon(NimDelete, ref data);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _window.Dispose();
    }
}
