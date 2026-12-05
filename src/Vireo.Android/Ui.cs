using Android.Animation;
using Android.App;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace Vireo.Mobile;

/// <summary>
/// One set of colours. Signal (2026-11-28): near-monochrome neutrals with a faint green, and Vireo teal as the one signal
/// colour, shown only while Vireo is working for you (blocking, downloading, a video found). Success has no colour.
/// </summary>
public sealed record Palette(
    Color Bg, Color Surface, Color Surface2, Color Pressed, Color Outline, Color Text, Color Muted,
    Color Sig, Color SigText, Color Ink, Color Warn, Color Danger, Color ChartOff, Color On, Color OnInk,
    Color Scrim, Color ToastAction, bool Light, bool Private)
{
    private static Color C(string hex) => Color.ParseColor(hex);

    public static readonly Palette Dark = new(C("#0A0D0C"), C("#151918"), C("#1E2321"), C("#283029"), C("#6B7572"), C("#EEF3F1"), C("#9FAAA6"),
        C("#3DDBB9"), C("#3DDBB9"), C("#04241D"), C("#F5B83D"), C("#FF5C7A"), C("#2E3533"), C("#EEF3F1"), C("#0A0D0C"),
        C("#7A000000"), C("#08705C"), false, false);

    /// <summary>Black: pure black behind everything (most phone screens switch black pixels off), the surfaces only just lifted; the same teal.</summary>
    public static readonly Palette BlackLook = Dark with { Bg = C("#000000"), Surface = C("#0D100F"), Surface2 = C("#161A19"), Pressed = C("#1F2422"), ChartOff = C("#1F2422"), OnInk = C("#000000"), Black = true };

    /// <summary>The black look (a dark one).</summary>
    public bool Black { get; init; }

    public static readonly Palette LightLook = new(C("#F1F4F2"), C("#FFFFFF"), C("#E4EAE7"), C("#D6DEDA"), C("#84908B"), C("#101614"), C("#56625D"),
        C("#3DDBB9"), C("#08705C"), C("#04241D"), C("#8A5A00"), C("#C21A3A"), C("#C6CFCB"), C("#101614"), C("#F1F4F2"),
        C("#52000000"), C("#3DDBB9"), true, false);

    /// <summary>Private tabs: navy, with ice for what is on; teal still means live work.</summary>
    public static readonly Palette PrivateLook = new(C("#0B0F1A"), C("#141B2B"), C("#1C2538"), C("#26304A"), C("#5E6A86"), C("#EEF2FA"), C("#A3A9B8"),
        C("#3DDBB9"), C("#3DDBB9"), C("#04241D"), C("#F5B83D"), C("#FF5C7A"), C("#2A3550"), C("#8FB8FF"), C("#0B0F1A"),
        C("#7A000000"), C("#08705C"), false, true);
}

/// <summary>Vireo's look on the phone (Signal): its colours, type, icons, motion, and a few view helpers.</summary>
public static class Ui
{
    /// <summary>The look the phone asks for (light or dark), set once when the screen is made.</summary>
    public static Palette Base { get; private set; } = Palette.Dark;
    /// <summary>The look in use now: the private one while a private tab is in front.</summary>
    public static Palette P { get; private set; } = Palette.Dark;

    /// <summary>The look from Settings: light, dark, black, or the phone's own (read from the screen's configuration).</summary>
    public static void Init(Context c)
    {
        var look = VireoApp.Instance.Settings.Look;
        var night = look is "dark" or "black" || (look != "light" && (c.Resources!.Configuration!.UiMode & UiMode.NightMask) == UiMode.NightYes);
        Base = look == "black" ? Palette.BlackLook : night ? Palette.Dark : Palette.LightLook;
        P = Base;
    }

    /// <summary>
    /// Tells Android which look the app has chosen (Android 12 and later), so its own parts (the launch screen, text
    /// handles, the system's dialogs) match: auto follows the phone.
    /// </summary>
    public static void TellSystem(Context c)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(31)) return;
        try
        {
            var look = VireoApp.Instance.Settings.Look;
            var um = (UiModeManager)c.GetSystemService(Context.UiModeService)!;
            um.SetApplicationNightMode(look is "dark" or "black" ? 2 : look == "light" ? 1 : 0);
        }
        catch { /* the look in the app is right either way */ }
    }

    public static void Use(bool isPrivate) => P = isPrivate ? Palette.PrivateLook : Base;

    public static Color Bg => P.Bg;
    public static Color Surface => P.Surface;
    public static Color Surface2 => P.Surface2;
    public static Color Pressed => P.Pressed;
    public static Color Outline => P.Outline;
    public static Color Text => P.Text;
    public static Color Muted => P.Muted;
    /// <summary>Teal as a fill (progress, the one primary button, the chart's today bar in the dark look).</summary>
    public static Color Sig => P.Sig;
    /// <summary>Teal as text or an icon on a surface (darker in the light look, so it reads).</summary>
    public static Color SigText => P.SigText;
    public static Color Ink => P.Ink;
    public static Color Warn => P.Warn;
    public static Color Danger => P.Danger;
    public static Color On => P.On;
    public static Color OnInk => P.OnInk;

    /// <summary>The lit part of a switch: white on the light look, a step above Pressed on the dark ones.</summary>
    public static Color Knob => P.Light ? P.Surface : P.Private ? Color.ParseColor("#2C3752") : P.Black ? Color.ParseColor("#262C2A") : Color.ParseColor("#2E3634");
    public static Color WithAlpha(Color c, float a) => Color.Argb((int)(a * 255), c.R, c.G, c.B);

    // ---- Type: Geist for words, Geist Mono for numbers ----

    private static Typeface? s_regular, s_medium, s_semi, s_mono, s_monoMedium;
    public static Typeface Regular(Context c) => s_regular ??= Load(c, "Geist-Regular.ttf");
    public static Typeface Medium(Context c) => s_medium ??= Load(c, "Geist-Medium.ttf");
    public static Typeface SemiBold(Context c) => s_semi ??= Load(c, "Geist-SemiBold.ttf");
    public static Typeface Bold(Context c) => SemiBold(c);
    public static Typeface Mono(Context c) => s_mono ??= Load(c, "GeistMono-Regular.ttf");
    public static Typeface MonoMedium(Context c) => s_monoMedium ??= Load(c, "GeistMono-Medium.ttf");
    private static Typeface Load(Context c, string file)
    {
        try { return Typeface.CreateFromAsset(c.Assets, "fonts/" + file)!; }
        catch { return Typeface.Default!; }
    }

    public static int Dp(Context c, float dp) => (int)Math.Round(TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, c.Resources!.DisplayMetrics));

    public static GradientDrawable Round(Context c, Color fill, float radiusDp, Color? stroke = null, float strokeDp = 1)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        d.SetCornerRadius(Dp(c, radiusDp));
        if (stroke is { } s) d.SetStroke(Math.Max(1, Dp(c, strokeDp)), s);
        return d;
    }

    /// <summary>The text cursor: 2 dp wide in the signal colour. Android sizes the cursor from the drawable's own
    /// width, so a plain shape with no size draws nothing.</summary>
    public static GradientDrawable Cursor(Context c)
    {
        var d = Round(c, Sig, 1);
        d.SetSize(Dp(c, 2), Dp(c, 20));
        return d;
    }

    /// <summary>Corners one by one (top left, top right, bottom right, bottom left), for grouped rows and sheets.</summary>
    public static GradientDrawable Corners(Context c, Color fill, float tl, float tr, float br, float bl)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        float a = Dp(c, tl), b = Dp(c, tr), r = Dp(c, br), l = Dp(c, bl);
        d.SetCornerRadii([a, a, b, b, r, r, l, l]);
        return d;
    }

    /// <summary>A press answers in the Pressed tone, inside the shape (12 dp corners unless said otherwise).</summary>
    public static Drawable Pressable(Context c, Drawable? content, bool round = false, float radiusDp = 12)
    {
        var mask = round ? (Drawable)new ShapeDrawable(new Android.Graphics.Drawables.Shapes.OvalShape()) : Round(c, Color.White, radiusDp);
        return new RippleDrawable(ColorStateList.ValueOf(WithAlpha(Text, 0.12f)), content, mask);
    }

    /// <summary>Text in Vireo's type. <paramref name="lineSp"/> sets the line height (16/24 for a row, 14/20 for a note).</summary>
    public static TextView Label(Context c, string text, float sp = 14, Color? color = null, Typeface? face = null, float lineSp = 0)
    {
        var t = new TextView(c) { Text = text };
        t.SetTextSize(ComplexUnitType.Sp, sp);
        t.SetTextColor(color ?? Text);
        t.Typeface = face ?? Regular(c);
        t.SetIncludeFontPadding(false);
        if (lineSp > 0 && OperatingSystem.IsAndroidVersionAtLeast(28))
            t.LineHeight = (int)TypedValue.ApplyDimension(ComplexUnitType.Sp, lineSp, c.Resources!.DisplayMetrics);
        return t;
    }

    /// <summary>A Material Symbols Sharp icon (see SignalIcons.cs), 24 dp unless said otherwise.</summary>
    public static Sym Icon(Context c, string path, Color color, float sizeDp = 24) => new(Dp(c, sizeDp), path, color);

    public static ImageView IconView(Context c, string path, Color color, float sizeDp = 24)
    {
        var v = new ImageView(c);
        v.SetScaleType(ImageView.ScaleType.Center);
        v.SetImageDrawable(Icon(c, path, color, sizeDp));
        return v;
    }

    /// <summary>A 48 dp icon button: the icon in the middle, a 12 dp rounded press.</summary>
    public static FrameLayout IconButton(Context c, string path, Color color, string description, Action click, float iconDp = 24)
    {
        var f = new FrameLayout(c) { Clickable = true, Focusable = true, ContentDescription = description };
        f.SetBackgroundDrawable(Pressable(c, null));
        f.AddView(IconView(c, path, color, iconDp), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        f.Click += (_, _) => click();
        return f;
    }

    public static LinearLayout.LayoutParams Wrap(int gravity = -1) => new(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = gravity < 0 ? GravityFlags.NoGravity : (GravityFlags)gravity };
    public static LinearLayout.LayoutParams Fill(float weight = 0) => new(0, ViewGroup.LayoutParams.WrapContent, weight);
    public static LinearLayout.LayoutParams Box(Context c, float wDp, float hDp) => new(Dp(c, wDp), Dp(c, hDp));
}

/// <summary>
/// An icon from Material Symbols path data (a 960 box, y from -960 to 0), filled in one colour. Android's own path reader
/// takes the full SVG path language, so the icons are used exactly as published.
/// </summary>
public sealed class Sym : Drawable
{
    private static readonly Dictionary<(string, int), Path> s_paths = [];
    private readonly int _size;
    private readonly Path _path;
    private readonly Paint _paint = new(PaintFlags.AntiAlias);

    public Sym(int sizePx, string data, Color color)
    {
        _size = sizePx;
        lock (s_paths)
        {
            if (!s_paths.TryGetValue((data, sizePx), out var p))
            {
                p = AndroidX.Core.Graphics.PathParser.CreatePathFromPathData(data) ?? new Path();
                var m = new Matrix();
                m.SetScale(sizePx / 960f, sizePx / 960f);
                m.PostTranslate(0, sizePx);
                p.Transform(m);
                s_paths[(data, sizePx)] = p;
            }
            _path = p;
        }
        _paint.Color = color;
        _paint.SetStyle(Paint.Style.Fill);
    }

    public Color Color { get => _paint.Color; set { _paint.Color = value; InvalidateSelf(); } }
    public override int IntrinsicWidth => _size;
    public override int IntrinsicHeight => _size;
    public override void Draw(Canvas canvas)
    {
        canvas.Save();
        canvas.Translate(Bounds.Left + (Bounds.Width() - _size) / 2f, Bounds.Top + (Bounds.Height() - _size) / 2f);
        canvas.DrawPath(_path, _paint);
        canvas.Restore();
    }
    public override void SetAlpha(int alpha) => _paint.Alpha = alpha;
    public override void SetColorFilter(ColorFilter? colorFilter) => _paint.SetColorFilter(colorFilter);
    [Obsolete("Required by Drawable")] public override int Opacity => (int)Format.Translucent;
}

/// <summary>
/// Signal's motion: springs with no bounce at all (damping 1.0, mass 1), as a timing curve. A critically damped spring
/// follows x(t) = 1 - (1 + w t) e^(-w t), w = sqrt(stiffness); it is taken as settled when 0.2% is left.
/// </summary>
public sealed class Spring : Java.Lang.Object, IInterpolator
{
    public static readonly Spring Fast = new(800), Default = new(400), Fade = new(1600), Quick = new(3800);
    private readonly double _w, _t, _end;

    private Spring(double stiffness)
    {
        _w = Math.Sqrt(stiffness);
        _t = 8.6 / _w;
        _end = Value(_t);
    }

    private double Value(double t) => 1 - (1 + _w * t) * Math.Exp(-_w * t);
    /// <summary>How long the spring takes to settle, for the animation's duration.</summary>
    public long Ms => (long)Math.Round(_t * 1000);
    public float GetInterpolation(float input) => (float)Math.Min(1, Value(input * _t) / _end);
}

/// <summary>Signal's switch: an outlined track with a small knob; on, the track fills and the knob grows (52 by 32 dp).</summary>
public sealed class SignalSwitch : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private float _t;
    private ValueAnimator? _anim;
    private bool _checked;
    public event Action<bool>? Toggled;

    public SignalSwitch(Context c, bool on) : base(c)
    {
        _checked = on;
        _t = on ? 1 : 0;
        Clickable = true;
        Focusable = true;
        Click += (_, _) => { if (Enabled) { Checked = !Checked; Toggled?.Invoke(Checked); } };
    }

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            _anim?.Cancel();
            _anim = ValueAnimator.OfFloat(_t, value ? 1 : 0)!;
            _anim.SetDuration(Spring.Fast.Ms);
            _anim.SetInterpolator(Spring.Fast);
            _anim.Update += (_, e) => { _t = (float)e.Animation.AnimatedValue!; Invalidate(); };
            _anim.Start();
        }
    }

    public override bool Enabled { get => base.Enabled; set { base.Enabled = value; Alpha = value ? 1 : 0.38f; } }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
        SetMeasuredDimension(Ui.Dp(Context!, 52), Ui.Dp(Context!, 32));

    protected override void OnDraw(Canvas canvas)
    {
        var c = Context!;
        float w = Width, h = Height, stroke = Ui.Dp(c, 2), r = h / 2;
        var off = Ui.Outline;
        var on = Ui.On;
        // Track: an outline that fills as it turns on.
        _paint.SetStyle(Paint.Style.Fill);
        _paint.Color = Ui.WithAlpha(on, _t);
        canvas.DrawRoundRect(0, 0, w, h, r, r, _paint);
        _paint.SetStyle(Paint.Style.Stroke);
        _paint.StrokeWidth = stroke;
        _paint.Color = Mix(off, on, _t);
        canvas.DrawRoundRect(stroke / 2, stroke / 2, w - stroke / 2, h - stroke / 2, r - stroke / 2, r - stroke / 2, _paint);
        // Knob: 16 dp at the left when off, 24 dp at the right when on.
        _paint.SetStyle(Paint.Style.Fill);
        var knob = Ui.Dp(c, 16) + (Ui.Dp(c, 24) - Ui.Dp(c, 16)) * _t;
        var cx = Ui.Dp(c, 14) + (w - Ui.Dp(c, 28)) * _t;
        _paint.Color = Mix(off, Ui.OnInk, _t);
        canvas.DrawCircle(cx, h / 2, knob / 2, _paint);
    }

    private static Color Mix(Color a, Color b, float t) =>
        Color.Argb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
}

/// <summary>
/// A number that rolls like an odometer: each digit that changes slides up one line, the columns 24 ms apart from the
/// right, clipped to one line (Geist Mono, so every digit is the same width).
/// </summary>
public sealed class Odometer : View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private string _text = "", _old = "";
    private float _t = 1;
    private ValueAnimator? _anim;
    private readonly float _line;

    public Odometer(Context c, float sp, float lineDp) : base(c)
    {
        _paint.SetTypeface(Ui.MonoMedium(c));
        _paint.TextSize = TypedValue.ApplyDimension(ComplexUnitType.Sp, sp, c.Resources!.DisplayMetrics);
        _line = Ui.Dp(c, lineDp);
    }

    public Color Color { get => _paint.Color; set { _paint.Color = value; Invalidate(); } }
    public float TextSizePx { get => _paint.TextSize; set { if (Math.Abs(_paint.TextSize - value) > 0.1f) { _paint.TextSize = value; RequestLayout(); } } }
    public string Text => _text;

    public void Set(string text, bool roll = true)
    {
        if (text == _text) return;
        _old = _text;
        _text = text;
        RequestLayout();
        _anim?.Cancel();
        if (!roll || _old.Length == 0) { _t = 1; Invalidate(); return; }
        _anim = ValueAnimator.OfFloat(0, 1)!;
        var spring = Spring.Default;
        _anim.SetDuration((long)(spring.Ms * 1.6) + 24L * Math.Max(_text.Length, _old.Length));
        _anim.Update += (_, e) => { _t = (float)e.Animation.AnimatedValue!; Invalidate(); };
        _anim.Start();
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        var n = Math.Max(1, _text.Length);
        SetMeasuredDimension((int)Math.Ceiling(_paint.MeasureText(new string('0', n))) + 1, (int)_line);
    }

    protected override void OnDraw(Canvas canvas)
    {
        var cw = _paint.MeasureText("0");
        var fm = _paint.GetFontMetrics()!;
        var baseY = (_line - (fm.Descent - fm.Ascent)) / 2 - fm.Ascent;
        canvas.Save();
        canvas.ClipRect(0, 0, Width, _line);
        var total = (_anim?.Duration ?? 1) / 1000f;
        for (var i = 0; i < _text.Length; i++)
        {
            var fromRight = _text.Length - 1 - i;
            var oldIndex = _old.Length - 1 - fromRight;
            var oldChar = oldIndex >= 0 ? _old[oldIndex] : ' ';
            var x = i * cw;
            var ch = _text[i].ToString();
            if (_t >= 1 || oldChar == _text[i]) { canvas.DrawText(ch, x, baseY, _paint); continue; }
            // This column starts 24 ms after the one to its right.
            var delay = fromRight * 0.024f / Math.Max(0.001f, total);
            var p = Math.Clamp((_t - delay) / Math.Max(0.001f, 1 - delay), 0, 1);
            p = Spring.Default.GetInterpolation(p);
            canvas.DrawText(oldChar.ToString(), x, baseY - p * _line, _paint);
            canvas.DrawText(ch, x, baseY + (1 - p) * _line, _paint);
        }
        canvas.Restore();
    }
}

/// <summary>
/// The window's background: the page colour, and the bar's colour under the phone's own navigation bar, so the bar runs
/// on to the bottom edge.
/// </summary>
public sealed class FrameBackground(View owner) : Drawable
{
    private readonly Paint _paint = new();
    /// <summary>The colour under the navigation bar when it is not the bar's (the light look's scrolled strip).</summary>
    public Color? Bottom { get; set; }
    public override void Draw(Canvas canvas)
    {
        _paint.Color = Ui.Bg;
        canvas.DrawRect(Bounds, _paint);
        var bottom = owner.PaddingBottom;
        if (bottom <= 0) return;
        _paint.Color = Bottom ?? Ui.Surface;
        canvas.DrawRect(Bounds.Left, Bounds.Bottom - bottom, Bounds.Right, Bounds.Bottom, _paint);
    }
    public override void SetAlpha(int alpha) { }
    public override void SetColorFilter(ColorFilter? colorFilter) { }
    [Obsolete("Required by Drawable")] public override int Opacity => (int)Format.Opaque;
}
