using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Spectra.Services;

/// <summary>
/// How Spectra moves things on screen, cheaply enough for a low-end laptop.
/// <list type="bullet">
/// <item>Only opacity and render transforms are animated: the graphics card moves an already drawn picture, nothing is laid
/// out again. (Animating a width re-lays out everything beside it every frame; next to a web page, that means the page too.)</item>
/// <item>While something moves it is kept as a cached picture, so a soft shadow or a long list is drawn once, not every frame;
/// the cache is dropped when it stops, so text is crisp again.</item>
/// <item>Without graphics acceleration (software drawing) animations run at a steady 30 frames a second rather than an
/// uneven 60.</item>
/// </list>
/// </summary>
public static class Motion
{
    private static readonly ConditionalWeakTable<UIElement, object> Current = new();

    /// <summary>Windows draws without a graphics card (rendering tier 0): the slowest machines.</summary>
    public static bool SoftwareDrawing => RenderCapability.Tier >> 16 == 0;

    /// <summary>Call once at start: a steady 30 frames a second where the machine cannot keep 60.</summary>
    public static void TuneForThisMachine()
    {
        if (!SoftwareDrawing) return;
        try { Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata { DefaultValue = 30 }); }
        catch (ArgumentException) { /* already set */ }
    }

    public static Duration Ms(double ms) => new(TimeSpan.FromMilliseconds(ms));

    /// <summary>Windows is set to show fewer animations (Settings, Accessibility, Animation effects off): big moves are skipped.</summary>
    public static bool Reduced => !System.Windows.SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// Slides <paramref name="element"/> (through <paramref name="slide"/>) and fades it, drawn as a cached picture while it
    /// moves. A newer call on the same element takes over; the older one's <paramref name="done"/> is then never run.
    /// </summary>
    public static void Run(UIElement element, TranslateTransform slide, double fromX, double toX, double fromOpacity, double toOpacity,
        Duration duration, IEasingFunction ease, Action? done = null, double fromY = 0, double toY = 0)
    {
        var token = new object();
        Current.AddOrUpdate(element, token);
        var keep = element.CacheMode is BitmapCache ? null : element.CacheMode;
        element.CacheMode = new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true };

        var fade = new DoubleAnimation(fromOpacity, toOpacity, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (!Current.TryGetValue(element, out var now) || now != token) return; // a newer move took over
            // Settle on the end values without animations holding them, and draw crisply again.
            element.BeginAnimation(UIElement.OpacityProperty, null);
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = toOpacity;
            slide.X = toX;
            slide.Y = toY;
            element.CacheMode = keep;
            Current.Remove(element);
            done?.Invoke();
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);
        if (fromX != toX || slide.X != toX) slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, toX, duration) { EasingFunction = ease });
        if (fromY != toY || slide.Y != toY) slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, toY, duration) { EasingFunction = ease });
    }

    /// <summary>
    /// Water's "surface tension": a menu or panel opens from 96% with a fade, rises a hair past full size (≈1%) and settles,
    /// with no bounce. With fewer animations in Windows it simply appears.
    /// </summary>
    public static void Settle(UIElement element, ScaleTransform scale, double openMs = 320)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (Reduced)
        {
            element.Opacity = 1;
            scale.ScaleX = scale.ScaleY = 1;
            return;
        }
        element.Opacity = 0;
        scale.ScaleX = scale.ScaleY = 0.96;
        CacheWhileMoving(element, openMs); // a soft shadow is drawn once, not every frame of the opening
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(openMs * 0.5)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var settle = new DoubleAnimationUsingKeyFrames { Duration = Ms(openMs) };
        settle.KeyFrames.Add(new SplineDoubleKeyFrame(1.01, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(openMs * 0.6)), new KeySpline(0.2, 0.8, 0.2, 1)));
        settle.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(openMs)), new KeySpline(0.4, 0, 0.2, 1)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
    }

    /// <summary>Every right-click menu opens with <see cref="Settle"/> (call once at start).</summary>
    public static void SettleContextMenus()
    {
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is not System.Windows.Controls.ContextMenu menu) return;
                if (menu.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
                    menu.RenderTransform = scale = new ScaleTransform(1, 1);
                // Grows out of the corner nearest the pointer, where it was opened.
                menu.RenderTransformOrigin = new Point(0, 0);
                Settle(menu, scale, 260);
            }));
    }

    /// <summary>Keeps <paramref name="element"/> a cached picture for <paramref name="forMs"/> (an animation on it that is not a slide).</summary>
    public static void CacheWhileMoving(UIElement element, double forMs)
    {
        var keep = element.CacheMode is BitmapCache ? null : element.CacheMode;
        element.CacheMode = new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true };
        var token = new object();
        Current.AddOrUpdate(element, token);
        _ = Task.Delay(TimeSpan.FromMilliseconds(forMs + 30)).ContinueWith(_ => element.Dispatcher.BeginInvoke(() =>
        {
            if (!Current.TryGetValue(element, out var now) || now != token) return;
            element.CacheMode = keep;
            Current.Remove(element);
        }), TaskScheduler.Default);
    }
}
