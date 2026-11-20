using Android.Content;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AWebView = Android.Webkit.WebView;

namespace Vireo.Mobile;

/// <summary>
/// Pull down at the top of a page to load it again. The pull starts only when the page itself reports that it has been
/// scrolled past its top (the same report that draws Android's stretch at the edge), so dragging down inside a box that
/// scrolls on its own (a map, a chat, a code block) never reloads the page by mistake, and a page that says "no
/// overscroll" in its style is left alone, as other browsers do.
/// </summary>
public sealed partial class BrowserActivity
{
    private ImageView? _pullCircle;
    private bool _pulling, _pullSpinning;
    private float _pullStartY, _pullAmount;

    private ImageView PullCircle()
    {
        if (_pullCircle is not null) return _pullCircle;
        var c = _pullCircle = new ImageView(this) { Visibility = ViewStates.Gone, Elevation = Ui.Dp(this, 6) };
        c.SetScaleType(ImageView.ScaleType.Center);
        c.SetImageDrawable(Ui.Glyph(this, Icons.Reload, Ui.Accent, 20, stroke: 2.4f));
        c.SetBackgroundDrawable(Ui.Round(this, Ui.Card2, 21, Ui.AccentLine));
        _pageFrame.AddView(c, new FrameLayout.LayoutParams(Ui.Dp(this, 42), Ui.Dp(this, 42), GravityFlags.Top | GravityFlags.CenterHorizontal));
        return c;
    }

    private float PullNeeded => Ui.Dp(this, 84);

    /// <summary>Called by the page view when it is dragged past its top.</summary>
    internal void PageOverscrolledTop(PageView view, float fingerY)
    {
        if (_pulling || _pullSpinning || view != _active?.View || _editing) return;
        _pulling = true;
        _pullStartY = fingerY;
        _pullAmount = 0;
        var c = PullCircle();
        c.Visibility = ViewStates.Visible;
        c.BringToFront();
        c.Alpha = 0;
        c.TranslationY = -Ui.Dp(this, 42);
        c.Rotation = 0;
    }

    internal void PageTouched(MotionEvent ev)
    {
        if (!_pulling || _pullCircle is not { } c) return;
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Move:
                // Resistance: the circle follows the finger at half speed and slows to a stop near the end.
                _pullAmount = Math.Max(0, ev.RawY - _pullStartY);
                var shown = Math.Min(_pullAmount * 0.5f, PullNeeded * 0.85f);
                c.TranslationY = -Ui.Dp(this, 42) + shown + Ui.Dp(this, 14);
                c.Alpha = Math.Min(1, _pullAmount / (PullNeeded * 0.6f));
                c.Rotation = _pullAmount * 0.9f;
                var ready = _pullAmount >= PullNeeded;
                c.ScaleX = c.ScaleY = ready ? 1.08f : 0.9f + 0.1f * Math.Min(1, _pullAmount / PullNeeded);
                if (ready && c.Tag is null) { c.Tag = "ready"; c.PerformHapticFeedback(FeedbackConstants.ContextClick); }
                else if (!ready) c.Tag = null;
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _pulling = false;
                c.Tag = null;
                if (ev.ActionMasked == MotionEventActions.Up && _pullAmount >= PullNeeded && _active?.View is { } v)
                {
                    _pullSpinning = true;
                    c.Animate()!.TranslationY(Ui.Dp(this, 18)).ScaleX(1).ScaleY(1).SetDuration(140).Start();
                    var spin = new Android.Views.Animations.RotateAnimation(0, 360, Dimension.RelativeToSelf, 0.5f, Dimension.RelativeToSelf, 0.5f)
                    { Duration = 700, RepeatCount = Android.Views.Animations.Animation.Infinite, Interpolator = new LinearInterpolator() };
                    c.StartAnimation(spin);
                    v.Reload();
                    // However the page goes, the circle never stays for long.
                    _root.PostDelayed(EndPull, 8000);
                }
                else HidePullCircle();
                break;
        }
    }

    /// <summary>The page finished loading (or the time ran out): the circle goes.</summary>
    private void EndPull()
    {
        if (!_pullSpinning) return;
        _pullSpinning = false;
        HidePullCircle();
    }

    private void HidePullCircle()
    {
        if (_pullCircle is not { } c) return;
        c.Animate()!.TranslationY(-Ui.Dp(this, 42)).Alpha(0).SetDuration(180).SetInterpolator(new AccelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(() => { c.ClearAnimation(); c.Visibility = ViewStates.Gone; })).Start();
    }
}

/// <summary>A page view that tells Vireo when it is dragged past its top (for pull-to-refresh).</summary>
public sealed class PageView : AWebView
{
    private readonly BrowserActivity _owner;
    private float _fingerY;
    private bool _down;

    public PageView(BrowserActivity owner) : base(owner)
    {
        _owner = owner;
        Touch += (_, e) =>
        {
            var ev = e.Event!;
            if (ev.ActionMasked == MotionEventActions.Down) _down = true;
            _fingerY = ev.RawY;
            _owner.PageTouched(ev);
            if (ev.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel) _down = false;
            e.Handled = false; // the page gets every touch as before
        };
    }

    protected override bool OverScrollBy(int deltaX, int deltaY, int scrollX, int scrollY, int scrollRangeX, int scrollRangeY, int maxOverScrollX, int maxOverScrollY, bool isTouchEvent)
    {
        // Pulled down (not flung) past the top of the page itself.
        if (_down && deltaY < 0 && scrollY <= 0) _owner.PageOverscrolledTop(this, _fingerY);
        return base.OverScrollBy(deltaX, deltaY, scrollX, scrollY, scrollRangeX, scrollRangeY, maxOverScrollX, maxOverScrollY, isTouchEvent);
    }
}
