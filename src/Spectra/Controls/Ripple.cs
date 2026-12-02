using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// Spectra's "water" touch: a soft ring of light spreads from the exact point you press, like a drop on still water, and
/// fades away. Put one on top of a button's content (inside its template, or over a control such as a tab header); it
/// never takes the mouse itself (it listens to the control it sits in), so clicks, drags and focus are untouched.
/// <list type="bullet">
/// <item>Cheap: each ripple is one drawn circle whose scale and opacity are animated (the render thread does the
/// work); nothing is laid out again, and the circle is removed when it has faded.</item>
/// <item>Clipped to the control's rounded corners (<see cref="CornerRadius"/>).</item>
/// <item>Off when Windows is set to show fewer animations (<see cref="Motion.Reduced"/>).</item>
/// </list>
/// </summary>
public sealed class RippleLayer : FrameworkElement
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(RippleLayer),
        new FrameworkPropertyMetadata(new CornerRadius(0), (d, _) => ((RippleLayer)d).UpdateClip()));

    /// <summary>The rounded shape the ripple stays inside (the same as the control's border).</summary>
    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>How long a ripple takes to spread and fade (the water concept: 500–700 ms).</summary>
    public static readonly TimeSpan Length = TimeSpan.FromMilliseconds(620);

    private readonly VisualCollection _drops;
    private UIElement? _host;

    public RippleLayer()
    {
        _drops = new VisualCollection(this);
        IsHitTestVisible = false;
        Focusable = false;
        SnapsToDevicePixels = false;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    /// <summary>How many ripples are on screen now (for the self-test).</summary>
    public int Count => _drops.Count;

    protected override int VisualChildrenCount => _drops.Count;
    protected override Visual GetVisualChild(int index) => _drops[index];

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateClip();
    }

    private void Attach()
    {
        Detach();
        // The control this layer belongs to: the button whose template it is in, or the nearest control around it.
        _host = TemplatedParent as UIElement ?? FindAncestor<Control>(this) as UIElement ?? VisualTreeHelper.GetParent(this) as UIElement;
        _host?.AddHandler(PreviewMouseLeftButtonDownEvent, (MouseButtonEventHandler)OnHostDown, handledEventsToo: true);
    }

    private void Detach()
    {
        _host?.RemoveHandler(PreviewMouseLeftButtonDownEvent, (MouseButtonEventHandler)OnHostDown);
        _host = null;
    }

    private void OnHostDown(object sender, MouseButtonEventArgs e)
    {
        if (Motion.Reduced || _host is null || !_host.IsEnabled || ActualWidth < 1 || ActualHeight < 1) return;
        // A press on another button inside this control (a tab's close button) is that button's, not this control's.
        if (InsideOtherButton(e.OriginalSource as DependencyObject)) return;
        Splash(e.GetPosition(this));
    }

    /// <summary>Starts one ripple at <paramref name="at"/> (in this layer's coordinates).</summary>
    public void Splash(Point at)
    {
        if (Motion.Reduced) return;
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 1 || h < 1) return;
        // Big enough to reach the farthest corner, so the whole surface is touched by the end.
        var reach = Math.Max(Math.Max(Distance(at, new Point(0, 0)), Distance(at, new Point(w, 0))),
                             Math.Max(Distance(at, new Point(0, h)), Distance(at, new Point(w, h))));

        var light = App.LightLook;
        var tint = light ? Color.FromArgb(0x16, 0, 0, 0) : Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF); // ~8.5% black / ~11% white
        var grow = new ScaleTransform(0.08, 0.08, at.X, at.Y);

        var drop = new DrawingVisual();
        using (var dc = drop.RenderOpen())
        {
            // A soft edge: the ring is a little lighter at its rim, like light caught on the crest of a wave.
            var fill = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5), GradientOrigin = new Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)(tint.A * 0.75), tint.R, tint.G, tint.B), 0),
                    new GradientStop(tint, 0.86),
                    new GradientStop(Color.FromArgb(0, tint.R, tint.G, tint.B), 1),
                },
            };
            dc.PushTransform(grow);
            dc.PushOpacity(1, FadeClock());
            dc.DrawEllipse(fill, null, at, reach, reach);
            dc.Pop();
            dc.Pop();
        }
        _drops.Add(drop);

        var spread = new DoubleAnimation(0.08, 1, Length) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        spread.Completed += (_, _) => _drops.Remove(drop);
        grow.BeginAnimation(ScaleTransform.ScaleXProperty, spread);
        grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.08, 1, Length) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>The ripple's fade: full for the first moment, then it eases away as it spreads.</summary>
    private static AnimationClock FadeClock()
    {
        var fade = new DoubleAnimationUsingKeyFrames { Duration = Length };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(Length), new KeySpline(0.3, 0, 0.4, 1)));
        return fade.CreateClock();
    }

    private bool InsideOtherButton(DependencyObject? from)
    {
        for (var d = from; d is not null && d != _host; d = UpOne(d))
            if (d is ButtonBase && d != _host) return true;
        return false;
    }

    private static DependencyObject? UpOne(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is T t) return t;
        return null;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private void UpdateClip()
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w <= 0 || h <= 0) { Clip = null; return; }
        Clip = RoundedRect(w, h, CornerRadius);
    }

    /// <summary>A rectangle with its own radius at each corner (a tab is round only at the top).</summary>
    internal static Geometry RoundedRect(double w, double h, CornerRadius r)
    {
        double Fit(double v) => Math.Max(0, Math.Min(v, Math.Min(w, h) / 2));
        double tl = Fit(r.TopLeft), tr = Fit(r.TopRight), br = Fit(r.BottomRight), bl = Fit(r.BottomLeft);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(tl, 0), true, true);
            c.LineTo(new Point(w - tr, 0), false, false);
            if (tr > 0) c.ArcTo(new Point(w, tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(w, h - br), false, false);
            if (br > 0) c.ArcTo(new Point(w - br, h), new Size(br, br), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(bl, h), false, false);
            if (bl > 0) c.ArcTo(new Point(0, h - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, false, false);
            c.LineTo(new Point(0, tl), false, false);
            if (tl > 0) c.ArcTo(new Point(tl, 0), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
    }
}
