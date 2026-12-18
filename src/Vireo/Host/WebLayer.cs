using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Windows.UI.Composition;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// A web view drawn as a visual in one of Vireo's windows (a <see cref="Surface"/>): the engine draws into it, Windows'
/// compositor puts it on the screen. Pages and Vireo's own interface are both made of these. It has a place and size in the
/// window (pixels), can be shown or hidden, takes the input passed to it (<see cref="InputRouter"/>), and can move to
/// another window of Vireo's without reloading.
/// </summary>
public class WebLayer : IInputTarget, IDisposable
{
    public WebLayer(Surface owner)
    {
        Owner = owner;
        Visual = owner.Compositor.CreateContainerVisual();
        Visual.IsVisible = false;
    }

    public Surface Owner { get; private set; }
    /// <summary>The visual the engine draws the web view into.</summary>
    public ContainerVisual Visual { get; }
    public CoreWebView2CompositionController? Composition { get; private set; }
    public CoreWebView2Controller? Controller => Composition;
    public CoreWebView2? CoreWebView2 { get; private set; }
    public bool IsReady => CoreWebView2 is not null;

    /// <summary>The colour shown before the page has drawn and where it draws nothing (alpha 0 or 255 only).</summary>
    public System.Drawing.Color DefaultBackgroundColor
    {
        get => _background;
        set { _background = value; if (Composition is { } c) try { c.DefaultBackgroundColor = value; } catch { /* closing */ } }
    }
    private System.Drawing.Color _background = System.Drawing.Color.White;

    public event EventHandler? CoreWebView2InitializationCompleted;
    public event EventHandler? IsVisibleChanged;
    public event EventHandler? SizeChanged;
    public event EventHandler? ZoomFactorChanged;
    public event EventHandler? GotFocus;

    /// <summary>
    /// Starts the web view in its window (once). <paramref name="options"/>: private windows' (InPrivate) and named profiles.
    /// </summary>
    public async Task EnsureCoreWebView2Async(CoreWebView2Environment env, CoreWebView2ControllerOptions? options = null)
    {
        if (Composition is not null || Owner.IsClosed) return; // (a closed window would be made again, for nobody)
        Owner.EnsureHandle();
        var c = options is null
            ? await env.CreateCoreWebView2CompositionControllerAsync(Owner.Handle)
            : await env.CreateCoreWebView2CompositionControllerAsync(Owner.Handle, options);
        if (_disposed) { try { c.Close(); } catch { } return; }
        Composition = c;
        c.DefaultBackgroundColor = DefaultBackgroundColor;
        c.ShouldDetectMonitorScaleChanges = true;
        c.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
        c.RootVisualTarget = Host.Composition.AsComObject(Visual);
        c.CursorChanged += (_, _) => Owner.Input.CursorChanged(this);
        c.GotFocus += (_, _) => { Owner.Input.FocusedBy(this); GotFocus?.Invoke(this, EventArgs.Empty); };
        c.ZoomFactorChanged += (_, _) => ZoomFactorChanged?.Invoke(this, EventArgs.Empty);
        c.IsVisible = _visible;
        ApplyBounds();
        CoreWebView2 = c.CoreWebView2;
        CoreWebView2InitializationCompleted?.Invoke(this, EventArgs.Empty);
    }

    // ---- Place and size ----

    private RECT _bounds;

    /// <summary>Where it is in its window's inside (pixels).</summary>
    public RECT Bounds
    {
        get => _bounds;
        set
        {
            var resized = value.Width != _bounds.Width || value.Height != _bounds.Height;
            _bounds = value;
            ApplyBounds();
            if (resized) SizeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ApplyBounds()
    {
        Visual.Offset = new System.Numerics.Vector3(_bounds.Left, _bounds.Top, 0);
        Visual.Size = new System.Numerics.Vector2(_bounds.Width, _bounds.Height);
        if (Composition is { } c)
        {
            try { c.Bounds = new System.Drawing.Rectangle(_bounds.Left, _bounds.Top, Math.Max(0, _bounds.Width), Math.Max(0, _bounds.Height)); }
            catch (Exception e) when (e is COMException or InvalidOperationException) { }
        }
    }

    /// <summary>Its size in device-independent units.</summary>
    public double ActualWidth => _bounds.Width / Owner.Scale;
    public double ActualHeight => _bounds.Height / Owner.Scale;

    /// <summary>A point of the web view (device-independent units from its top left) on the screen (pixels).</summary>
    public Point PointToScreen(Point local)
    {
        var p = new POINT(_bounds.Left + (int)Math.Round(local.X * Owner.Scale), _bounds.Top + (int)Math.Round(local.Y * Owner.Scale));
        if (Owner.Handle != IntPtr.Zero) ClientToScreen(Owner.Handle, ref p);
        return new Point(p.X, p.Y);
    }

    // ---- Shown or hidden ----

    private bool _visible;

    /// <summary>
    /// Shown or not. A hidden web view draws nothing and the engine knows it is hidden (pages slow their timers, can be
    /// frozen); its visual leaves the screen at once.
    /// </summary>
    public bool IsVisible
    {
        get => _visible;
        set
        {
            // Already shown to the engine but kept out of sight (drawn ahead, Shown false): only its visual comes on screen,
            // with no call to the engine (which can be slow to answer when it is busy).
            if (_visible == value) { if (value && !Visual.IsVisible) Visual.IsVisible = true; return; }
            _visible = value;
            Visual.IsVisible = value;
            if (Composition is { } c)
            {
                try { c.IsVisible = value; }
                catch (Exception e) when (e is COMException or InvalidOperationException) { }
            }
            if (!value) Owner.Input.Forget(this);
            IsVisibleChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Says it again to the engine and the compositor: a "shown" or "hidden" the engine refused (it was busy, or waking) is
    /// not left standing, with the page drawing nothing while Vireo counts it as shown.
    /// </summary>
    public void Reassert()
    {
        Visual.IsVisible = _visible;
        if (Composition is not { } c) return;
        try { if (c.IsVisible != _visible) c.IsVisible = _visible; }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
    }

    /// <summary>WPF's way of saying it (kept for the code that reads the page's visibility that way).</summary>
    public Visibility Visibility { get => _visible ? Visibility.Visible : Visibility.Collapsed; set => IsVisible = value == Visibility.Visible; }

    /// <summary>The page is drawn but not shown: its visual is out of the tree, the engine still draws (switching to it is instant).</summary>
    public bool Shown { get => Visual.IsVisible; set => Visual.IsVisible = value && _visible; }

    // ---- Zoom and focus ----

    public double ZoomFactor
    {
        get { try { return Composition?.ZoomFactor ?? 1; } catch { return 1; } }
        set { try { if (Composition is { } c) c.ZoomFactor = value; } catch (Exception e) when (e is COMException or InvalidOperationException) { } }
    }

    /// <summary>Gives it the keyboard.</summary>
    public bool Focus()
    {
        if (Composition is null) return false;
        Owner.Input.Focus(this);
        return true;
    }

    public bool HasFocus => Owner.Input.Focused == this;

    // ---- Moving to another window ----

    /// <summary>
    /// Moves the web view to another of Vireo's windows, as it is (no reload: a playing video goes on). The caller puts
    /// <see cref="Visual"/> into the new window's tree.
    /// </summary>
    public void MoveTo(Surface other)
    {
        if (other == Owner) return;
        Owner.Input.Forget(this);
        Visual.Parent?.Children.Remove(Visual);
        Owner = other;
        other.EnsureHandle();
        if (Composition is { } c)
        {
            try { c.ParentWindow = other.Handle; }
            catch (Exception e) when (e is COMException or InvalidOperationException) { App.Log("Moving a page to another window", e); }
        }
    }

    // ---- Going away ----

    /// <summary>
    /// The engine under it went (its main process ended): lets go of the dead web view and keeps the visual and the place,
    /// so <see cref="EnsureCoreWebView2Async"/> can start it again on a new engine.
    /// </summary>
    public void Drop()
    {
        if (_disposed || Composition is not { } c) return;
        Owner.Input.Forget(this);
        try { c.RootVisualTarget = null; c.Close(); }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
        Composition = null;
        CoreWebView2 = null;
    }

    private bool _disposed;
    public bool IsDisposed => _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Owner.Input.Forget(this);
        Visual.Parent?.Children.Remove(Visual);
        try { if (Composition is { } c) { c.RootVisualTarget = null; c.Close(); } }
        catch (Exception e) when (e is COMException or InvalidOperationException) { }
        Composition = null;
        CoreWebView2 = null;
        Visual.Dispose();
        GC.SuppressFinalize(this);
    }
}
