using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// A thin ring that fills clockwise: drawn around the toolbar's download button while something downloads.
/// Water: the fill rises to each new value like liquid (≈420 ms, eased) instead of jumping, and a faint sheen of light
/// travels slowly round the filled part (a gradient turned by the render thread, so nothing is drawn again for it). Both
/// are off when Windows shows fewer animations.
/// </summary>
public sealed class ProgressRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((ProgressRing)d).Flow((double)e.OldValue, (double)e.NewValue)));

    /// <summary>What the ring draws now: follows <see cref="Value"/>, easing up to it.</summary>
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 to 1; below zero shows a short spinning arc (the size is not known).</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>The fill being drawn (for the self-test).</summary>
    internal double Shown => (double)GetValue(ShownProperty);

    private readonly RotateTransform _sheenTurn = new(0, 0.5, 0.5);

    public ProgressRing()
    {
        IsVisibleChanged += (_, _) => Sheen(IsVisible);
    }

    private void Flow(double from, double to)
    {
        // Unknown size, or the first value, or going back (a new download joined): no easing, the ring just shows it.
        if (Motion.Reduced || to < 0 || from < 0 || to < from || !IsVisible)
        {
            BeginAnimation(ShownProperty, null);
            SetValue(ShownProperty, to);
            return;
        }
        BeginAnimation(ShownProperty, new DoubleAnimation(to, Motion.Ms(420)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void Sheen(bool on)
    {
        if (on && !Motion.Reduced)
            _sheenTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, Motion.Ms(2600)) { RepeatBehavior = RepeatBehavior.Forever });
        else _sheenTurn.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 4) return;
        const double thickness = 2.2;
        var r = (size - thickness) / 2;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var track = new Pen(new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)), thickness);
        track.Freeze();
        dc.DrawEllipse(null, track, c, r, r);

        var accent = (Color)UiKit.Find("AccentColor");
        var value = Value < 0 ? Value : Shown;
        double start = -90, sweep;
        if (value < 0) { start = (Environment.TickCount64 / 4 % 360) - 90; sweep = 90; }
        else sweep = Math.Clamp(value, 0, 1) * 360;
        if (sweep <= 0.5) return;

        // The sheen: a band where the ink thins a little, turning slowly round (not frozen: the render thread turns it).
        Brush ink = new SolidColorBrush(accent);
        if (!Motion.Reduced && value >= 0)
            ink = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1), RelativeTransform = _sheenTurn,
                GradientStops =
                {
                    new GradientStop(accent, 0), new GradientStop(accent, 0.36),
                    new GradientStop(Color.FromArgb((byte)(accent.A * 0.55), accent.R, accent.G, accent.B), 0.5),
                    new GradientStop(accent, 0.64), new GradientStop(accent, 1),
                },
            };
        if (sweep >= 359.5) { dc.DrawEllipse(null, new Pen(ink, thickness), c, r, r); return; }

        Point At(double degrees) => new(c.X + r * Math.Cos(degrees * Math.PI / 180), c.Y + r * Math.Sin(degrees * Math.PI / 180));
        var arc = new StreamGeometry();
        using (var ctx = arc.Open())
        {
            ctx.BeginFigure(At(start), false, false);
            ctx.ArcTo(At(start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, true);
        }
        arc.Freeze();
        var pen = new Pen(ink, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, pen, arc);
    }
}
