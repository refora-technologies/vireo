using Android.Content;
using Android.Graphics;
using Android.Views;
using Color = Android.Graphics.Color;
using Path = Android.Graphics.Path;

namespace Spectra.Mobile;

/// <summary>
/// How tabs go when they are shredded (Settings > Tabs and pages > Shred animation). Bubble is the default: the tabs melt
/// into one drop of liquid that swells into a bubble and pops. The others: Ribbons (slit into curling strips), Into the
/// button (the cards fly into the shred button), Slash (one cut, the halves fall away) and Cross-cut (paper confetti).
/// Each one is a timeline in milliseconds, drawn on three layers over the tab grid: the scene (cut off at the bottom row,
/// so everything that leaves goes behind it), the liquid (blurred and cut back to a hard edge, so drops join with a neck
/// as water does), and the layer over both.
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
/// Bubble: each tab melts as it flies to the middle (corners round off, it takes its page's colour, drops run from its
/// bottom edge pulling necks of liquid behind them); the tabs run together into one drop whose colours swirl, wobbling as
/// each one joins; it thins into a clear bubble with a rainbow film, rises a little, swells once more and pops into a
/// flash ring, curling bits of film and a spray of droplets that fall behind the bottom row.
/// </summary>
internal sealed class ShredBubble : ShredPlay
{
    private const float Melt = 220, Stiff = 11;
    private sealed record Drip(float T0, float Hang, float Fx, float R, float G);
    private sealed record Drop(float A, float V, float Sz, float G, float Life, Color? Col);
    private sealed record Shard(float A, float Len, float V, float Spin, int Hue);
    private readonly float[] _g, _arr, _ph;
    private readonly Drip[][] _drips;
    private readonly float _cx, _cy, _ru, _last, _i0, _i1, _r0, _r1;
    private readonly (float T, float Dx, float R)[] _ballDrips;
    private readonly Drop[] _drops;
    private readonly Shard[] _shards;
    private readonly Path _blob = new();
    private readonly Paint _fill = new(PaintFlags.AntiAlias);
    private readonly Paint _pic = new(PaintFlags.AntiAlias | PaintFlags.FilterBitmap);
    private readonly Matrix _m = new();
    private readonly BitmapShader[] _shaders;
    private static readonly Color[] Hues = [Color.ParseColor("#FF5C7A"), Color.ParseColor("#FFD45A"), Color.ParseColor("#3DDBB9"), Color.ParseColor("#8FA3FF")];

    public override bool Liquid => true;

    public ShredBubble(ShredScene s) : base(s)
    {
        var n = Cards.Count;
        _ru = 24 * D;
        _cx = S.Width / 2;
        _cy = S.Top + (S.Mouth - S.Top) * .42f;
        _g = new float[n]; _arr = new float[n]; _ph = new float[n];
        _drips = new Drip[n][];
        _shaders = new BitmapShader[n];
        for (var i = 0; i < n; i++)
        {
            var q = new Random(700 + i * 11);
            float Q() => q.NextSingle();
            _g[i] = 60 + i * 55;
            _arr[i] = _g[i] + Melt * .7f + 420;
            _ph[i] = Q() * 6.28f;
            var gi = _g[i];
            _drips[i] = Enumerable.Range(0, 7).Select(j => new Drip(gi + 30 + j * 50 + Q() * 30, 140 + Q() * 90, .1f + j / 6f * .8f + (Q() - .5f) * .1f, (5 + Q() * 4) * D, (.0012f + Q() * .0007f) * D)).ToArray();
            _shaders[i] = new BitmapShader(Cards[i].Img, Shader.TileMode.Clamp!, Shader.TileMode.Clamp!);
            Ticks.Add(_arr[i]);
        }
        _last = _arr.Max();
        _i0 = _last + 60;
        _i1 = _i0 + 300;
        Pop = _i1 + 170;
        _r0 = _ru * MathF.Sqrt(n);
        _r1 = _r0 * 1.45f + 8 * D;
        _ballDrips = [(_last - 130, -.28f, 7 * D), (_last + 10, .2f, 6 * D)];
        var r = new Random(707);
        float R() => r.NextSingle();
        _drops = Enumerable.Range(0, 44).Select(_ => new Drop(R() * 6.28f, (.16f + R() * .34f) * D, (1.2f + R() * 2.8f) * D, (.0016f + R() * .0008f) * D, 450 + R() * 380, R() < .45f ? Cards[r.Next(n)].Col : null)).ToArray();
        _shards = Enumerable.Range(0, 12).Select(j => new Shard(j / 12f * 6.28f + R() * .3f, .22f + R() * .3f, (.1f + R() * .12f) * D, (R() - .5f) * .006f, j % 4)).ToArray();
        End = Pop + 320;
        Tail = Pop + 900;
    }

    private (float M, float P, float X, float Y, float W, float H, float Rad) Shape(int i, float t)
    {
        var k = Cards[i];
        var m = EaseInOut(Clamp((t - _g[i]) / Melt));
        var p = SpringP(t - _g[i] - Melt * .7f, Stiff);
        var q = EaseOut(p);
        var sag = 12 * D * m * (1 - p);
        return (m, p, Lerp(k.X + k.W / 2, _cx, p), Lerp(k.Y + k.H / 2 + sag / 2, _cy, p), Lerp(k.W * (1 - .04f * m), 2 * _ru, q), Lerp(k.H + sag, 2 * _ru, q), Lerp(12 * D + 16 * D * m, _ru, q));
    }

    private float BallR(float t)
    {
        float a = 0;
        foreach (var arr in _arr) a += EaseOut(Clamp((t - arr + 90) / 170));
        var rr = _ru * MathF.Sqrt(a);
        if (t > _i0) rr = Lerp(rr, _r1, EaseOut(Clamp((t - _i0) / (_i1 - _i0))));
        if (t > Pop - 90) rr *= 1 + .05f * EaseIn(Clamp((t - Pop + 90) / 90));
        return rr;
    }

    private float BallY(float t) => _cy - 10 * D * EaseInOut(Clamp((t - _i0) / (Pop - _i0)));

    private float Wob(float th, float t)
    {
        var w = .012f * MathF.Sin(2 * th + t * .006f);
        for (var i = 0; i < Cards.Count; i++)
        {
            if (t <= _arr[i] - 40) continue;
            var amp = .06f * MathF.Exp(-(t - _arr[i] + 40) / 240);
            w += amp * MathF.Sin(2 * th + _ph[i] + t * .018f) + amp * .5f * MathF.Sin(3 * th - _ph[i] + t * .025f);
        }
        if (t > _i0) w += .06f * MathF.Exp(-(t - _i0) / 320) * MathF.Sin(2 * th + t * .02f);
        if (t > Pop - 90) w += .03f * MathF.Sin(2 * th + 1.2f) * Clamp((t - Pop + 90) / 90);
        return w;
    }

    private Path Blob(float cx, float cy, float rr, float t)
    {
        _blob.Reset();
        for (var i = 0; i <= 64; i++)
        {
            var th = i / 64f * MathF.PI * 2;
            var k = rr * (1 + Wob(th, t));
            float x = cx + MathF.Cos(th) * k, y = cy + MathF.Sin(th) * k;
            if (i == 0) _blob.MoveTo(x, y); else _blob.LineTo(x, y);
        }
        _blob.Close();
        return _blob;
    }

    public override float GooAlpha(float t) => 1 - Clamp((t - _i0) / (_i1 - _i0));

    public override void Scene(Canvas c, float t)
    {
        for (var i = 0; i < Cards.Count; i++) if (t < _g[i]) Card(c, Cards[i], Cards[i].X, Cards[i].Y);
    }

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
                    float x = s.X - s.W / 2 + s.W * d.Fx, y0 = s.Y + s.H / 2 - 4 * D, y = y0 + 4 * D + 14 * D * k, r = d.R * (.45f + .55f * k);
                    Line.StrokeWidth = r * 1.1f;
                    c.DrawLine(x, y0, x, y, Line);
                    c.DrawCircle(x, y, r, _fill);
                    continue;
                }
                {
                    var s = Shape(i, d.T0 + d.Hang);
                    var a2 = a - d.Hang;
                    float x = s.X - s.W / 2 + s.W * d.Fx, y = s.Y + s.H / 2 + 14 * D + .5f * d.G * a2 * a2, r = d.R * (1 - Clamp(a2 / 1000));
                    if (y > S.Mouth + 14 * D || r < .6f * D) continue;
                    var stretch = 1 + Clamp(a2 / 300) * .25f;
                    c.DrawOval(x - r * .9f, y - r * stretch, x + r * .9f, y + r * stretch, _fill);
                }
            }
            if (t > _arr[i] + 200) continue;
            var sh = Shape(i, t);
            var inset = 3 * D;
            c.DrawRoundRect(sh.X - sh.W / 2 + inset, sh.Y - sh.H / 2 + inset, sh.X + sh.W / 2 - inset, sh.Y + sh.H / 2 - inset, Math.Max(0, sh.Rad - inset), Math.Max(0, sh.Rad - inset), _fill);
        }
        var rr = BallR(t);
        var cy = BallY(t);
        if (rr <= 1 || t >= Pop) return;
        var inn = Enumerable.Range(0, Cards.Count).Where(i => t > _arr[i] - 90).ToList();
        _fill.Color = Cards[inn.Count > 0 ? inn[^1] : 0].Col;
        c.DrawPath(Blob(_cx, cy, rr, t), _fill);
        c.Save();
        c.ClipPath(Blob(_cx, cy, rr, t));
        for (var n = 0; n < inn.Count; n++)
        {
            var i = inn[n];
            var f = EaseOut(Clamp((t - _arr[i] + 90) / 220));
            var an = _ph[i] + t * .0032f * (n % 2 == 1 ? 1 : -1);
            _fill.Color = Cards[i].Col;
            c.DrawCircle(_cx + MathF.Cos(an) * rr * .42f, cy + MathF.Sin(an) * rr * .42f, rr * .5f * f, _fill);
            _fill.Color = Cards[i].Pc;
            c.DrawCircle(_cx - MathF.Cos(an) * rr * .3f, cy - MathF.Sin(an) * rr * .3f, rr * .22f * f, _fill);
        }
        c.Restore();
        _fill.Color = Cards[^1].Col;
        foreach (var (bt, dx, br) in _ballDrips)
        {
            var a = t - bt;
            var x = _cx + dx * rr;
            if (a < 0 && a > -160) { var k = 1 + a / 160; c.DrawCircle(x, cy + rr * .82f + k * 7 * D, br * k, _fill); }
            else if (a >= 0)
            {
                float y = cy + rr * .82f + 7 * D + .5f * .0013f * D * a * a, r = br * (1 - Clamp(a / 1100));
                if (y < S.Mouth + 12 * D) c.DrawCircle(x, y, r, _fill);
            }
        }
    }

    public override void Over(Canvas c, float t)
    {
        var rr = BallR(t);
        var cy = BallY(t);
        var thin = Clamp((t - _i0) / (_i1 - _i0));
        var ink = S.Light ? new Color(16, 22, 20) : Color.White;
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

        // A glint on the liquid.
        if (rr > 8 * D && t < _i1)
        {
            var ga = (1 - thin) * Clamp(rr / _r0);
            _fill.Color = Alpha(Color.White, .75f * ga);
            Oval(c, _cx - rr * .36f + MathF.Sin(t * .004f) * 2 * D, cy - rr * .42f, rr * .2f, rr * .1f, -.6f, _fill);
            _fill.Color = Alpha(Color.White, .3f * ga);
            c.DrawCircle(_cx + rr * .4f, cy + rr * .42f, rr * .06f, _fill);
        }

        // The bubble's film.
        if (t >= _i0 && t < Pop)
        {
            var dark = !S.Light;
            _fill.SetShader(new RadialGradient(_cx - rr * .25f, cy - rr * .3f, MathF.Max(1, rr * 1.02f),
                [Alpha(ink, .02f * thin).ToArgb(), Alpha(ink, .05f * thin).ToArgb(), Alpha(ink, (dark ? .16f : .1f) * thin).ToArgb(), Alpha(ink, (dark ? .34f : .22f) * thin).ToArgb()],
                [0, .7f, .93f, 1], Shader.TileMode.Clamp!));
            c.DrawPath(Blob(_cx, cy, rr, t), _fill);
            _fill.SetShader(null);
            var film = new SweepGradient(_cx, cy, Hues.Append(Hues[0]).Select(h => Alpha(h, .6f).ToArgb()).ToArray(), [0, .25f, .5f, .75f, 1]);
            _m.SetRotate(Deg(t * .002f), _cx, cy);
            film.SetLocalMatrix(_m);
            _fill.SetShader(film);
            _fill.Alpha = (int)(thin * .14f * 255);
            c.DrawPath(Blob(_cx, cy, rr * .97f, t), _fill);
            _fill.Alpha = 255;
            Line.SetShader(film);
            Line.Alpha = (int)(thin * 255);
            Line.StrokeWidth = 2.2f * D;
            c.DrawPath(Blob(_cx, cy, rr - D, t), Line);
            Line.SetShader(null);
            Line.Alpha = 255;
            _fill.SetShader(null);
            _fill.Color = Alpha(Color.White, .85f * thin);
            Oval(c, _cx - rr * .4f, cy - rr * .44f, rr * .18f, rr * .08f, -.65f, _fill);
            _fill.Color = Alpha(Color.White, .45f * thin);
            Oval(c, _cx + rr * .42f, cy + rr * .46f, rr * .07f, rr * .035f, -.65f, _fill);
        }

        // The pop.
        var pa = t - Pop;
        if (pa >= 0 && pa < 900)
        {
            var r1 = _r1 * 1.05f;
            var pcy = BallY(Pop);
            if (pa < 240)
            {
                var k = pa / 240;
                Line.Color = Alpha(ink, .55f * (1 - k));
                Line.StrokeWidth = (2 * (1 - k) + .3f) * D;
                c.DrawCircle(_cx, pcy, r1 * (1 + .45f * EaseOut(k)), Line);
            }
            foreach (var s in _shards)
            {
                var k = pa / 300;
                if (k >= 1) continue;
                var rad = r1 + s.V * pa;
                var a0 = s.A + s.Spin * pa;
                Line.Color = Alpha(Hues[s.Hue], .8f * (1 - k));
                Line.StrokeWidth = Math.Max(.5f, 2 * (1 - k) * D);
                Dst.Set(_cx - rad, pcy - rad, _cx + rad, pcy + rad);
                c.DrawArc(Dst, Deg(a0), Deg(s.Len * (1 - k)), false, Line);
            }
            var mist = S.Light ? new Color(120, 150, 145) : new Color(220, 240, 236);
            foreach (var d in _drops)
            {
                if (pa > d.Life) continue;
                var k = pa / d.Life;
                var rad = r1 + d.V * pa;
                float x = _cx + MathF.Cos(d.A) * rad, y = pcy + MathF.Sin(d.A) * rad + .5f * d.G * pa * pa, sz = d.Sz * (1 - k * .4f);
                _fill.Color = d.Col is { } col ? Alpha(col, 1 - k) : Alpha(mist, .85f * (1 - k));
                c.DrawCircle(x, y, sz, _fill);
                _fill.Color = Alpha(Color.White, .7f * (1 - k));
                c.DrawCircle(x - sz * .3f, y - sz * .3f, sz * .3f, _fill);
            }
        }
        c.Restore();
    }

    private static void Oval(Canvas c, float cx, float cy, float rx, float ry, float rot, Paint p)
    {
        c.Save();
        c.Rotate(Deg(rot), cx, cy);
        c.DrawOval(cx - rx, cy - ry, cx + rx, cy + ry, p);
        c.Restore();
    }
}
