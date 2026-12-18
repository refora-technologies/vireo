using Microsoft.Web.WebView2.Core;
using Windows.UI.Composition;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// A browser window's frame (an installed app's too): one <see cref="Surface"/>, Vireo's interface over all of it
/// (<see cref="ShellView"/>), and the pages, each a <see cref="WebLayer"/>, in the place the interface leaves for them.
/// <list type="bullet">
/// <item>Layers: the window's backdrop, then the interface, then the pages. The interface draws around the page, never over
/// it, so a playing video is composed straight to the screen. While a menu, a suggestion list or a dialog is open (the
/// interface says so: "over"), the interface moves above the pages until it closes.</item>
/// <item>Input: what is under the pointer gets it: a menu over the page, the page, else the interface.</item>
/// <item>Window buttons, the area that drags the window, snap layouts: from the interface's layout.</item>
/// </list>
/// </summary>
public sealed class BrowserFrame
{
    private readonly ContainerVisual _pages;
    private readonly List<WebLayer> _layers = [];
    private bool _shellOnTop;
    private RECT _pageArea;

    public BrowserFrame(Surface window)
    {
        Window = window;
        Shell = new ShellView(window);
        _pages = window.Compositor.CreateContainerVisual();
        _pages.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        window.Root.Children.InsertAbove(Shell.Visual, window.Backdrop);
        window.Root.Children.InsertAbove(_pages, Shell.Visual);
        window.HitTest = Shell.HitTest;
        window.Input.Interface = Shell;
        window.Input.TargetAt = TargetAt;
        window.SizeChanged += (_, _) => Fit();
        window.DpiChanged += (_, _) => Fit();
        window.StateChanged += (_, _) => Fit();
        Shell.LayoutChanged += OnLayout;
        Shell.Ready += () => { Fit(); Window.Reveal(); _ = DropSkeletonSoon(); };
    }

    // ---- The interface's outline while it is made ----
    // The interface is a page: until the engine has started and drawn it (a second or more right after an update, when its
    // caches are new), the window had only its own colour, a black frame nothing could be clicked in. Its outline (the
    // toolbar's band and the address field) is drawn here by the compositor from the first frame, in the look's colours,
    // under the interface, and goes once the interface has drawn itself over it.
    private ContainerVisual? _skeleton;
    private SpriteVisual? _skBand, _skLine, _skField;
    private CompositionRoundedRectangleGeometry? _skFieldShape;

    /// <summary>Shows the toolbar's outline (for the standard layout: tabs on top, the bar showing) until the interface is drawn.</summary>
    public void ShowSkeleton(System.Windows.Media.Color band, System.Windows.Media.Color line, System.Windows.Media.Color field)
    {
        if (_skeleton is not null || Shell.IsLoaded) return;
        var c = Window.Compositor;
        _skeleton = c.CreateContainerVisual();
        _skeleton.RelativeSizeAdjustment = System.Numerics.Vector2.One;
        _skBand = c.CreateSpriteVisual();
        _skBand.Brush = c.CreateColorBrush(Composition.Color(band));
        _skLine = c.CreateSpriteVisual();
        _skLine.Brush = c.CreateColorBrush(Composition.Color(line));
        _skField = c.CreateSpriteVisual();
        _skField.Brush = c.CreateColorBrush(Composition.Color(field));
        _skFieldShape = c.CreateRoundedRectangleGeometry();
        _skField.Clip = c.CreateGeometricClip(_skFieldShape);
        _skeleton.Children.InsertAtTop(_skBand);
        _skeleton.Children.InsertAtTop(_skLine);
        _skeleton.Children.InsertAtTop(_skField);
        Window.Root.Children.InsertAbove(_skeleton, Window.Backdrop); // under the interface
        PlaceSkeleton();
    }

    /// <summary>Where the toolbar is drawn (browser.css: a 40 px tab row, a 48 px toolbar, the field 120 px in, 156 px short of the right).</summary>
    private void PlaceSkeleton()
    {
        if (_skeleton is null || _skBand is null || _skLine is null || _skField is null || _skFieldShape is null) return;
        var s = (float)Window.Scale;
        float w = Window.ClientPixels.Width;
        _skBand.Offset = new System.Numerics.Vector3(0, 40 * s, 0);
        _skBand.Size = new System.Numerics.Vector2(w, 48 * s);
        _skLine.Offset = new System.Numerics.Vector3(0, 88 * s - Math.Max(1, s), 0);
        _skLine.Size = new System.Numerics.Vector2(w, Math.Max(1, s));
        var fieldW = Math.Max(0, w - 276 * s);
        _skField.Offset = new System.Numerics.Vector3(120 * s, 46 * s, 0);
        _skField.Size = new System.Numerics.Vector2(fieldW, 36 * s);
        _skFieldShape.Size = _skField.Size;
        _skFieldShape.CornerRadius = new System.Numerics.Vector2(10 * s, 10 * s);
    }

    /// <summary>The interface is drawn: its outline goes (after a moment, so the interface's first picture is on screen).</summary>
    private async Task DropSkeletonSoon()
    {
        if (_skeleton is not { } sk) return;
        await Task.Delay(150);
        _skeleton = null;
        try { sk.Parent?.Children.Remove(sk); sk.Dispose(); } catch { /* the window went */ }
        _skBand = _skLine = _skField = null;
        _skFieldShape = null;
    }

    public Surface Window { get; }
    public ShellView Shell { get; }

    /// <summary>Where the page goes, in the window's pixels (what the interface leaves for it).</summary>
    public RECT PageArea => _pageArea;
    /// <summary>The page's place changed (the window was resized, the bar folded away, a side panel opened).</summary>
    public event Action? PageAreaChanged;

    /// <summary>Starts the interface (<paramref name="page"/>: its page in the Shell folder).</summary>
    public async Task StartAsync(CoreWebView2Environment env, string page = "browser.html")
    {
        Window.EnsureHandle();
        Window.Input.Environment = env;
        Shell.IsVisible = true;
        Fit();
        await Shell.StartAsync(env, page);
        Fit();
    }

    /// <summary>The interface again on a new engine, after the old one went (<see cref="ShellView.EngineLost"/>).</summary>
    public async Task RestartShellAsync(CoreWebView2Environment env)
    {
        // Its view was on the engine that went, whether or not its own word of that has come yet.
        Console.WriteLine("SHELL  restarting on a new engine");
        Shell.Drop();
        Window.Input.Environment = env;
        await Shell.RestartAsync(env);
        Fit();
        Console.WriteLine("SHELL  restarted");
    }

    // ---- Pages ----

    /// <summary>A page's layer joins this window (hidden until the caller shows it).</summary>
    public void Attach(WebLayer layer)
    {
        if (_layers.Contains(layer)) return;
        if (layer.Owner != Window) layer.MoveTo(Window);
        _layers.Add(layer);
        _pages.Children.InsertAtTop(layer.Visual);
        layer.IsVisibleChanged += OnLayerVisibility;
        if (layer.IsVisible) layer.Bounds = _pageArea;
    }

    /// <summary>A page's layer leaves this window (closed, or moving to another).</summary>
    public void Detach(WebLayer layer)
    {
        if (!_layers.Remove(layer)) return;
        layer.IsVisibleChanged -= OnLayerVisibility;
        if (layer.Visual.Parent == _pages) _pages.Children.Remove(layer.Visual);
    }

    public IReadOnlyList<WebLayer> Layers => _layers;

    /// <summary>A layer brought to the front among the pages (the one being shown, over one fading out).</summary>
    public void BringToFront(WebLayer layer)
    {
        if (layer.Visual.Parent != _pages) return;
        _layers.Remove(layer);
        _layers.Add(layer); // the last is the top one, for input too
        _pages.Children.Remove(layer.Visual);
        _pages.Children.InsertAtTop(layer.Visual);
    }

    private void OnLayerVisibility(object? sender, EventArgs e)
    {
        // A page shown again takes the place as it is now (hidden pages are not resized on every change: the engine would lay
        // them all out again for nothing).
        if (sender is WebLayer { IsVisible: true } l) l.Bounds = _pageArea;
    }

    // ---- The page pushed by the bar ----

    private (bool Down, float Dy, TimeSpan Time, System.Numerics.Vector4 Ease)? _push;

    /// <summary>When the push began (for the self-test: the page's place is worked out from it while it moves).</summary>
    public (DateTime Start, bool Down, float Dy, TimeSpan Time)? LastPush { get; private set; }

    /// <summary>
    /// The bar that comes down over the top of the page pushes it down as it comes (or gives the room back as it goes):
    /// the pages' layer moves on the compositor, in step with the bar. The page keeps its size: once the bar is down it
    /// stands lower in the window, its bottom past the window's edge (its place changes, so clicks follow it), and it
    /// comes back up whole. <paramref name="dy"/> is in pixels.
    /// </summary>
    public void Push(bool down, float dy, TimeSpan time, System.Numerics.Vector4 ease, bool cancel = false)
    {
        SettleFold();
        if (cancel)
        {
            // The bar went back before it arrived: the page was never resized, so its layer just goes home from where it is.
            _push = null;
            if (time <= TimeSpan.Zero) SettlePush();
            else Slide(null, 0, time, ease);
            return;
        }
        if (time <= TimeSpan.Zero || dy <= 0) { _push = null; SettlePush(); return; }
        _push = (down, dy, time, ease);
        if (down) Slide(0, dy, time, ease); // the page takes its lower place when the bar has arrived (the layout says so)
    }

    /// <summary>Moves the pages' layer from <paramref name="from"/> (null: from wherever it is now) to <paramref name="to"/>.</summary>
    private void Slide(float? from, float to, TimeSpan time, System.Numerics.Vector4 ease)
    {
        var c = Window.Compositor;
        var curve = c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(ease.X, ease.Y), new System.Numerics.Vector2(ease.Z, ease.W));
        var move = c.CreateVector3KeyFrameAnimation();
        if (from is float f) move.InsertKeyFrame(0, new System.Numerics.Vector3(0, f, 0));
        move.InsertKeyFrame(1, new System.Numerics.Vector3(0, to, 0), curve);
        move.Duration = time;
        _pages.StartAnimation("Offset", move);
        LastPush = (DateTime.UtcNow, to > (from ?? 0), Math.Abs(to - (from ?? 0)), time);
    }

    private void SettlePush()
    {
        _pages.StopAnimation("Offset");
        _pages.Offset = System.Numerics.Vector3.Zero;
    }

    // ---- The page beside a side list that folds or opens ----

    private bool _folding;

    /// <summary>
    /// The side tab list folds or opens: the pages' layer slides to its new place on the compositor, in step with the list,
    /// at its old size (cut at the far edge where its new place is narrower). The page itself is told nothing until the
    /// interface says the movement is over (its next layout): it is then resized, and laid out, once.
    /// </summary>
    /// <param name="to">Where the page will be, in the window's pixels.</param>
    public void Fold(RECT to, TimeSpan time, System.Numerics.Vector4 ease)
    {
        if (time <= TimeSpan.Zero || _push is not null || _pageArea.Width <= 0 || to.Width <= 0) return;
        try
        {
            var c = Window.Compositor;
            var curve = c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(ease.X, ease.Y), new System.Numerics.Vector2(ease.Z, ease.W));
            // From wherever it is now: the list can be turned round half way.
            var move = c.CreateVector3KeyFrameAnimation();
            move.InsertKeyFrame(1, new System.Numerics.Vector3(to.Left - _pageArea.Left, 0, 0), curve);
            move.Duration = time;
            _folding = true;
            _pages.StartAnimation("Offset", move);
            if (_corner > 0 && _clipShape is { } shape)
            {
                var cut = c.CreateVector2KeyFrameAnimation();
                cut.InsertKeyFrame(1, new System.Numerics.Vector2(Math.Min(to.Width, _pageArea.Width), _pageArea.Height), curve);
                cut.Duration = time;
                shape.StartAnimation("Size", cut);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException) { SettleFold(); /* it takes its place at the end, then */ }
    }

    private void SettleFold()
    {
        if (!_folding) return;
        _folding = false;
        SettlePush();
        _clipShape?.StopAnimation("Size"); // ClipPages gives it its size again
    }

    // ---- Layout ----

    private void Fit()
    {
        if (Window.Handle == IntPtr.Zero) return;
        var c = Window.ClientPixels;
        var all = new RECT(0, 0, c.Width, c.Height);
        if (!Shell.Bounds.Equals(all)) Shell.Bounds = all;
        PlaceSkeleton();
        OnLayout();
    }

    private void OnLayout()
    {
        SettleFold(); // the interface is silent while the side list moves: this is its end (or the window was resized)
        var c = Window.ClientPixels;
        var l = Shell.Layout;
        var page = l.Page;
        // Inside the window, whatever the interface says (its layout can lag a resize by a frame); only a page pushed down whole
        // by the bar reaches past the window's bottom, by as much as it was pushed (it keeps its size).
        page = new RECT(Math.Clamp(page.Left, 0, c.Width), Math.Clamp(page.Top, 0, c.Height), Math.Clamp(page.Right, 0, c.Width),
            Math.Clamp(page.Bottom, 0, c.Height + Math.Max(0, Math.Clamp(page.Top, 0, c.Height))));
        if (!page.Equals(_pageArea))
        {
            var was = _pageArea;
            _pageArea = page;
            // The page moved down under the arrived bar: its layer is back in its place as the page takes its lower place
            // (same size). Going up, the page is back at the top at once and its layer moves up from where it was, with the bar.
            if (_push is { Down: true } && page.Top > was.Top) { _push = null; SettlePush(); }
            else if (_push is { Down: false } up && page.Top < was.Top)
            {
                _push = null;
                _pages.StopAnimation("Offset");
                Slide(was.Top - page.Top, 0, up.Time, up.Ease);
            }
            foreach (var layer in _layers) if (layer.IsVisible) layer.Bounds = page;
            PageAreaChanged?.Invoke();
        }
        ClipPages(l.PageCorner);
        var onTop = l.Modal || l.Over.Length > 0;
        if (onTop != _shellOnTop)
        {
            _shellOnTop = onTop;
            var children = Window.Root.Children;
            children.Remove(Shell.Visual);
            if (onTop) children.InsertAtTop(Shell.Visual);
            else children.InsertAbove(Shell.Visual, Window.Backdrop);
        }
    }

    private CompositionRoundedRectangleGeometry? _clipShape;
    private CompositionGeometricClip? _clip;
    private float _corner;

    /// <summary>
    /// The pages cut to the page's place with round corners (the interface asks for them: the page as a sheet of its own beside a
    /// side tab list), or not cut at all (0). A page sliding in or out (Zen Glide) stays inside the sheet.
    /// </summary>
    private void ClipPages(float corner)
    {
        if (corner <= 0)
        {
            if (_corner > 0) { _pages.Clip = null; _corner = 0; }
            return;
        }
        try
        {
            var c = Window.Compositor;
            _clipShape ??= c.CreateRoundedRectangleGeometry();
            _clip ??= c.CreateGeometricClip(_clipShape);
            _clipShape.Offset = new System.Numerics.Vector2(_pageArea.Left, _pageArea.Top);
            _clipShape.Size = new System.Numerics.Vector2(Math.Max(0, _pageArea.Right - _pageArea.Left), Math.Max(0, _pageArea.Bottom - _pageArea.Top));
            _clipShape.CornerRadius = new System.Numerics.Vector2(corner, corner);
            if (_pages.Clip != _clip) _pages.Clip = _clip;
            _corner = corner;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or NotSupportedException) { /* square corners, then */ }
    }

    /// <summary>What gets the pointer at a point of the window (pixels).</summary>
    private IInputTarget? TargetAt(int x, int y)
    {
        if (Shell.Covers(x, y)) return Shell;
        for (var i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            if (layer.IsVisible && layer.Shown && layer.Bounds.Contains(x, y)) return layer; // a page drawn ahead out of sight is not clicked
        }
        return Shell;
    }
}
