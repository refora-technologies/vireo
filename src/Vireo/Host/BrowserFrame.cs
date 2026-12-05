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
internal sealed class BrowserFrame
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
        Shell.Ready += () => { Fit(); Window.Reveal(); };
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

    // ---- Layout ----

    private void Fit()
    {
        if (Window.Handle == IntPtr.Zero) return;
        var c = Window.ClientPixels;
        var all = new RECT(0, 0, c.Width, c.Height);
        if (!Shell.Bounds.Equals(all)) Shell.Bounds = all;
        OnLayout();
    }

    private void OnLayout()
    {
        var c = Window.ClientPixels;
        var l = Shell.Layout;
        var page = l.Page;
        // Inside the window, whatever the interface says (its layout can lag a resize by a frame).
        page = new RECT(Math.Clamp(page.Left, 0, c.Width), Math.Clamp(page.Top, 0, c.Height), Math.Clamp(page.Right, 0, c.Width), Math.Clamp(page.Bottom, 0, c.Height));
        if (!page.Equals(_pageArea))
        {
            _pageArea = page;
            foreach (var layer in _layers) if (layer.IsVisible) layer.Bounds = page;
            PageAreaChanged?.Invoke();
        }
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

    /// <summary>What gets the pointer at a point of the window (pixels).</summary>
    private IInputTarget? TargetAt(int x, int y)
    {
        if (Shell.Covers(x, y)) return Shell;
        for (var i = _layers.Count - 1; i >= 0; i--)
        {
            var layer = _layers[i];
            if (layer.IsVisible && layer.Bounds.Contains(x, y)) return layer;
        }
        return Shell;
    }
}
