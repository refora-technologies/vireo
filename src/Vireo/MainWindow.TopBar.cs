using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Zen's "tab mode": the top bar slides up out of the way while you are in the page (which then has the whole window,
// edge to edge) and slides back down when the pointer rests in a small band at the window's top, when you press Alt,
// Ctrl+L or F6, while one of its menus is open, and for a moment when the window moves to another site. App windows hide
// it by default; normal windows can, from Settings or the menu. In full screen the same bar comes down over the page.
//
// The interface slides the bar (Shell/browser.js): it comes down over the page and, once down, the page takes its place
// below it (one resize, never one per frame); it goes the other way round. The window watches the pointer (also over the
// page, which the interface cannot see) and says when the bar is wanted.
public partial class MainWindow
{
    // Only the very edge brings the bar down, as Firefox's and macOS's hidden bars do: a band a few pixels deep at the window's
    // top (on a maximized window, the screen's top, which the pointer cannot pass), and a little above a window that does not
    // reach the screen's top, so a quick flick that overshoots still counts. Nothing lower: a site's own top buttons (an
    // app's header, its search box) are never covered or moved by a bar that was not asked for.
    private const double EdgeDepth = 3;    // DIPs down from the top edge
    private const double EdgeAbove = 10;   // DIPs above a window's top edge (a window below the screen's top)
    private const double LeaveMargin = 24; // px below the bar before the pointer counts as "in the page"
    private const double EdgeDwellMs = 50; // a pointer only passing over the edge (to another window) does not bring the bar
    private const double HideAfterMs = 400; // the pointer away from the bar this long: it folds away
    // Wanting the bar before the edge is reached, read from how the pointer moves (it is not needed to find the exact edge):
    // - thrown at the top: still fast (1.1 DIP/ms or more, not slowing) and due at the edge within 50 ms. A hand aiming
    //   at a site's own button slows down as it nears it; one heading for the bar does not.
    // - resting near the top (14 DIPs) for 350 ms where the page shows its plain arrow: over nothing it could click (a
    //   site's button or link shows the hand, its text the I-beam), so the rest is for the bar.
    private const double FlickBand = 40, FlickSpeed = 1.1, FlickDueMs = 50;
    private const double RestBand = 14, RestMs = 350, RestSlack = 3;
    private readonly List<(DateTime At, double Y, int X)> _trail = [];
    private DateTime _restSince = DateTime.MaxValue;
    private Host.Win32.POINT _restAt;

    private DispatcherTimer? _barWatch;
    private DateTime _holdUntil;            // kept shown until then (Alt, loading)
    private DateTime _inPageSince = DateTime.MaxValue;
    private DateTime _hotSince = DateTime.MaxValue;
    private string? _barHost;               // the site the bar last showed itself for
    private bool _barDown;                  // the interface's word: the hidden bar is down now
    private bool _barWanted;                // what the window last asked for

    /// <summary>Whether this window folds its top bar away (app windows: on unless turned off; normal windows: off unless on).</summary>
    private bool HidesTopBar => !_fullscreen && (IsApp ? _settings.HideTopBarInApps : _settings.HideTopBar);

    /// <summary>The bar is folded away (hidden by the setting, or in full screen): it comes down from the top edge.</summary>
    private bool BarFolded => HidesTopBar;

    private void InitTopBar()
    {
        Address.GotKeyboardFocus += RevealBar;
        _barWatch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _barWatch.Tick += (_, _) => WatchPointer();
        Loaded += (_, _) => { ApplyBarMode(); UpdateBarWatch(); };
        IsVisibleChanged += (_, _) => UpdateBarWatch();
        StateChanged += (_, _) => UpdateBarWatch();
        Closed += (_, _) => _barWatch.Stop();
    }

    /// <summary>Watched (about 30 times a second) only while it can matter: the bar is folded away and the window is on screen.</summary>
    private void UpdateBarWatch()
    {
        if (_barWatch is null) return;
        var want = (HidesTopBar || (_fullscreen && !_fullscreenFromPage)) && IsVisible && WindowState != WindowState.Minimized;
        if (want && !_barWatch.IsEnabled) _barWatch.Start();
        else if (!want && _barWatch.IsEnabled) _barWatch.Stop();
    }

    internal void ApplyBarMode()
    {
        UpdateBarWatch();
        QueueWindow();
        if (HidesTopBar) HoldBar(1000);
    }

    internal static void ApplyBarModeEverywhere() { foreach (var w in EveryWindow) w.ApplyBarMode(); }

    private void RevealBar() { if (BarFoldedNow) AskBar(true); _inPageSince = DateTime.MaxValue; }

    private bool BarFoldedNow => HidesTopBar || (_fullscreen && !_fullscreenFromPage);

    /// <summary>Shows the bar and keeps it for a moment, whatever the pointer does.</summary>
    private void HoldBar(int ms)
    {
        if (!BarFoldedNow) return;
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        if (until > _holdUntil) _holdUntil = until;
        AskBar(true);
    }

    private void AskBar(bool down)
    {
        _barWanted = down;
        Shell.Post("reveal", new { on = down });
    }

    /// <summary>The interface's bar went down or up (by the window's word, or the pointer leaving it).</summary>
    private void OnShellReveal(bool on)
    {
        _barDown = on;
        _barWanted = on;
        if (!on) _holdUntil = default;
    }

    /// <summary>
    /// From RefreshToolbar: the bar shows for a moment only when the window moves to another site (so you see where you are),
    /// never for pages of the same site loading (the next song in a playlist, a video, a mail).
    /// </summary>
    private void NoteLoadingForBar()
    {
        if (Active is not { IsLoading: true } tab || tab.IsStartPage) return;
        var host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? Media.MediaProbe.RootDomainOf(u.Host) : null;
        if (string.IsNullOrEmpty(host)) return;
        if (_barHost is not null && !host.Equals(_barHost, StringComparison.OrdinalIgnoreCase)) HoldBar(1200);
        _barHost = host;
    }

    private void WatchPointer()
    {
        if (!BarFoldedNow || !IsVisible || WindowState == WindowState.Minimized || !Host.Win32.GetCursorPos(out var c)) return;
        var inside = ClientPixels;
        var origin = new Host.Win32.POINT(0, 0);
        Host.Win32.ClientToScreen(Handle, ref origin);
        var scale = Scale;
        var insideX = c.X >= origin.X && c.X < origin.X + inside.Width;
        var fromTop = (c.Y - origin.Y) / scale; // DIPs below the window's top edge
        var bottom = origin.Y + inside.Height;
        var now = DateTime.UtcNow;
        // The edge: measured from the screen's top too, so a maximized window (whose top lies beyond the screen) has its band
        // where the pointer stops. Above a window that sits lower on the screen, a few pixels of overshoot still count.
        var screenTop = Native.ScreenOf(Handle)?.Bounds.Y ?? int.MinValue;
        var edgeY = Math.Max(origin.Y, screenTop);
        var fromEdge = (c.Y - edgeY) / scale;
        var above = origin.Y > screenTop ? EdgeAbove : 0;
        // Only this window's own edge: not where another window lies over it (the pointer is working in that one), and the
        // few pixels above it only while this window is the one in use.
        var mine = PointerOverThisWindow(c);
        var hot = insideX && fromEdge <= EdgeDepth && !_barWanted
            && (fromEdge >= 0 ? mine : fromEdge >= -above && Host.Win32.GetForegroundWindow() == Handle);
        var held = (Host.Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
        if (!hot && !_barWanted && insideX && mine && !held && WantsBarSoon(now, c, fromEdge)) { RevealBar(); _trail.Clear(); return; }
        if (hot)
        {
            // A button held (dragging the window by its edge, selecting text up to the top): the bar waits until it is let go.
            if (_hotSince == DateTime.MaxValue || (Host.Win32.GetAsyncKeyState(0x01) & 0x8000) != 0) _hotSince = now;
            else if ((now - _hotSince).TotalMilliseconds >= EdgeDwellMs) RevealBar();
            return;
        }
        _hotSince = DateTime.MaxValue;
        // Shown and not in use: it folds away once the pointer is off the bar, wherever it went (into the page, another
        // screen, another program) and whether or not this window is in front, so it never stays down by itself.
        var barBottom = BarHeightPx / scale;
        var onBar = insideX && fromTop > -2 && fromTop <= barBottom + LeaveMargin && c.Y <= bottom && mine;
        var busy = Address.IsKeyboardFocused || _menuOpen || _findOpen || now < _holdUntil;
        if (_barWanted && !onBar && !busy)
        {
            if (_inPageSince == DateTime.MaxValue) _inPageSince = now;
            else if ((now - _inPageSince).TotalMilliseconds > HideAfterMs) AskBar(false);
        }
        else _inPageSince = DateTime.MaxValue;
    }

    /// <summary>
    /// Whether the pointer's way of moving says the bar is wanted before it reaches the edge: thrown at the top, or resting
    /// near it over nothing the page could click (see FlickBand and RestBand).
    /// </summary>
    private bool WantsBarSoon(DateTime now, Host.Win32.POINT c, double fromEdge)
    {
        _trail.Add((now, fromEdge, c.X));
        while (_trail.Count > 0 && (now - _trail[0].At).TotalMilliseconds > 90) _trail.RemoveAt(0);
        if (fromEdge < 0 || fromEdge > FlickBand) { _restSince = DateTime.MaxValue; return false; }

        // Thrown: the speed over the last ~50 ms, and over its later half (still as fast: not braking for a target).
        if (_trail.Count >= 3)
        {
            var (t0, y0, _) = _trail[0];
            var (tm, ym, _) = _trail[_trail.Count / 2];
            var span = (now - t0).TotalMilliseconds;
            var late = (now - tm).TotalMilliseconds;
            if (span >= 24 && late >= 10)
            {
                var speed = (y0 - fromEdge) / span;     // DIP/ms upward
                var lateSpeed = (ym - fromEdge) / late;
                if (speed >= FlickSpeed && lateSpeed >= speed * 0.8 && fromEdge / Math.Max(lateSpeed, 0.01) <= FlickDueMs) return true;
            }
        }

        // Resting near the top, over nothing the page could click.
        if (fromEdge > RestBand) { _restSince = DateTime.MaxValue; return false; }
        if (_restSince == DateTime.MaxValue || Math.Abs(c.X - _restAt.X) > RestSlack || Math.Abs(c.Y - _restAt.Y) > RestSlack)
        {
            _restSince = now;
            _restAt = c;
            return false;
        }
        if ((now - _restSince).TotalMilliseconds < RestMs) return false;
        _restSince = DateTime.MaxValue;
        return PageShowsPlainArrow();
    }

    /// <summary>The page under the pointer shows the plain arrow (not a hand over a link or button, nor the I-beam over text).</summary>
    private bool PageShowsPlainArrow()
    {
        try { return Active?.View?.Composition is { } c && c.SystemCursorId == 32512 /* IDC_ARROW */; }
        catch { return false; }
    }

    /// <summary>The pointer is over this window itself (or one of its own popups), not over another window lying on top of it.</summary>
    private bool PointerOverThisWindow(Host.Win32.POINT c)
    {
        var at = Host.Win32.WindowFromPoint(c);
        if (at == IntPtr.Zero) return false;
        var root = Host.Win32.GetAncestor(at, 2 /* GA_ROOT */);
        return root == Handle || Host.Win32.GetAncestor(root, 3 /* GA_ROOTOWNER */) == Handle;
    }

    /// <summary>The bar's full height in pixels (the interface's tab row and toolbar, as laid out).</summary>
    private int BarHeightPx => Shell.Layout.Bar.Height;

    /// <summary>For tests and checks: whether the bar is down, and whether it is folded away at all.</summary>
    internal (double Reveal, bool OverPage, double CutDip) BarForTest() => (_barDown || !BarFoldedNow ? 1 : 0, BarFoldedNow, 0);
    internal void RevealBarForTest(bool down) { if (down) HoldBar(2500); else { _holdUntil = default; AskBar(false); } }
    internal double BarPushForTest => _barDown ? PageRect.Top : 0;
    internal string PushForTest => $"push {_frame.LastPush?.Dy:0.#} px over {_frame.LastPush?.Time.TotalMilliseconds:0} ms, page area top {_frame.PageArea.Top}, scale {Scale}/{Shell.Layout.Scale}";
    /// <summary>The window's inside top and the full bar's bottom, in screen pixels (for the self-test).</summary>
    internal (double Top, double BarBottom) BarEdgesForTest()
    {
        var origin = new Host.Win32.POINT(0, 0);
        Host.Win32.ClientToScreen(Handle, ref origin);
        return (origin.Y, origin.Y + BarHeightPx);
    }

    private void OnMenuToggleTopBar(object sender, RoutedEventArgs e)
    {
        HideMenu();
        if (IsApp) _settings.HideTopBarInApps = !_settings.HideTopBarInApps;
        else _settings.HideTopBar = !_settings.HideTopBar;
        _settings.Commit();
        ApplyBarModeEverywhere();
    }

    private string TopBarMenuText => HidesTopBar ? "Always show the top bar" : "Hide the top bar";

    // ---- Scrollbars: none to be seen, in pages or in Vireo (scrolling works the same). "Show scrollbars" brings them back. ----

    private const string NoScrollbarsCss = "*{scrollbar-width:none!important}::-webkit-scrollbar{display:none!important;width:0!important;height:0!important}";
    // Two ways in, as sites differ: a stylesheet made in script and adopted by the document (a site's security policy that
    // forbids added <style> elements does not stop it; mkvdrama.net has such a policy), and a <style> element (for pages
    // where adopting is not possible). Adopted again once the page has loaded, in case the site set its own list.
    internal const string NoScrollbarsScript =
        "(()=>{const css='" + NoScrollbarsCss + "';" +
        "const adopt=()=>{try{const d=document;let sh=window.__vireoNoBars;if(!sh){sh=new CSSStyleSheet();sh.replaceSync(css);window.__vireoNoBars=sh}" +
        "if(!d.adoptedStyleSheets.includes(sh))d.adoptedStyleSheets=[...d.adoptedStyleSheets,sh]}catch(e){}};" +
        "const add=()=>{adopt();if(document.getElementById('vireo-no-scrollbars'))return;const s=document.createElement('style');s.id='vireo-no-scrollbars';" +
        "s.textContent=css;(document.head||document.documentElement).appendChild(s)};" +
        "if(document.documentElement)add();else new MutationObserver((m,o)=>{if(document.documentElement){o.disconnect();add()}}).observe(document,{childList:true});" +
        "document.addEventListener('DOMContentLoaded',add,{once:true});addEventListener('load',adopt,{once:true});})();";
    internal const string ShowScrollbarsNow =
        "document.getElementById('vireo-no-scrollbars')?.remove();" +
        "if(window.__vireoNoBars)document.adoptedStyleSheets=document.adoptedStyleSheets.filter(s=>s!==window.__vireoNoBars);";

    private static readonly ConditionalWeakTable<CoreWebView2, string> s_noScrollbarIds = new();

    internal static bool ScrollbarsHidden => s_settings?.ShowScrollbars != true;

    private static async void HideScrollbarsIn(CoreWebView2 core)
    {
        try
        {
            if (s_noScrollbarIds.TryGetValue(core, out _)) return;
            var id = await core.AddScriptToExecuteOnDocumentCreatedAsync(NoScrollbarsScript);
            s_noScrollbarIds.AddOrUpdate(core, id);
        }
        catch { /* the page closed meanwhile */ }
    }

    private static void ShowScrollbarsIn(CoreWebView2 core)
    {
        try
        {
            if (s_noScrollbarIds.TryGetValue(core, out var id)) { core.RemoveScriptToExecuteOnDocumentCreated(id); s_noScrollbarIds.Remove(core); }
            RunQuietly(core, ShowScrollbarsNow);
        }
        catch { /* the page closed meanwhile */ }
    }

    /// <summary>The setting changed: every open page and Vireo's own lists follow at once.</summary>
    internal static void ApplyScrollbarsEverywhere()
    {
        ApplyScrollbarLook();
        foreach (var w in EveryWindow)
            foreach (var t in w._tabs)
                if (t.View?.CoreWebView2 is { } core)
                {
                    if (ScrollbarsHidden) { HideScrollbarsIn(core); RunQuietly(core, NoScrollbarsScript); }
                    else ShowScrollbarsIn(core);
                }
        Controls.PrismWidget.ApplyScrollbars();
    }

    private static Style? s_noScrollBarStyle;

    /// <summary>Vireo's own scrollbars (menus, panels, side tabs, settings) fold to nothing; the wheel and touch still scroll.</summary>
    internal static void ApplyScrollbarLook()
    {
        var resources = Application.Current.Resources;
        if (ScrollbarsHidden)
        {
            if (s_noScrollBarStyle is null)
            {
                var based = Application.Current.TryFindResource(typeof(System.Windows.Controls.Primitives.ScrollBar)) as Style; // the theme's slim one
                s_noScrollBarStyle = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar), based);
                s_noScrollBarStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(FrameworkElement.HeightProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(UIElement.OpacityProperty, 0.0));
                s_noScrollBarStyle.Setters.Add(new Setter(UIElement.IsHitTestVisibleProperty, false));
                s_noScrollBarStyle.Seal();
            }
            resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = s_noScrollBarStyle;
        }
        else resources.Remove(typeof(System.Windows.Controls.Primitives.ScrollBar));
    }


    // ---- App windows: the title (the interface fades from one page's to the next) ----

    private void SetAppTitle(string text)
    {
        if (_bar.AppTitle == text) return;
        _bar.AppTitle = text;
        QueueToolbar();
    }
}
