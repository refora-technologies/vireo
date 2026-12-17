using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// Something in a window that takes input: Vireo's interface or a web page, each a web view drawn as a visual (an engine
/// "composition controller"). It gets the mouse, touch and pen from the window (they are passed on to it here, at points
/// relative to its own top left), and the keyboard while it has the focus.
/// </summary>
public interface IInputTarget
{
    CoreWebView2CompositionController? Composition { get; }
    /// <summary>Where it is in the window's inside, in pixels.</summary>
    RECT Bounds { get; }
}

/// <summary>
/// Passes a window's input on to what is under it, as browsers do between their interface and their pages:
/// <list type="bullet">
/// <item>the mouse goes to the web view under it (<see cref="TargetAt"/>), and stays with the one a button went down in until
/// every button is up (dragging a selection out of the page, or a tab out of the strip, keeps going);</item>
/// <item>each web view is told when the mouse leaves it, so its hover effects end;</item>
/// <item>touch and pen go the same way, with all they carry (pressure, tilt, contact size);</item>
/// <item>the pointer's shape is the one the web view under it asks for;</item>
/// <item>the keyboard goes to the web view that was clicked last (or given it), and comes back to it when the window does;</item>
/// <item>files and links dragged in from other programs go to the web view under them.</item>
/// </list>
/// </summary>
public sealed class InputRouter(Surface surface)
{
    /// <summary>The window whose input this is.</summary>
    public Surface Window => surface;

    /// <summary>Which web view is at a point (pixels in the window's inside); null: none (Windows' default handling).</summary>
    public Func<int, int, IInputTarget?>? TargetAt { get; set; }
    /// <summary>Vireo's interface: its window buttons are told about the pointer over them (hover, pressed).</summary>
    public IInputTarget? Interface { get; set; }
    /// <summary>The environment, to describe touch and pen input to the engine.</summary>
    public CoreWebView2Environment? Environment { get; set; }

    private IInputTarget? _hover, _captured, _focused;
    private DropTarget? _drop;

    /// <summary>Has the keyboard (what was clicked last, or given the focus).</summary>
    public IInputTarget? Focused => _focused;

    public void Attach()
    {
        try
        {
            _drop = new DropTarget(this);
            // Drag and drop needs OLE on this thread, not only COM (without it Windows answers E_OUTOFMEMORY). Calling it
            // again on a thread that has it is harmless (S_FALSE).
            _ = OleInitialize(IntPtr.Zero);
            var hr = RegisterDragDrop(surface.Handle, _drop);
            if (hr != 0) App.Log($"Taking dragged files and links: 0x{hr:X8}", null);
        }
        catch (Exception e) { App.Log("Taking dragged files and links", e); }
    }

    public void Detach()
    {
        try { if (surface.Handle != IntPtr.Zero) RevokeDragDrop(surface.Handle); } catch { /* the window is going */ }
        _hover = _captured = _focused = null;
        _rest?.Stop();
        _restOver = _pageHid = null;
    }

    /// <summary>A web view is going away: nothing is sent to it any more.</summary>
    public void Forget(IInputTarget target)
    {
        if (_hover == target) _hover = null;
        if (_restOver == target) { _rest?.Stop(); _restOver = _pageHid = null; }
        if (_captured == target) { _captured = null; ReleaseCapture(); }
        if (_focused == target) _focused = null;
    }

    // ---- Mouse ----

    /// <summary>A button went down over a target (before it is told): the window closes its menus when the page is clicked.</summary>
    public event Action<IInputTarget, CoreWebView2MouseEventKind, uint>? Pressed;

    public bool Mouse(int msg, IntPtr wParam, IntPtr lParam)
    {
        var p = new POINT(LoWord(lParam), HiWord(lParam));
        if (msg is WM_MOUSEWHEEL or WM_MOUSEHWHEEL) ScreenToClient(surface.Handle, ref p); // the wheel's point is on the screen
        var target = _captured ?? TargetAt?.Invoke(p.X, p.Y);
        if (_captured is null && target != _hover)
        {
            if (_hover is not null) Send(_hover, CoreWebView2MouseEventKind.Leave, 0, 0, default);
            _hover = target;
            if (target is not null) SetCursor();
        }
        if (target?.Composition is null) return false;

        var keys = (CoreWebView2MouseEventVirtualKeys)(LoWord(wParam) & 0x7F);
        uint data = 0;
        CoreWebView2MouseEventKind kind;
        switch (msg)
        {
            case WM_MOUSEMOVE: kind = CoreWebView2MouseEventKind.Move; break;
            case WM_LBUTTONDOWN: kind = CoreWebView2MouseEventKind.LeftButtonDown; break;
            case WM_LBUTTONUP: kind = CoreWebView2MouseEventKind.LeftButtonUp; break;
            case WM_LBUTTONDBLCLK: kind = CoreWebView2MouseEventKind.LeftButtonDoubleClick; break;
            case WM_RBUTTONDOWN: kind = CoreWebView2MouseEventKind.RightButtonDown; break;
            case WM_RBUTTONUP: kind = CoreWebView2MouseEventKind.RightButtonUp; break;
            case WM_RBUTTONDBLCLK: kind = CoreWebView2MouseEventKind.RightButtonDoubleClick; break;
            case WM_MBUTTONDOWN: kind = CoreWebView2MouseEventKind.MiddleButtonDown; break;
            case WM_MBUTTONUP: kind = CoreWebView2MouseEventKind.MiddleButtonUp; break;
            case WM_MBUTTONDBLCLK: kind = CoreWebView2MouseEventKind.MiddleButtonDoubleClick; break;
            case WM_XBUTTONDOWN: kind = CoreWebView2MouseEventKind.XButtonDown; data = (uint)HiWord(wParam); break;
            case WM_XBUTTONUP: kind = CoreWebView2MouseEventKind.XButtonUp; data = (uint)HiWord(wParam); break;
            case WM_XBUTTONDBLCLK: kind = CoreWebView2MouseEventKind.XButtonDoubleClick; data = (uint)HiWord(wParam); break;
            case WM_MOUSEWHEEL: kind = CoreWebView2MouseEventKind.Wheel; data = unchecked((uint)HiWord(wParam)); break;
            case WM_MOUSEHWHEEL: kind = CoreWebView2MouseEventKind.HorizontalWheel; data = unchecked((uint)HiWord(wParam)); break;
            default: return false;
        }

        var down = msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN or WM_LBUTTONDBLCLK or WM_RBUTTONDBLCLK or WM_MBUTTONDBLCLK or WM_XBUTTONDBLCLK;
        if (down)
        {
            try { Pressed?.Invoke(target, kind, data); } catch (Exception e) { App.Log("A press", e); }
            if (_captured is null) { _captured = target; SetCapture(surface.Handle); }
            if (_focused != target) Focus(target);
        }
        if (kind == CoreWebView2MouseEventKind.Move && _captured is null) WakePointer(target, keys, p);
        Send(target, kind, keys, data, p);
        if (msg is WM_LBUTTONUP or WM_RBUTTONUP or WM_MBUTTONUP or WM_XBUTTONUP)
        {
            // The window keeps the mouse while any button is still down (the up message still lists the button it is about).
            var still = LoWord(wParam) & (MK_LBUTTON | MK_RBUTTON | MK_MBUTTON | MK_XBUTTON1 | MK_XBUTTON2);
            if (still == 0 && _captured is not null) { _captured = null; ReleaseCapture(); }
        }
        return true;
    }

    // The engine, once a page has hidden the pointer (a video player while it is still), keeps saying "no pointer" even after
    // the page shows it again, so it would stay hidden over the picture. While it says so and the pointer moves, the page
    // itself is asked what the spot under the pointer wants (at most every 100 ms), and that is shown; when the engine next
    // says "none" (the page hid it again), that answer is dropped.
    private IntPtr _pageSaid;
    private IInputTarget? _pageSaidFor;
    private long _askedAt;
    private bool _asking;
    // Moves that came while the page was being asked (or within the 100 ms): the page is asked once more afterwards, about
    // where the pointer is then. On a busy computer the first answer can come from before the page saw the move ("none"),
    // and without this the pointer stayed hidden until the mouse moved again.
    private (IInputTarget Target, POINT At)? _movedSinceAsk;

    private void WakePointer(IInputTarget target, CoreWebView2MouseEventVirtualKeys keys, POINT p)
    {
        if (target.Composition is not { } c) return;
        _pageHid = null; // it moved: what the engine says counts again
        RestSoon(target, p);
        IntPtr engine;
        try { engine = c.Cursor; } catch { return; }
        if (engine != IntPtr.Zero) { _pageSaidFor = null; return; }
        var t = System.Environment.TickCount64;
        if (_asking || t - _askedAt < 100) { _movedSinceAsk = (target, p); return; }
        _movedSinceAsk = null;
        _asking = true;
        _askedAt = t;
        _ = AskPageAsync(target, c, p.X - target.Bounds.Left, p.Y - target.Bounds.Top);
    }

    // The other way round: started under a pointer already resting there, the engine never says that a page hid it (a video
    // kept the pointer over its picture). While the pointer rests over a page, the page is asked now and then for a few
    // seconds, and a spot that wants no pointer gets none until it moves.
    private IInputTarget? _pageHid;
    private System.Windows.Threading.DispatcherTimer? _rest;
    private IInputTarget? _restOver;
    private POINT _restAt;
    private int _restAsks;

    private void RestSoon(IInputTarget target, POINT p)
    {
        if (target is not PageView) return;
        (_restOver, _restAt, _restAsks) = (target, p, 0);
        if (_rest is null)
        {
            _rest = new() { Interval = TimeSpan.FromMilliseconds(900) };
            _rest.Tick += (_, _) => _ = RestAskAsync();
        }
        _rest.Stop();
        _rest.Start();
    }

    private async Task RestAskAsync()
    {
        var (target, at) = (_restOver, _restAt);
        if (target?.Composition is not { } c || _hover != target || ++_restAsks > 7) { _rest?.Stop(); return; }
        try
        {
            if (c.Cursor == IntPtr.Zero || _captured is not null) return; // the engine hid it itself, or something is dragged
            var (x, y) = (at.X - target.Bounds.Left, at.Y - target.Bounds.Top);
            var said = await MainWindow.EvaluateQuietlyAsync(c.CoreWebView2,
                $"(()=>{{const e=document.elementFromPoint({x}/devicePixelRatio,{y}/devicePixelRatio);return !!e&&getComputedStyle(e).cursor==='none'}})()");
            if (_hover != target || _restAt.X != at.X || _restAt.Y != at.Y) return; // moved on meanwhile
            _pageHid = said == "true" ? target : null;
            SetCursor();
        }
        catch { /* the page is going away */ }
    }

    private async Task AskPageAsync(IInputTarget target, CoreWebView2CompositionController c, int x, int y)
    {
        try
        {
            // Quietly: asked the plain way it counted as a click, and a page that hides the pointer could then open windows.
            var said = await MainWindow.EvaluateQuietlyAsync(c.CoreWebView2,
                $"(()=>{{const e=document.elementFromPoint({x}/devicePixelRatio,{y}/devicePixelRatio);if(!e)return'';const k=getComputedStyle(e).cursor;" +
                "if(k!=='auto')return k;return e.closest('a[href],button,[role=button]')?'pointer':e.closest('input,textarea,[contenteditable]')?'text':'default';})()");
            if (_hover != target || c.Cursor != IntPtr.Zero) return;
            var id = said switch { "\"none\"" => 0, "\"pointer\"" => 32649, "\"text\"" => 32513, "\"wait\"" => 32514, "\"crosshair\"" => 32515, "\"progress\"" => 32650, "\"move\"" => 32646, "\"not-allowed\"" => 32648, _ => 32512 };
            _pageSaid = id == 0 ? IntPtr.Zero : Win32.LoadCursor(IntPtr.Zero, (IntPtr)id);
            _pageSaidFor = target;
            Win32.SetCursor(_pageSaid);
        }
        catch { /* the page is going away */ }
        finally { _asking = false; }
        if (_movedSinceAsk is not { } moved || moved.Target != target) return;
        _movedSinceAsk = null;
        await Task.Delay(100);
        try
        {
            if (_hover != target || _asking || c.Cursor != IntPtr.Zero) return; // moved on, already asked, or the engine shows one
        }
        catch { return; }
        _asking = true;
        _askedAt = System.Environment.TickCount64;
        _ = AskPageAsync(target, c, moved.At.X - target.Bounds.Left, moved.At.Y - target.Bounds.Top);
    }

    private static void Send(IInputTarget target, CoreWebView2MouseEventKind kind, CoreWebView2MouseEventVirtualKeys keys, uint data, POINT p)
    {
        if (target.Composition is not { } c) return;
        var b = target.Bounds;
        // "Left" carries no point (the engine refuses one outside the view); every other kind is at the pointer, which may be
        // outside the view while a button is held (a drag carries on past its edge).
        var at = kind == CoreWebView2MouseEventKind.Leave ? System.Drawing.Point.Empty : new System.Drawing.Point(p.X - b.Left, p.Y - b.Top);
        try { c.SendMouseInput(kind, keys, data, at); }
        catch (Exception e) when (e is InvalidOperationException or COMException) { /* the page is going away */ }
        catch (ArgumentException e) { App.Log($"Mouse input ({kind}) refused by the engine", e); }
    }

    public void MouseLeft()
    {
        if (_captured is not null) return; // still dragging: the window has the mouse
        if (_hover is not null) Send(_hover, CoreWebView2MouseEventKind.Leave, 0, 0, default);
        _hover = null;
    }

    public void CaptureLost(IntPtr gainedBy)
    {
        if (gainedBy == surface.Handle || _captured is null) return;
        _captured = null;
    }

    public enum CaptionEvent { Move, Down, Up, Leave }

    /// <summary>
    /// The pointer over Vireo's own window buttons, which Windows owns (snap layouts open from the maximize button): Vireo's
    /// interface is told, so the buttons light up and press as any other.
    /// </summary>
    public void CaptionButton(IntPtr screenPoint, CaptionEvent what)
    {
        if (Interface?.Composition is null) return;
        if (what == CaptionEvent.Leave) { Send(Interface, CoreWebView2MouseEventKind.Leave, 0, 0, default); if (_hover == Interface) _hover = null; return; }
        var p = new POINT(LoWord(screenPoint), HiWord(screenPoint));
        ScreenToClient(surface.Handle, ref p);
        if (_hover is not null && _hover != Interface) { Send(_hover, CoreWebView2MouseEventKind.Leave, 0, 0, default); }
        _hover = Interface;
        Send(Interface, what switch
        {
            CaptionEvent.Down => CoreWebView2MouseEventKind.LeftButtonDown,
            CaptionEvent.Up => CoreWebView2MouseEventKind.LeftButtonUp,
            _ => CoreWebView2MouseEventKind.Move,
        }, what == CaptionEvent.Down ? CoreWebView2MouseEventVirtualKeys.LeftButton : 0, 0, p);
    }

    // ---- Pointer shape ----

    /// <summary>Puts up the pointer shape the web view under the mouse asks for. False: none to show (Windows' own).</summary>
    public bool SetCursor()
    {
        var t = _captured ?? _hover;
        if (t?.Composition is not { } c) return false;
        try
        {
            if (_pageHid == t) { Win32.SetCursor(IntPtr.Zero); return true; }
            var engine = c.Cursor;
            Win32.SetCursor(engine == IntPtr.Zero && _pageSaidFor == t ? _pageSaid : engine);
            return true;
        }
        catch { return false; }
    }

    /// <summary>A web view changed its pointer shape (call from its CursorChanged).</summary>
    public void CursorChanged(IInputTarget target)
    {
        // A new word from the engine (the page hid the pointer again, or it is working again): the page's own answer is done.
        if (target == _pageSaidFor) _pageSaidFor = null;
        if (target == _pageHid) _pageHid = null;
        if (target == (_captured ?? _hover)) SetCursor();
    }

    // ---- Keyboard focus ----

    /// <summary>Gives the keyboard to a web view.</summary>
    public void Focus(IInputTarget target)
    {
        _focused = target;
        try { target.Composition?.MoveFocus(CoreWebView2MoveFocusReason.Programmatic); }
        catch (Exception e) when (e is InvalidOperationException or COMException) { }
    }

    /// <summary>Remembers which web view has the keyboard (call from its GotFocus).</summary>
    public void FocusedBy(IInputTarget target) => _focused = target;

    /// <summary>The window got the keyboard back (switched to, restored): it goes on in the web view that had it.</summary>
    public void RestoreFocus()
    {
        if (_focused is { } f) Focus(f);
        else if (Interface is { } i) Focus(i);
    }

    // ---- Touch and pen ----

    public bool Pointer(int msg, IntPtr wParam, IntPtr lParam, out IntPtr result)
    {
        result = IntPtr.Zero;
        var id = (uint)(wParam.ToInt64() & 0xFFFF);
        if (!GetPointerType(id, out var type) || type is not (2 /* PT_TOUCH */ or 3 /* PT_PEN */)) return false; // the mouse comes as the mouse
        if (msg == WM_POINTERACTIVATE) return false;
        if (Environment is null) return false;
        var p = new POINT(LoWord(lParam), HiWord(lParam));
        ScreenToClient(surface.Handle, ref p);
        var target = _captured ?? TargetAt?.Invoke(p.X, p.Y);
        if (target?.Composition is not { } c) return false;
        var kind = msg switch
        {
            WM_POINTERDOWN => CoreWebView2PointerEventKind.Down,
            WM_POINTERUP => CoreWebView2PointerEventKind.Up,
            WM_POINTERUPDATE => CoreWebView2PointerEventKind.Update,
            WM_POINTERENTER => CoreWebView2PointerEventKind.Enter,
            WM_POINTERLEAVE => CoreWebView2PointerEventKind.Leave,
            WM_POINTERCAPTURECHANGED => CoreWebView2PointerEventKind.Leave,
            _ => (CoreWebView2PointerEventKind?)null,
        };
        if (kind is null) return false;
        try
        {
            var info = PointerInput.Describe(Environment, id, type, surface.Handle, target.Bounds);
            if (info is null) return false;
            if (kind == CoreWebView2PointerEventKind.Down && _focused != target) Focus(target);
            c.SendPointerInput(kind.Value, info);
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or COMException or ArgumentException) { return false; }
    }

    // ---- Accessibility ----

    /// <summary>
    /// Screen readers asking the window for its contents. Answered by Windows' default for now; see
    /// <see cref="AccessibilityRoot"/> for the tree that joins Vireo's interface and the page.
    /// </summary>
    public IntPtr? Accessibility(IntPtr wParam, IntPtr lParam) => AccessibilityRoot?.Invoke(wParam, lParam);

    /// <summary>Answers a screen reader's WM_GETOBJECT (set by the window that knows its web views).</summary>
    public Func<IntPtr, IntPtr, IntPtr?>? AccessibilityRoot { get; set; }

    // ---- Dragging files and links in ----

    [DllImport("ole32.dll")] private static extern int RegisterDragDrop(IntPtr hwnd, IDropTarget target);
    [DllImport("ole32.dll")] private static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr hwnd);

    /// <summary>Something is being dragged over Vireo's interface (not a page): it says what it does with it.</summary>
    public Func<System.Windows.IDataObject, int, int, DragAction, int>? InterfaceDrop { get; set; }

    public enum DragAction { Enter, Over, Leave, Drop }

    [StructLayout(LayoutKind.Sequential)] internal struct POINTL { public int X, Y; }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDropTarget
    {
        [PreserveSig] int DragEnter(IntPtr dataObject, int keyState, POINTL pt, ref int effect);
        [PreserveSig] int DragOver(int keyState, POINTL pt, ref int effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IntPtr dataObject, int keyState, POINTL pt, ref int effect);
    }

    /// <summary>
    /// Windows' drop target for the window. Over a page, the engine gets the drag as it is (the page decides: an upload box
    /// takes files, a link opens). Over Vireo's own interface, Vireo decides (links and files dropped on the tabs open in tabs).
    /// </summary>
    [ComVisible(true)]
    private sealed class DropTarget(InputRouter router) : IDropTarget
    {
        private IInputTarget? _over;
        private IntPtr _data;

        private (IInputTarget? Target, POINT Client) At(POINTL pt)
        {
            var p = new POINT(pt.X, pt.Y);
            ScreenToClient(router.Window.Handle, ref p);
            return (router.TargetAt?.Invoke(p.X, p.Y), p);
        }

        public int DragEnter(IntPtr dataObject, int keyState, POINTL pt, ref int effect)
        {
            if (_data != IntPtr.Zero) Marshal.Release(_data);
            _data = dataObject;
            Marshal.AddRef(_data);
            var (target, p) = At(pt);
            _over = target;
            effect = Enter(target, keyState, p, effect);
            return 0;
        }

        public int DragOver(int keyState, POINTL pt, ref int effect)
        {
            var (target, p) = At(pt);
            if (target != _over)
            {
                Leave(_over);
                _over = target;
                effect = Enter(target, keyState, p, effect);
                return 0;
            }
            effect = target == router.Interface
                ? router.InterfaceDrop?.Invoke(DataOf(_data), p.X, p.Y, DragAction.Over) ?? 0
                : EngineDrag.Over(target, keyState, Relative(target, p));
            return 0;
        }

        public int DragLeave()
        {
            Leave(_over);
            _over = null;
            if (_data != IntPtr.Zero) { Marshal.Release(_data); _data = IntPtr.Zero; }
            return 0;
        }

        public int Drop(IntPtr dataObject, int keyState, POINTL pt, ref int effect)
        {
            var (target, p) = At(pt);
            if (target != _over) { Leave(_over); Enter(target, keyState, p, effect); }
            effect = target == router.Interface
                ? router.InterfaceDrop?.Invoke(DataOf(dataObject), p.X, p.Y, DragAction.Drop) ?? 0
                : EngineDrag.Drop(target, dataObject, keyState, Relative(target, p));
            _over = null;
            if (_data != IntPtr.Zero) { Marshal.Release(_data); _data = IntPtr.Zero; }
            return 0;
        }

        private int Enter(IInputTarget? target, int keyState, POINT p, int allowed)
        {
            if (target is null) return 0;
            if (target == router.Interface) return router.InterfaceDrop?.Invoke(DataOf(_data), p.X, p.Y, DragAction.Enter) ?? 0;
            return EngineDrag.Enter(target, _data, keyState, Relative(target, p));
        }

        private void Leave(IInputTarget? target)
        {
            if (target is null) return;
            if (target == router.Interface) router.InterfaceDrop?.Invoke(DataOf(_data), 0, 0, DragAction.Leave);
            else EngineDrag.Leave(target);
        }

        private static POINT Relative(IInputTarget? t, POINT p) => t is null ? p : new POINT(p.X - t.Bounds.Left, p.Y - t.Bounds.Top);

        private static System.Windows.IDataObject DataOf(IntPtr raw) =>
            raw == IntPtr.Zero ? new System.Windows.DataObject()
            : new System.Windows.DataObject((System.Runtime.InteropServices.ComTypes.IDataObject)Marshal.GetObjectForIUnknown(raw));
    }
}
