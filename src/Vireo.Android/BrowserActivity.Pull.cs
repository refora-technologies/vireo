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
/// Signal's way (no spinning circle): a 2 dp line grows from the middle of the page's top edge as you pull, with a small
/// label that follows the finger; full width means "release"; letting go hands over to the bar's own loading line.
/// </summary>
public sealed partial class BrowserActivity
{
    private PullIndicator? _pull;
    private bool _pulling;
    private float _pullStartY, _pullAmount;

    private PullIndicator Pull()
    {
        if (_pull is not null) return _pull;
        _pull = new PullIndicator(this) { Visibility = ViewStates.Gone };
        _pageFrame.AddView(_pull, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 72), GravityFlags.Top));
        return _pull;
    }

    private float PullNeeded => Ui.Dp(this, 96);

    /// <summary>Called by the page view when it is dragged past its top.</summary>
    internal void PageOverscrolledTop(PageView view, float fingerY)
    {
        if (_pulling || view != _active?.View || _editing) return;
        _pulling = true;
        _pullStartY = fingerY;
        _pullAmount = 0;
        var p = Pull();
        p.Animate()!.Cancel();
        p.Alpha = 1;
        p.Set(0, false);
        p.Visibility = ViewStates.Visible;
        p.BringToFront();
    }

    internal void PageTouched(MotionEvent ev)
    {
        if (!_pulling || _pull is not { } p) return;
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Move:
                _pullAmount = Math.Max(0, ev.RawY - _pullStartY);
                var ready = _pullAmount >= PullNeeded;
                if (ready && !p.Ready) p.PerformHapticFeedback(FeedbackConstants.ContextClick);
                p.Set(Math.Min(1, _pullAmount / PullNeeded), ready, Math.Min(_pullAmount * 0.25f, Ui.Dp(this, 20)));
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _pulling = false;
                if (ev.ActionMasked == MotionEventActions.Up && _pullAmount >= PullNeeded && _active?.View is { } v)
                {
                    // Handed over: the line folds up and the bar's loading line takes it from here.
                    p.Leave(reloading: true);
                    v.Reload();
                }
                else p.Leave(reloading: false);
                break;
        }
    }

    /// <summary>The page finished loading: nothing of the pull is left on screen.</summary>
    private void EndPull() { if (!_pulling) _pull?.Gone(); }
}

/// <summary>
/// The pull-to-reload mark: a 2 dp line on the page's top edge that grows from the middle with the pull, and a small
/// label in mono ("Pull to reload", then "Release to reload") on the bar's colour, following the finger a little.
/// </summary>
public sealed class PullIndicator : View
{
    private readonly Android.Graphics.Paint _line = new(Android.Graphics.PaintFlags.AntiAlias);
    private readonly Android.Graphics.Paint _chip = new(Android.Graphics.PaintFlags.AntiAlias);
    private readonly Android.Graphics.Paint _text = new(Android.Graphics.PaintFlags.AntiAlias);
    private float _p, _drop;
    public bool Ready { get; private set; }

    public PullIndicator(Context c) : base(c)
    {
        Clickable = false;
        _text.SetTypeface(Ui.MonoMedium(c));
        _text.TextSize = Android.Util.TypedValue.ApplyDimension(Android.Util.ComplexUnitType.Sp, 12, c.Resources!.DisplayMetrics);
        _text.TextAlign = Android.Graphics.Paint.Align.Center;
    }

    public void Set(float progress, bool ready, float drop = 0)
    {
        _p = progress; Ready = ready; _drop = drop;
        Invalidate();
    }

    /// <summary>Let go: the line runs out to the edges and fades (reloading), or draws back into the middle (not far enough).</summary>
    public void Leave(bool reloading)
    {
        var from = _p;
        var a = Android.Animation.ValueAnimator.OfFloat(0, 1)!;
        a.SetDuration(Spring.Fast.Ms);
        a.SetInterpolator(Spring.Fast);
        a.Update += (_, e) =>
        {
            var t = (float)e.Animation.AnimatedValue!;
            if (reloading) { _p = 1; Alpha = 1 - t; }
            else { _p = from * (1 - t); Alpha = 1 - t * 0.6f; }
            _drop *= 0.8f;
            Invalidate();
        };
        a.AnimationEnd += (_, _) => Gone();
        a.Start();
    }

    public void Gone() { Visibility = ViewStates.Gone; Alpha = 1; _p = 0; }

    protected override void OnDraw(Android.Graphics.Canvas canvas)
    {
        var c = Context!;
        float w = Width, line = Ui.Dp(c, 2);
        // The line: muted while pulling, the text colour once far enough.
        _line.Color = Ready ? Ui.Text : Ui.Muted;
        var half = w * _p / 2;
        canvas.DrawRect(w / 2 - half, 0, w / 2 + half, line, _line);
        // The label, fading in with the pull.
        var label = Ready ? "Release to reload" : "Pull to reload";
        var tw = _text.MeasureText(label);
        float padX = Ui.Dp(c, 12), h = Ui.Dp(c, 28);
        var top = Ui.Dp(c, 10) + _drop;
        var alpha = (int)(255 * Math.Clamp((_p - 0.15f) / 0.5f, 0, 1));
        _chip.Color = Ui.Surface;
        _chip.Alpha = alpha;
        canvas.DrawRoundRect(w / 2 - tw / 2 - padX, top, w / 2 + tw / 2 + padX, top + h, h / 2, h / 2, _chip);
        _text.Color = Ready ? Ui.Text : Ui.Muted;
        _text.Alpha = alpha;
        var fm = _text.GetFontMetrics()!;
        canvas.DrawText(label, w / 2, top + h / 2 - (fm.Ascent + fm.Descent) / 2, _text);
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
