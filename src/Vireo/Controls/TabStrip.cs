using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

using Vireo.Services;

namespace Vireo.Controls;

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
    private const double Gap = 0; // tabs sit side by side, a thin line between them (as in File Explorer)
    /// <summary>The curved feet of the shown tab where it meets the toolbar.</summary>
    private const double Foot = 8;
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
    private UIElement? _keepInView, _follow;
    private DoubleAnimation? _glide;

    public TabStrip()
    {
        Background = Brushes.Transparent; // so the wheel is caught between tabs too
        LayoutUpdated += (_, _) => UpdatePill();
    }

    // ---- The shown tab's pill: drawn by the strip, so it glides from tab to tab like a drop of water (its leading edge
    // goes first and the trailing one follows) instead of one tab going dark and another lighting up. ----

    private const double PillMs = 300;
    private Rect _pill = Rect.Empty, _pillFrom = Rect.Empty, _pillTarget = Rect.Empty;
    private TabHeader? _pillOwner;
    private DateTime _pillStart;
    private bool _pillMoving;
    private SolidColorBrush? _pillBrush;

    private void UpdatePill()
    {
        TabHeader? active = null;
        for (var i = 0; i < InternalChildren.Count; i++)
            if (InternalChildren[i] is TabHeader { IsActive: true, Visibility: Visibility.Visible } h) { active = h; break; }
        if (active is null || active.ActualWidth <= 0)
        {
            if (!_pill.IsEmpty) { _pill = _pillTarget = Rect.Empty; _pillOwner = null; InvalidateVisual(); }
            return;
        }
        Rect target;
        try { target = new Rect(active.TranslatePoint(new Point(0, 0), this), active.RenderSize); }
        catch (InvalidOperationException) { return; }
        if (Orientation == Orientation.Horizontal && _viewport > 0)
        {
            // Never under the new-tab button, nor past the strip's start.
            var left = Math.Max(0, target.Left);
            var right = Math.Min(_viewport, target.Right);
            target = right > left ? new Rect(left, target.Top, right - left, target.Height) : Rect.Empty;
        }
        var color = active.PillColor;
        if (_pillBrush is null || _pillBrush.Color != color) { _pillBrush = new SolidColorBrush(color); _pillBrush.Freeze(); InvalidateVisual(); }
        if (target == _pillTarget && active == _pillOwner) return;
        var switched = active != _pillOwner && _pillOwner is not null && !_pill.IsEmpty && !target.IsEmpty;
        _pillOwner = active;
        _pillTarget = target;
        if (switched && !Motion.Reduced)
        {
            _pillFrom = _pill;
            _pillStart = DateTime.UtcNow;
            if (!_pillMoving) { _pillMoving = true; CompositionTarget.Rendering += OnPillFrame; }
        }
        else if (!_pillMoving) { _pill = target; InvalidateVisual(); }
    }

    private void OnPillFrame(object? sender, EventArgs e)
    {
        var t = Math.Min(1, (DateTime.UtcNow - _pillStart).TotalMilliseconds / PillMs);
        static double Ease(double x) => 1 - Math.Pow(1 - Math.Clamp(x, 0, 1), 3);
        var lead = Ease(t / 0.7);  // the edge in the direction of travel arrives first...
        var trail = Ease(t);       // ...the other follows, so the pill stretches and settles
        var to = _pillTarget;
        if (to.IsEmpty || _pillFrom.IsEmpty) { _pill = to; t = 1; }
        else if (Orientation == Orientation.Horizontal)
        {
            var forward = to.Left >= _pillFrom.Left;
            var l = Lerp(_pillFrom.Left, to.Left, forward ? trail : lead);
            var r = Lerp(_pillFrom.Right, to.Right, forward ? lead : trail);
            _pill = new Rect(l, Lerp(_pillFrom.Top, to.Top, trail), Math.Max(0, r - l), Lerp(_pillFrom.Height, to.Height, trail));
        }
        else
        {
            var down = to.Top >= _pillFrom.Top;
            var top = Lerp(_pillFrom.Top, to.Top, down ? trail : lead);
            var bottom = Lerp(_pillFrom.Bottom, to.Bottom, down ? lead : trail);
            _pill = new Rect(Lerp(_pillFrom.Left, to.Left, trail), top, Lerp(_pillFrom.Width, to.Width, trail), Math.Max(0, bottom - top));
        }
        InvalidateVisual();
        if (t >= 1) { _pillMoving = false; CompositionTarget.Rendering -= OnPillFrame; _pill = _pillTarget; }
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (Orientation == Orientation.Horizontal) DrawLines(dc);
        if (_pill.IsEmpty || _pillBrush is null || _pillOwner is null) return;
        var joined = _pillOwner.InTopRow && Orientation == Orientation.Horizontal;
        dc.DrawGeometry(_pillBrush, null, joined ? WithFeet(_pill, _pillOwner.PillCorners) : Rounded(_pill, _pillOwner.PillCorners));
    }

    /// <summary>
    /// File Explorer's tab row: a short thin line between two tabs, left out beside the shown tab and the one under the mouse
    /// (they have their own shape).
    /// </summary>
    private void DrawLines(DrawingContext dc)
    {
        if (TryFindResource("Line2Color") is not Color color) return;
        Pen? pen = null;
        TabHeader? before = null;
        for (var i = 0; i < InternalChildren.Count - 1; i++)
        {
            if (InternalChildren[i] is not TabHeader { Visibility: Visibility.Visible, InTopRow: true } h || GetPresence(h) < 0.6) { before = null; continue; }
            if (before is not null && !before.IsActive && !before.IsHovered && !h.IsActive && !h.IsHovered)
            {
                Point at;
                try { at = h.TranslatePoint(new Point(0, 0), this); } catch (InvalidOperationException) { before = h; continue; }
                var x = Math.Round(at.X) + 0.5;
                if (x > 1 && x < _viewport - 1)
                {
                    pen ??= Frozen(new Pen(new SolidColorBrush(color), 1));
                    var mid = at.Y + h.ActualHeight / 2;
                    dc.DrawLine(pen, new Point(x, mid - 8), new Point(x, mid + 8));
                }
            }
            before = h;
        }
    }

    private static Pen Frozen(Pen p) { p.Freeze(); return p; }

    /// <summary>The shown tab in the top row: rounded at the top, and its feet curve out into the toolbar below.</summary>
    private static Geometry WithFeet(Rect r, CornerRadius c)
    {
        double Fit(double v) => Math.Max(0, Math.Min(v, Math.Min(r.Width, r.Height) / 2));
        double tl = Fit(c.TopLeft), tr = Fit(c.TopRight), f = Math.Min(Foot, r.Height / 2);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.Left - f, r.Bottom), true, true);
            ctx.ArcTo(new Point(r.Left, r.Bottom - f), new Size(f, f), 0, false, SweepDirection.Counterclockwise, false, false);
            ctx.LineTo(new Point(r.Left, r.Top + tl), false, false);
            if (tl > 0) ctx.ArcTo(new Point(r.Left + tl, r.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Right - tr, r.Top), false, false);
            if (tr > 0) ctx.ArcTo(new Point(r.Right, r.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Right, r.Bottom - f), false, false);
            ctx.ArcTo(new Point(r.Right + f, r.Bottom), new Size(f, f), 0, false, SweepDirection.Counterclockwise, false, false);
        }
        g.Freeze();
        return g;
    }

    /// <summary>A rectangle with its own radius at each corner (the shown tab is square where it joins the toolbar).</summary>
    private static Geometry Rounded(Rect r, CornerRadius c)
    {
        double Fit(double v) => Math.Max(0, Math.Min(v, Math.Min(r.Width, r.Height) / 2));
        double tl = Fit(c.TopLeft), tr = Fit(c.TopRight), br = Fit(c.BottomRight), bl = Fit(c.BottomLeft);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.Left + tl, r.Top), true, true);
            ctx.LineTo(new Point(r.Right - tr, r.Top), false, false);
            if (tr > 0) ctx.ArcTo(new Point(r.Right, r.Top + tr), new Size(tr, tr), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Right, r.Bottom - br), false, false);
            if (br > 0) ctx.ArcTo(new Point(r.Right - br, r.Bottom), new Size(br, br), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Left + bl, r.Bottom), false, false);
            if (bl > 0) ctx.ArcTo(new Point(r.Left, r.Bottom - bl), new Size(bl, bl), 0, false, SweepDirection.Clockwise, false, false);
            ctx.LineTo(new Point(r.Left, r.Top + tl), false, false);
            if (tl > 0) ctx.ArcTo(new Point(r.Left + tl, r.Top), new Size(tl, tl), 0, false, SweepDirection.Clockwise, false, false);
        }
        g.Freeze();
        return g;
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
        if (_keepInView is { } keep) { ScrollTo(keep, width); _keepInView = null; _follow = GetPresence(keep) < 1 ? keep : null; }
        else if (_follow is { } growing)
        {
            // A new tab grows in from nothing: the row keeps it in view as it grows (once, at its start, it was too
            // narrow to scroll for), so it never ends half under the new-tab button.
            if (GetPresence(growing) >= 1 || !InternalChildren.Contains(growing)) _follow = null;
            ScrollTo(growing, width, glide: false);
        }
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
        InvalidateVisual(); // the lines between tabs follow them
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

    /// <summary>How much of the row shows beside the new-tab button (for the self-test).</summary>
    internal double Viewport => _viewport;

    /// <summary>Brings a tab fully into view (called when it becomes the one shown).</summary>
    public void KeepInView(UIElement tab)
    {
        _keepInView = tab;
        InvalidateArrange();
    }

    private void ScrollTo(UIElement tab, double width, bool glide = true)
    {
        if (_overflow <= 0) { if (glide) Glide(0); return; }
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
                if (glide) Glide(offset);
                else if (Math.Clamp(offset, 0, _overflow) > _target + 0.5)
                {
                    // Following a growing tab, never back: still gliding to it, the glide is aimed further; otherwise the
                    // row moves with it frame by frame (its growth is the motion).
                    if (_glide is not null) Glide(offset);
                    else { _target = Math.Clamp(offset, 0, _overflow); ScrollOffset = _target; }
                }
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
        if (Math.Abs(_target - ScrollOffset) < 0.5) { _glide = null; BeginAnimation(ScrollOffsetProperty, null); ScrollOffset = _target; return; }
        var a = new DoubleAnimation(ScrollOffset, _target, new Duration(TimeSpan.FromMilliseconds(260)))
        { EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 6 } };
        a.Completed += (_, _) =>
        {
            if (_glide != a) return; // a later glide took over
            _glide = null;
            BeginAnimation(ScrollOffsetProperty, null);
            ScrollOffset = _target;
        };
        _glide = a;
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
