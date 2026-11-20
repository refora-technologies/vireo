using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace Vireo.Mobile;

/// <summary>Vireo's look on the phone: the desktop's colours (Themes/Theme.xaml) and font, and a few view helpers.</summary>
public static class Ui
{
    public static readonly Color Bg = Color.ParseColor("#0F1716");
    public static readonly Color Page = Color.ParseColor("#121B19");
    public static readonly Color Card = Color.ParseColor("#172220");
    public static readonly Color Card2 = Color.ParseColor("#1D2A27");
    public static readonly Color Line = Color.ParseColor("#14FFFFFF");
    public static readonly Color Text = Color.ParseColor("#EAF2F0");
    public static readonly Color Muted = Color.ParseColor("#8FA39E");
    public static readonly Color Icon = Color.ParseColor("#CFE0DB");
    public static readonly Color Accent = Color.ParseColor("#3DDBB9");
    public static readonly Color AccentInk = Color.ParseColor("#04241D");
    public static readonly Color AccentSoft = Color.ParseColor("#243DDBB9");
    public static readonly Color AccentLine = Color.ParseColor("#5A3DDBB9");
    public static readonly Color Warn = Color.ParseColor("#F2C46D");
    public static readonly Color Danger = Color.ParseColor("#FF6B6B");
    public static readonly Color Private = Color.ParseColor("#13111A");
    public static readonly Color PrivateAccent = Color.ParseColor("#B9A7FF");

    private static Typeface? s_regular, s_medium, s_semi, s_bold;
    public static Typeface Regular(Context c) => s_regular ??= Load(c, "PlusJakartaSans-Regular.ttf");
    public static Typeface Medium(Context c) => s_medium ??= Load(c, "PlusJakartaSans-Medium.ttf");
    public static Typeface SemiBold(Context c) => s_semi ??= Load(c, "PlusJakartaSans-SemiBold.ttf");
    public static Typeface Bold(Context c) => s_bold ??= Load(c, "PlusJakartaSans-Bold.ttf");
    private static Typeface Load(Context c, string file)
    {
        try { return Typeface.CreateFromAsset(c.Assets, "fonts/" + file)!; }
        catch { return Typeface.Default!; }
    }

    public static int Dp(Context c, float dp) => (int)TypedValue.ApplyDimension(ComplexUnitType.Dip, dp, c.Resources!.DisplayMetrics);

    public static GradientDrawable Round(Context c, Color fill, float radiusDp, Color? stroke = null, float strokeDp = 1)
    {
        var d = new GradientDrawable();
        d.SetColor(fill);
        d.SetCornerRadius(Dp(c, radiusDp));
        if (stroke is { } s) d.SetStroke(Math.Max(1, Dp(c, strokeDp)), s);
        return d;
    }

    /// <summary>A touch ripple over a shape, the way Android buttons answer a tap.</summary>
    public static Drawable Pressable(Context c, Drawable content, bool round = false) =>
        new RippleDrawable(Android.Content.Res.ColorStateList.ValueOf(Color.ParseColor("#22FFFFFF")), content, round ? new ShapeDrawable(new Android.Graphics.Drawables.Shapes.OvalShape()) : content);

    public static TextView Label(Context c, string text, float sp = 14, Color? color = null, Typeface? face = null)
    {
        var t = new TextView(c) { Text = text };
        t.SetTextSize(ComplexUnitType.Sp, sp);
        t.SetTextColor(color ?? Text);
        t.Typeface = face ?? Regular(c);
        t.SetIncludeFontPadding(false);
        return t;
    }

    /// <summary>An icon drawn from an SVG-like path (24 x 24 box), stroked or filled, in one colour.</summary>
    public static Drawable Glyph(Context c, string path, Color color, float sizeDp = 22, bool fill = false, float stroke = 2f) =>
        new GlyphDrawable(Dp(c, sizeDp), path, color, fill, stroke * Dp(c, sizeDp) / 24f);

    public static LinearLayout.LayoutParams Wrap(int gravity = -1) => new(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = gravity < 0 ? GravityFlags.NoGravity : (GravityFlags)gravity };
    public static LinearLayout.LayoutParams Fill(float weight = 0) => new(0, ViewGroup.LayoutParams.WrapContent, weight);
}

/// <summary>Simple icons from path strings (move, line, curve, close), so no image files are needed.</summary>
public sealed class GlyphDrawable : Drawable
{
    private readonly int _size;
    private readonly Path _path;
    private readonly Paint _paint;

    public GlyphDrawable(int size, string svgPath, Color color, bool fill, float strokeWidth)
    {
        _size = size;
        _path = SvgPath.Parse(svgPath, size / 24f);
        _paint = new Paint(PaintFlags.AntiAlias) { Color = color, StrokeWidth = strokeWidth, StrokeCap = Paint.Cap.Round, StrokeJoin = Paint.Join.Round };
        _paint.SetStyle(fill ? Paint.Style.Fill : Paint.Style.Stroke);
    }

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

/// <summary>Reads the small subset of SVG path data the icons use: M L H V C Q Z (absolute and relative) and circles as "O cx cy r".</summary>
public static class SvgPath
{
    public static Path Parse(string d, float scale)
    {
        var p = new Path();
        var tokens = Tokens(d).ToList();
        float x = 0, y = 0, sx = 0, sy = 0;
        var i = 0;
        char cmd = 'M';
        float N() => float.Parse(tokens[i++], System.Globalization.CultureInfo.InvariantCulture);
        while (i < tokens.Count)
        {
            if (char.IsLetter(tokens[i][0])) cmd = tokens[i++][0];
            var rel = char.IsLower(cmd);
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M': { var nx = N(); var ny = N(); x = rel ? x + nx : nx; y = rel ? y + ny : ny; sx = x; sy = y; p.MoveTo(x * scale, y * scale); cmd = rel ? 'l' : 'L'; break; }
                case 'L': { var nx = N(); var ny = N(); x = rel ? x + nx : nx; y = rel ? y + ny : ny; p.LineTo(x * scale, y * scale); break; }
                case 'H': { var nx = N(); x = rel ? x + nx : nx; p.LineTo(x * scale, y * scale); break; }
                case 'V': { var ny = N(); y = rel ? y + ny : ny; p.LineTo(x * scale, y * scale); break; }
                case 'C':
                {
                    float x1 = N(), y1 = N(), x2 = N(), y2 = N(), nx = N(), ny = N();
                    if (rel) { x1 += x; y1 += y; x2 += x; y2 += y; nx += x; ny += y; }
                    p.CubicTo(x1 * scale, y1 * scale, x2 * scale, y2 * scale, nx * scale, ny * scale); x = nx; y = ny; break;
                }
                case 'Q':
                {
                    float x1 = N(), y1 = N(), nx = N(), ny = N();
                    if (rel) { x1 += x; y1 += y; nx += x; ny += y; }
                    p.QuadTo(x1 * scale, y1 * scale, nx * scale, ny * scale); x = nx; y = ny; break;
                }
                case 'O': { float cx = N(), cy = N(), r = N(); p.AddCircle(cx * scale, cy * scale, r * scale, Path.Direction.Cw!); break; }
                case 'Z': p.Close(); x = sx; y = sy; break;
                default: i++; break;
            }
        }
        return p;
    }

    private static IEnumerable<string> Tokens(string d)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var ch in d)
        {
            if (char.IsLetter(ch)) { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } yield return ch.ToString(); }
            else if (ch is ' ' or ',') { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } }
            else if (ch == '-' && sb.Length > 0 && sb[^1] != 'e') { yield return sb.ToString(); sb.Clear(); sb.Append(ch); }
            else sb.Append(ch);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }
}

/// <summary>The icons, as path data on a 24 x 24 box.</summary>
public static class Icons
{
    public const string Shield = "M12 3 L20 6 V12 C20 17 16.5 20 12 21 C7.5 20 4 17 4 12 V6 Z";
    public const string Menu = "O12 5 2 O12 12 2 O12 19 2";
    public const string Search = "O11 11 7 M20 20 L16 16";
    public const string Lock = "M5 11 H19 V20 H5 Z M8 11 V8 C8 3 16 3 16 8 V11";
    public const string Plus = "M12 5 V19 M5 12 H19";
    public const string Close = "M6 6 L18 18 M18 6 L6 18";
    public const string Back = "M15 5 L8 12 L15 19";
    public const string Forward = "M9 5 L16 12 L9 19";
    public const string Reload = "M19 12 C19 16 16 19 12 19 C8 19 5 16 5 12 C5 8 8 5 12 5 C14.5 5 16.5 6 18 8 M18 3 V8 H13";
    public const string Download = "M12 4 V16 M6 10 L12 16 L18 10 M5 20 H19";
    public const string Bookmark = "M6 3 H18 V21 L12 17 L6 21 Z";
    public const string History = "O12 12 8 M12 8 V12 L15 14";
    public const string Video = "M3 6 H21 V18 H3 Z M10 9 L15 12 L10 15 Z";
    public const string Grid = "M4 4 H11 V11 H4 Z M13 4 H20 V11 H13 Z M4 13 H11 V20 H4 Z M13 13 H20 V20 H13 Z";
    public const string Find = "O11 11 6 M20 20 L16 16";
    public const string Share = "M7 12 L12 7 L17 12 M12 7 V20";
    public const string Desktop = "M3 5 H21 V17 H3 Z M8 21 H16";
    public const string Settings = "O12 12 3 M12 2 V5 M12 19 V22 M2 12 H5 M19 12 H22 M5 5 L7 7 M17 17 L19 19 M5 19 L7 17 M17 7 L19 5";
    public const string Private = "O8 14 3 O16 14 3 M3 10 H21";
    public const string Check = "M5 12.5 L9.5 17 L19 7";
    public const string Pause = "M7 5 H10 V19 H7 Z M14 5 H17 V19 H14 Z";
    public const string Play = "M7 5 V19 L18 12 Z";
    public const string Open = "M14 4 H20 V10 M20 4 L11 13 M18 14 V19 H5 V6 H10";
    public const string Trash = "M5 7 H19 M9 7 V4 H15 V7 M7 7 L8 20 H16 L17 7";
    public const string Star = "M12 3 L14.6 9 L21 9.3 L16 13.4 L17.8 20 L12 16.3 L6.2 20 L8 13.4 L3 9.3 L9.4 9 Z";
    public const string Copy = "M9 9 H19 V19 H9 Z M15 9 V5 H5 V15 H9";
    public const string Paste = "M8 4 H16 V7 H8 Z M8 5 H5 V21 H19 V5 H16";
    public const string Globe = "O12 12 9 M3 12 H21 M12 3 C8 8 8 16 12 21 M12 3 C16 8 16 16 12 21";
    public const string Edit = "M4 20 H8 L19 9 L15 5 L4 16 Z M13 7 L17 11";
    public const string FillIn = "M17 17 L7 7 M7 15 V7 H15";
    public const string Undo = "M9 7 L4 12 L9 17 M4 12 H15 C18 12 20 14 20 17";
}

/// <summary>
/// Rounded corners for the page without clipping it: the four corner pieces outside a rounded rectangle, painted in the
/// frame's colour over the page. It never changes while scrolling, so it costs almost nothing to draw.
/// </summary>
public sealed class CornerMask : Android.Views.View
{
    private readonly Paint _paint = new(PaintFlags.AntiAlias);
    private readonly float _radius;
    private Path? _path;

    public CornerMask(Context c, Color color, float radius) : base(c)
    {
        _radius = radius;
        _paint.Color = color;
        Clickable = false;
        Focusable = false;
        ImportantForAccessibility = Android.Views.ImportantForAccessibility.No;
    }

    public void SetColor(Color color) { _paint.Color = color; Invalidate(); }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        var outer = new Path();
        outer.AddRect(0, 0, w, h, Path.Direction.Cw!);
        var inner = new Path();
        inner.AddRoundRect(0, 0, w, h, _radius, _radius, Path.Direction.Cw!);
        outer.InvokeOp(inner, Path.Op.Difference!);
        _path = outer;
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (_path is not null) canvas.DrawPath(_path, _paint);
    }
}
