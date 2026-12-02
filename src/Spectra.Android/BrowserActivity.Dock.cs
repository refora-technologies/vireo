using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Spectra.Mobile;

/// <summary>
/// The dock under the thumb: pull the bar up and its top edge stretches toward the finger (a bump that narrows as it
/// grows, like the drop), then the dock follows and settles above the bar with Home, Bookmarks, History, Downloads and
/// New tab. The items rise from where the finger was, nearest first. Tap the page, drag it down or press back to close.
/// Sideways on the bar, the page follows the finger with the next tab's picture beside it.
/// </summary>
public sealed partial class BrowserActivity
{
    private DockView _dock = null!;
    private View _dockScrim = null!, _grab = null!;

    private void BuildDock()
    {
        _dockScrim = new View(this) { Alpha = 0, Visibility = ViewStates.Gone, Clickable = true };
        _dockScrim.SetBackgroundColor(Color.Black);
        _dockScrim.Click += (_, _) => _dock.Close();
        _root.AddView(_dockScrim, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = BarHeight });

        _dock = new DockView(this, [
            (Icons.Home, "Home", GoHome),
            (Icons.Bookmarks, "Bookmarks", () => Hub.Show(Hub.Section.Bookmarks)),
            (Icons.History, "History", () => Hub.Show(Hub.Section.History)),
            (Icons.Download, "Downloads", () => Hub.Show(Hub.Section.Downloads)),
            (Icons.Add, "New tab", () => NewTab(null, isPrivate: _active?.Private ?? false)),
        ]);
        _dock.Moved += open =>
        {
            // The page dims a little under the dock, and the grab line fades as the dock comes up.
            _dockScrim.Alpha = 0.32f * Math.Clamp(open, 0, 1);
            _dockScrim.Visibility = open > 0.001f || _dock.IsOpen ? ViewStates.Visible : ViewStates.Gone;
            _grab.Alpha = 0.55f * (1 - Math.Clamp(open * 1.5f, 0, 1));
        };
        _root.AddView(_dock, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, _dock.Tall, GravityFlags.Bottom) { BottomMargin = BarHeight });
    }

    /// <summary>The grab line on the bar's top edge: the hint that the bar pulls up.</summary>
    private View BuildGrab()
    {
        _grab = new View(this) { Alpha = 0.55f, ImportantForAccessibility = ImportantForAccessibility.No };
        return _grab;
    }

    private void PaintDock()
    {
        _grab.SetBackgroundDrawable(Ui.Round(this, Ui.Outline, 2));
        _dock.Repaint();
    }

    /// <summary>
    /// Home, in the tab on screen: the page sinks back (down 28 dp, 5% smaller) and fades over a plain background while
    /// the start page loads under it; then the background fades and the start page's rows rise in on their own.
    /// </summary>
    private void GoHome()
    {
        if (_active is not { } t) { NewTab(null); return; }
        if (t.IsStartPage) return;
        var cover = new FrameLayout(this);
        cover.SetBackgroundColor(Ui.Bg);
        Bitmap? shot = null;
        if (_pageFrame.Width > 0 && _pageFrame.Height > 0)
        {
            try
            {
                shot = Bitmap.CreateBitmap(_pageFrame.Width, _pageFrame.Height, Bitmap.Config.Rgb565!)!;
                using var canvas = new Canvas(shot);
                _pageFrame.Draw(canvas);
                var image = new ImageView(this);
                image.SetImageBitmap(shot);
                cover.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            }
            catch { shot = null; }
        }
        _root.AddView(cover, _root.IndexOfChild(_pageFrame) + 1, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = BarHeight });
        Wake(t, load: null);
        t.View?.LoadUrl(PageAssets.Start);
        t.Url = PageAssets.Start;
        TabChanged(t);
        if (cover.ChildCount > 0)
        {
            var image = cover.GetChildAt(0)!;
            image.PivotX = _pageFrame.Width / 2f;
            image.PivotY = _pageFrame.Height;
            image.Animate()!.TranslationY(Ui.Dp(this, 28)).ScaleX(0.95f).ScaleY(0.95f).Alpha(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
        cover.Animate()!.Alpha(0).SetStartDelay(Math.Max(220, Spring.Default.Ms / 2)).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade)
            .WithEndAction(new Java.Lang.Runnable(() => { _root.RemoveView(cover); shot?.Recycle(); }))!.Start();
    }

    // ---- Sideways on the bar: the page follows the finger 1:1, the next tab's picture waits beside it ----

    private FrameLayout? _peek;
    private Tab? _peekTab;
    private int _peekSide;

    /// <summary>The tab beside this one on the same side (normal or private): +1 the next, -1 the last.</summary>
    private Tab? Neighbour(int by)
    {
        var side = _tabs.Where(t => t.Private == (_active?.Private ?? false)).ToList();
        var at = _active is null ? -1 : side.IndexOf(_active);
        var i = at + by;
        return at < 0 || i < 0 || i >= side.Count ? null : side[i];
    }

    private void SideDrag(float dx)
    {
        var w = _pageFrame.Width;
        if (w == 0) return;
        var by = dx < 0 ? 1 : -1;
        if (by != _peekSide)
        {
            _peekSide = by;
            _peekTab = Neighbour(by);
            DropPeek();
            if (_peekTab is { } n)
            {
                _peek = new FrameLayout(this) { ClipToOutline = true };
                _peek.SetBackgroundColor(Ui.Surface2);
                if (n.Picture is { IsRecycled: false } p)
                {
                    var image = new TopCropImage(this);
                    image.SetImageBitmap(p);
                    _peek.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
                }
                else
                {
                    var host = Ui.Label(this, n.IsStartPage ? "New tab" : Sites.Short(n.Url), 14, Ui.Muted, Ui.Regular(this), 20);
                    host.Gravity = GravityFlags.Center;
                    _peek.AddView(host, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
                }
                _root.AddView(_peek, _root.IndexOfChild(_pageFrame) + 1, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = BarHeight });
            }
        }
        // With no tab that way, the page only gives a little (a rubber band), so the end is felt.
        var x = _peekTab is null ? Math.Sign(dx) * Ui.Dp(this, 56) * (1 - MathF.Exp(-Math.Abs(dx) / Ui.Dp(this, 56))) : dx;
        _pageFrame.TranslationX = x;
        if (_peek is not null) _peek.TranslationX = x + by * (w + Ui.Dp(this, 12));
        _shown.TranslationX = x * 0.35f;
        _shown.Alpha = 1 - Math.Clamp(Math.Abs(x) / (w * 0.7f), 0, 1);
    }

    private void SideRelease(float dx, float vx)
    {
        var w = _pageFrame.Width;
        var fast = Math.Abs(vx) > Ui.Dp(this, 500) && Math.Sign(vx) == Math.Sign(dx);
        if (_peekTab is { } next && w > 0 && (Math.Abs(dx) > w * 0.25f || fast))
        {
            var gap = Ui.Dp(this, 12);
            var dir = dx < 0 ? -1 : 1;
            var peek = _peek;
            _peek = null;
            _peekSide = 0;
            _peekTab = null;
            _pageFrame.Animate()!.TranslationX(dir * (w + gap)).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            peek?.Animate()!.TranslationX(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).WithEndAction(new Java.Lang.Runnable(() =>
            {
                Show(next);
                _pageFrame.Animate()!.Cancel();
                _pageFrame.TranslationX = 0;
                _shown.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
                // The picture stays a moment over the page while it draws, then fades.
                peek.Animate()!.Alpha(0).SetStartDelay(next.View is null ? 260 : 90).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade)
                    .WithEndAction(new Java.Lang.Runnable(() => _root.RemoveView(peek)))!.Start();
            }))!.Start();
            return;
        }
        SideCancel();
    }

    private void SideCancel()
    {
        _pageFrame.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
        _shown.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
        if (_peek is { } p)
        {
            var w = _pageFrame.Width + Ui.Dp(this, 12);
            p.Animate()!.TranslationX(_peekSide * w).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
                .WithEndAction(new Java.Lang.Runnable(() => _root.RemoveView(p)))!.Start();
        }
        _peek = null;
        _peekSide = 0;
        _peekTab = null;
    }

    private void DropPeek()
    {
        if (_peek is { } p) _root.RemoveView(p);
        _peek = null;
    }

    // ---- The reading strip pulls up too: it grows back into the bar and the dock comes out in the same movement ----

    private void StripGestures()
    {
        float x0 = 0, y0 = 0;
        var pulling = false;
        VelocityTracker? vt = null;
        var slop = Ui.Dp(this, 10);
        _ticker.Touch += (_, e) =>
        {
            var ev = e.Event!;
            vt ??= VelocityTracker.Obtain();
            vt!.AddMovement(ev);
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Down:
                    x0 = ev.RawX; y0 = ev.RawY; pulling = false;
                    break;
                case MotionEventActions.Move:
                    var dy = ev.RawY - y0;
                    if (!pulling && -dy > slop && -dy > Math.Abs(ev.RawX - x0)) { pulling = true; Compact(false); HintUsed(); }
                    if (pulling) _dock.Drag(-dy - (BarHeight - StripHeight), ev.RawX);
                    break;
                case MotionEventActions.Up or MotionEventActions.Cancel:
                    vt.ComputeCurrentVelocity(1000);
                    if (pulling) _dock.Release(ev.ActionMasked == MotionEventActions.Cancel ? 1 : vt.YVelocity);
                    else if (ev.ActionMasked == MotionEventActions.Up) Compact(false); // a tap brings the bar back
                    vt.Recycle(); vt = null;
                    pulling = false;
                    break;
            }
            e.Handled = true;
        };
    }

    // ---- The first times: the bar shows that it pulls up ----

    private LinearLayout? _hint;

    /// <summary>
    /// After a site has loaded, the first three times (until the gesture is used or "Got it" is tapped): the bar's top
    /// edge rises a little by itself and settles, twice, like a breath, with a short note above it.
    /// </summary>
    private void MaybeHintDock()
    {
        var s = App.Settings;
        if (s.GestureHint >= 3 || _hint is not null || _editing || _compact || _tabsOpen || _overlays.Count > 0) return;
        if (_active is not { IsInternal: false, IsStartPage: false } || !_onScreen) return;
        s.GestureHint++;
        s.Commit();
        _root.PostDelayed(ShowDockHint, 900);
    }

    private void ShowDockHint()
    {
        if (_hint is not null || _editing || _tabsOpen || _dock.IsOpen || _overlays.Count > 0) return;
        var card = _hint = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
        card.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 14), Ui.Dp(this, 8), Ui.Dp(this, 4));
        card.SetBackgroundDrawable(Ui.Round(this, Ui.Text, 16));
        card.AddView(Ui.Label(this, "Pull the bar up", 15, Ui.Bg, Ui.SemiBold(this), 20));
        var body = Ui.Label(this, "For Home, Bookmarks, History and Downloads. Swipe it sideways to go to your other tabs.", 14, Ui.WithAlpha(Ui.Bg, 0.78f), Ui.Regular(this), 20);
        body.SetPadding(0, Ui.Dp(this, 2), Ui.Dp(this, 8), 0);
        card.AddView(body);
        var ok = Ui.Label(this, "Got it", 14, Ui.Bg, Ui.SemiBold(this));
        ok.Gravity = GravityFlags.Center;
        ok.Clickable = true;
        ok.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 16), 0);
        ok.SetBackgroundDrawable(Ui.Pressable(this, null));
        ok.Click += (_, _) => HintUsed();
        card.AddView(ok, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 44)) { Gravity = GravityFlags.End, TopMargin = Ui.Dp(this, 4) });
        _root.AddView(card, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom)
        { LeftMargin = Ui.Dp(this, 16), RightMargin = Ui.Dp(this, 16), BottomMargin = BarHeight + Ui.Dp(this, 20) });
        card.Alpha = 0;
        card.TranslationY = Ui.Dp(this, 12);
        card.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        // The edge breathes up twice; the note stays until the gesture is used or "Got it".
        _root.PostDelayed(() => { if (_hint == card) _dock.Peek(); }, 320);
        _root.PostDelayed(() => { if (_hint == card) _dock.Peek(); }, 1500);
    }

    /// <summary>The gesture was used (or "Got it"): the note goes and does not come back.</summary>
    private void HintUsed()
    {
        if (App.Settings.GestureHint < 99) { App.Settings.GestureHint = 99; App.Settings.Commit(); }
        if (_hint is not { } card) return;
        _hint = null;
        card.Animate()!.Alpha(0).TranslationY(Ui.Dp(this, 8)).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => _root.RemoveView(card)))!.Start();
    }
}

/// <summary>
/// The dock's drawing and its physics. The shape is the bar's colour rising out of the bar's top edge: a flat dock of
/// height <c>open * 88 dp</c> and, while a finger pulls, a bump under the finger as tall as the finger leads the dock
/// (a Gaussian whose width shrinks as it stretches). Let go and the bump springs back with a little wobble (damping
/// 0.3), the dock settles (no bounce) and the items rise, the nearest to the finger first, with a touch of overshoot.
/// Each frame steps the springs with the real time since the last one, four small steps a frame.
/// </summary>
public sealed class DockView : FrameLayout
{
    private sealed class Sp(float x, float k, float z = 1)
    {
        public float X = x, T = x, V, K = k, Z = z;
        public bool Step(float dt)
        {
            var h = dt / 4; var c = 2 * MathF.Sqrt(K) * Z;
            for (var i = 0; i < 4; i++) { V += (-K * (X - T) - c * V) * h; X += V * h; }
            if (Math.Abs(X - T) < 0.0005f && Math.Abs(V) < 0.005f) { X = T; V = 0; return false; }
            return true;
        }
    }

    private readonly float _dockH, _room, _dp;
    private readonly Sp _open = new(0, 380), _bump = new(0, 520), _bx = new(0, 700);
    private readonly List<(LinearLayout View, Sp Q, Action Act)> _items = [];
    private readonly Paint _fill = new(PaintFlags.AntiAlias), _edge = new(PaintFlags.AntiAlias);
    private readonly Android.Graphics.Path _path = new();
    private long _last;
    private bool _dragging, _running;
    private float _lift;

    public int Tall { get; }
    public bool IsOpen { get; private set; }
    public event Action<float>? Moved;

    public DockView(Context c, (string Icon, string Name, Action Act)[] items) : base(c)
    {
        _dp = Ui.Dp(c, 1);
        _dockH = Ui.Dp(c, 88);
        _room = Ui.Dp(c, 170);
        Tall = (int)(_dockH + Ui.Dp(c, 150));
        SetWillNotDraw(false);
        SetClipChildren(false);
        _edge.SetStyle(Paint.Style.Stroke);
        _edge.StrokeWidth = _dp;
        foreach (var (icon, name, act) in items)
        {
            var b = new LinearLayout(c) { Orientation = Orientation.Vertical, Clickable = true, ContentDescription = name, Visibility = ViewStates.Invisible };
            b.SetGravity(GravityFlags.Center);
            b.AddView(new ImageView(c) { Tag = icon }, new LinearLayout.LayoutParams(Ui.Dp(c, 24), Ui.Dp(c, 24)));
            var label = Ui.Label(c, name, 12, Ui.Muted, Ui.Medium(c), 16);
            label.SetSingleLine(true);
            label.Gravity = GravityFlags.Center;
            b.AddView(label, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(c, 4) });
            var sp = new Sp(0, 420);
            b.Click += (_, _) => { Close(); PostDelayed(act, 90); };
            AddView(b, new LayoutParams(0, Ui.Dp(c, 76), GravityFlags.Bottom | GravityFlags.Left) { BottomMargin = Ui.Dp(c, 6) });
            _items.Add((b, sp, act));
        }
        Repaint();
    }

    public void Repaint()
    {
        _fill.Color = Ui.Surface;
        // A hairline on the edge, so the dock reads against a white page in the light look.
        _edge.Color = Ui.WithAlpha(Ui.Outline, Ui.P.Light ? 0.35f : 0.18f);
        foreach (var (v, _, _) in _items)
        {
            var icon = (ImageView)v.GetChildAt(0)!;
            icon.SetImageDrawable(Ui.Icon(Context!, (string)icon.Tag!, Ui.Text));
            ((TextView)v.GetChildAt(1)!).SetTextColor(Ui.Muted);
            v.SetBackgroundDrawable(Ui.Pressable(Context!, null, radiusDp: 16));
        }
        Invalidate();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        // Five equal places across; set after this layout pass (a change made during it would be ignored).
        var pad = Ui.Dp(Context!, 8);
        var each = (w - 2 * pad) / Math.Max(1, _items.Count);
        Post(() =>
        {
            for (var i = 0; i < _items.Count; i++)
            {
                var v = _items[i].View;
                var lp = (LayoutParams)v.LayoutParameters!;
                lp.Width = each;
                lp.LeftMargin = pad + i * each;
                v.LayoutParameters = lp;
            }
        });
        if (_bx.X == 0) _bx.X = _bx.T = w / 2f;
    }

    /// <summary>The finger pulls: <paramref name="pull"/> px above the bar (or above the open dock's top), at x.</summary>
    public void Drag(float pull, float x)
    {
        _dragging = true;
        // 1:1 up to the dock's height; past it, a rubber band (the further it goes, the harder it gets), and that
        // extra is what stretches the edge into a bump under the finger.
        pull = Math.Max(0, pull);
        _lift = pull <= _dockH ? pull : _dockH + _room * (1 - MathF.Exp(-(pull - _dockH) / _room));
        _open.T = Math.Clamp(_lift / _dockH, 0, 1);
        _bump.Z = 1;
        _bx.T = x;
        foreach (var (v, _, _) in _items) v.Visibility = ViewStates.Visible;
        Run();
    }

    /// <summary>The finger lets go: open or close by where it got to and how fast it was going (px per second, up is negative).</summary>
    public void Release(float vy)
    {
        _dragging = false;
        var fling = vy < -500 * _dp;
        var drop = vy > 500 * _dp;
        Settle(!drop && (fling || _open.X > 0.45f));
    }

    public void Close() { if (IsOpen || _open.X > 0) Settle(false); }

    /// <summary>A hint: the edge in the middle is pushed up once and springs back (about 26 dp high, a little wobble).</summary>
    public void Peek()
    {
        if (IsOpen || _dragging || Width == 0) return;
        _bx.X = _bx.T = Width / 2f;
        _bump.T = 0;
        _bump.Z = 0.3f;
        _bump.V = 620 * _dp;
        Run();
    }

    private void Settle(bool open)
    {
        IsOpen = open;
        _open.T = open ? 1 : 0;
        _bump.T = 0;
        _bump.Z = 0.3f; // the stretched edge springs back with a little wobble, like the drop's surface
        for (var i = 0; i < _items.Count; i++)
        {
            var (v, q, _) = _items[i];
            if (open)
            {
                v.Visibility = ViewStates.Visible;
                var cx = v.Left + v.Width / 2f;
                var delay = (long)(60 + Math.Abs(cx - _bx.X) / _dp * 0.4f);
                PostDelayed(() => { if (!IsOpen) return; q.Z = 0.78f; q.T = 1; Run(); }, delay);
            }
            else { q.Z = 1; q.T = 0; }
        }
        Run();
    }

    private void Run()
    {
        if (_running) return;
        _running = true;
        _last = 0;
        PostInvalidateOnAnimation();
    }

    protected override void OnDraw(Canvas canvas)
    {
        var now = Java.Lang.JavaSystem.NanoTime();
        var dt = _last == 0 ? 1 / 60f : Math.Min(0.034f, (now - _last) / 1e9f);
        _last = now;
        if (_dragging)
        {
            // The bump is how far the finger leads the dock: the edge stretches toward it, then the dock catches up.
            _bump.T = Math.Max(0, _lift - _open.X * _dockH);
            for (var i = 0; i < _items.Count; i++)
            {
                var (v, q, _) = _items[i];
                var cx = v.Left + v.Width / 2f;
                q.Z = 1;
                q.T = Math.Clamp((_open.X - 0.25f - Math.Abs(cx - _bx.X) / Math.Max(1, Width) * 0.3f) / 0.5f, 0, 1);
            }
        }
        var busy = _dragging;
        busy |= _open.Step(dt);
        busy |= _bump.Step(dt);
        busy |= _bx.Step(dt);
        foreach (var (_, q, _) in _items) busy |= q.Step(dt);

        // The shape: from the bottom, up the left side, along the top edge every 4 dp, down the right side.
        float h = Height, w = Width, d = _open.X * _dockH, b = _bump.X, bx = _bx.X;
        var sig = Math.Max(34 * _dp, 64 * _dp - Math.Abs(b) * 0.22f);
        _path.Reset();
        _path.MoveTo(0, h + 1);
        var step = 4 * _dp;
        var first = true;
        for (float x = 0; x <= w + step; x += step)
        {
            var xx = Math.Min(x, w);
            var y = h - d - b * MathF.Exp(-((xx - bx) * (xx - bx)) / (2 * sig * sig));
            if (first) { _path.LineTo(0, y); first = false; }
            _path.LineTo(xx, y);
        }
        _path.LineTo(w, h + 1);
        _path.Close();
        if (d > 0.3f || Math.Abs(b) > 0.3f)
        {
            canvas.DrawPath(_path, _fill);
            canvas.DrawPath(_path, _edge);
        }

        var o = _open.X;
        foreach (var (v, q, _) in _items)
        {
            var k = q.X;
            v.TranslationY = (1 - o) * _dockH * 0.6f + 14 * _dp * (1 - k);
            v.ScaleX = v.ScaleY = 0.86f + 0.14f * k;
            v.Alpha = Math.Clamp(k, 0, 1) * Math.Clamp(o * 1.4f, 0, 1);
        }
        Moved?.Invoke(o);
        base.OnDraw(canvas);

        if (busy) PostInvalidateOnAnimation();
        else
        {
            _running = false;
            if (!IsOpen) foreach (var (v, _, _) in _items) v.Visibility = ViewStates.Invisible;
        }
    }

    // A drag down on the open dock closes it (it follows the finger while it goes).
    private float _y0;
    private VelocityTracker? _vt;
    public override bool OnInterceptTouchEvent(MotionEvent? ev)
    {
        if (ev is null || !IsOpen) return false;
        if (ev.ActionMasked == MotionEventActions.Down) { _y0 = ev.RawY; return false; }
        return ev.ActionMasked == MotionEventActions.Move && ev.RawY - _y0 > Ui.Dp(Context!, 12);
    }

    public override bool OnTouchEvent(MotionEvent? ev)
    {
        if (ev is null) return false;
        // Only a drag that began on the dock itself, not a touch on the empty space above it.
        if (ev.ActionMasked == MotionEventActions.Down) return IsOpen && ev.GetY() > Height - _open.X * _dockH;
        _vt ??= VelocityTracker.Obtain();
        _vt!.AddMovement(ev);
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Move:
                Drag(_dockH - (ev.RawY - _y0), _bx.X);
                return true;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _vt.ComputeCurrentVelocity(1000);
                Release(_vt.YVelocity);
                _vt.Recycle(); _vt = null;
                return true;
        }
        return true;
    }
}
