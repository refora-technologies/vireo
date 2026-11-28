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
/// How it looks: the page itself comes down with the finger (stretching like a rubber band), and in the gap above it
/// Vireo's mark grows in, a ring drawing round it as you pull. When the ring closes the mark swells once (with a tick):
/// let go and the page springs back up while it reloads, the bar's own loading line taking over.
/// </summary>
public sealed partial class BrowserActivity
{
    private PullMark? _pull;
    private bool _pulling;
    private float _pullStartY, _pullAmount;

    private PullMark Pull()
    {
        if (_pull is not null) return _pull;
        _pull = new PullMark(this) { Visibility = ViewStates.Gone };
        // Under the page: the page slides down to show it.
        _pageFrame.AddView(_pull, 0, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 120), GravityFlags.Top));
        return _pull;
    }

    /// <summary>How far the page comes down at most, and how far it must come for a reload.</summary>
    private float PullRoom => Ui.Dp(this, 112);
    private float PullNeeded => Ui.Dp(this, 76);

    /// <summary>Rubber band: the page follows the finger less and less, and never further than the room there is.</summary>
    private float Stretch(float finger) => PullRoom * (1 - (float)Math.Exp(-finger / (PullRoom * 1.6f)));

    /// <summary>Called by the page view when it is dragged past its top.</summary>
    internal void PageOverscrolledTop(PageView view, float fingerY)
    {
        if (_pulling || view != _active?.View || _editing) return;
        _pulling = true;
        _pullStartY = fingerY;
        _pullAmount = 0;
        var p = Pull();
        p.Reset();
        p.Visibility = ViewStates.Visible;
        _webHost.Animate()!.Cancel();
    }

    internal void PageTouched(MotionEvent ev)
    {
        if (!_pulling || _pull is not { } p) return;
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Move:
                _pullAmount = Math.Max(0, ev.RawY - _pullStartY);
                var gap = Stretch(_pullAmount);
                _webHost.TranslationY = gap;
                var ready = gap >= PullNeeded;
                if (ready && !p.Ready) p.PerformHapticFeedback(FeedbackConstants.ContextClick);
                p.Set(gap, Math.Min(1, gap / PullNeeded), ready);
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _pulling = false;
                var go = ev.ActionMasked == MotionEventActions.Up && p.Ready && _active?.View is not null;
                if (go) _active!.View!.Reload();
                p.Leave(go);
                // The page springs back up (no bounce), covering the mark as it goes.
                _webHost.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default)
                    .WithEndAction(new Java.Lang.Runnable(p.Gone)).Start();
                break;
        }
    }

    /// <summary>The page finished loading: nothing of the pull is left on screen.</summary>
    private void EndPull() { if (!_pulling && _webHost.TranslationY == 0) _pull?.Gone(); }
}

/// <summary>
/// What the pull shows above the page: Vireo's mark, growing in with the pull, and a ring drawing round it (muted, then
/// the text colour once it closes). Ready: the ring is whole and the mark swells a little. Letting go to reload: the
/// ring turns teal (Vireo working) and the page comes back over it.
/// </summary>
public sealed class PullMark : View
{
    private readonly Android.Graphics.Paint _ring = new(Android.Graphics.PaintFlags.AntiAlias);
    private readonly VireoMark _mark = new();
    private float _gap, _p, _pop = 1, _fade = 1;
    private bool _going;
    private Android.Animation.ValueAnimator? _anim;
    public bool Ready { get; private set; }

    public PullMark(Context c) : base(c)
    {
        _ring.SetStyle(Android.Graphics.Paint.Style.Stroke);
        _ring.StrokeWidth = Ui.Dp(c, 2.5f);
        _ring.StrokeCap = Android.Graphics.Paint.Cap.Round;
    }

    public void Reset() { _anim?.Cancel(); _gap = 0; _p = 0; _pop = 1; _fade = 1; _going = false; Ready = false; Invalidate(); }

    public void Set(float gap, float progress, bool ready)
    {
        if (ready && !Ready) Pop();
        if (!ready && Ready) _pop = 1;
        _gap = gap; _p = progress; Ready = ready;
        Invalidate();
    }

    /// <summary>The ring closing: the mark swells 12% and settles back (one smooth swell, no bounce).</summary>
    private void Pop()
    {
        _anim?.Cancel();
        _anim = Android.Animation.ValueAnimator.OfFloat(0, 1)!;
        _anim.SetDuration(Spring.Default.Ms);
        _anim.Update += (_, e) => { var t = (float)e.Animation.AnimatedValue!; _pop = 1 + 0.12f * (float)Math.Sin(Math.PI * t); Invalidate(); };
        _anim.Start();
    }

    /// <summary>Let go: reloading (the ring turns teal and stays until the page covers it), or not far enough (it fades).</summary>
    public void Leave(bool reloading)
    {
        _going = reloading;
        _anim?.Cancel();
        _pop = 1;
        _anim = Android.Animation.ValueAnimator.OfFloat(1, 0)!;
        _anim.SetDuration(Spring.Default.Ms);
        _anim.SetInterpolator(Spring.Default);
        _anim.Update += (_, e) => { _fade = (float)e.Animation.AnimatedValue!; Invalidate(); };
        _anim.Start();
    }

    /// <summary>Follows the page while it springs back up.</summary>
    public void Follow(float gap) { _gap = gap; Invalidate(); }

    public void Gone() { Visibility = ViewStates.Gone; Reset(); }

    protected override void OnDraw(Android.Graphics.Canvas canvas)
    {
        var c = Context!;
        // The mark sits in the middle of the gap above the page, and goes back up with it.
        var page = ((View)Parent!).FindViewWithTag("webhost")?.TranslationY ?? _gap;
        var shown = Math.Min(page, Height);
        if (shown <= 1) return;
        float cx = Width / 2f, cy = shown / 2f;
        var size = Ui.Dp(c, 32) * (0.55f + 0.45f * _p) * _pop;
        var alpha = Math.Clamp(_p * 1.4f, 0, 1) * (_going ? 1 : _fade);
        _mark.SetBounds((int)(cx - size / 2), (int)(cy - size / 2), (int)(cx + size / 2), (int)(cy + size / 2));
        _mark.Alpha = (int)(255 * alpha);
        _mark.Draw(canvas);
        // The ring, a little outside the mark, drawn from the top clockwise.
        var r = Ui.Dp(c, 23) * (0.6f + 0.4f * _p) * _pop;
        _ring.Color = _going ? Ui.Sig : Ready ? Ui.Text : Ui.Muted;
        _ring.Alpha = (int)(255 * alpha);
        canvas.DrawArc(cx - r, cy - r, cx + r, cy + r, -90, 360 * Math.Min(1, _p), false, _ring);
        if (_going || _fade < 1) PostInvalidateOnAnimation(); // keep up with the page while it returns
    }
}

/// <summary>Vireo's mark (assets vireo-mark.svg): the round teal badge with the bird in Vireo's dark ink.</summary>
public sealed class VireoMark : Android.Graphics.Drawables.Drawable
{
    private static readonly Android.Graphics.Path s_body = Bird("M12 36C15 25 25 18 37 19.5C41 14.5 48 12.5 54 14.5C50.5 17.5 49 20.5 49 24C49 37 39 47 25 47C19 47 14 43 12 36Z M13 37L6.5 47.5L19 44Z");
    private static readonly Android.Graphics.Path s_wing = Bird("M22 37C27 29.5 36 27.5 43 29.5C40 38 32 43 22 37Z");
    private static readonly Android.Graphics.Shader s_badge = new Android.Graphics.LinearGradient(0, 0, 64, 64,
        Android.Graphics.Color.ParseColor("#6FF0D2"), Android.Graphics.Color.ParseColor("#23B894"), Android.Graphics.Shader.TileMode.Clamp!);
    private readonly Android.Graphics.Paint _paint = new(Android.Graphics.PaintFlags.AntiAlias);
    private int _alpha = 255;

    /// <summary>The bird's paths on the badge's 64 box (placed as in the SVG: centred, at 84%).</summary>
    private static Android.Graphics.Path Bird(string d)
    {
        var p = AndroidX.Core.Graphics.PathParser.CreatePathFromPathData(d) ?? new Android.Graphics.Path();
        var m = new Android.Graphics.Matrix();
        m.SetTranslate(-30.25f, -30f);
        m.PostScale(0.84f, 0.84f);
        m.PostTranslate(32, 32);
        p.Transform(m);
        return p;
    }

    public override void Draw(Android.Graphics.Canvas canvas)
    {
        var b = Bounds;
        if (b.Width() <= 0) return;
        canvas.Save();
        canvas.Translate(b.Left, b.Top);
        var k = b.Width() / 64f;
        canvas.Scale(k, k);
        _paint.SetShader(s_badge);
        _paint.Alpha = _alpha;
        canvas.DrawCircle(32, 32, 30.5f, _paint);
        _paint.SetShader(null);
        _paint.Color = Android.Graphics.Color.ParseColor("#04241D");
        _paint.Alpha = _alpha;
        canvas.DrawPath(s_body, _paint);
        _paint.Color = Android.Graphics.Color.ParseColor("#3DDBB9");
        _paint.Alpha = _alpha;
        canvas.DrawPath(s_wing, _paint);
        canvas.DrawCircle(32 + (44 - 30.25f) * 0.84f, 32 + (21 - 30f) * 0.84f, 2.3f * 0.84f, _paint);
        canvas.Restore();
    }

    public new int Alpha { get => _alpha; set { _alpha = Math.Clamp(value, 0, 255); InvalidateSelf(); } }
    public override void SetAlpha(int alpha) => Alpha = alpha;
    public override void SetColorFilter(Android.Graphics.ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);
    [Obsolete("Required by Drawable")] public override int Opacity => (int)Android.Graphics.Format.Translucent;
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
