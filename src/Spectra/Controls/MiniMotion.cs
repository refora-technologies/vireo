using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// The move between browser mode and mini mode: a picture of the browser shrinks and fades into the widget (and grows back out
/// of it). Only the picture moves, in a see-through window of its own over both places; the real browser is hidden (or shown)
/// at once, so no web page is resized frame by frame and Windows' own minimize animation is never used. About 300 ms; with
/// reduced motion there is no move at all.
/// </summary>
internal sealed class MiniMotion : Window
{
    private readonly PixelRect _area;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();

    private MiniMotion(BitmapSource picture, PixelRect area)
    {
        _area = area;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000; // placed in pixels once it has a window (below)
        Top = -32000;
        Width = 10;
        Height = 10;
        _image.Source = picture;
        _image.RenderTransform = new TransformGroup { Children = { _scale, _move } };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.LowQuality); // smooth enough while moving, and cheap
        var canvas = new Canvas { ClipToBounds = true };
        canvas.Children.Add(_image);
        Content = canvas;
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // Twice: the first move can land on a screen with another scaling, which resizes the window; the second is exact.
            Native.MoveWindow(hwnd, _area);
            Native.MoveWindow(hwnd, _area);
        };
    }

    /// <summary>
    /// Moves <paramref name="picture"/> from <paramref name="from"/> to <paramref name="to"/> (screen pixels), fading from
    /// <paramref name="fromOpacity"/> to <paramref name="toOpacity"/>. <paramref name="started"/> runs once the picture covers
    /// the place it starts from (hide the real window then); the task ends when the move is done and the picture is gone.
    /// </summary>
    public static async Task RunAsync(BitmapSource? picture, PixelRect from, PixelRect to, double fromOpacity, double toOpacity, Action? started = null, Action? ending = null, double ms = 300)
    {
        if (picture is null || Motion.Reduced || from.Width < 50 || to.Width < 20)
        {
            started?.Invoke();
            ending?.Invoke();
            return;
        }
        var area = Union(from, to);
        var win = new MiniMotion(picture, area);
        win.Show();
        var scale = win.PixelsPerDip();
        win.Place(from, area, scale, fromOpacity);
        // One frame for the picture to be on screen before the real window goes.
        await win.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        started?.Invoke();

        var done = new TaskCompletionSource();
        var duration = Motion.Ms(ms);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        double X(PixelRect r) => (r.X - area.X) / scale;
        double Y(PixelRect r) => (r.Y - area.Y) / scale;
        var sx = new DoubleAnimation(1, (double)to.Width / from.Width, duration) { EasingFunction = ease };
        var sy = new DoubleAnimation(1, (double)to.Height / from.Height, duration) { EasingFunction = ease };
        var mx = new DoubleAnimation(X(from), X(to), duration) { EasingFunction = ease };
        var my = new DoubleAnimation(Y(from), Y(to), duration) { EasingFunction = ease };
        var fade = new DoubleAnimation(fromOpacity, toOpacity, duration) { EasingFunction = ease };
        fade.Completed += (_, _) => done.TrySetResult();
        win._scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);
        win._scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        win._move.BeginAnimation(TranslateTransform.XProperty, mx);
        win._move.BeginAnimation(TranslateTransform.YProperty, my);
        win._image.BeginAnimation(OpacityProperty, fade);
        await Task.WhenAny(done.Task, Task.Delay((int)ms + 600));
        ending?.Invoke();
        // The real window draws its first frame under the picture before the picture goes.
        await Task.Delay(60);
        win.Close();
    }

    private double PixelsPerDip()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        return (Native.ScreenOf(hwnd)?.Dpi ?? 96) / 96.0;
    }

    private void Place(PixelRect from, PixelRect area, double scale, double opacity)
    {
        _image.Width = from.Width / scale;
        _image.Height = from.Height / scale;
        _move.X = (from.X - area.X) / scale;
        _move.Y = (from.Y - area.Y) / scale;
        _image.Opacity = opacity;
    }

    private static PixelRect Union(PixelRect a, PixelRect b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new PixelRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }
}
