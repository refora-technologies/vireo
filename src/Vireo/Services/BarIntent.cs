namespace Vireo.Services;

/// <summary>
/// When the hidden top bar is wanted, read from how the pointer moves (MainWindow.TopBar.cs keeps the state and asks these;
/// it handles the top edge itself). Tuned on human-like movements (minimum-jerk paths, the shape real pointer moves follow)
/// against the ways a hand moves near the top of a page: to a site's own top buttons (its search box, its avatar), into the
/// free space above them, and to the top edge. Distances are DIPs below the top edge (negative above it), times ms.
///
/// Not used: guessing a throw at the edge from speed and braking before it gets there. It saves 20 to 50 ms at most over the
/// edge itself, and the pointer's input comes in bursts on a busy PC (a pause, then a jump), which made fast moves to a
/// site's top buttons look like throws (40 to 76 times in 300 simulated moves, whatever the thresholds).
/// </summary>
public static class BarIntent
{
    public readonly record struct Sample(double T, double X, double Y);

    public const double Stretch = 16; // ms: speeds are read over this much of the past
    // The free space above a site's own top buttons: moving up into it brings the bar at once (nothing on the page is up
    // there), arriving slowly or sideways after 60 ms (a small overshoot past a button is corrected sooner than that).
    public const double UpSpeed = 0.05, GapRestMs = 60;
    // Going down (leaving the top): the edge and the free space do not count.
    public const double DownSpeed = 0.3;
    // Leaving the bar: heading down into the page on purpose folds it at once; drifting off it, after a short grace; heading
    // back up toward it (within 120 DIPs below it) keeps it.
    public const double DiveSpeed = 0.5, FoldGraceMs = 180, ReturnSpeed = 0.3, ReturnReach = 120;

    /// <summary>Where the pointer was at time t (its last sample at or before t; the first one before the history starts).</summary>
    public static (double X, double Y) At(IReadOnlyList<Sample> s, double t)
    {
        if (s.Count == 0) return (0, 0);
        for (var i = s.Count - 1; i >= 0; i--) if (s[i].T <= t) return (s[i].X, s[i].Y);
        return (s[0].X, s[0].Y);
    }

    /// <summary>Upward speed (DIP/ms, positive is up) over [now - from, now - to]. Samples oldest first.</summary>
    public static double UpwardSpeed(IReadOnlyList<Sample> s, double now, double from, double to)
    {
        if (s.Count < 2 || from <= to) return 0;
        var a = At(s, now - from).Y;
        var b = At(s, now - to).Y;
        return (a - b) / (from - to);
    }

    /// <summary>
    /// The pointer's way of moving near the top, before it reaches the edge (the window handles the edge itself): into the
    /// free space above the page's own top buttons. Returns why the bar is wanted, or null.
    /// </summary>
    public sealed class Watch
    {
        private double _gapSince = double.NaN;

        /// <param name="s">The pointer's recent samples, oldest first, Y in DIPs below the top edge.</param>
        /// <param name="gapDepth">The free space under the pointer's column, in DIPs below the top edge (0: none or not known).</param>
        public string? Wants(IReadOnlyList<Sample> s, double now, double gapDepth) => Wants(s, now, _ => gapDepth);

        /// <param name="depthAt">The free space at a column (DIPs from the window's left, as the samples' X), in DIPs below
        /// the top edge (0: none or not known).</param>
        public string? Wants(IReadOnlyList<Sample> s, double now, Func<double, double> depthAt)
        {
            if (s.Count == 0) return null;
            var (x, y) = At(s, now);
            if (y < 0 || y >= depthAt(x) || MovingDown(s, now)) { Reset(); return null; }
            // Moving up through the free space between a site's top buttons on the way to one of them (the avatar, from
            // lower left) is not for the bar: only a move whose way ahead stays free up to the top edge brings it at once.
            if (MovingUp(s, now)) { Reset(); return HeadsUpThroughFree(s, now, depthAt) ? "gap" : null; }
            if (double.IsNaN(_gapSince)) _gapSince = now;
            if (now - _gapSince < GapRestMs) return null;
            Reset();
            return "gap";
        }

        public void Reset() => _gapSince = double.NaN;
    }

    public static bool MovingUp(IReadOnlyList<Sample> s, double now) => UpwardSpeed(s, now, Stretch, 0) > UpSpeed;

    /// <summary>Whether the pointer's way ahead (its line of the last moments, carried on to the top edge) stays in the free
    /// space, column by column: it is heading for the top, not for one of the page's buttons beside it.</summary>
    public static bool HeadsUpThroughFree(IReadOnlyList<Sample> s, double now, Func<double, double> depthAt)
    {
        var (x, y) = At(s, now);
        var (x0, y0) = At(s, now - 2 * Stretch);
        var up = y0 - y;
        if (up <= 0) return false;
        var topX = x + (x - x0) / up * y; // where the line meets the top edge
        for (var k = 1; k <= 8; k++)
        {
            var px = x + (topX - x) * k / 8;
            var py = y * (1 - k / 8.0);
            if (py >= depthAt(px) && !(k == 8 && depthAt(px) > 0)) return false;
        }
        return true;
    }

    public static bool MovingDown(IReadOnlyList<Sample> s, double now, double speed = DownSpeed) => -UpwardSpeed(s, now, 2 * Stretch, 0) > speed;

    /// <summary>The free space at the top of a page, column by column: how deep it is before the first thing the page could
    /// click (a link, a button, a box to type in), in pixels of the page's own view.</summary>
    public sealed class Gap(double column, IReadOnlyList<double> depths)
    {
        public double Column { get; } = column;
        public IReadOnlyList<double> Depths { get; } = depths;

        /// <summary>The depth at x (pixels from the page's left), the shallowest of its column and the ones beside it, so a
        /// button's edge between two columns is never missed.</summary>
        public double DepthAt(double x)
        {
            if (Column <= 0 || Depths.Count == 0 || x < 0) return 0;
            var i = (int)(x / Column);
            if (i >= Depths.Count) return 0;
            var d = Depths[i];
            if (i > 0) d = Math.Min(d, Depths[i - 1]);
            if (i + 1 < Depths.Count) d = Math.Min(d, Depths[i + 1]);
            return Math.Max(0, d);
        }
    }

    /// <summary>
    /// Asked of the page (as its own script, in its own view): for columns 12 CSS px apart across the top, how far down the
    /// first thing it could click starts, up to 56 CSS px (the height of most sites' own top bars), in the view's pixels. Clickable: a hand or other working pointer,
    /// a link, button, box to type in or control (and frames, which Vireo cannot look into). A container the size of the page
    /// that is only focusable does not count. Each element is judged once.
    /// </summary>
    public const string GapScript =
        "(()=>{const S=12,M=56,W=innerWidth,dpr=devicePixelRatio,seen=new Map(),out=[];" +
        "const Q='a[href],button,input,select,textarea,summary,label,[contenteditable=\"\"],[contenteditable=true],[role=button],[role=link],[role=tab],[role=menuitem],[role=textbox],[role=searchbox],[role=combobox],[role=checkbox],[role=switch],[role=slider],[role=option],[onclick],[tabindex]:not([tabindex=\"-1\"])';" +
        "const hit=e=>{if(!e)return false;if(seen.has(e))return seen.get(e);let r=false;const t=e.tagName;" +
        "if(t==='IFRAME'||t==='EMBED'||t==='OBJECT')r=true;else{const k=getComputedStyle(e).cursor;" +
        "if(k&&k!=='auto'&&k!=='default'&&k!=='none')r=true;else{const c=e.closest(Q);if(c){const b=c.getBoundingClientRect();r=b.width<W*.6;}}}" +
        "seen.set(e,r);return r};" +
        "for(let x=S/2;x<W;x+=S){let d=M;for(let y=1;y<M;y+=3){if(hit(document.elementFromPoint(x,y))){d=Math.max(0,y-3);break}}out.push(Math.round(d*dpr))}" +
        "return {s:S*dpr,d:out}})()";

    /// <summary>Reads the page's answer to GapScript (the engine's JSON of it); null when it is not one.</summary>
    public static Gap? ReadGap(string? json)
    {
        try
        {
            if (string.IsNullOrEmpty(json) || json == "null") return null;
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != System.Text.Json.JsonValueKind.Object || !r.TryGetProperty("s", out var s) || !r.TryGetProperty("d", out var d)
                || d.ValueKind != System.Text.Json.JsonValueKind.Array) return null;
            var depths = new List<double>(d.GetArrayLength());
            foreach (var v in d.EnumerateArray()) depths.Add(v.ValueKind == System.Text.Json.JsonValueKind.Number ? v.GetDouble() : 0);
            return new Gap(s.GetDouble(), depths);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }
}
