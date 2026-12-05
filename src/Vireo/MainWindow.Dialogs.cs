using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Vireo;

// Windows of Vireo's own that are still drawn by WPF (a dialog, a file picker, a message) want a WPF window as their owner.
// The browser window is not one any more, so each has a stand-in: a 1 px window, invisible and clear to the mouse, owned by
// the browser window and kept at its centre. A dialog owned by it opens centred on the browser window, stays in front of it,
// and the browser window waits while it is open, as before.
public partial class MainWindow
{
    private Window? _dialogOwner;

    internal Window DialogOwner
    {
        get
        {
            if (_dialogOwner is null)
            {
                _dialogOwner = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, Opacity = 0,
                    ShowInTaskbar = false, ShowActivated = false, ResizeMode = ResizeMode.NoResize, Width = 1, Height = 1, Title = Title,
                };
                new WindowInteropHelper(_dialogOwner).Owner = Handle;
                Closed += (_, _) => { _dialogOwner?.Close(); _dialogOwner = null; };
            }
            if (!_dialogOwner.IsVisible) _dialogOwner.Show();
            // At the browser window's centre (pixels: Windows' own measure, whatever the screens' scaling).
            var b = Bounds;
            var proxy = new WindowInteropHelper(_dialogOwner).Handle;
            Host.Win32.SetWindowPos(proxy, IntPtr.Zero, b.Left + b.Width / 2, b.Top + b.Height / 2, 1, 1, Host.Win32.SWP_NOACTIVATE | Host.Win32.SWP_NOZORDER | Host.Win32.SWP_NOOWNERZORDER);
            return _dialogOwner;
        }
    }
}
