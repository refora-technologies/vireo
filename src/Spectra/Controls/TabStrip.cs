using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Spectra.Controls;

/// <summary>
/// Lays tabs out in a row. Tabs share the width: they start wide and shrink as more are opened, down to a width where
/// the icon and some of the title still show; past that the row scrolls (the mouse wheel, and the tab being shown is
/// always brought into view), with the edge faded where more tabs wait. A tab being opened or closed grows or shrinks
/// smoothly through <see cref="PresenceProperty"/> (0 = not there, 1 = full size). The last child is the "new tab"
/// button: never squeezed, never scrolled away.
/// </summary>
public sealed class TabStrip : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(TabStrip),
        new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    /// <summary>Horizontal: tabs share the width (top and bottom). Vertical: a list, one tab per row (left and right).</summary>
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }

    public const double RowHeight = 38;

    public const double MaxTabWidth = 240;
    /// <summary>The narrowest a tab gets in a row: the icon and a few letters of the title (it scrolls past this).</summary>
    public const double MinTabWidth = 120;
    private const double Gap = 2;
    private const double Fade = 28;

    public static readonly DependencyProperty PresenceProperty = DependencyProperty.RegisterAttached(
        "Presence", typeof(double), typeof(TabStrip),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsParentMeasure | FrameworkPropertyMetadataOptions.AffectsParentArrange));

    public static double GetPresence(DependencyObject d) => (double)d.GetValue(PresenceProperty);
    public static void SetPresence(DependencyObject d, double value) => d.SetValue(PresenceProperty, value);

    /// <summary>How far the row is scrolled (0 = its start). Animated, so the row glides rather than jumps.</summary>
    public static readonly DependencyProperty ScrollOffsetProperty = DependencyProperty.Register(
        nameof(ScrollOffset), typeof(double), typeof(TabStrip), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public double ScrollOffset { get => (double)GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    private double _target, _overflow, _viewport;
    private UIElement? _keepInView;

    public TabStrip()
    {
        Background = Brushes.Transparent; // so the wheel is caught between tabs too
    }

    /// <summary>
    /// Each tab and the "+" take clicks in the title bar; the strip itself does not, so its empty space (after the last
    /// tab, and between tabs) drags the window and a double-click there maximizes it, as in Chrome.
    /// </summary>
    protected override void OnVisualChildrenChanged(DependencyObject? visualAdded, DependencyObject? visualRemoved)
    {
        base.OnVisualChildrenChanged(visualAdded, visualRemoved);
        if (visualAdded is UIElement added) System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(added, true);
    }

    private double TabWidth(double available, out double trailing)
    {
        var count = InternalChildren.Count;
        trailing = count > 0 ? InternalChildren[count - 1].DesiredSize.Width : 0;
        double weight = 0;
        for (var i = 0; i < count - 1; i++) weight += GetPresence(InternalChildren[i]);
        if (weight <= 0) return MaxTabWidth;
        var room = Math.Max(0, available - trailing - Gap * Math.Max(0, count - 2));
        return Math.Clamp(room / weight, MinTabWidth, MaxTabWidth);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Orientation == Orientation.Vertical) return MeasureVertical(availableSize);
        var count = InternalChildren.Count;
        if (count == 0) return default;
        var last = InternalChildren[count - 1];
        last.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var width = TabWidth(availableSize.Width, out var trailing);
        double used = trailing;
        for (var i = 0; i < count - 1; i++)
        {
            var child = InternalChildren[i];
            var w = width * GetPresence(child);
            child.Measure(new Size(Math.Max(0, w), availableSize.Height));
            used += w + Gap;
        }
        return new Size(Math.Min(used, double.IsInfinity(availableSize.Width) ? used : availableSize.Width), availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Orientation == Orientation.Vertical) { OpacityMask = null; return ArrangeVertical(finalSize); }
        var count = InternalChildren.Count;
        if (count == 0) return finalSize;
        var width = TabWidth(finalSize.Width, out var trailing);

        // The row's whole length, and how much of it the strip can show beside the new-tab button.
        double total = 0;
        for (var i = 0; i < count - 1; i++) total += Math.Max(0, width * GetPresence(InternalChildren[i])) + Gap;
        _viewport = Math.Max(0, finalSize.Width - trailing);
        _overflow = Math.Max(0, total - _viewport);
        if (_keepInView is { } keep) { ScrollTo(keep, width); _keepInView = null; }
        var offset = Math.Clamp(ScrollOffset, 0, _overflow);

        double x = 0;
        for (var i = 0; i < count - 1; i++)
        {
            var child = InternalChildren[i];
            var w = Math.Max(0, width * GetPresence(child));
            var left = x - offset;
            child.Arrange(new Rect(left, 0, w, finalSize.Height));
            // A tab partly past either end is cut at the end (never drawn over the new-tab button).
            var from = Math.Max(0, -left);
            var to = Math.Min(w, _viewport - left);
            child.Clip = from <= 0 && to >= w ? null : new RectangleGeometry(new Rect(from, 0, Math.Max(0, to - from), finalSize.Height));
            x += w + Gap;
        }
        // With more tabs than room, the button sits at the strip's end; otherwise right after the last tab.
        var buttonX = _overflow > 0 ? _viewport : Math.Min(x, _viewport);
        InternalChildren[count - 1].Arrange(new Rect(buttonX, 0, trailing, finalSize.Height));
        UpdateFade(offset, finalSize.Width);
        return finalSize;
    }

    /// <summary>The ends fade where more tabs are hidden (only the tab area; the new-tab button stays solid).</summary>
    private void UpdateFade(double offset, double width)
    {
        if (_overflow <= 0 || width <= 0) { OpacityMask = null; return; }
        var start = offset > 0.5 ? Fade : 0;
        var end = offset < _overflow - 0.5 ? Fade : 0;
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0), MappingMode = BrushMappingMode.RelativeToBoundingBox };
        double F(double px) => Math.Clamp(px / width, 0, 1);
        brush.GradientStops.Add(new GradientStop(start > 0 ? Colors.Transparent : Colors.Black, 0));
        brush.GradientStops.Add(new GradientStop(Colors.Black, F(start)));
        brush.GradientStops.Add(new GradientStop(Colors.Black, F(_viewport - end)));
        brush.GradientStops.Add(new GradientStop(end > 0 ? Colors.Transparent : Colors.Black, F(_viewport)));
        brush.GradientStops.Add(new GradientStop(Colors.Black, F(_viewport + 0.5)));
        brush.GradientStops.Add(new GradientStop(Colors.Black, 1));
        brush.Freeze();
        OpacityMask = brush;
    }

    /// <summary>Brings a tab fully into view (called when it becomes the one shown).</summary>
    public void KeepInView(UIElement tab)
    {
        _keepInView = tab;
        InvalidateArrange();
    }

    private void ScrollTo(UIElement tab, double width)
    {
        if (_overflow <= 0) { Glide(0); return; }
        double x = 0;
        for (var i = 0; i < InternalChildren.Count - 1; i++)
        {
            var child = InternalChildren[i];
            var w = Math.Max(0, width * GetPresence(child));
            if (child == tab)
            {
                var offset = _target;
                if (x - Fade < offset) offset = x - Fade;
                else if (x + w + Fade > offset + _viewport) offset = x + w + Fade - _viewport;
                Glide(offset);
                return;
            }
            x += w + Gap;
        }
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (Orientation == Orientation.Vertical || _overflow <= 0) return;
        Glide(_target - e.Delta * 0.6);
        e.Handled = true;
    }

    /// <summary>Scrolls to an offset on a short ease (no bounce), from wherever the row is now.</summary>
    private void Glide(double offset)
    {
        _target = Math.Clamp(offset, 0, _overflow);
        if (Math.Abs(_target - ScrollOffset) < 0.5) { BeginAnimation(ScrollOffsetProperty, null); ScrollOffset = _target; return; }
        var a = new DoubleAnimation(ScrollOffset, _target, new Duration(TimeSpan.FromMilliseconds(260)))
        { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 } };
        a.Completed += (_, _) => { BeginAnimation(ScrollOffsetProperty, null); ScrollOffset = _target; };
        BeginAnimation(ScrollOffsetProperty, a, HandoffBehavior.SnapshotAndReplace);
    }

    // ---- Vertical list: every tab is a full-width row; a tab opening or closing grows or shrinks its row. ----

    private Size MeasureVertical(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 220 : available.Width;
        double y = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var isTrailing = i == InternalChildren.Count - 1;
            var h = isTrailing ? RowHeight : RowHeight * GetPresence(child);
            child.Measure(new Size(width, Math.Max(0, h)));
            y += Math.Max(0, h);
        }
        return new Size(width, y);
    }

    private Size ArrangeVertical(Size finalSize)
    {
        double y = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var isTrailing = i == InternalChildren.Count - 1;
            var h = Math.Max(0, isTrailing ? RowHeight : RowHeight * GetPresence(child));
            child.Clip = null;
            child.Arrange(new Rect(0, y, finalSize.Width, h));
            y += h;
        }
        return finalSize;
    }
}
