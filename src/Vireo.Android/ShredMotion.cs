using Android.Content;
using Android.Graphics;
using Android.Views;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace Vireo.Mobile;

/// <summary>
/// How tabs go when they are shredded (Settings > Tabs and pages > Shred animation). Splash is the default: the tabs melt
/// into one drop of liquid that turns teal, swells and bursts into droplets. The others: Ribbons (slit into curling strips), Into the
/// button (the cards fly into the shred button), Slash (one cut, the halves fall away) and Cross-cut (paper confetti).
/// Each one is a timeline in milliseconds, drawn on three layers over the tab grid: the scene (cut off at the bottom row,
/// so everything that leaves goes behind it), the liquid (blurred and cut back to a hard edge, so drops join with a neck
/// as water does), and the layer over both.
/// </summary>
public static class ShredMotion
{
    public static readonly string[] Kinds = ["splash", "ribbons", "button", "slash", "crosscut"];

    internal static ShredPlay Make(string kind, ShredScene s) => kind switch
    {
        "ribbons" => new ShredRibbons(s),
        "button" => new ShredIntoButton(s),
        "slash" => new ShredSlash(s),
        "crosscut" => new ShredCrossCut(s),
        _ => new ShredSplash(s), // "splash", and "bubble" from before 1.3
    };
}

/// <summary>What a shred plays on, in the tab grid's own pixels.</summary>
internal sealed class ShredScene
{
    public required List<ShredCard> Cards { get; init; }
    public float Width { get; init; }
    public float Top { get; init; }
    public float Mouth { get; init; }
    public float D { get; init; }
    public PointF Button { get; init; } = new();
    public bool Light { get; init; }
    public Color Bg { get; init; }
}

/// <summary>A card being shredded: its picture, where it was, and the colours taken from it.</summary>
internal sealed class ShredCard
{
    public required Bitmap Img { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float W => Img.Width;
    public float H => Img.Height;
    public int K { get; init; }
    /// <summary>The page's colour, made a little richer: the colour of its liquid.</summary>
    public Color Col { get; private set; }
    /// <summary>The colour of its top: a second colour swirling in the liquid.</summary>
    public Color Pc { get; private set; }
    /// <summary>The paper's plain back.</summary>
    public Color Back { get; private set; }

    public static ShredCard From(Bitmap img, float x, float y, int k)
    {
        var c = new ShredCard { Img = img, X = x, Y = y, K = k };
        try
        {
            using var small = Bitmap.CreateScaledBitmap(img, 4, 6, true)!;
            int r = 0, g = 0, b = 0, n = 0, tr = 0, tg = 0, tb = 0;
            for (var j = 0; j < 5; j++)
                for (var i = 0; i < 4; i++)
                {
                    var p = new Color(small.GetPixel(i, j));
                    if (p.A < 128) continue;
                    r += p.R; g += p.G; b += p.B; n++;
                    if (j <= 1) { tr += p.R; tg += p.G; tb += p.B; }
                }
            if (n == 0) { c.Col = c.Pc = Color.Gray; c.Back = Color.LightGray; return c; }
            var avg = new Color(r / n, g / n, b / n);
            var top = new Color(tr / 8, tg / 8, tb / 8);
            c.Col = Rich(avg, .5f, .86f);
            c.Pc = Rich(top, .45f, .92f);
            var lum = (.2126f * avg.R + .7152f * avg.G + .0722f * avg.B) / 255f;
            c.Back = ShredPlay.Mix(avg, lum > .5f ? Color.ParseColor("#ECECEA") : Color.ParseColor("#2A2A2E"), .6f);
        }
        catch { c.Col = c.Pc = Color.Gray; c.Back = Color.LightGray; }
        return c;
    }

    private static Color Rich(Color c, float minV, float maxV)
    {
        var hsv = new float[3];
        Color.ColorToHSV(c, hsv);
        hsv[1] = Math.Min(1, hsv[1] * 1.3f + .12f);
        hsv[2] = Math.Clamp(hsv[2], minV, maxV);
        return new Color(Color.HSVToColor(hsv));
    }
}

/// <summary>A layer that draws whatever it is given (the shred's scene, liquid or top layer).</summary>
internal sealed class ShredLayer(Context context, Action<Canvas> draw) : View(context)
{
    protected override void OnDraw(Canvas canvas) => draw(canvas);
}

/// <summary>One shred's timeline. Times in milliseconds from the start; sizes in the grid's pixels.</summary>
internal abstract class ShredPlay
{
    protected readonly ShredScene S;
    protected readonly float D;
    protected readonly List<ShredCard> Cards;
    protected readonly Paint P = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    protected readonly Paint Line = new(PaintFlags.AntiAlias);
    protected readonly Rect Src = new();
    protected readonly RectF Dst = new();

    /// <summary>When the tabs are gone (the grid closes up then); the bits may go on until <see cref="Tail"/>.</summary>
    public float End { get; protected set; }
    public float Tail { get; protected set; }
    /// <summary>Light ticks (a card going), and one firm one at the end (-1: none).</summary>
    public List<float> Ticks { get; } = [];
    public float Pop { get; protected set; } = -1;
    public virtual bool Liquid => false;
    /// <summary>A second, tighter liquid (Splash's strands and droplets).</summary>
    public virtual bool Liquid2 => false;

    protected ShredPlay(ShredScene s)
    {
        S = s;
        D = s.D;
        Cards = s.Cards;
        Line.SetStyle(Paint.Style.Stroke);
        Line.StrokeCap = Paint.Cap.Round;
    }

    public virtual void Scene(Canvas c, float t) { }
    public virtual void Goo(Canvas c, float t) { }
    public virtual float GooAlpha(float t) => 1;
    public virtual void Goo2(Canvas c, float t) { }
    public virtual void Over(Canvas c, float t) { }
    /// <summary>How much the shred button is chewing (0-1).</summary>
    public virtual float Chew(float t) => 0;

    public static Color Red => Ui.P.Light ? Color.ParseColor("#C21A3A") : Color.ParseColor("#D42A4A");

    protected void Card(Canvas c, ShredCard k, float x, float y, float scale = 1, float sx = 1, float sy = 1, float rot = 0, float alpha = 1)
    {
        if (alpha <= 0) return;
        c.Save();
        c.Translate(x + k.W / 2, y + k.H / 2);
        if (rot != 0) c.Rotate(Deg(rot));
        c.Scale(scale * sx, scale * sy);
        P.Alpha = (int)(Clamp(alpha) * 255);
        c.DrawBitmap(k.Img, -k.W / 2, -k.H / 2, P);
        P.Alpha = 255;
        c.Restore();
    }

    /// <summary>A part of a card's picture, drawn into a box.</summary>
    protected void Blit(Canvas c, ShredCard k, float sx, float sy, float sw, float sh, float dx, float dy, float dw, float dh)
    {
        Src.Set((int)sx, (int)sy, (int)Math.Ceiling(sx + sw), (int)Math.Ceiling(sy + sh));
        Dst.Set(dx, dy, dx + dw, dy + dh);
        c.DrawBitmap(k.Img, Src, Dst, P);
    }

    public static float Clamp(float v, float a = 0, float b = 1) => Math.Max(a, Math.Min(b, v));
    public static float Lerp(float a, float b, float p) => a + (b - a) * p;
    public static float EaseOut(float p) => 1 - MathF.Pow(1 - Clamp(p), 3);
    public static float EaseIn(float p) { p = Clamp(p); return p * p * p; }
    public static float EaseInOut(float p) { p = Clamp(p); return p < .5f ? 4 * p * p * p : 1 - MathF.Pow(-2 * p + 2, 3) / 2; }
    /// <summary>Signal's springs are critically damped: progress after <paramref name="ms"/> at stiffness w*w.</summary>
    public static float SpringP(float ms, float w) { if (ms <= 0) return 0; var t = ms / 1000f; return 1 - (1 + w * t) * MathF.Exp(-w * t); }
    public static float Deg(float rad) => rad * 180 / MathF.PI;
    public static Color Alpha(Color c, float a) => new(c.R, c.G, c.B, (int)(Clamp(a) * 255));
    public static Color Mix(Color a, Color b, float p) => new((int)Lerp(a.R, b.R, p), (int)Lerp(a.G, b.G, p), (int)Lerp(a.B, b.B, p), (int)Lerp(a.A, b.A, p));
}

/// <summary>Android's animations are off: the cards just fade.</summary>
internal sealed class ShredFade : ShredPlay
{
    public ShredFade(ShredScene s) : base(s) { End = Tail = 320; Pop = 310; }

    public override void Scene(Canvas c, float t)
    {
        var a = 1 - Clamp((t - 60) / 250);
        foreach (var k in Cards) Card(c, k, k.X, k.Y, alpha: a);
    }
}

/// <summary>
/// Cross-cut: cut lines race across each card, a bright point at each blade's tip; then it bursts from the middle out into
/// 80 pieces that tumble (showing their plain backs) and fall behind the bottom row. Cards go 70 ms apart.
/// </summary>
internal sealed class ShredCrossCut : ShredPlay
{
    private const int Cols = 8, Rows = 10;
    private sealed record Chip(float Cx, float Cy, float Delay, float Vx, float Vy, float Wf, float Vr, float G);
    private readonly float[] _s, _burst;
    private readonly List<Chip>[] _chips;
    private readonly List<PointF> _tips = [];
    private readonly Paint[] _pics;
    private float[] _v = [], _tx = [];
    private int[] _col = [];
    private short[] _idx = [];

    /// <summary>
    /// Every piece of a card in one draw (Android 10 and later): four corners each, turned and flipped here; a piece showing
    /// its back takes one colour from its own middle, darker as it turns.
    /// </summary>
    private void Batched(Canvas c, int i, float t)
    {
        var k = Cards[i];
        var chips = _chips[i];
        float cw = k.W / Cols, ch = k.H / Rows, gap = .35f * D;
        if (_v.Length < chips.Count * 8)
        {
            _v = new float[chips.Count * 8]; _tx = new float[chips.Count * 8]; _col = new int[chips.Count * 4]; _idx = new short[chips.Count * 6];
            for (var q = 0; q < chips.Count; q++)
            {
                var b = (short)(q * 4);
                _idx[q * 6] = b; _idx[q * 6 + 1] = (short)(b + 1); _idx[q * 6 + 2] = (short)(b + 2);
                _idx[q * 6 + 3] = b; _idx[q * 6 + 4] = (short)(b + 2); _idx[q * 6 + 5] = (short)(b + 3);
            }
        }
        var n = 0;
        foreach (var p in chips)
        {
            var a = t - _burst[i] - p.Delay;
            float cx = k.X + p.Cx + cw / 2, cy = k.Y + p.Cy + ch / 2, rot = 0, sy = 1;
            if (a > 0)
            {
                const float tau = 420;
                cx = k.X + p.Cx + p.Vx * tau * (1 - MathF.Exp(-a / tau)) + cw / 2;
                cy = k.Y + p.Cy + p.Vy * a + .5f * p.G * a * a + ch / 2;
                if (cy - ch / 2 > S.Mouth + 4 * D) continue;
                rot = p.Vr * a;
                sy = MathF.Cos(p.Wf * a);
            }
            float co = MathF.Cos(rot), si = MathF.Sin(rot), hw = cw / 2 - gap, hh = (ch / 2 - gap) * sy;
            var o = n * 8;
            ReadOnlySpan<float> lx = [-hw, hw, hw, -hw], ly = [-hh, -hh, hh, hh];
            for (var v = 0; v < 4; v++)
            {
                _v[o + v * 2] = cx + lx[v] * co - ly[v] * si;
                _v[o + v * 2 + 1] = cy + lx[v] * si + ly[v] * co;
            }
            if (sy > 0)
            {
                _tx[o] = p.Cx + gap; _tx[o + 1] = p.Cy + gap; _tx[o + 2] = p.Cx + cw - gap; _tx[o + 3] = p.Cy + gap;
                _tx[o + 4] = p.Cx + cw - gap; _tx[o + 5] = p.Cy + ch - gap; _tx[o + 6] = p.Cx + gap; _tx[o + 7] = p.Cy + ch - gap;
            }
            else for (var v = 0; v < 4; v++) { _tx[o + v * 2] = p.Cx + cw / 2; _tx[o + v * 2 + 1] = p.Cy + ch / 2; }
            var g = (int)(255 * (1 - (1 - MathF.Abs(sy)) * .5f) * (sy > 0 ? 1 : .85f));
            var shade = new Color(g, g, g).ToArgb();
            for (var v = 0; v < 4; v++) _col[n * 4 + v] = shade;
            n++;
        }
        if (n > 0) c.DrawVertices(Canvas.VertexMode.Triangles!, n * 8, _v, 0, _tx, 0, _col, 0, _idx, 0, n * 6, _pics[i]);
    }

    public ShredCrossCut(ShredScene s) : base(s)
    {
        _s = new float[Cards.Count];
        _burst = new float[Cards.Count];
        _chips = new List<Chip>[Cards.Count];
        _pics = new Paint[Cards.Count];
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var r = new Random(202 + i * 31);
            float R() => r.NextSingle();
            _s[i] = 120 + i * 70;
            _burst[i] = _s[i] + 190;
            Ticks.Add(_burst[i]);
            float cw = k.W / Cols, ch = k.H / Rows;
            var list = new List<Chip>();
            for (var j = 0; j < Rows; j++)
                for (var c = 0; c < Cols; c++)
                {
                    float cx = c * cw, cy = j * ch;
                    if (k.Y + cy >= S.Mouth) continue;
                    float dx = cx + cw / 2 - k.W / 2, dy = cy + ch / 2 - k.H / 2, len = MathF.Max(1, MathF.Sqrt(dx * dx + dy * dy));
                    list.Add(new Chip(cx, cy, len / D / 127 * 55 + R() * 18,
                        (dx / len * (.05f + R() * .13f) + (R() - .5f) * .03f) * D,
                        (dy / len * .05f - (.08f + R() * .2f)) * D,
                        (.009f + R() * .02f) * (R() < .5f ? -1 : 1), (R() - .5f) * .008f, (.0019f + R() * .0006f) * D));
                }
            _chips[i] = list;
            _pics[i] = new Paint(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
            _pics[i].SetShader(new BitmapShader(k.Img, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!));
        }
        var last = _burst.Max();
        End = last + 240;
        Tail = last + 1500;
    }

    public override void Scene(Canvas c, float t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            float cw = k.W / Cols, ch = k.H / Rows;
            if (lt < 0) { Card(c, k, k.X, k.Y); continue; }
            if (t < _burst[i])
            {
                Card(c, k, k.X, k.Y, 1 - .015f * MathF.Sin(MathF.PI * lt / 190));
                Line.Color = S.Bg;
                Line.StrokeWidth = 1.4f * D;
                _tips.Clear();
                for (var n = 1; n < Cols; n++)
                {
                    var p = EaseOut(Clamp((lt - n * 9) / 110));
                    if (p <= 0) continue;
                    var x = k.X + n * cw;
                    c.DrawLine(x, k.Y, x, k.Y + k.H * p, Line);
                    if (p < 1) _tips.Add(new PointF(x, k.Y + k.H * p));
                }
                for (var j = 1; j < Rows; j++)
                {
                    var p = EaseOut(Clamp((lt - 60 - j * 9) / 110));
                    if (p <= 0) continue;
                    var y = k.Y + j * ch;
                    c.DrawLine(k.X, y, k.X + k.W * p, y, Line);
                    if (p < 1) _tips.Add(new PointF(k.X + k.W * p, y));
                }
                Line.SetStyle(Paint.Style.Fill);
                foreach (var tip in _tips)
                {
                    Line.Color = Alpha(Red, .35f);
                    c.DrawCircle(tip.X, tip.Y, 4 * D, Line);
                    Line.Color = Color.White;
                    c.DrawCircle(tip.X, tip.Y, 1.6f * D, Line);
                }
                Line.SetStyle(Paint.Style.Stroke);
                continue;
            }
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) { Batched(c, i, t); continue; }
            var gap = .35f * D;
            foreach (var p in _chips[i])
            {
                var a = t - _burst[i] - p.Delay;
                if (a <= 0) { Blit(c, k, p.Cx, p.Cy, cw, ch, k.X + p.Cx + gap, k.Y + p.Cy + gap, cw - 2 * gap, ch - 2 * gap); continue; }
                const float tau = 420;
                var x = k.X + p.Cx + p.Vx * tau * (1 - MathF.Exp(-a / tau));
                var y = k.Y + p.Cy + p.Vy * a + .5f * p.G * a * a;
                if (y > S.Mouth + 4 * D) continue;
                var sy = MathF.Cos(p.Wf * a);
                c.Save();
                c.Translate(x + cw / 2, y + ch / 2);
                c.Rotate(Deg(p.Vr * a));
                c.Scale(1, sy);
                if (sy > 0) Blit(c, k, p.Cx, p.Cy, cw, ch, -cw / 2 + gap, -ch / 2 + gap, cw - 2 * gap, ch - 2 * gap);
                else { Line.SetStyle(Paint.Style.Fill); Line.Color = k.Back; c.DrawRect(-cw / 2 + gap, -ch / 2 + gap, cw / 2 - gap, ch / 2 - gap, Line); }
                var shade = (1 - MathF.Abs(sy)) * .5f;
                if (shade > .02f) { Line.SetStyle(Paint.Style.Fill); Line.Color = Alpha(Color.Black, shade); c.DrawRect(-cw / 2 + gap, -ch / 2 + gap, cw / 2 - gap, ch / 2 - gap, Line); }
                Line.SetStyle(Paint.Style.Stroke);
                c.Restore();
            }
        }
    }
}

/// <summary>
/// Ribbons: a blade runs up each card opening ten slits; the strips let go a few ms apart and fall as paper ribbons that
/// curl and twist more the further they fall, darker where they turn away. Each strip is a bent mesh of its picture (and
/// a second mesh in the paper's back colour where it shows its back). Cards go 80 ms apart.
/// </summary>
internal sealed class ShredRibbons : ShredPlay
{
    private const int N = 10;
    private sealed record Strip(int J, Bitmap Img, float Delay, float Vx, float Vr, float Ph, float Ph2, float F, float G, float Amp, float Tw);
    private readonly float[] _s, _rel;
    private readonly List<Strip>[] _strips;
    private readonly Bitmap _white;
    private readonly Paint _blade = new(PaintFlags.AntiAlias);
    private float[] _vf = [], _vb = [];
    private int[] _cf = [], _cb = [];

    public ShredRibbons(ShredScene s) : base(s)
    {
        _white = Bitmap.CreateBitmap(1, 1, Bitmap.Config.Argb8888!)!;
        _white.EraseColor(Color.White);
        _s = new float[Cards.Count];
        _rel = new float[Cards.Count];
        _strips = new List<Strip>[Cards.Count];
        _blade.SetStyle(Paint.Style.Stroke);
        Tail = 0;
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var r = new Random(303 + i * 17);
            float R() => r.NextSingle();
            _s[i] = 120 + i * 80;
            _rel[i] = _s[i] + 170;
            Ticks.Add(_rel[i]);
            var sw = (int)(k.W / N);
            var list = new List<Strip>();
            for (var j = 0; j < N; j++)
            {
                var w = j == N - 1 ? (int)k.W - sw * j : sw;
                Bitmap slice;
                try { slice = Bitmap.CreateBitmap(k.Img, sw * j, 0, w, (int)k.H)!; } catch { continue; }
                var st = new Strip(j, slice, R() * 110, ((j - (N - 1) / 2f) * .012f + (R() - .5f) * .03f) * D, (R() - .5f) * .0007f,
                    R() * 6.28f, R() * 6.28f, .018f + R() * .014f, (.0016f + R() * .0005f) * D, (3 + R() * 5) * D, 1 + R() * .9f);
                list.Add(st);
                Tail = Math.Max(Tail, _rel[i] + st.Delay + MathF.Sqrt(2 * Math.Max(0, S.Mouth + 4 * D - k.Y) / st.G));
            }
            _strips[i] = list;
        }
        End = _rel.Max() + 340;
        Tail = Math.Max(Tail, End);
    }

    public override void Scene(Canvas c, float t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            var sw = (int)(k.W / N);
            if (lt < 0) { Card(c, k, k.X, k.Y); continue; }
            if (t < _rel[i])
            {
                var p = EaseInOut(lt / 170);
                var ytip = k.Y + k.H * (1 - p);
                Card(c, k, k.X, k.Y);
                Line.Color = S.Bg;
                Line.StrokeWidth = 1.3f * D;
                for (var j = 1; j < N; j++) { var x = k.X + j * sw; c.DrawLine(x, k.Y + k.H, x, ytip, Line); }
                _blade.StrokeWidth = 1.5f * D;
                _blade.SetShader(new LinearGradient(k.X - 6 * D, 0, k.X + k.W + 6 * D, 0, [Alpha(Color.White, 0).ToArgb(), Alpha(Color.White, .95f).ToArgb(), Alpha(Color.White, 0).ToArgb()], [0, .5f, 1], Shader.TileMode.Clamp!));
                c.DrawLine(k.X - 6 * D, ytip, k.X + k.W + 6 * D, ytip, _blade);
                continue;
            }
            foreach (var st in _strips[i])
            {
                var a = t - _rel[i] - st.Delay;
                if (a <= 0) { c.DrawBitmap(st.Img, k.X + st.J * sw, k.Y, P); continue; }
                var dy = .5f * st.G * a * a;
                if (k.Y + dy > S.Mouth + 4 * D) continue;
                float sW = st.Img.Width;
                var curl = st.Amp * Clamp(a / 450);
                var twist = st.Tw * Clamp(a / 550);
                var rows = Math.Max(8, (int)Math.Ceiling(k.H / (5 * D)));
                var n = (rows + 1) * 2;
                if (_vf.Length != n * 2) { _vf = new float[n * 2]; _vb = new float[n * 2]; _cf = new int[n]; _cb = new int[n]; }
                for (var row = 0; row <= rows; row++)
                {
                    var ly = k.H * row / rows;
                    var lyd = ly / D;
                    var ang = lyd * st.F + st.Ph + a * .011f;
                    var ox = curl * MathF.Sin(ang);
                    var slope = curl / D * st.F * MathF.Cos(ang);
                    var cw = MathF.Cos(twist * MathF.Sin(lyd * .021f + st.Ph2 + a * .008f));
                    var half = MathF.Max(.2f * D, (sW - .6f * D) / 2 * MathF.Abs(cw));
                    var shade = Clamp((1 - MathF.Abs(cw)) * .38f + MathF.Max(0, -slope) * .06f);
                    var front = cw > 0;
                    var o = row * 4;
                    _vf[o] = front ? ox - half : ox; _vf[o + 1] = ly; _vf[o + 2] = front ? ox + half : ox; _vf[o + 3] = ly;
                    _vb[o] = front ? ox : ox - half; _vb[o + 1] = ly; _vb[o + 2] = front ? ox : ox + half; _vb[o + 3] = ly;
                    var g = (int)(255 * (1 - shade));
                    _cf[row * 2] = _cf[row * 2 + 1] = new Color(g, g, g).ToArgb();
                    var back = Mix(k.Back, Color.Black, shade);
                    _cb[row * 2] = _cb[row * 2 + 1] = back.ToArgb();
                }
                c.Save();
                c.Translate(k.X + st.J * sw + sW / 2 + st.Vx * a, k.Y + dy);
                c.Rotate(Deg(st.Vr * a));
                c.DrawBitmapMesh(_white, 1, rows, _vb, 0, _cb, 0, P);
                c.DrawBitmapMesh(st.Img, 1, rows, _vf, 0, _cf, 0, P);
                c.Restore();
            }
        }
    }
}

/// <summary>
/// Into the button: the cards fly together to the middle and stack, fanned a little; the stack squeezes once, then curves
/// down into the shred button, shrinking and turning as it goes. The button turns red and chews, a ring pulses out and a
/// few shreds drop from it.
/// </summary>
internal sealed class ShredIntoButton : ShredPlay
{
    private readonly float _cx, _cy, _squeeze, _f0, _a;
    private readonly float[] _g, _rot;
    private readonly (float X, float Vy, float Vx, float Dl, Color Col)[] _spit;

    public ShredIntoButton(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _cx = S.Width / 2;
        _cy = S.Top + (S.Mouth - S.Top) * .47f;
        _g = new float[n];
        _rot = new float[n];
        for (var i = 0; i < n; i++)
        {
            _g[i] = 80 + i * 38;
            _rot[i] = (i - (n - 1) / 2f) * .05f + (new Random(i + 9).NextSingle() - .5f) * .03f;
        }
        _squeeze = 80 + (n - 1) * 38 + 330;
        _f0 = _squeeze + 150;
        _a = _f0 + 430;
        var r = new Random(9);
        _spit = Enumerable.Range(0, 14).Select(_ => ((r.NextSingle() - .5f) * 16 * D, (.05f + r.NextSingle() * .09f) * D, (r.NextSingle() - .5f) * .05f * D, r.NextSingle() * 120, Cards[r.Next(n)].Col)).ToArray();
        Ticks.Add(80);
        Pop = _a;
        End = _a + 280;
        Tail = _a + 560;
    }

    private (float X, float Y, float S, float Rot, float Sy, float Alpha) Pose(int i, float t)
    {
        var k = Cards[i];
        var n = Cards.Count;
        var p = SpringP(t - _g[i], 17);
        float x = Lerp(k.X + k.W / 2, _cx, p), y = Lerp(k.Y + k.H / 2, _cy, p), sc = Lerp(1, .55f, p), rot = Lerp(0, _rot[i], p), sy = 1, alpha = 1;
        if (t > _squeeze && t < _squeeze + 150) { var q = MathF.Sin(MathF.PI * (t - _squeeze) / 150); sy = 1 - .07f * q; sc *= 1 + .03f * q; }
        if (t > _f0)
        {
            var lag = (n - 1 - i) * 14;
            var u = Clamp((t - _f0 - lag) / (_a - _f0 - (n - 1) * 14));
            var w = EaseInOut(u);
            float qx = _cx + 90 * D, qy = _cy + 250 * D, bx = S.Button.X, by = S.Button.Y;
            x = (1 - w) * (1 - w) * _cx + 2 * (1 - w) * w * qx + w * w * bx;
            y = (1 - w) * (1 - w) * _cy + 2 * (1 - w) * w * qy + w * w * by;
            sc = Lerp(.55f, .05f, EaseIn(u) * .7f + w * .3f);
            rot = _rot[i] * (1 - w) + w * .5f;
            alpha = 1 - Clamp((u - .82f) / .18f);
        }
        return (x - k.W / 2, y - k.H / 2, sc, rot, sy, alpha);
    }

    public override void Scene(Canvas c, float t)
    {
        if (t >= _f0) return;
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            if (t < _g[i]) { Card(c, k, k.X, k.Y); continue; }
            var q = Pose(i, t);
            Card(c, k, q.X, q.Y, q.S, sy: q.Sy, rot: q.Rot);
        }
    }

    public override void Over(Canvas c, float t)
    {
        if (t >= _f0 && t < _a + 20)
            for (var i = 0; i < Cards.Count; i++) { var q = Pose(i, t); Card(c, Cards[i], q.X, q.Y, q.S, rot: q.Rot, alpha: q.Alpha); }
        var a = t - _a;
        if (a <= 0 || a >= 560) return;
        var k = a / 560;
        Line.SetStyle(Paint.Style.Stroke);
        Line.Color = Alpha(Red, .55f * (1 - k));
        Line.StrokeWidth = 2 * D;
        c.DrawCircle(S.Button.X, S.Button.Y, (24 + 46 * EaseOut(k)) * D, Line);
        Line.SetStyle(Paint.Style.Fill);
        foreach (var s in _spit)
        {
            var st = a - s.Dl;
            if (st < 0 || st > 320) continue;
            Line.Color = Alpha(s.Col, 1 - st / 320);
            float x = S.Button.X + s.X + s.Vx * st, y = S.Button.Y + 10 * D + s.Vy * st + .0006f * D * st * st;
            c.DrawRect(x, y, x + 1.6f * D, y + 5 * D, Line);
        }
        Line.SetStyle(Paint.Style.Stroke);
    }

    public override float Chew(float t) => Clamp((t - _a + 40) / 60) * Clamp((_a + 420 - t) / 160);
}

/// <summary>
/// Slash: one quick glowing cut per card, at a slight angle, alternating direction, 85 ms apart; the two halves slip along
/// the cut, then fall and spin apart.
/// </summary>
internal sealed class ShredSlash : ShredPlay
{
    private sealed class Half
    {
        public required Path Shape;
        public required PointF[] Poly;
        public required PointF A, B, Cen;
        public float Sg, Vn, Vr, G;
    }
    private readonly float[] _s, _split, _dir;
    private readonly PointF[] _u, _n, _p0, _p1;
    private readonly Half[][] _halves;
    private readonly Paint[] _pics;
    private readonly Paint _blade = new(PaintFlags.AntiAlias);

    public ShredSlash(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _s = new float[n]; _split = new float[n]; _dir = new float[n];
        _u = new PointF[n]; _n = new PointF[n]; _p0 = new PointF[n]; _p1 = new PointF[n];
        _halves = new Half[n][];
        _pics = new Paint[n];
        _blade.SetStyle(Paint.Style.Stroke);
        _blade.StrokeCap = Paint.Cap.Round;
        for (var i = 0; i < n; i++)
        {
            var k = Cards[i];
            var r = new Random(404 + i * 7);
            float R() => r.NextSingle();
            _s[i] = 130 + i * 85;
            _split[i] = _s[i] + 90;
            Ticks.Add(_s[i] + 45);
            var th = (i % 2 == 1 ? 1 : -1) * (.28f + R() * .16f);
            _u[i] = new PointF(MathF.Cos(th), MathF.Sin(th));
            _n[i] = new PointF(-_u[i].Y, _u[i].X);
            _dir[i] = i % 2 == 1 ? 1 : -1;
            _halves[i] = [MakeHalf(k, _n[i], 1, R, _dir[i]), MakeHalf(k, _n[i], -1, R, _dir[i])];
            var a = _halves[i][0].A; var b = _halves[i][0].B;
            float Proj(PointF p) => p.X * _u[i].X + p.Y * _u[i].Y;
            (_p0[i], _p1[i]) = (Proj(a) - Proj(b)) * _dir[i] <= 0 ? (a, b) : (b, a);
            var pic = new Paint(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
            pic.SetShader(new BitmapShader(k.Img, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!));
            _pics[i] = pic;
        }
        var last = _split.Max();
        End = last + 300;
        Tail = last + 1300;
    }

    private static Half MakeHalf(ShredCard k, PointF nrm, float sg, Func<float> r, float dir)
    {
        float cx = k.W / 2, cy = k.H / 2;
        PointF[] corners = [new(0, 0), new(k.W, 0), new(k.W, k.H), new(0, k.H)];
        float Side(PointF p) => sg * ((p.X - cx) * nrm.X + (p.Y - cy) * nrm.Y);
        var poly = new List<PointF>();
        var seg = new List<PointF>();
        for (var i = 0; i < 4; i++)
        {
            PointF a = corners[i], b = corners[(i + 1) % 4];
            float sa = Side(a), sb = Side(b);
            if (sa >= 0) poly.Add(a);
            if (sa * sb < 0) { var t = sa / (sa - sb); var q = new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); poly.Add(q); seg.Add(q); }
        }
        var path = new Path();
        for (var i = 0; i < poly.Count; i++) { if (i == 0) path.MoveTo(poly[i].X, poly[i].Y); else path.LineTo(poly[i].X, poly[i].Y); }
        path.Close();
        var cen = new PointF(poly.Average(p => p.X), poly.Average(p => p.Y));
        return new Half
        {
            Shape = path, Poly = [.. poly], A = seg.Count > 0 ? seg[0] : new PointF(0, cy), B = seg.Count > 1 ? seg[1] : new PointF(k.W, cy), Cen = cen, Sg = sg,
            Vn = .05f + r() * .05f, Vr = (.0007f + r() * .0011f) * sg * dir, G = .0022f + r() * .0004f,
        };
    }

    public override void Scene(Canvas c, float t)
    {
        for (var i = 0; i < Cards.Count; i++)
        {
            var k = Cards[i];
            var lt = t - _s[i];
            if (lt < 0) { Card(c, k, k.X, k.Y); continue; }
            if (t < _split[i])
            {
                Card(c, k, k.X, k.Y, 1 + .012f * MathF.Sin(MathF.PI * lt / 90));
                PointF p0 = _p0[i], p1 = _p1[i];
                float ux = p1.X - p0.X, uy = p1.Y - p0.Y, len = MathF.Max(1, MathF.Sqrt(ux * ux + uy * uy)), ext = 16 * D;
                float ax = p0.X - ux / len * ext, ay = p0.Y - uy / len * ext, bx = p1.X + ux / len * ext, by = p1.Y + uy / len * ext;
                var h = EaseOut(lt / 90);
                var tl = MathF.Max(0, h - .55f);
                float hx = k.X + Lerp(ax, bx, h), hy = k.Y + Lerp(ay, by, h), tx = k.X + Lerp(ax, bx, tl), ty = k.Y + Lerp(ay, by, tl);
                _blade.SetShader(null);
                _blade.Color = Alpha(Red, .3f);
                _blade.StrokeWidth = 7 * D;
                c.DrawLine(tx, ty, hx, hy, _blade);
                _blade.SetShader(new LinearGradient(tx, ty, hx, hy, [Alpha(Color.White, 0).ToArgb(), Color.White.ToArgb()], [0, 1], Shader.TileMode.Clamp!));
                _blade.StrokeWidth = 2.4f * D;
                c.DrawLine(tx, ty, hx, hy, _blade);
                continue;
            }
            var a = t - _split[i];
            if (OperatingSystem.IsAndroidVersionAtLeast(29)) { Batched(c, i, a); continue; }
            foreach (var h in _halves[i])
            {
                var e0 = EaseOut(Clamp(a / 110));
                var slip = e0 * 10 * D * h.Sg * _dir[i];
                var part = e0 * 3 * D;
                var a2 = MathF.Max(0, a - 70);
                var off = part + h.Vn * D * a2;
                var dx = _u[i].X * slip + _n[i].X * h.Sg * off;
                var dy = _u[i].Y * slip + _n[i].Y * h.Sg * off + .5f * h.G * D * a2 * a2;
                if (k.Y + dy > S.Mouth + 4 * D) continue;
                c.Save();
                c.Translate(k.X + h.Cen.X + dx, k.Y + h.Cen.Y + dy);
                c.Rotate(Deg(h.Vr * a2));
                c.Translate(-h.Cen.X, -h.Cen.Y);
                c.DrawPath(h.Shape, _pics[i]);
                var glow = 1 - Clamp(a / 240);
                if (glow > 0)
                {
                    Line.Color = Alpha(Color.White, glow);
                    Line.StrokeWidth = 1.6f * D;
                    c.DrawLine(h.A.X, h.A.Y, h.B.X, h.B.Y, Line);
                }
                c.Restore();
            }
        }
    }

    private readonly float[] _v = new float[36], _tx = new float[36], _cut = new float[8];

    /// <summary>Both halves of a card in one draw (Android 10 and later): each half's corners moved and turned here.</summary>
    private void Batched(Canvas c, int i, float a)
    {
        var k = Cards[i];
        var n = 0;
        var e0 = EaseOut(Clamp(a / 110));
        var a2 = MathF.Max(0, a - 70);
        var glow = 1 - Clamp(a / 240);
        var cuts = 0;
        foreach (var h in _halves[i])
        {
            var slip = e0 * 10 * D * h.Sg * _dir[i];
            var off = e0 * 3 * D + h.Vn * D * a2;
            var dx = _u[i].X * slip + _n[i].X * h.Sg * off;
            var dy = _u[i].Y * slip + _n[i].Y * h.Sg * off + .5f * h.G * D * a2 * a2;
            if (k.Y + dy > S.Mouth + 4 * D) continue;
            float co = MathF.Cos(h.Vr * a2), si = MathF.Sin(h.Vr * a2), ox = k.X + h.Cen.X + dx, oy = k.Y + h.Cen.Y + dy;
            (float X, float Y) At(PointF p) { float x = p.X - h.Cen.X, y = p.Y - h.Cen.Y; return (ox + x * co - y * si, oy + x * si + y * co); }
            for (var j = 1; j + 1 < h.Poly.Length && n + 6 <= _v.Length; j++)
                foreach (var p in new[] { h.Poly[0], h.Poly[j], h.Poly[j + 1] })
                {
                    var (x, y) = At(p);
                    _v[n] = x; _v[n + 1] = y; _tx[n] = p.X; _tx[n + 1] = p.Y;
                    n += 2;
                }
            if (glow > 0 && cuts < 2)
            {
                (_cut[cuts * 4], _cut[cuts * 4 + 1]) = At(h.A);
                (_cut[cuts * 4 + 2], _cut[cuts * 4 + 3]) = At(h.B);
                cuts++;
            }
        }
        if (n > 0) c.DrawVertices(Canvas.VertexMode.Triangles!, n, _v, 0, _tx, 0, null, 0, null, 0, 0, _pics[i]);
        Line.Color = Alpha(Color.White, glow);
        Line.StrokeWidth = 1.6f * D;
        for (var j = 0; j < cuts; j++) c.DrawLine(_cut[j * 4], _cut[j * 4 + 1], _cut[j * 4 + 2], _cut[j * 4 + 3], Line);
    }
}

/// <summary>
/// Splash: each tab melts as it flies to the middle in its page's colour, drips hanging from its bottom edge and falling;
/// the tabs run together into one drop whose colours swirl, wobbling as each one joins. Vireo's teal spreads through it
/// from the middle like ink (the teal and flat highlight of pull to refresh). It gathers itself (a small squash), swells
/// on a spring, and its rim ripples, unevenly, as liquid does; where the ripples crest, strands stretch out, thin and
/// pinch off into droplets that fly, slow in the air, fall, wobble round and splash flat into the bottom row. The core
/// sags as it empties and draws together into a last drop that falls after them. The same as the computer's
/// (Shell/shred.js); the splash is a small simulation (gravity, air drag) stepped in fixed steps.
/// </summary>
internal sealed class ShredSplash : ShredPlay
{
    private const float Melt = 220, Step = 4, Drag = .0016f;
    private static readonly Color Teal = Color.ParseColor("#3DDBB9"), Shine = Color.ParseColor("#B4F6E5");
    private sealed record Drip(float T0, float Hang, float Fx, float R, float G);
    private sealed record Mode(int K, float A, float Ph, float Dr);
    private sealed class Bead { public float X, Y, Vx, Vy, R, Ph; public bool Dead; }
    private sealed record Splat(float X, float T, float R, float Vx);
    private sealed class Sim
    {
        public float T;
        public required Bead[] Ps;
        public int Alive;
        public List<Splat> Splats { get; } = [];
        public float HeartY, HeartVy, HeartR;
        public bool HeartDead;
    }

    private readonly float[] _g, _arr;
    private readonly Drip[][] _drips;
    private readonly float _cx, _cy, _ru, _u, _wash, _washed, _gather, _swell, _burst, _rim, _rimMax = 1;
    private readonly Mode[] _modes;
    private readonly Bead[] _start;
    private readonly float _rb;
    private Sim? _sim;
    private readonly Path _path = new();
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _pic = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    private readonly Matrix _m = new();
    private readonly BitmapShader[] _shaders;

    public override bool Liquid => true;
    public override bool Liquid2 => true;

    public ShredSplash(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _ru = 24 * D;
        _u = _ru / 18;
        _cx = S.Width / 2;
        _cy = S.Top + (S.Mouth - S.Top) * .42f;
        _g = new float[n]; _arr = new float[n];
        _drips = new Drip[n][];
        _shaders = new BitmapShader[n];
        for (var i = 0; i < n; i++)
        {
            var q = Seeded(700 + i * 11);
            _g[i] = 60 + Math.Min(i, 12) * 50;
            _arr[i] = _g[i] + Melt * .7f + 420;
            var gi = _g[i];
            _drips[i] = Enumerable.Range(0, 5).Select(j => new Drip(gi + 40 + j * 55 + q() * 30, 130 + q() * 90, .12f + j / 4f * .76f + (q() - .5f) * .1f, (4.2f + q() * 3.2f) * _u, (.0012f + q() * .0006f) * _u)).ToArray();
            _shaders[i] = new BitmapShader(Cards[i].Img, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!);
            Ticks.Add(_arr[i]);
        }
        var last = n > 0 ? _arr.Max() : 0;
        // No still moment between the melt and the burst: the teal comes in as the last tabs arrive, and the squash, the
        // swell and the ripples follow straight on.
        _wash = last - 60; _washed = _wash + 280;
        _gather = _washed - 60; _swell = _gather + 100;
        _burst = _swell + 300; _rim = _burst - 220;
        // The rim's ripples: several uneven waves that drift, so the bumps come up irregular.
        var qr = Seeded(31);
        _modes = new (int K, float A)[] { (3, .35f), (5, 1), (6, .55f), (8, .7f), (11, .4f), (13, .22f) }.Select(m => new Mode(m.K, m.A * (.7f + qr() * .6f), qr() * 6.283f, (qr() - .5f) * .006f)).ToArray();
        var max = 0f;
        for (var i = 0; i < 720; i++) max = Math.Max(max, Math.Abs(RimAt(i / 720f * 6.283f, _burst)));
        _rimMax = Math.Max(.001f, max);
        (_start, _rb) = Strands();
        Pop = _burst;
        var probe = Fresh();
        while (probe.T < 4000 && (probe.Alive > 0 || !probe.HeartDead)) Advance(probe);
        Tail = _burst + probe.T + 300;
        // The tabs and their data go once the last drop has landed: closing pages and making the new tab hold the screen's
        // thread for a moment, which would stop the droplets in the air.
        End = Tail;
    }

    private static Func<float> Seeded(int seed) { long s = seed; return () => (s = s * 16807 % 2147483647) / 2147483647f; }

    /// <summary>An underdamped spring from 0 to 1 (f: cycles a second, z: damping ratio): it overshoots and settles.</summary>
    private static float SpringU(float ms, float f, float z)
    {
        if (ms <= 0) return 0;
        float t = ms / 1000, w = 2 * MathF.PI * f, wd = w * MathF.Sqrt(1 - z * z);
        return 1 - MathF.Exp(-z * w * t) * (MathF.Cos(wd * t) + z * w / wd * MathF.Sin(wd * t));
    }

    private float RimAt(float th, float t)
    {
        var w = 0f;
        foreach (var m in _modes) w += m.A * MathF.Cos(m.K * th + m.Ph + m.Dr * (t - _burst));
        return w / _rimMax;
    }

    private (float M, float P, float X, float Y, float W, float H, float Rad) Shape(int i, float t)
    {
        var k = Cards[i];
        var m = EaseInOut(Clamp((t - _g[i]) / Melt));
        var p = SpringP(t - _g[i] - Melt * .7f, 11);
        var q = EaseOut(p);
        var sag = 12 * _u * m * (1 - p);
        return (m, p, Lerp(k.X + k.W / 2, _cx, p), Lerp(k.Y + k.H / 2 + sag / 2, _cy, p), Lerp(k.W * (1 - .04f * m), 2 * _ru, q), Lerp(k.H + sag, 2 * _ru, q), Lerp(12 * D + 16 * D * m, _ru, q));
    }

    private float Arrived(float t)
    {
        float a = 0;
        foreach (var v in _arr) a += EaseOut(Clamp((t - v + 90) / 170));
        return a;
    }

    /// <summary>The drop before the burst: its size, its squash, and the time (for its wobble).</summary>
    private (float R, float Sx, float Sy) Drop(float t)
    {
        var b = _ru * .82f * MathF.Sqrt(Math.Min(Arrived(t), 9));
        var ga = Clamp((t - _gather) / (_swell - _gather));
        var squash = t < _swell ? MathF.Sin(MathF.PI * ga) : 0;
        var r = b * (1 - .03f * squash) * (1 + .3f * SpringU(t - _swell, 3.1f, .42f));
        return (r, 1 + .07f * squash, 1 - .09f * squash);
    }

    private float Wob(float th, float t)
    {
        var w = .012f * MathF.Sin(2 * th + t * .006f);
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t <= _arr[i] - 40) continue;
            float e = t - _arr[i] + 40, amp = .065f * MathF.Exp(-e / 230);
            if (amp < .002f) continue;
            w += amp * MathF.Cos(e * .021f) * MathF.Sin(2 * th + i * 1.7f) + amp * .5f * MathF.Cos(e * .03f) * MathF.Sin(3 * th - i);
        }
        if (t > _swell) { var e = t - _swell; w += .05f * MathF.Exp(-e / 200) * MathF.Cos(e * .03f) * MathF.Cos(2 * th - MathF.PI / 2); }
        var rimA = t > _rim ? Math.Min(.085f, .005f * MathF.Exp((t - _rim) / 64)) : 0;
        if (rimA > 0) w += rimA * RimAt(th, t) + .012f * MathF.Sin(2 * th + t * .05f) * (rimA / .085f);
        return w;
    }

    private Path DropPath(float t)
    {
        var (r, sx, sy) = Drop(t);
        _path.Reset();
        for (var i = 0; i < 120; i++)
        {
            var th = i / 120f * MathF.PI * 2;
            var k = r * (1 + Wob(th, t));
            float x = _cx + MathF.Cos(th) * k * sx, y = _cy + MathF.Sin(th) * k * sy + r * (1 - sy);
            if (i == 0) _path.MoveTo(x, y); else _path.LineTo(x, y);
        }
        _path.Close();
        return _path;
    }

    /// <summary>
    /// The strands at the burst: only where the rim crests, so they come out uneven in number, angle and strength. Each
    /// is a thick base, a thin neck and a heavier bulb; the outer beads move faster, so it stretches until the liquid can
    /// no longer hold it and pinches into droplets. Each bead leaves at its own slight angle and speed and the strand
    /// bends, so the drops scatter rather than stand in lines. And a spray of small drops between the strands.
    /// </summary>
    private (Bead[], float) Strands()
    {
        var q = Seeded(4242);
        var rb = Drop(_burst - 1).R * 1.04f;
        var ps = new List<Bead>();
        const int N = 720;
        var v = new float[N];
        for (var i = 0; i < N; i++) v[i] = RimAt(i / (float)N * 6.283f, _burst);
        var j = 0;
        for (var i = 0; i < N; i++)
        {
            if (!(v[i] > .22f && v[i] >= v[(i + 1) % N] && v[i] > v[(i + N - 1) % N])) continue;
            float h = v[i], th = i / (float)N * 6.283f + (q() - .5f) * .1f, up = Math.Max(0, -MathF.Sin(th));
            float pow = (.55f + .65f * h) * (.8f + q() * .4f) * (1 - .42f * up) * _u, bend = (q() - .5f) * .9f;
            int K = 2 + Math.Min(3, (int)MathF.Floor(h * 2 + q() * 1.6f));
            var tip = .1f + .08f * h * (.8f + q() * .4f);
            for (var b = 0; b < K; b++)
            {
                float f = b / (float)(K - 1), dd = .84f + .44f * f;
                var r = b == 0 ? .19f : b == K - 1 ? tip : Lerp(.13f, .08f, f) * (.75f + q() * .5f);
                float a = th + bend * f * f + (q() - .5f) * .5f * f, sp = (.035f + .28f * f) * pow * (.7f + q() * .6f);
                ps.Add(new Bead { X = _cx + MathF.Cos(th) * rb * dd, Y = _cy + MathF.Sin(th) * rb * dd, Vx = MathF.Cos(a) * sp, Vy = MathF.Sin(a) * sp + (-.015f + .03f * f * q()) * _u, R = rb * r, Ph = b + j });
            }
            j++;
        }
        for (var i = 0; i < 16; i++)
        {
            float a = q() * 6.283f, sp = (.14f + q() * .26f) * _u;
            ps.Add(new Bead { X = _cx + MathF.Cos(a) * rb * .96f, Y = _cy + MathF.Sin(a) * rb * .96f, Vx = MathF.Cos(a) * sp, Vy = MathF.Sin(a) * sp - .02f * _u, R = rb * (.035f + q() * .045f), Ph = i });
        }
        return (ps.ToArray(), rb);
    }

    private Sim Fresh() => new()
    {
        Ps = _start.Select(p => new Bead { X = p.X, Y = p.Y, Vx = p.Vx, Vy = p.Vy, R = p.R, Ph = p.Ph }).ToArray(),
        Alive = _start.Length,
        HeartY = _cy + 16 * _u, HeartVy = .03f * _u, HeartR = _rb * .3f,
    };

    private void Advance(Sim sim)
    {
        var g = .0015f * _u;
        foreach (var p in sim.Ps)
        {
            if (p.Dead) continue;
            p.Vy += g * Step; p.Vx *= 1 - Drag * Step; p.Vy *= 1 - Drag * .6f * Step;
            p.X += p.Vx * Step; p.Y += p.Vy * Step;
            if (p.Y + p.R * .8f >= S.Mouth) { p.Dead = true; sim.Alive--; sim.Splats.Add(new Splat(p.X, sim.T, p.R, p.Vx)); }
        }
        if (sim.T > 240 && !sim.HeartDead)
        {
            sim.HeartVy += g * .9f * Step; sim.HeartY += sim.HeartVy * Step;
            if (sim.HeartY + sim.HeartR * .8f >= S.Mouth) { sim.HeartDead = true; sim.Splats.Add(new Splat(_cx, sim.T, sim.HeartR, 0)); }
        }
        sim.T += Step;
    }

    /// <summary>The splash as it is <paramref name="e"/> ms after the burst (stepped on from the last frame).</summary>
    private Sim At(float e)
    {
        if (_sim is null || e < _sim.T - Step) _sim = Fresh();
        while (_sim.T + Step <= e) Advance(_sim);
        return _sim;
    }

    private (float Y, float Rx, float Ry) Heart(float e, Sim sim)
    {
        var cy = _cy + 16 * _u * EaseIn(Clamp(e / 240));
        var y = e < 240 ? cy : sim.HeartY;
        float age = Math.Max(0, e - 120), wob = .22f * MathF.Exp(-age / 260) * MathF.Cos(age * .03f), sp = Math.Min(.35f, Math.Abs(sim.HeartVy) / _u * .9f);
        var sy = 1 + wob + sp;
        return (y, sim.HeartR / MathF.Sqrt(sy), sim.HeartR * sy);
    }

    /// <summary>The flat highlight of pull to refresh: a small crescent and a dot, top left of a drop.</summary>
    private void ShineOn(Canvas c, float x, float y, float rx, float ry, float alpha)
    {
        if (rx < 3.2f * _u || alpha <= 0) return;
        float hx = x - rx * .42f, hy = y - ry * .2f, a = rx * .5f, b = ry * .62f;
        _fill.Color = Alpha(Shine, alpha);
        _path.Reset();
        _path.MoveTo(hx, hy + b * .35f);
        _path.QuadTo(hx - a * .25f, hy - b * .55f, hx + a * .55f, hy - b * .72f);
        _path.QuadTo(hx + a * .05f, hy - b * .35f, hx, hy + b * .35f);
        _path.Close();
        c.DrawPath(_path, _fill);
        if (rx > 6 * _u) c.DrawCircle(hx + a * .95f, hy - b * .55f, Math.Max(1.1f * D, rx * .06f), _fill);
    }

    private void Oval(Canvas c, float x, float y, float rx, float ry, float rot)
    {
        if (rx <= 0 || ry <= 0) return;
        if (rot == 0) { c.DrawOval(x - rx, y - ry, x + rx, y + ry, _fill); return; }
        c.Save();
        c.Rotate(Deg(rot), x, y);
        c.DrawOval(x - rx, y - ry, x + rx, y + ry, _fill);
        c.Restore();
    }

    public override void Scene(Canvas c, float t)
    {
        for (var i = 0; i < Cards.Count; i++) if (t < _g[i]) Card(c, Cards[i], Cards[i].X, Cards[i].Y);
    }

    // The melt and the drop, in the soft liquid.
    public override void Goo(Canvas c, float t)
    {
        _fill.SetStyle(Paint.Style.Fill);
        Line.StrokeCap = Paint.Cap.Round;
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t < _g[i]) continue;
            var col = Cards[i].Col;
            _fill.Color = col;
            Line.Color = col;
            foreach (var d in _drips[i])
            {
                var a = t - d.T0;
                if (a < 0) continue;
                if (a < d.Hang)
                {
                    var s = Shape(i, t);
                    var k = EaseOut(a / d.Hang);
                    float x = s.X - s.W / 2 + s.W * d.Fx, y0 = s.Y + s.H / 2 - 4 * _u, y = y0 + (4 + 14 * k) * _u, r = d.R * (.45f + .55f * k);
                    Line.StrokeWidth = r * 1.1f;
                    c.DrawLine(x, y0, x, y, Line);
                    c.DrawCircle(x, y, r, _fill);
                    continue;
                }
                {
                    var s = Shape(i, d.T0 + d.Hang);
                    var a2 = a - d.Hang;
                    float x = s.X - s.W / 2 + s.W * d.Fx, y = s.Y + s.H / 2 + 14 * _u + .5f * d.G * a2 * a2, r = d.R * (1 - Clamp(a2 / 1000));
                    if (y > S.Mouth + 14 * _u || r < .6f * D) continue;
                    var stretch = 1 + Clamp(a2 / 300) * .25f;
                    c.DrawOval(x - r * .9f, y - r * stretch, x + r * .9f, y + r * stretch, _fill);
                }
            }
            if (t > _arr[i] + 200) continue;
            var sh = Shape(i, t);
            var inset = 3 * D;
            c.DrawRoundRect(sh.X - sh.W / 2 + inset, sh.Y - sh.H / 2 + inset, sh.X + sh.W / 2 - inset, sh.Y + sh.H / 2 - inset, Math.Max(0, sh.Rad - inset), Math.Max(0, sh.Rad - inset), _fill);
        }
        if (t >= _burst) return;
        var (r0, _, _) = Drop(t);
        if (r0 <= 1) return;
        // The colours of the tabs that joined swirl inside; teal spreads from the middle like ink, with a wavy front.
        var inn = Enumerable.Range(0, Cards.Count).Where(i => t > _arr[i] - 90).ToList();
        _fill.Color = Cards[inn.Count > 0 ? inn[^1] : 0].Col;
        c.DrawPath(DropPath(t), _fill);
        c.Save();
        c.ClipPath(DropPath(t));
        for (var n = 0; n < inn.Count; n++)
        {
            var i = inn[n];
            float f = EaseOut(Clamp((t - _arr[i] + 90) / 220)), an = i * 1.7f + t * .0034f * (n % 2 == 1 ? 1 : -1);
            _fill.Color = Cards[i].Col;
            Oval(c, _cx + MathF.Cos(an) * r0 * .42f, _cy + MathF.Sin(an) * r0 * .42f, r0 * .52f * f, r0 * .46f * f, an);
            _fill.Color = Cards[i].Pc;
            c.DrawCircle(_cx - MathF.Cos(an * 1.3f) * r0 * .3f, _cy - MathF.Sin(an * 1.3f) * r0 * .3f, r0 * .2f * f, _fill);
        }
        var w = Clamp((t - _wash) / (_washed - _wash));
        if (w > 0)
        {
            var front = r0 * 1.25f * EaseInOut(w);
            _fill.Color = Teal;
            _path.Reset();
            for (var i = 0; i < 72; i++)
            {
                var th = i / 72f * MathF.PI * 2;
                var k = front * (1 + .09f * MathF.Sin(5 * th + t * .01f) + .05f * MathF.Sin(8 * th - t * .013f));
                float x = _cx + MathF.Cos(th) * k, y = _cy + MathF.Sin(th) * k;
                if (i == 0) _path.MoveTo(x, y); else _path.LineTo(x, y);
            }
            _path.Close();
            c.DrawPath(_path, _fill);
        }
        c.Restore();
    }

    // The splash, in the tighter liquid: strands and small drops keep their shape and pinch off cleanly.
    public override void Goo2(Canvas c, float t)
    {
        var e = t - _burst;
        if (e < 0) return;
        var sim = At(e);
        _fill.SetStyle(Paint.Style.Fill);
        _fill.Color = Teal;
        // The core empties into the strands, sagging as it goes, and draws together into the last drop.
        float ck = EaseInOut(Clamp(e / 230)), coreR = Lerp(_rb * .95f, _rb * .3f, ck), cy = _cy + 16 * _u * EaseIn(Clamp(e / 240));
        if (e < 240)
        {
            _path.Reset();
            for (var i = 0; i < 96; i++)
            {
                var th = i / 96f * MathF.PI * 2;
                var k = coreR * (1 + .085f * (1 - ck) * RimAt(th, t) + .1f * ck * (1 - ck) * MathF.Sin(th));
                float x = _cx + MathF.Cos(th) * k * (1 + .06f * ck), y = cy + MathF.Sin(th) * k * (1 - .04f * ck);
                if (i == 0) _path.MoveTo(x, y); else _path.LineTo(x, y);
            }
            _path.Close();
            c.DrawPath(_path, _fill);
        }
        if (!sim.HeartDead) { var h = Heart(e, sim); Oval(c, _cx, h.Y, h.Rx, h.Ry, 0); }
        foreach (var p in sim.Ps)
        {
            if (p.Dead) continue;
            var st = 1 + Math.Min(.55f, MathF.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy) / _u * 1.6f) + .18f * MathF.Exp(-e / 320) * MathF.Cos(e * .045f + p.Ph);
            Oval(c, p.X, p.Y, p.R * st, p.R / MathF.Sqrt(st), MathF.Atan2(p.Vy, p.Vx));
        }
        // Splashes on the bottom row: the drop flattens and spreads into it.
        foreach (var s in sim.Splats)
        {
            var a = e - s.T;
            if (a < 0 || a > 260) continue;
            float k = Clamp(a / 180), wdt = s.R * (1.1f + 2.4f * EaseOut(k)), hh = s.R * 1.1f * (1 - k) + 1.4f * _u * (1 - Clamp((a - 180) / 80)), lean = s.Vx / _u, bottom = S.Mouth;
            _path.Reset();
            _path.MoveTo(s.X - wdt + lean * 20 * _u, bottom + 2 * D);
            _path.QuadTo(s.X - wdt * .6f, bottom - hh * 1.2f, s.X + lean * 30 * _u, bottom - hh * 1.35f);
            _path.QuadTo(s.X + wdt * .6f, bottom - hh * 1.2f, s.X + wdt + lean * 20 * _u, bottom + 2 * D);
            _path.Close();
            c.DrawPath(_path, _fill);
        }
    }

    public override void Over(Canvas c, float t)
    {
        c.Save();
        c.ClipRect(0, S.Top, S.Width, S.Mouth);
        _fill.SetStyle(Paint.Style.Fill);
        // The tabs as they melt, over their liquid.
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t < _g[i] || t > _arr[i]) continue;
            var s = Shape(i, t);
            var a = 1 - Clamp((s.P - .15f) / .45f);
            if (a <= 0) continue;
            var k = Cards[i];
            Dst.Set(s.X - s.W / 2, s.Y - s.H / 2, s.X + s.W / 2, s.Y + s.H / 2);
            _m.SetRectToRect(new RectF(0, 0, k.W, k.H), Dst, Matrix.ScaleToFit.Fill!);
            _shaders[i].SetLocalMatrix(_m);
            _pic.SetShader(_shaders[i]);
            _pic.Alpha = (int)(a * 255);
            c.DrawRoundRect(Dst, s.Rad, s.Rad, _pic);
            _fill.Color = Alpha(k.Col, Clamp(s.M * .3f + s.P * .9f) * .85f * a);
            c.DrawRoundRect(Dst, s.Rad, s.Rad, _fill);
        }
        if (t < _burst)
        {
            var (r, sx, sy) = Drop(t);
            if (r > 1) ShineOn(c, _cx, _cy + r * (1 - sy), r * sx, r * sy, Clamp((t - _wash - 150) / 200));
            c.Restore();
            return;
        }
        var e = t - _burst;
        var sim = At(e);
        if (!sim.HeartDead) { var h = Heart(e, sim); ShineOn(c, _cx, h.Y, h.Rx, h.Ry, Clamp((e - 120) / 150)); }
        foreach (var p in sim.Ps)
        {
            if (p.Dead || p.R < 4.2f * _u) continue;
            var st = 1 + Math.Min(.55f, MathF.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy) / _u * 1.6f);
            ShineOn(c, p.X, p.Y, p.R / MathF.Sqrt(st), p.R * Math.Min(st, 1.2f), Clamp((e - 140) / 160));
        }
        // A speck or two jumps off the bigger splashes.
        _fill.Color = Teal;
        foreach (var s in sim.Splats)
        {
            var a = e - s.T;
            if (a < 0 || a > 240 || s.R <= 4 * _u) continue;
            foreach (var side in new[] { -1, 1 })
            {
                float x = s.X + side * (s.R * .9f + .07f * _u * a), y = S.Mouth - 3 * _u - .2f * _u * a + .0011f * _u * a * a, r = 1.6f * _u * (1 - a / 300);
                if (y < S.Mouth) c.DrawCircle(x, y, r, _fill);
            }
        }
        c.Restore();
    }
}
