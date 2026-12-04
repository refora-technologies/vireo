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

    // ---- Water, part two: flow, bubble/sink, droplet pop, meniscus ----

    /// <summary>
    /// Water's "flow": <paramref name="items"/> come in one after another, each rising <paramref name="drift"/> px and fading in,
    /// <paramref name="stepMs"/> apart, the whole stagger capped at <paramref name="capMs"/> so a long list never makes you wait.
    /// Only opacity and a translate move; each element ends on its own resting values with no animation left holding them
    /// (an element whose opacity a style sets, a disabled button, keeps that opacity). Collapsed items are skipped. Nothing
    /// moves when Windows shows fewer animations. Returns how many items flowed (for the self-test).
    /// </summary>
    public static int Flow(IEnumerable<UIElement> items, double stepMs = 24, double capMs = 240, double drift = 7, double durMs = 300, double delayMs = 0)
    {
        if (Reduced) return 0;
        var n = 0;
        foreach (var item in items)
        {
            if (item.Visibility != Visibility.Visible) continue;
            var begin = TimeSpan.FromMilliseconds(delayMs + Math.Min(capMs, n * stepMs));
            n++;
            var slide = item.RenderTransform as TranslateTransform;
            if (slide is null || slide.IsFrozen)
            {
                // Only an element with no transform of its own gets one (its own transform is never replaced).
                if (item.RenderTransform is null || item.RenderTransform == Transform.Identity || (item.RenderTransform is MatrixTransform m && m.Matrix.IsIdentity))
                    item.RenderTransform = slide = new TranslateTransform();
                else slide = null;
            }
            // Each item waits hidden (and lowered) until its turn, then rises to its own resting values; FillBehavior.Stop
            // hands it back to them at the end, so nothing is left holding the element.
            item.BeginAnimation(UIElement.OpacityProperty, null);
            var rest = item.Opacity;
            var spline = new KeySpline(0.2, 0.8, 0.2, 1);
            var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(begin)));
            fade.KeyFrames.Add(new SplineDoubleKeyFrame(rest, KeyTime.FromTimeSpan(begin + TimeSpan.FromMilliseconds(durMs * 0.8)), spline));
            item.BeginAnimation(UIElement.OpacityProperty, fade);
            if (slide is not null)
            {
                slide.BeginAnimation(TranslateTransform.YProperty, null);
                var rise = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                rise.KeyFrames.Add(new DiscreteDoubleKeyFrame(drift, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                rise.KeyFrames.Add(new LinearDoubleKeyFrame(drift, KeyTime.FromTimeSpan(begin)));
                rise.KeyFrames.Add(new SplineDoubleKeyFrame(slide.Y, KeyTime.FromTimeSpan(begin + TimeSpan.FromMilliseconds(durMs)), spline));
                slide.BeginAnimation(TranslateTransform.YProperty, rise);
            }
        }
        return n;
    }

    /// <summary>The visible children of <paramref name="panel"/> flow in (see <see cref="Flow"/>).</summary>
    public static int FlowChildren(System.Windows.Controls.Panel panel, double stepMs = 24, double capMs = 240, double drift = 7, double durMs = 300, double delayMs = 0) =>
        Flow(panel.Children.OfType<UIElement>().ToList(), stepMs, capMs, drift, durMs, delayMs);

    /// <summary>
    /// A small piece appearing (a badge, a chip, the downloads ring, the Save video pill) the way a droplet lands: from 60%
    /// with a fade, a hair past full size (≈2%), and settled. No bounce. Instant when reduced.
    /// </summary>
    public static void Pop(FrameworkElement element, double ms = 300)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            element.RenderTransform = scale = new ScaleTransform(1, 1);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        if (Reduced) { scale.ScaleX = scale.ScaleY = 1; return; }
        var grow = new DoubleAnimationUsingKeyFrames { Duration = Ms(ms) };
        grow.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.6, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        grow.KeyFrames.Add(new SplineDoubleKeyFrame(1.02, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms * 0.62)), new KeySpline(0.2, 0.8, 0.2, 1)));
        grow.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new KeySpline(0.4, 0, 0.2, 1)));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation { From = 0, Duration = Ms(ms * 0.5), FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>
    /// A notice rising like a bubble: up from <paramref name="depth"/> px below with a fade, a hair past its place and settled.
    /// </summary>
    public static void Bubble(UIElement card, TranslateTransform slide, double depth = 12, double ms = 340)
    {
        card.BeginAnimation(UIElement.OpacityProperty, null);
        slide.BeginAnimation(TranslateTransform.YProperty, null);
        if (Reduced) { card.Opacity = 1; slide.Y = 0; return; }
        CacheWhileMoving(card, ms);
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, Ms(ms * 0.55)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        var rise = new DoubleAnimationUsingKeyFrames { Duration = Ms(ms) };
        rise.KeyFrames.Add(new DiscreteDoubleKeyFrame(depth, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        rise.KeyFrames.Add(new SplineDoubleKeyFrame(-1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms * 0.65)), new KeySpline(0.2, 0.8, 0.2, 1)));
        rise.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), new KeySpline(0.4, 0, 0.2, 1)));
        slide.BeginAnimation(TranslateTransform.YProperty, rise);
    }

    /// <summary>The bubble going: it sinks a few px and fades, quicker than it rose; then <paramref name="done"/>.</summary>
    public static void Sink(UIElement card, TranslateTransform? slide, Action done, double depth = 6, double ms = 200)
    {
        if (Reduced) { done(); return; }
        CacheWhileMoving(card, ms);
        var fade = new DoubleAnimation(0, Ms(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => done();
        card.BeginAnimation(UIElement.OpacityProperty, fade);
        slide?.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(depth, Ms(ms)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
    }

    /// <summary>
    /// Water's "meniscus": a field's focus edge swells in like the rim of water against glass (a faint edge first, then the
    /// full line, eased) instead of popping on; it ebbs away a little quicker. <paramref name="brush"/> must be the field's own
    /// (unfrozen) border brush.
    /// </summary>
    public static void Meniscus(SolidColorBrush brush, bool focused, Color edge)
    {
        if (brush.IsFrozen) return;
        var clear = Color.FromArgb(0, edge.R, edge.G, edge.B);
        if (Reduced) { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = focused ? edge : Colors.Transparent; return; }
        if (!focused)
        {
            var ebb = new ColorAnimation(clear, Ms(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            ebb.Completed += (_, _) => { if (brush.Color.A == 0) { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = Colors.Transparent; } };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, ebb);
            return;
        }
        var swell = new ColorAnimationUsingKeyFrames { Duration = Ms(260) };
        if (brush.Color.A == 0) swell.KeyFrames.Add(new DiscreteColorKeyFrame(clear, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        swell.KeyFrames.Add(new SplineColorKeyFrame(Color.FromArgb((byte)(edge.A * 0.45), edge.R, edge.G, edge.B), KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), new KeySpline(0.2, 0.8, 0.2, 1)));
        swell.KeyFrames.Add(new SplineColorKeyFrame(edge, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), new KeySpline(0.3, 0, 0.2, 1)));
        brush.BeginAnimation(SolidColorBrush.ColorProperty, swell);
    }

    /// <summary>A hover or highlight fill that eases in like liquid (≈140 ms) and drains a little slower (≈200 ms).</summary>
    public static void Liquid(SolidColorBrush brush, Color to)
    {
        if (brush.IsFrozen) return;
        if (Reduced) { brush.BeginAnimation(SolidColorBrush.ColorProperty, null); brush.Color = to; return; }
        brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, Ms(to.A == 0 ? 200 : 140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>
    /// <see cref="Settle"/> for a card that may not have a scale of its own yet: it is given one, growing out of
    /// <paramref name="origin"/> (0..1 of its size: where it was opened from).
    /// </summary>
    public static void SettleCard(FrameworkElement card, Point origin, double openMs = 280)
    {
        card.RenderTransformOrigin = origin;
        if (card.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
            card.RenderTransform = scale = new ScaleTransform(1, 1);
        Settle(card, scale, openMs);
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
