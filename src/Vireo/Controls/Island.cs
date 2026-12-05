using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Vireo.Host;

namespace Vireo.Controls;

/// <summary>
/// A part of a browser window that Vireo still draws itself (a side panel, a popup that has not moved into the window's
/// interface yet): a plain, opaque window of its own, owned by the browser window and kept exactly over the place the
/// interface leaves for it. Opaque and without glass, so it draws the dependable way on any graphics card.
/// </summary>
internal class Island : Window
{
    private readonly Surface _owner;
    private Win32.RECT _place;

    /// <param name="look">Where the owner's own colours are (a private window's), so the island draws in them too.</param>
    public Island(Surface owner, FrameworkElement? look = null)
    {
        _owner = owner;
        if (look is not null)
            foreach (var d in look.Resources.MergedDictionaries)
                if (d.Source is not null) Resources.MergedDictionaries.Add(new ResourceDictionary { Source = d.Source });
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        SetResourceReference(BackgroundProperty, "Surface1");
        SetResourceReference(FontFamilyProperty, "UiFont");
        SetResourceReference(ForegroundProperty, "Text");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            new WindowInteropHelper(this).Owner = owner.Handle;
            // Square, no frame of Windows' own: it is part of the browser window, not a window to the eye.
            var corner = 1; // DWMWCP_DONOTROUND
            _ = DwmSetWindowAttribute(handle, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref corner, sizeof(int));
            var none = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE: no border line
            _ = DwmSetWindowAttribute(handle, 34 /* DWMWA_BORDER_COLOR */, ref none, sizeof(int));
            Apply();
        };
        owner.LocationChanged += (_, _) => Apply();
        owner.SizeChanged += (_, _) => Apply();
        owner.Closed += (_, _) => Close();
    }

    /// <summary>Its place in the owner's inside, in pixels (where the interface left room for it).</summary>
    public Win32.RECT Place
    {
        get => _place;
        set { _place = value; Apply(); }
    }

    private void Apply()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || _owner.Handle == IntPtr.Zero) return;
        var p = new Win32.POINT(_place.Left, _place.Top);
        Win32.ClientToScreen(_owner.Handle, ref p);
        Win32.SetWindowPos(handle, IntPtr.Zero, p.X, p.Y, Math.Max(0, _place.Width), Math.Max(0, _place.Height), Win32.SWP_NOACTIVATE | Win32.SWP_NOZORDER | Win32.SWP_NOOWNERZORDER);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
