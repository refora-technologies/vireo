using Android.Content;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using AWebView = Android.Webkit.WebView;

namespace Spectra.Mobile;

/// <summary>
/// Pull down at the top of a page to load it again. The pull starts only when the page itself reports that it has been
/// scrolled past its top (the same report that draws Android's stretch at the edge), so dragging down inside a box that
/// scrolls on its own (a map, a chat, a code block) never reloads the page by mistake, and a page that says "no
/// overscroll" in its style is left alone, as other browsers do.
/// How it looks: a drop of Spectra's teal ink is drawn out of the top edge as the page comes down (see DropView).
/// </summary>
public sealed partial class BrowserActivity
{
    private DropView? _drop;
    private bool _pulling;
    private float _pullStartY;

    private DropView Drop()
    {
        if (_drop is not null) return _drop;
        _drop = new DropView(this, _webHost) { Visibility = ViewStates.Gone };
        // Over the page: the drop hangs in the gap above it, and its loading line runs along the page's top edge.
        _pageFrame.AddView(_drop, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 220), GravityFlags.Top));
        return _drop;
    }

    /// <summary>While the drop's line shows a reload, the bar's own line keeps out of the way.</summary>
    private bool DropShowsLoading => _drop?.ShowsLoading == true;

    /// <summary>Called by the page view when it is dragged past its top.</summary>
    internal void PageOverscrolledTop(PageView view, float fingerY)
    {
        if (_pulling || view != _active?.View || _editing || _drop?.Busy == true) return;
        _pulling = true;
        _pullStartY = fingerY;
        var d = Drop();
        d.BringToFront();
        d.Start();
    }

    internal void PageTouched(MotionEvent ev)
    {
        if (!_pulling || _drop is not { } d) return;
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Move:
                d.Move((ev.RawY - _pullStartY) / Resources!.DisplayMetrics!.Density);
                break;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _pulling = false;
                if (d.Release(ev.ActionMasked == MotionEventActions.Up) && _active?.View is { } v)
                {
                    v.Reload();
                    UpdateMeter();
                }
                break;
        }
    }

    /// <summary>The page finished loading: the drop's line completes.</summary>
    private void EndPull() => _drop?.Loaded();

    private void PullProgress(int progress) => _drop?.Progress(progress);
}

/// <summary>
/// Pull to reload as a drop of ink (flat, vector, no shading): one teal shape and a flat highlight.
/// <list type="bullet">
/// <item>Pull: the top edge gives way and the ink is drawn out of it, a wide base, a neck, the drop. The drop hangs on a
/// spring (it lags behind the finger and catches up) and stretches with its speed; the neck thins as the pull grows.</item>
/// <item>Snap (far enough): the neck breaks; a small droplet pops out of the break and falls back in; what is left at the
/// top springs back into the edge; the drop squashes and wobbles round. A tick.</item>
/// <item>Let go: the drop is pulled up as if on elastic, stretching as it speeds, and splats on the top edge; two tiny
/// droplets fly off. The splat spreads into the loading line (a flat capsule) that grows to both edges with the page's
/// real progress, turns white once when done, and goes.</item>
/// <item>Let go too early: the neck holds and the drop is pulled back into the edge.</item>
/// </list>
/// Everything is in dp; the page itself is moved through its holder's translation (a transform only, no layout).
/// </summary>
public sealed class DropView : View
{
    private enum Phase { Idle, Pull, Free, Rise, Splat, Load, Done, Retract }

    private static readonly Android.Graphics.Color Teal = Android.Graphics.Color.ParseColor("#3DDBB9");
    private static readonly Android.Graphics.Color Light = Android.Graphics.Color.ParseColor("#B4F6E5");
    private const float Room = 130, Need = 72;

    private readonly View _page;
    private readonly float _d;
    private readonly Android.Graphics.Paint _ink = new(Android.Graphics.PaintFlags.AntiAlias);
    private readonly Android.Graphics.Paint _hi = new(Android.Graphics.PaintFlags.AntiAlias);
    private readonly Android.Graphics.Path _path = new();
    private readonly Android.Graphics.RectF _rect = new();

    private Phase _phase;
    private float _finger, _gap, _pageY, _y, _v, _wob, _wobV, _resH, _resV, _r = 12, _load, _clock, _splatAt, _doneAt = -1, _loadAt;
    private (float Y, float V, float R)? _sat;
    private readonly List<(float X, float Y, float Vx, float Vy, float R)> _spl = [];
    private long _lastNs;

    public DropView(Context c, View page) : base(c)
    {
        _page = page;
        _d = c.Resources!.DisplayMetrics!.Density;
        Clickable = false;
        Focusable = false;
        ImportantForAccessibility = ImportantForAccessibility.No;
        _hi.Color = Light;
    }

    /// <summary>A pull or its reload is under way (a new pull waits for it).</summary>
    public bool Busy => _phase is not (Phase.Idle or Phase.Done);
    public bool ShowsLoading => _phase is Phase.Rise or Phase.Splat or Phase.Load;

    private float Stretch(float f) => Room * (1 - (float)Math.Exp(-f / (Room * 1.4f)));

    public void Start()
    {
        _phase = Phase.Pull;
        _finger = _gap = _y = _v = _wob = _wobV = _resH = _resV = _load = 0;
        _r = 7; _sat = null; _spl.Clear(); _doneAt = -1;
        Visibility = ViewStates.Visible;
        _lastNs = 0;
        PostInvalidateOnAnimation();
    }

    public void Move(float fingerDp)
    {
        if (_phase is not (Phase.Pull or Phase.Free)) return;
        _finger = Math.Max(0, fingerDp);
        _gap = Stretch(_finger);
        PostInvalidateOnAnimation();
    }

    /// <summary>Let go. True when the drop had broken off: then the page reloads.</summary>
    public bool Release(bool up)
    {
        if (_phase == Phase.Free && up) { _phase = Phase.Rise; _v = Math.Min(_v, 0) - 120; _load = 0; PostInvalidateOnAnimation(); return true; }
        if (_phase is Phase.Pull or Phase.Free) { _phase = Phase.Retract; PostInvalidateOnAnimation(); }
        return false;
    }

    public void Progress(int percent) { if (ShowsLoading) _load = Math.Max(_load, Math.Clamp(percent / 100f, 0, 1)); }

    public void Loaded()
    {
        if (!ShowsLoading) return;
        _load = 1;
        if (_phase == Phase.Load && _doneAt < 0) _doneAt = _clock;
    }

    private void Step(float dt)
    {
        _clock += dt;
        var p = Math.Min(1, _gap / Need);
        // The page: with the finger while pulling, then back up (no bounce).
        if (_phase is Phase.Pull or Phase.Free) _pageY = _gap;
        else _pageY += (0 - _pageY) * (1 - (float)Math.Exp(-dt * 12));
        // What is left at the top after the snap, springing back into the edge; and the drop's wobble.
        _resV += (-260 * _resH - 12 * _resV) * dt; _resH += _resV * dt;
        _wobV += (-900 * _wob - 9 * _wobV) * dt; _wob += _wobV * dt;
        switch (_phase)
        {
            case Phase.Pull or Phase.Free:
            {
                // A weight on elastic: it follows the finger with a lag, and a little past.
                var target = Math.Max(10, _gap * 0.6f);
                _v += (420 * (target - _y) - 20 * _v) * dt; _y += _v * dt;
                _r = 7 + 6 * p;
                if (_phase == Phase.Pull && _gap >= Need)
                {
                    _phase = Phase.Free;
                    _resH = Math.Max(6, (_y - _r) * 0.35f); _resV = 0;
                    _sat = ((_y - _r) * 0.45f, 60, 2.4f);
                    _wob = 0.18f; _wobV = 0;
                    PerformHapticFeedback(FeedbackConstants.ContextClick);
                }
                break;
            }
            case Phase.Rise:
                _v += (-2600 - 6 * _v) * dt; _y += _v * dt;
                if (_y - _r * 1.3f <= 0)
                {
                    _phase = Phase.Splat; _splatAt = _clock; _y = 0;
                    _spl.Add((180, 2, -150, 110, 2.4f));
                    _spl.Add((180, 2, 135, 90, 2f));
                }
                break;
            case Phase.Splat:
                if (_clock - _splatAt > 0.16f) { _phase = Phase.Load; _loadAt = _clock; if (_load >= 1) _doneAt = _clock + 0.2f; }
                break;
            case Phase.Load:
                // Never stays for ever: a page that reports no progress is taken as loaded after a while.
                if (_doneAt < 0 && _clock - _loadAt > 12) _doneAt = _clock;
                if (_doneAt >= 0 && _clock - _doneAt > 0.75f) _phase = Phase.Done;
                break;
            case Phase.Retract:
                _v += (380 * (0 - _y) - 16 * _v) * dt; _y += _v * dt;
                _r = Math.Max(0, _r - dt * 30);
                if (Math.Abs(_y) < 0.6f && Math.Abs(_v) < 20) { _phase = Phase.Idle; _resH = 3; _resV = 0; }
                break;
        }
        if (_sat is { } s)
        {
            var v = s.V + 900 * dt; var y = s.Y + v * dt;
            _sat = y >= _y - _r * 0.8f ? null : (y, v, s.R);
            if (_sat is null) _wobV += 3;
        }
        for (var i = _spl.Count - 1; i >= 0; i--)
        {
            var d = _spl[i];
            var vy = d.Vy - 520 * dt;
            d = (d.X + d.Vx * dt, d.Y + vy * dt, d.Vx, vy, d.R - dt * 3);
            if (d.R < 0.3f || d.Y < -4) _spl.RemoveAt(i); else _spl[i] = d;
        }
    }

    protected override void OnDraw(Android.Graphics.Canvas canvas)
    {
        var now = Java.Lang.JavaSystem.NanoTime();
        var dt = _lastNs == 0 ? 0.016f : Math.Min(0.05f, (now - _lastNs) / 1e9f);
        _lastNs = now;
        for (var i = 0; i < 4; i++) Step(dt / 4);
        _page.TranslationY = _pageY * _d;

        canvas.Save();
        canvas.Scale(_d, _d);
        var w = Width / _d;
        var cx = w / 2;
        Paint(canvas, cx, w);
        canvas.Restore();

        var settled = (_phase is Phase.Idle or Phase.Done) && Math.Abs(_pageY) < 0.3f && Math.Abs(_resH) < 0.3f && _spl.Count == 0;
        if (settled) { _page.TranslationY = 0; Visibility = ViewStates.Gone; _lastNs = 0; }
        else PostInvalidateOnAnimation();
    }

    private void Paint(Android.Graphics.Canvas canvas, float cx, float w)
    {
        var p = Math.Min(1, _gap / Need);
        _ink.Color = Teal;
        // Squash and stretch: speed stretches it along its path; the wobble swaps width and height.
        var speed = Math.Clamp(_v / 700, -1, 1);
        var sy = 1 + Math.Abs(speed) * 0.45f + (_phase == Phase.Pull ? 0.25f * p : 0) + _wob;
        var sx = 1 / (float)Math.Sqrt(sy);
        float rx = _r * sx, ry = _r * sy;
        _path.Reset();
        if (_phase is Phase.Pull or Phase.Retract && _y > 0.5f && _r > 0.4f)
        {
            // One shape from the top edge: a wide base, curving in to the neck, then round the drop.
            var b = (_phase == Phase.Retract ? 22 : 28 - 12 * p) + 4;
            var n = _phase == Phase.Retract ? Math.Max(3, _r * 0.6f) : Math.Max(1.1f, 7 * (float)Math.Pow(1 - p, 1.25));
            float dy = _y, top = Math.Max(2, dy - ry * 0.85f), ny = Math.Max(1.5f, top * 0.55f);
            _path.MoveTo(cx - b, 0);
            _path.CubicTo(cx - b * 0.3f, 0, cx - n, ny * 0.45f, cx - n, ny);
            _path.CubicTo(cx - n, ny + (top - ny) * 0.6f, cx - rx, dy - ry * 0.75f, cx - rx, dy);
            _rect.Set(cx - rx, dy - ry, cx + rx, dy + ry);
            _path.ArcTo(_rect, 180, -180);
            _path.CubicTo(cx + rx, dy - ry * 0.75f, cx + n, ny + (top - ny) * 0.6f, cx + n, ny);
            _path.CubicTo(cx + n, ny * 0.45f, cx + b * 0.3f, 0, cx + b, 0);
            _path.Close();
            canvas.DrawPath(_path, _ink);
            Highlight(canvas, cx, dy, rx, ry);
        }
        else if (_phase is Phase.Free or Phase.Rise)
        {
            _rect.Set(cx - rx, _y - ry, cx + rx, _y + ry);
            canvas.DrawOval(_rect, _ink);
            // The point that stays a moment where the neck broke, pulled round by the wobble.
            if (_phase == Phase.Free && _wob > 0.04f)
            {
                var t = _wob * 22;
                _path.MoveTo(cx - 3, _y - ry + 2); _path.QuadTo(cx, _y - ry - t, cx + 3, _y - ry + 2); _path.Close();
                canvas.DrawPath(_path, _ink);
            }
            Highlight(canvas, cx, _y, rx, ry);
        }
        else if (_phase == Phase.Splat)
        {
            // Flattened against the edge, spreading sideways.
            var k = Math.Min(1, (_clock - _splatAt) / 0.16f);
            float sw = 14 + 34 * k, h = 9 * (1 - k) + 1.6f;
            _path.MoveTo(cx - sw, 0); _path.QuadTo(cx - sw * 0.7f, h * 1.3f, cx, h * 1.4f); _path.QuadTo(cx + sw * 0.7f, h * 1.3f, cx + sw, 0); _path.Close();
            canvas.DrawPath(_path, _ink);
        }
        // The bump left at the top after the snap, springing back into the edge.
        if (Math.Abs(_resH) > 0.3f)
        {
            _path.Reset();
            _path.MoveTo(cx - 20, 0); _path.CubicTo(cx - 8, 0, cx - 6, _resH, cx, _resH); _path.CubicTo(cx + 6, _resH, cx + 8, 0, cx + 20, 0); _path.Close();
            canvas.DrawPath(_path, _ink);
        }
        if (_sat is { } s) canvas.DrawCircle(cx, s.Y, s.R, _ink);
        foreach (var d in _spl) canvas.DrawCircle(cx - 180 + d.X, d.Y, d.R, _ink);
        // The loading line: a flat capsule from the middle out to both edges with the page's progress.
        if (_phase is Phase.Splat or Phase.Load || (_phase == Phase.Done && _clock - _doneAt < 0.75f))
        {
            var k = _phase == Phase.Splat ? Math.Min(1, (_clock - _splatAt) / 0.16f) : 1;
            var lw = _phase == Phase.Splat ? 96 * k : Math.Max(96, w * Math.Max(_load, 0.02f));
            var done = _doneAt >= 0 && _clock >= _doneAt;
            var fade = done ? Math.Clamp(1 - (_clock - _doneAt - 0.45f) / 0.3f, 0, 1) : 1;
            _ink.Color = done ? Ui.Text : Teal;
            _ink.Alpha = (int)(255 * fade);
            _rect.Set(cx - lw / 2, 0, cx + lw / 2, 3);
            canvas.DrawRoundRect(_rect, 1.5f, 1.5f, _ink);
            _ink.Alpha = 255;
        }
    }

    /// <summary>A flat highlight: a small crescent and a dot, top left of the drop (no gradient, no glow).</summary>
    private void Highlight(Android.Graphics.Canvas canvas, float x, float y, float rx, float ry)
    {
        if (rx < 4) return;
        float hx = x - rx * 0.42f, hy = y - ry * 0.2f, a = rx * 0.5f, b = ry * 0.62f;
        _path.Reset();
        _path.MoveTo(hx, hy + b * 0.35f);
        _path.QuadTo(hx - a * 0.25f, hy - b * 0.55f, hx + a * 0.55f, hy - b * 0.72f);
        _path.QuadTo(hx + a * 0.05f, hy - b * 0.35f, hx, hy + b * 0.35f);
        _path.Close();
        canvas.DrawPath(_path, _hi);
        canvas.DrawCircle(hx + a * 0.95f, hy - b * 0.55f, 1.1f, _hi);
    }
}

/// <summary>A page view that tells Spectra when it is dragged past its top (for pull-to-refresh).</summary>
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

    /// <summary>While this is true (sound is playing and background play is on), the page is told its window is
    /// visible even when Spectra is in the background or the screen is off, so the engine does not pause it.</summary>
    public Func<bool>? KeepAwake { get; set; }

    protected override void OnWindowVisibilityChanged(ViewStates visibility) =>
        base.OnWindowVisibilityChanged(KeepAwake?.Invoke() == true ? ViewStates.Visible : visibility);

    protected override bool OverScrollBy(int deltaX, int deltaY, int scrollX, int scrollY, int scrollRangeX, int scrollRangeY, int maxOverScrollX, int maxOverScrollY, bool isTouchEvent)
    {
        // Pulled down (not flung) past the top of the page itself.
        if (_down && deltaY < 0 && scrollY <= 0) _owner.PageOverscrolledTop(this, _fingerY);
        return base.OverScrollBy(deltaX, deltaY, scrollX, scrollY, scrollRangeX, scrollRangeY, maxOverScrollX, maxOverScrollY, isTouchEvent);
    }
}
