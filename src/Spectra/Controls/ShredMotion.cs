using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Spectra.Services;

namespace Spectra.Controls;

/// <summary>
/// How tabs go when they are shredded, the same five as on the phone (Settings, Tabs: Shred animation). Bubble is the
/// default: the tabs melt into one drop of liquid that swells into a bubble and pops. The others: Ribbons, Into the button,
/// Slash and Cross-cut. Each is a timeline in milliseconds drawn on three layers over All tabs: the scene (cut off at the
/// grid's edges), the liquid (blurred and cut back to a hard edge by <see cref="GooEffect"/>, so drops join with a neck,
/// as water does) and the layer over both.
/// </summary>
public static class ShredMotion
{
    public static readonly string[] Kinds = ["bubble", "ribbons", "button", "slash", "crosscut"];

    internal static ShredPlay Make(string kind, ShredScene s) => kind switch
    {
        "ribbons" => new ShredRibbons(s),
        "button" => new ShredIntoButton(s),
        "slash" => new ShredSlash(s),
        "crosscut" => new ShredCrossCut(s),
        _ => new ShredBubble(s),
    };
}

/// <summary>What a shred plays on, in All tabs' own units.</summary>
internal sealed class ShredScene
{
    public required List<ShredCard> Cards { get; init; }
    public double Width { get; init; }
    public double Top { get; init; }
    public double Bottom { get; init; }
    public Point Button { get; init; }
    public bool Light { get; init; }
    public Color Bg { get; init; }
}

/// <summary>A card being shredded: its picture, where it was, and the colours taken from it.</summary>
internal sealed class ShredCard
{
    public required BitmapSource Img { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double W { get; init; }
    public double H { get; init; }
    /// <summary>Pixels of the picture per unit of the window.</summary>
    public double Scale => Img.PixelWidth / Math.Max(1, W);
    public Color Col { get; private set; } = Colors.Gray;
    public Color Pc { get; private set; } = Colors.Gray;
    public Color Back { get; private set; } = Colors.LightGray;

    public static ShredCard From(BitmapSource img, double x, double y, double w, double h)
    {
        var c = new ShredCard { Img = img, X = x, Y = y, W = w, H = h };
        try
        {
            var small = new FormatConvertedBitmap(new TransformedBitmap(img, new ScaleTransform(4.0 / img.PixelWidth, 6.0 / img.PixelHeight)), PixelFormats.Bgra32, null, 0);
            var px = new byte[small.PixelWidth * small.PixelHeight * 4];
            small.CopyPixels(px, small.PixelWidth * 4, 0);
            double r = 0, g = 0, b = 0, n = 0, tr = 0, tg = 0, tb = 0, tn = 0;
            for (var j = 0; j < small.PixelHeight; j++)
                for (var i = 0; i < small.PixelWidth; i++)
                {
                    var o = (j * small.PixelWidth + i) * 4;
                    if (px[o + 3] < 128) continue;
                    b += px[o]; g += px[o + 1]; r += px[o + 2]; n++;
                    if (j <= 1) { tb += px[o]; tg += px[o + 1]; tr += px[o + 2]; tn++; }
                }
            if (n == 0) return c;
            var avg = Color.FromRgb((byte)(r / n), (byte)(g / n), (byte)(b / n));
            var top = tn > 0 ? Color.FromRgb((byte)(tr / tn), (byte)(tg / tn), (byte)(tb / tn)) : avg;
            c.Col = Rich(avg, .5, .86);
            c.Pc = Rich(top, .45, .92);
            var lum = (.2126 * avg.R + .7152 * avg.G + .0722 * avg.B) / 255;
            c.Back = ShredPlay.Mix(avg, lum > .5 ? Color.FromRgb(0xEC, 0xEC, 0xEA) : Color.FromRgb(0x2A, 0x2A, 0x2E), .6);
        }
        catch { /* grey it is */ }
        return c;
    }

    /// <summary>A part of the picture, by its place on the card.</summary>
    public BitmapSource Part(double x, double y, double w, double h)
    {
        var s = Scale;
        int px = Math.Clamp((int)(x * s), 0, Img.PixelWidth - 1), py = Math.Clamp((int)(y * s), 0, Img.PixelHeight - 1);
        int pw = Math.Clamp((int)Math.Ceiling(w * s), 1, Img.PixelWidth - px), ph = Math.Clamp((int)Math.Ceiling(h * s), 1, Img.PixelHeight - py);
        var part = new CroppedBitmap(Img, new Int32Rect(px, py, pw, ph));
        part.Freeze();
        return part;
    }

    private static Color Rich(Color c, double minV, double maxV)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s = max == 0 ? 0 : (max - min) / max, v = max;
        if (max != min)
        {
            var d = max - min;
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6;
        }
        s = Math.Min(1, s * 1.3 + .12);
        v = Math.Clamp(v, minV, maxV);
        var k = (int)(h * 6);
        var f = h * 6 - k;
        double p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        var (rr, gg, bb) = (k % 6) switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return Color.FromRgb((byte)(rr * 255), (byte)(gg * 255), (byte)(bb * 255));
    }
}

/// <summary>A layer that draws whatever it is given (the shred's scene, liquid or top layer).</summary>
internal sealed class ShredLayer(Action<DrawingContext> draw) : FrameworkElement
{
    protected override void OnRender(DrawingContext dc) => draw(dc);
}

/// <summary>
/// The liquid's hard edge: a pixel shader that cuts a blurred layer back where its cover passes 40%. Compiled from
/// Assets/goo.fx with scripts/compile-shader.ps1. Null when it cannot load (the liquid then stays soft).
/// </summary>
internal sealed class GooEffect : ShaderEffect
{
    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(GooEffect), 0);
    private static PixelShader? s_shader;
    private static bool s_failed;

    private GooEffect()
    {
        PixelShader = s_shader;
        UpdateShaderValue(InputProperty);
    }

    public Brush Input { get => (Brush)GetValue(InputProperty); set => SetValue(InputProperty, value); }

    public static GooEffect? TryCreate()
    {
        if (s_failed) return null;
        try
        {
            if (s_shader is null)
            {
                var shader = new PixelShader();
                using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", "goo.ps"));
                shader.SetStreamSource(file);
                shader.Freeze();
                s_shader = shader;
            }
            return new GooEffect();
        }
        catch { s_failed = true; return null; }
    }
}

/// <summary>One shred's timeline. Times in milliseconds from the start; sizes in the window's units.</summary>
internal abstract class ShredPlay
{
    protected readonly ShredScene S;
    protected readonly List<ShredCard> Cards;

    /// <summary>When the tabs are gone (the grid closes up then); the bits may go on until <see cref="Tail"/>.</summary>
    public double End { get; protected set; }
    public double Tail { get; protected set; }
    public virtual bool Liquid => false;

    protected ShredPlay(ShredScene s) { S = s; Cards = s.Cards; }

    public virtual void Scene(DrawingContext dc, double t) { }
    public virtual void Goo(DrawingContext dc, double t) { }
    public virtual double GooAlpha(double t) => 1;
    public virtual void Over(DrawingContext dc, double t) { }
    /// <summary>How much the shred button is chewing (0-1).</summary>
    public virtual double Chew(double t) => 0;

    public static Color Red => App.LightLook ? Color.FromRgb(0xC2, 0x1A, 0x3A) : Color.FromRgb(0xD4, 0x2A, 0x4A);

    protected static void Card(DrawingContext dc, ShredCard k, double x, double y, double scale = 1, double sx = 1, double sy = 1, double rot = 0, double alpha = 1)
    {
        if (alpha <= 0) return;
        var m = Matrix.Identity;
        m.Translate(-k.W / 2, -k.H / 2);
        m.Scale(scale * sx, scale * sy);
        if (rot != 0) m.Rotate(Deg(rot));
        m.Translate(x + k.W / 2, y + k.H / 2);
        dc.PushTransform(new MatrixTransform(m));
        if (alpha < 1) dc.PushOpacity(alpha);
        dc.DrawImage(k.Img, new Rect(0, 0, k.W, k.H));
        if (alpha < 1) dc.Pop();
        dc.Pop();
    }

    protected static void Turned(DrawingContext dc, double cx, double cy, double rot, double sy = 1)
    {
        var m = Matrix.Identity;
        if (sy != 1) m.Scale(1, sy);
        if (rot != 0) m.Rotate(Deg(rot));
        m.Translate(cx, cy);
        dc.PushTransform(new MatrixTransform(m));
    }

    private static readonly Dictionary<uint, SolidColorBrush> s_brushes = [];
    /// <summary>A solid brush, kept (frozen) for the colour.</summary>
    protected static SolidColorBrush B(Color c, double a = 1)
    {
        var col = Color.FromArgb((byte)(Clamp(a) * c.A), c.R, c.G, c.B);
        var key = (uint)(col.A << 24 | col.R << 16 | col.G << 8 | col.B);
        if (s_brushes.TryGetValue(key, out var b)) return b;
        b = new SolidColorBrush(col);
        b.Freeze();
        if (s_brushes.Count < 4096) s_brushes[key] = b;
        return b;
    }

    protected static Pen P(Color c, double width, double a = 1)
    {
        var p = new Pen(B(c, a), width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    public static double Clamp(double v, double a = 0, double b = 1) => Math.Max(a, Math.Min(b, v));
    public static double Lerp(double a, double b, double p) => a + (b - a) * p;
    public static double EaseOut(double p) => 1 - Math.Pow(1 - Clamp(p), 3);
    public static double EaseIn(double p) { p = Clamp(p); return p * p * p; }
    public static double EaseInOut(double p) { p = Clamp(p); return p < .5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2; }
    /// <summary>Signal's springs are critically damped: progress after <paramref name="ms"/> at stiffness w*w.</summary>
    public static double SpringP(double ms, double w) { if (ms <= 0) return 0; var t = ms / 1000; return 1 - (1 + w * t) * Math.Exp(-w * t); }
    public static double Deg(double rad) => rad * 180 / Math.PI;
    public static Color Mix(Color a, Color b, double p) => Color.FromArgb((byte)Lerp(a.A, b.A, p), (byte)Lerp(a.R, b.R, p), (byte)Lerp(a.G, b.G, p), (byte)Lerp(a.B, b.B, p));
}

/// <summary>Windows' animations are off: the cards just fade.</summary>
internal sealed class ShredFade : ShredPlay
{
    public ShredFade(ShredScene s) : base(s) { End = Tail = 320; }

    public override void Scene(DrawingContext dc, double t)
    {
        var a = 1 - Clamp((t - 60) / 250);
        foreach (var k in Cards) Card(dc, k, k.X, k.Y, alpha: a);
    }
}

/// <summary>
/// Cross-cut: cut lines race across each card, a bright point at each blade's tip; then it bursts from the middle out into
/// pieces that tumble (showing their plain backs) and fall out of sight. Cards go 70 ms apart.
/// </summary>
internal sealed class ShredCrossCut : ShredPlay
{
    private const int Cols = 6, Rows = 6;
    private sealed record Chip(double Cx, double Cy, BitmapSource Img, double Delay, double Vx, double Vy, double Wf, double Vr, double G);
    private readonly double[] _s, _burst;
    private readonly List<Chip>[] _chips;

    public ShredCrossCut(ShredScene s) : base(s)
    {
        _s = new double[Cards.Count];
        _burst = new double[Cards.Count];
        _chips = new List<Chip>[Cards.Count];
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var r = new Random(202 + i * 31);
            _s[i] = 120 + i * 70;
            _burst[i] = _s[i] + 190;
            double cw = k.W / Cols, ch = k.H / Rows;
            var list = new List<Chip>();
            for (var j = 0; j < Rows; j++)
                for (var c = 0; c < Cols; c++)
                {
                    double cx = c * cw, cy = j * ch;
                    if (k.Y + cy >= S.Bottom) continue;
                    double dx = cx + cw / 2 - k.W / 2, dy = cy + ch / 2 - k.H / 2, len = Math.Max(1, Math.Sqrt(dx * dx + dy * dy));
                    list.Add(new Chip(cx, cy, k.Part(cx, cy, cw, ch), len / 127 * 55 + r.NextDouble() * 18,
                        dx / len * (.05 + r.NextDouble() * .13) + (r.NextDouble() - .5) * .03,
                        dy / len * .05 - (.08 + r.NextDouble() * .2),
                        (.009 + r.NextDouble() * .02) * (r.NextDouble() < .5 ? -1 : 1), (r.NextDouble() - .5) * .008, .0019 + r.NextDouble() * .0006));
                }
            _chips[i] = list;
        }
        var last = _burst.Max();
        End = last + 240;
        Tail = last + 1500;
    }

    public override void Scene(DrawingContext dc, double t)
    {
        var cut = P(S.Bg, 1.4);
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            double cw = k.W / Cols, ch = k.H / Rows;
            if (lt < 0) { Card(dc, k, k.X, k.Y); continue; }
            if (t < _burst[i])
            {
                Card(dc, k, k.X, k.Y, 1 - .015 * Math.Sin(Math.PI * lt / 190));
                var tips = new List<Point>();
                for (var n = 1; n < Cols; n++)
                {
                    var p = EaseOut(Clamp((lt - n * 9) / 110));
                    if (p <= 0) continue;
                    var x = k.X + n * cw;
                    dc.DrawLine(cut, new Point(x, k.Y), new Point(x, k.Y + k.H * p));
                    if (p < 1) tips.Add(new Point(x, k.Y + k.H * p));
                }
                for (var j = 1; j < Rows; j++)
                {
                    var p = EaseOut(Clamp((lt - 60 - j * 9) / 110));
                    if (p <= 0) continue;
                    var y = k.Y + j * ch;
                    dc.DrawLine(cut, new Point(k.X, y), new Point(k.X + k.W * p, y));
                    if (p < 1) tips.Add(new Point(k.X + k.W * p, y));
                }
                foreach (var tip in tips)
                {
                    dc.DrawEllipse(B(Red, .35), null, tip, 4, 4);
                    dc.DrawEllipse(Brushes.White, null, tip, 1.6, 1.6);
                }
                continue;
            }
            const double gap = .35;
            foreach (var p in _chips[i])
            {
                var a = t - _burst[i] - p.Delay;
                var box = new Rect(-cw / 2 + gap, -ch / 2 + gap, cw - 2 * gap, ch - 2 * gap);
                if (a <= 0) { dc.DrawImage(p.Img, new Rect(k.X + p.Cx + gap, k.Y + p.Cy + gap, cw - 2 * gap, ch - 2 * gap)); continue; }
                const double tau = 420;
                var x = k.X + p.Cx + p.Vx * tau * (1 - Math.Exp(-a / tau));
                var y = k.Y + p.Cy + p.Vy * a + .5 * p.G * a * a;
                if (y > S.Bottom + 4) continue;
                var sy = Math.Cos(p.Wf * a);
                Turned(dc, x + cw / 2, y + ch / 2, p.Vr * a, Math.Abs(sy) < .02 ? .02 : sy);
                if (sy > 0) dc.DrawImage(p.Img, box);
                else dc.DrawRectangle(B(k.Back), null, box);
                var shade = (1 - Math.Abs(sy)) * .5;
                if (shade > .03) dc.DrawRectangle(B(Colors.Black, Math.Round(shade * 16) / 16), null, box);
                dc.Pop();
            }
        }
    }
}

/// <summary>
/// Ribbons: a blade runs up each card opening slits; the strips let go a few ms apart and fall as paper ribbons that curl
/// and twist more the further they fall, darker where they turn away, showing their plain back where they turn over.
/// </summary>
internal sealed class ShredRibbons : ShredPlay
{
    private const int N = 8, Segs = 8;
    private sealed record Strip(int J, BitmapSource[] Parts, double Delay, double Vx, double Vr, double Ph, double Ph2, double F, double G, double Amp, double Tw);
    private readonly double[] _s, _rel;
    private readonly List<Strip>[] _strips;

    public ShredRibbons(ShredScene s) : base(s)
    {
        _s = new double[Cards.Count];
        _rel = new double[Cards.Count];
        _strips = new List<Strip>[Cards.Count];
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var r = new Random(303 + i * 17);
            _s[i] = 120 + i * 80;
            _rel[i] = _s[i] + 170;
            double sw = k.W / N, sh = k.H / Segs;
            var list = new List<Strip>();
            for (var j = 0; j < N; j++)
            {
                var parts = Enumerable.Range(0, Segs).Select(q => k.Part(j * sw, q * sh, sw, sh)).ToArray();
                var st = new Strip(j, parts, r.NextDouble() * 110, (j - (N - 1) / 2.0) * .012 + (r.NextDouble() - .5) * .03, (r.NextDouble() - .5) * .0007,
                    r.NextDouble() * 6.28, r.NextDouble() * 6.28, .018 + r.NextDouble() * .014, .0016 + r.NextDouble() * .0005, 3 + r.NextDouble() * 5, 1 + r.NextDouble() * .9);
                list.Add(st);
                Tail = Math.Max(Tail, _rel[i] + st.Delay + Math.Sqrt(2 * Math.Max(0, S.Bottom + 4 - k.Y) / st.G));
            }
            _strips[i] = list;
        }
        End = _rel.Max() + 340;
        Tail = Math.Max(Tail, End);
    }

    public override void Scene(DrawingContext dc, double t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            double sw = k.W / N, sh = k.H / Segs;
            if (lt < 0) { Card(dc, k, k.X, k.Y); continue; }
            if (t < _rel[i])
            {
                var p = EaseInOut(lt / 170);
                var ytip = k.Y + k.H * (1 - p);
                Card(dc, k, k.X, k.Y);
                var cut = P(S.Bg, 1.3);
                for (var j = 1; j < N; j++) { var x = k.X + j * sw; dc.DrawLine(cut, new Point(x, k.Y + k.H), new Point(x, ytip)); }
                var blade = new LinearGradientBrush(new GradientStopCollection { new(Color.FromArgb(0, 255, 255, 255), 0), new(Color.FromArgb(242, 255, 255, 255), .5), new(Color.FromArgb(0, 255, 255, 255), 1) }, new Point(0, 0), new Point(1, 0));
                dc.DrawLine(new Pen(blade, 1.5), new Point(k.X - 6, ytip), new Point(k.X + k.W + 6, ytip));
                continue;
            }
            foreach (var st in _strips[i])
            {
                var a = t - _rel[i] - st.Delay;
                if (a <= 0)
                {
                    for (var q = 0; q < Segs; q++) dc.DrawImage(st.Parts[q], new Rect(k.X + st.J * sw, k.Y + q * sh, sw, sh + .4));
                    continue;
                }
                var dy = .5 * st.G * a * a;
                if (k.Y + dy > S.Bottom + 4) continue;
                var curl = st.Amp * Clamp(a / 450);
                var twist = st.Tw * Clamp(a / 550);
                Turned(dc, k.X + st.J * sw + sw / 2 + st.Vx * a, k.Y + dy, st.Vr * a);
                for (var q = 0; q < Segs; q++)
                {
                    var ly = q * sh + sh / 2;
                    var ang = ly * st.F + st.Ph + a * .011;
                    var ox = curl * Math.Sin(ang);
                    var slope = curl * st.F * Math.Cos(ang);
                    var cw = Math.Cos(twist * Math.Sin(ly * .021 + st.Ph2 + a * .008));
                    var wv = Math.Max(.4, (sw - .6) * Math.Abs(cw));
                    var box = new Rect(ox - wv / 2, q * sh, wv, sh + .5);
                    if (cw > 0) dc.DrawImage(st.Parts[q], box);
                    else dc.DrawRectangle(B(k.Back), null, box);
                    var shade = (1 - Math.Abs(cw)) * .38 + Math.Max(0, -slope) * .06;
                    if (shade > .03) dc.DrawRectangle(B(Colors.Black, Math.Round(Clamp(shade) * 16) / 16), null, box);
                }
                dc.Pop();
            }
        }
    }
}

/// <summary>
/// Into the button: the cards fly together to the middle and stack, fanned a little; the stack squeezes once, then curves
/// into the shred button, shrinking and turning as it goes. The button turns red and chews, a ring pulses out and a few
/// shreds drop from it.
/// </summary>
internal sealed class ShredIntoButton : ShredPlay
{
    private readonly double _cx, _cy, _squeeze, _f0, _a;
    private readonly double[] _g, _rot;
    private readonly (double X, double Vy, double Vx, double Dl, Color Col)[] _spit;

    public ShredIntoButton(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _cx = S.Width / 2;
        _cy = S.Top + (S.Bottom - S.Top) * .47;
        _g = new double[n];
        _rot = new double[n];
        for (var i = 0; i < n; i++)
        {
            _g[i] = 80 + i * 38;
            _rot[i] = (i - (n - 1) / 2.0) * .05 + (new Random(i + 9).NextDouble() - .5) * .03;
        }
        _squeeze = 80 + (n - 1) * 38 + 330;
        _f0 = _squeeze + 150;
        _a = _f0 + 430;
        var r = new Random(9);
        _spit = Enumerable.Range(0, 14).Select(_ => ((r.NextDouble() - .5) * 16, .05 + r.NextDouble() * .09, (r.NextDouble() - .5) * .05, r.NextDouble() * 120, Cards[r.Next(n)].Col)).ToArray();
        End = _a + 280;
        Tail = _a + 560;
    }

    private (double X, double Y, double S, double Rot, double Sy, double Alpha) Pose(int i, double t)
    {
        var k = Cards[i];
        var n = Cards.Count;
        var p = SpringP(t - _g[i], 17);
        double x = Lerp(k.X + k.W / 2, _cx, p), y = Lerp(k.Y + k.H / 2, _cy, p), sc = Lerp(1, .8, p), rot = Lerp(0, _rot[i], p), sy = 1, alpha = 1;
        if (t > _squeeze && t < _squeeze + 150) { var q = Math.Sin(Math.PI * (t - _squeeze) / 150); sy = 1 - .07 * q; sc *= 1 + .03 * q; }
        if (t > _f0)
        {
            var lag = (n - 1 - i) * 14;
            var u = Clamp((t - _f0 - lag) / (_a - _f0 - (n - 1) * 14));
            var w = EaseInOut(u);
            // The curve swings out to the side away from the button before it dives in.
            double bx = S.Button.X, by = S.Button.Y, qx = _cx + (bx < _cx ? 160 : -160), qy = (_cy + by) / 2 + 120;
            x = (1 - w) * (1 - w) * _cx + 2 * (1 - w) * w * qx + w * w * bx;
            y = (1 - w) * (1 - w) * _cy + 2 * (1 - w) * w * qy + w * w * by;
            sc = Lerp(.8, .06, EaseIn(u) * .7 + w * .3);
            rot = _rot[i] * (1 - w) + w * .5;
            alpha = 1 - Clamp((u - .82) / .18);
        }
        return (x - k.W / 2, y - k.H / 2, sc, rot, sy, alpha);
    }

    public override void Scene(DrawingContext dc, double t)
    {
        if (t >= _f0) return;
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            if (t < _g[i]) { Card(dc, k, k.X, k.Y); continue; }
            var q = Pose(i, t);
            Card(dc, k, q.X, q.Y, q.S, sy: q.Sy, rot: q.Rot);
        }
    }

    public override void Over(DrawingContext dc, double t)
    {
        if (t >= _f0 && t < _a + 20)
            for (var i = 0; i < Cards.Count; i++) { var q = Pose(i, t); Card(dc, Cards[i], q.X, q.Y, q.S, rot: q.Rot, alpha: q.Alpha); }
        var a = t - _a;
        if (a <= 0 || a >= 560) return;
        var k = a / 560;
        dc.DrawEllipse(null, P(Red, 2, .55 * (1 - k)), S.Button, 24 + 46 * EaseOut(k), 24 + 46 * EaseOut(k));
        foreach (var s in _spit)
        {
            var st = a - s.Dl;
            if (st < 0 || st > 320) continue;
            dc.DrawRectangle(B(s.Col, 1 - st / 320), null, new Rect(S.Button.X + s.X + s.Vx * st, S.Button.Y + 10 + s.Vy * st + .0006 * st * st, 1.6, 5));
        }
    }

    public override double Chew(double t) => Clamp((t - _a + 40) / 60) * Clamp((_a + 420 - t) / 160);
}

/// <summary>
/// Slash: one quick glowing cut per card, at a slight angle, alternating direction, 85 ms apart; the two halves slip along
/// the cut, then fall and spin apart.
/// </summary>
internal sealed class ShredSlash : ShredPlay
{
    private sealed class Half
    {
        public required Geometry Shape;
        public required Point A, B, Cen;
        public double Sg, Vn, Vr, G;
    }
    private readonly double[] _s, _split, _dir;
    private readonly Vector[] _u, _n;
    private readonly Point[] _p0, _p1;
    private readonly Half[][] _halves;

    public ShredSlash(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _s = new double[n]; _split = new double[n]; _dir = new double[n];
        _u = new Vector[n]; _n = new Vector[n]; _p0 = new Point[n]; _p1 = new Point[n];
        _halves = new Half[n][];
        for (var i = 0; i < n; i++)
        {
            var k = Cards[i];
            var r = new Random(404 + i * 7);
            _s[i] = 130 + i * 85;
            _split[i] = _s[i] + 90;
            var th = (i % 2 == 1 ? 1 : -1) * (.28 + r.NextDouble() * .16);
            _u[i] = new Vector(Math.Cos(th), Math.Sin(th));
            _n[i] = new Vector(-_u[i].Y, _u[i].X);
            _dir[i] = i % 2 == 1 ? 1 : -1;
            _halves[i] = [MakeHalf(k, _n[i], 1, r, _dir[i]), MakeHalf(k, _n[i], -1, r, _dir[i])];
            Point a = _halves[i][0].A, b = _halves[i][0].B;
            double Proj(Point p) => p.X * _u[i].X + p.Y * _u[i].Y;
            (_p0[i], _p1[i]) = (Proj(a) - Proj(b)) * _dir[i] <= 0 ? (a, b) : (b, a);
        }
        var last = _split.Max();
        End = last + 300;
        Tail = last + 1300;
    }

    private static Half MakeHalf(ShredCard k, Vector nrm, double sg, Random r, double dir)
    {
        double cx = k.W / 2, cy = k.H / 2;
        Point[] corners = [new(0, 0), new(k.W, 0), new(k.W, k.H), new(0, k.H)];
        double Side(Point p) => sg * ((p.X - cx) * nrm.X + (p.Y - cy) * nrm.Y);
        var poly = new List<Point>();
        var seg = new List<Point>();
        for (var i = 0; i < 4; i++)
        {
            Point a = corners[i], b = corners[(i + 1) % 4];
            double sa = Side(a), sb = Side(b);
            if (sa >= 0) poly.Add(a);
            if (sa * sb < 0) { var t = sa / (sa - sb); var q = new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); poly.Add(q); seg.Add(q); }
        }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(poly[0], true, true);
            ctx.PolyLineTo(poly.Skip(1).ToList(), false, false);
        }
        g.Freeze();
        return new Half
        {
            Shape = g, A = seg.Count > 0 ? seg[0] : new Point(0, cy), B = seg.Count > 1 ? seg[1] : new Point(k.W, cy),
            Cen = new Point(poly.Average(p => p.X), poly.Average(p => p.Y)), Sg = sg,
            Vn = .05 + r.NextDouble() * .05, Vr = (.0007 + r.NextDouble() * .0011) * sg * dir, G = .0022 + r.NextDouble() * .0004,
        };
    }

    public override void Scene(DrawingContext dc, double t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            if (lt < 0) { Card(dc, k, k.X, k.Y); continue; }
            if (t < _split[i])
            {
                Card(dc, k, k.X, k.Y, 1 + .012 * Math.Sin(Math.PI * lt / 90));
                Point p0 = _p0[i], p1 = _p1[i];
                var u = p1 - p0;
                u.Normalize();
                Point a = p0 - u * 16, b = p1 + u * 16;
                var h = EaseOut(lt / 90);
                var tl = Math.Max(0, h - .55);
                Point head = new(k.X + Lerp(a.X, b.X, h), k.Y + Lerp(a.Y, b.Y, h)), tail = new(k.X + Lerp(a.X, b.X, tl), k.Y + Lerp(a.Y, b.Y, tl));
                dc.DrawLine(P(Red, 7, .3), tail, head);
                var glow = new LinearGradientBrush(Color.FromArgb(0, 255, 255, 255), Colors.White, new Point(tail.X, tail.Y), new Point(head.X, head.Y)) { MappingMode = BrushMappingMode.Absolute };
                dc.DrawLine(new Pen(glow, 2.4) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, tail, head);
                continue;
            }
            var at = t - _split[i];
            var e0 = EaseOut(Clamp(at / 110));
            var a2 = Math.Max(0, at - 70);
            var shine = 1 - Clamp(at / 240);
            foreach (var h in _halves[i])
            {
                var slip = e0 * 10 * h.Sg * _dir[i];
                var off = e0 * 3 + h.Vn * a2;
                var d = _u[i] * slip + _n[i] * (h.Sg * off) + new Vector(0, .5 * h.G * a2 * a2);
                if (k.Y + d.Y > S.Bottom + 4) continue;
                var m = Matrix.Identity;
                m.Translate(-h.Cen.X, -h.Cen.Y);
                m.Rotate(Deg(h.Vr * a2));
                m.Translate(k.X + h.Cen.X + d.X, k.Y + h.Cen.Y + d.Y);
                dc.PushTransform(new MatrixTransform(m));
                dc.PushClip(h.Shape);
                dc.DrawImage(k.Img, new Rect(0, 0, k.W, k.H));
                dc.Pop();
                if (shine > 0) dc.DrawLine(P(Colors.White, 1.6, shine), h.A, h.B);
                dc.Pop();
            }
        }
    }
}

/// <summary>
/// Bubble: each tab melts as it flies to the middle (corners round off, it takes its page's colour, drops run from its
/// bottom edge pulling necks of liquid behind them); the tabs run together into one drop whose colours swirl, wobbling as
/// each one joins; it thins into a clear bubble with a rainbow film, rises a little, swells once more and pops into a
/// flash ring, curling bits of film and a spray of droplets.
/// </summary>
internal sealed class ShredBubble : ShredPlay
{
    private const double Melt = 220, Stiff = 11;
    private sealed record Drip(double T0, double Hang, double Fx, double R, double G);
    private sealed record Drop(double A, double V, double Sz, double G, double Life, Color? Col);
    private sealed record Shard(double A, double Len, double V, double Spin, int Hue);
    private readonly double[] _g, _arr, _ph;
    private readonly Drip[][] _drips;
    private readonly double _cx, _cy, _ru, _last, _i0, _i1, _pop, _r0, _r1;
    private readonly (double T, double Dx, double R)[] _ballDrips;
    private readonly Drop[] _drops;
    private readonly Shard[] _shards;
    private static readonly Color[] Hues = [Color.FromRgb(0xFF, 0x5C, 0x7A), Color.FromRgb(0xFF, 0xD4, 0x5A), Color.FromRgb(0x3D, 0xDB, 0xB9), Color.FromRgb(0x8F, 0xA3, 0xFF)];

    public override bool Liquid => true;

    public ShredBubble(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        var size = Cards.Count > 0 ? Cards.Average(c => c.W) : 248;
        _ru = Math.Clamp(size / 7.5, 18, 34);
        _cx = S.Width / 2;
        _cy = S.Top + (S.Bottom - S.Top) * .45;
        _g = new double[n]; _arr = new double[n]; _ph = new double[n];
        _drips = new Drip[n][];
        for (var i = 0; i < n; i++)
        {
            var q = new Random(700 + i * 11);
            _g[i] = 60 + Math.Min(i, 12) * 45;
            _arr[i] = _g[i] + Melt * .7 + 420;
            _ph[i] = q.NextDouble() * 6.28;
            var gi = _g[i];
            _drips[i] = Enumerable.Range(0, 6).Select(j => new Drip(gi + 30 + j * 50 + q.NextDouble() * 30, 140 + q.NextDouble() * 90, .1 + j / 5.0 * .8 + (q.NextDouble() - .5) * .1, 4 + q.NextDouble() * 3.5, .0012 + q.NextDouble() * .0007)).ToArray();
        }
        _last = _arr.Max();
        _i0 = _last + 60;
        _i1 = _i0 + 300;
        _pop = _i1 + 170;
        _r0 = _ru * Math.Sqrt(Math.Min(n, 9));
        _r1 = _r0 * 1.45 + 8;
        _ballDrips = [(_last - 130, -.28, 7), (_last + 10, .2, 6)];
        var r = new Random(707);
        _drops = Enumerable.Range(0, 44).Select(_ => new Drop(r.NextDouble() * 6.28, .16 + r.NextDouble() * .34, 1.2 + r.NextDouble() * 2.8, .0016 + r.NextDouble() * .0008, 450 + r.NextDouble() * 380, r.NextDouble() < .45 ? Cards[r.Next(n)].Col : null)).ToArray();
        _shards = Enumerable.Range(0, 12).Select(j => new Shard(j / 12.0 * 6.28 + r.NextDouble() * .3, .22 + r.NextDouble() * .3, .1 + r.NextDouble() * .12, (r.NextDouble() - .5) * .006, j % 4)).ToArray();
        End = _pop + 320;
        Tail = _pop + 900;
    }

    private (double M, double P, double X, double Y, double W, double H, double Rad) Shape(int i, double t)
    {
        var k = Cards[i];
        var m = EaseInOut(Clamp((t - _g[i]) / Melt));
        var p = SpringP(t - _g[i] - Melt * .7, Stiff);
        var q = EaseOut(p);
        var sag = 12 * m * (1 - p);
        return (m, p, Lerp(k.X + k.W / 2, _cx, p), Lerp(k.Y + k.H / 2 + sag / 2, _cy, p), Lerp(k.W * (1 - .04 * m), 2 * _ru, q), Lerp(k.H + sag, 2 * _ru, q), Lerp(12 + 16 * m, _ru, q));
    }

    private double BallR(double t)
    {
        double a = 0;
        foreach (var arr in _arr) a += EaseOut(Clamp((t - arr + 90) / 170));
        var rr = _ru * Math.Sqrt(Math.Min(a, 9));
        if (t > _i0) rr = Lerp(rr, _r1, EaseOut(Clamp((t - _i0) / (_i1 - _i0))));
        if (t > _pop - 90) rr *= 1 + .05 * EaseIn(Clamp((t - _pop + 90) / 90));
        return rr;
    }

    private double BallY(double t) => _cy - 10 * EaseInOut(Clamp((t - _i0) / (_pop - _i0)));

    private double Wob(double th, double t)
    {
        var w = .012 * Math.Sin(2 * th + t * .006);
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t <= _arr[i] - 40) continue;
            var amp = .06 * Math.Exp(-(t - _arr[i] + 40) / 240);
            if (amp < .002) continue;
            w += amp * Math.Sin(2 * th + _ph[i] + t * .018) + amp * .5 * Math.Sin(3 * th - _ph[i] + t * .025);
        }
        if (t > _i0) w += .06 * Math.Exp(-(t - _i0) / 320) * Math.Sin(2 * th + t * .02);
        if (t > _pop - 90) w += .03 * Math.Sin(2 * th + 1.2) * Clamp((t - _pop + 90) / 90);
        return w;
    }

    private Geometry Blob(double cx, double cy, double rr, double t)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var pts = new List<Point>(64);
            for (var i = 0; i < 64; i++)
            {
                var th = i / 64.0 * Math.PI * 2;
                var k = rr * (1 + Wob(th, t));
                pts.Add(new Point(cx + Math.Cos(th) * k, cy + Math.Sin(th) * k));
            }
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        g.Freeze();
        return g;
    }

    public override double GooAlpha(double t) => 1 - Clamp((t - _i0) / (_i1 - _i0));

    public override void Scene(DrawingContext dc, double t)
    {
        for (var i = 0; i < Cards.Count; i++) if (t < _g[i]) Card(dc, Cards[i], Cards[i].X, Cards[i].Y);
    }

    public override void Goo(DrawingContext dc, double t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t < _g[i]) continue;
            var col = B(Cards[i].Col);
            foreach (var d in _drips[i])
            {
                var a = t - d.T0;
                if (a < 0) continue;
                if (a < d.Hang)
                {
                    var s = Shape(i, t);
                    var k = EaseOut(a / d.Hang);
                    double x = s.X - s.W / 2 + s.W * d.Fx, y0 = s.Y + s.H / 2 - 4, y = y0 + 4 + 14 * k, r = d.R * (.45 + .55 * k);
                    dc.DrawLine(new Pen(col, r * 1.1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(x, y0), new Point(x, y));
                    dc.DrawEllipse(col, null, new Point(x, y), r, r);
                    continue;
                }
                var sh = Shape(i, d.T0 + d.Hang);
                var a2 = a - d.Hang;
                double dx = sh.X - sh.W / 2 + sh.W * d.Fx, dy = sh.Y + sh.H / 2 + 14 + .5 * d.G * a2 * a2, dr = d.R * (1 - Clamp(a2 / 1000));
                if (dy > S.Bottom + 14 || dr < .6) continue;
                dc.DrawEllipse(col, null, new Point(dx, dy), dr * .9, dr * (1 + Clamp(a2 / 300) * .25));
            }
            if (t > _arr[i] + 200) continue;
            var body = Shape(i, t);
            dc.DrawRoundedRectangle(col, null, new Rect(body.X - body.W / 2 + 3, body.Y - body.H / 2 + 3, Math.Max(0, body.W - 6), Math.Max(0, body.H - 6)), Math.Max(0, body.Rad - 3), Math.Max(0, body.Rad - 3));
        }
        var rr = BallR(t);
        var cy = BallY(t);
        if (rr <= 1 || t >= _pop) return;
        var inn = Enumerable.Range(0, Cards.Count).Where(i => t > _arr[i] - 90).ToList();
        var blob = Blob(_cx, cy, rr, t);
        dc.DrawGeometry(B(Cards[inn.Count > 0 ? inn[^1] : 0].Col), null, blob);
        dc.PushClip(blob);
        for (var n = 0; n < inn.Count; n++)
        {
            var i = inn[n];
            var f = EaseOut(Clamp((t - _arr[i] + 90) / 220));
            var an = _ph[i] + t * .0032 * (n % 2 == 1 ? 1 : -1);
            dc.DrawEllipse(B(Cards[i].Col), null, new Point(_cx + Math.Cos(an) * rr * .42, cy + Math.Sin(an) * rr * .42), rr * .5 * f, rr * .5 * f);
            dc.DrawEllipse(B(Cards[i].Pc), null, new Point(_cx - Math.Cos(an) * rr * .3, cy - Math.Sin(an) * rr * .3), rr * .22 * f, rr * .22 * f);
        }
        dc.Pop();
        var last = B(Cards[^1].Col);
        foreach (var (bt, dx, br) in _ballDrips)
        {
            var a = t - bt;
            var x = _cx + dx * rr;
            if (a < 0 && a > -160) { var k = 1 + a / 160; dc.DrawEllipse(last, null, new Point(x, cy + rr * .82 + k * 7), br * k, br * k); }
            else if (a >= 0)
            {
                double y = cy + rr * .82 + 7 + .5 * .0013 * a * a, r = br * (1 - Clamp(a / 1100));
                if (y < S.Bottom + 12) dc.DrawEllipse(last, null, new Point(x, y), r, r);
            }
        }
    }

    public override void Over(DrawingContext dc, double t)
    {
        var rr = BallR(t);
        var cy = BallY(t);
        var thin = Clamp((t - _i0) / (_i1 - _i0));
        var ink = S.Light ? Color.FromRgb(16, 22, 20) : Colors.White;
        dc.PushClip(new RectangleGeometry(new Rect(0, S.Top, S.Width, Math.Max(0, S.Bottom - S.Top))));

        // The tabs as they melt, over their liquid.
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t < _g[i] || t > _arr[i]) continue;
            var s = Shape(i, t);
            var a = 1 - Clamp((s.P - .15) / .45);
            if (a <= 0) continue;
            var k = Cards[i];
            var box = new Rect(s.X - s.W / 2, s.Y - s.H / 2, Math.Max(1, s.W), Math.Max(1, s.H));
            dc.PushOpacity(a);
            dc.PushClip(new RectangleGeometry(box, s.Rad, s.Rad));
            dc.DrawImage(k.Img, box);
            dc.DrawRectangle(B(k.Col, Clamp(s.M * .3 + s.P * .9) * .85), null, box);
            dc.Pop();
            dc.Pop();
        }

        // A glint on the liquid.
        if (rr > 8 && t < _i1)
        {
            var ga = (1 - thin) * Clamp(rr / _r0);
            Oval(dc, B(Colors.White, .75 * ga), _cx - rr * .36 + Math.Sin(t * .004) * 2, cy - rr * .42, rr * .2, rr * .1, -.6);
            dc.DrawEllipse(B(Colors.White, .3 * ga), null, new Point(_cx + rr * .4, cy + rr * .42), rr * .06, rr * .06);
        }

        // The bubble's film.
        if (t >= _i0 && t < _pop)
        {
            var dark = !S.Light;
            Color I(double a) => Color.FromArgb((byte)(Clamp(a * thin) * 255), ink.R, ink.G, ink.B);
            var fill = new RadialGradientBrush(new GradientStopCollection { new(I(.02), 0), new(I(.05), .7), new(I(dark ? .16 : .1), .93), new(I(dark ? .34 : .22), 1) })
            {
                GradientOrigin = new Point(.38, .35), Center = new Point(.5, .5), RadiusX = .51, RadiusY = .51,
            };
            var blob = Blob(_cx, cy, rr, t);
            dc.DrawGeometry(fill, null, blob);
            var film = new LinearGradientBrush(new GradientStopCollection(Hues.Append(Hues[0]).Select((h, n) => new GradientStop(Color.FromArgb((byte)(153 * thin), h.R, h.G, h.B), n / 4.0))), 0)
            {
                RelativeTransform = new RotateTransform(Deg(t * .002), .5, .5),
            };
            dc.PushOpacity(.14 * thin);
            dc.DrawGeometry(film, null, Blob(_cx, cy, rr * .97, t));
            dc.Pop();
            dc.DrawGeometry(null, new Pen(film, 2.2), Blob(_cx, cy, rr - 1, t));
            Oval(dc, B(Colors.White, .85 * thin), _cx - rr * .4, cy - rr * .44, rr * .18, rr * .08, -.65);
            Oval(dc, B(Colors.White, .45 * thin), _cx + rr * .42, cy + rr * .46, rr * .07, rr * .035, -.65);
        }

        // The pop.
        var pa = t - _pop;
        if (pa >= 0 && pa < 900)
        {
            var r1 = _r1 * 1.05;
            var pcy = BallY(_pop);
            var c = new Point(_cx, pcy);
            if (pa < 240)
            {
                var k = pa / 240;
                var ring = r1 * (1 + .45 * EaseOut(k));
                dc.DrawEllipse(null, P(ink, 2 * (1 - k) + .3, .55 * (1 - k)), c, ring, ring);
            }
            foreach (var s in _shards)
            {
                var k = pa / 300;
                if (k >= 1) continue;
                var rad = r1 + s.V * pa;
                var a0 = s.A + s.Spin * pa;
                var a1 = a0 + s.Len * (1 - k);
                var arc = new StreamGeometry();
                using (var ctx = arc.Open())
                {
                    ctx.BeginFigure(new Point(_cx + Math.Cos(a0) * rad, pcy + Math.Sin(a0) * rad), false, false);
                    ctx.ArcTo(new Point(_cx + Math.Cos(a1) * rad, pcy + Math.Sin(a1) * rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, true, false);
                }
                arc.Freeze();
                dc.DrawGeometry(null, P(Hues[s.Hue], Math.Max(.5, 2 * (1 - k)), .8 * (1 - k)), arc);
            }
            var mist = S.Light ? Color.FromRgb(120, 150, 145) : Color.FromRgb(220, 240, 236);
            foreach (var d in _drops)
            {
                if (pa > d.Life) continue;
                var k = pa / d.Life;
                var rad = r1 + d.V * pa;
                double x = _cx + Math.Cos(d.A) * rad, y = pcy + Math.Sin(d.A) * rad + .5 * d.G * pa * pa, sz = d.Sz * (1 - k * .4);
                dc.DrawEllipse(d.Col is { } col ? B(col, 1 - k) : B(mist, .85 * (1 - k)), null, new Point(x, y), sz, sz);
                dc.DrawEllipse(B(Colors.White, .7 * (1 - k)), null, new Point(x - sz * .3, y - sz * .3), sz * .3, sz * .3);
            }
        }
        dc.Pop();
    }

    private static void Oval(DrawingContext dc, Brush b, double cx, double cy, double rx, double ry, double rot)
    {
        dc.PushTransform(new RotateTransform(Deg(rot), cx, cy));
        dc.DrawEllipse(b, null, new Point(cx, cy), rx, ry);
        dc.Pop();
    }
}
