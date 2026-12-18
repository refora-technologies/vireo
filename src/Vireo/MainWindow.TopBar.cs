using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Zen's "tab mode": the top bar slides up out of the way while you are in the page (which then has the whole window,
// edge to edge) and slides back down when the pointer reaches the window's top or the free space above the page's own top
// buttons (Services/BarIntent.cs reads the pointer's way of moving), when you press Alt,
// Ctrl+L or F6, while one of its menus is open, and for a moment when the window moves to another site. App windows hide
// it by default; normal windows can, from Settings or the menu. In full screen the same bar comes down over the page.
//
// The interface slides the bar (Shell/browser.js): it comes down over the page and, once down, the page takes its place
// below it (one resize, never one per frame); it goes the other way round. The window watches the pointer (also over the
// page, which the interface cannot see) and says when the bar is wanted.
public partial class MainWindow
{
    // The edge: a band a few pixels deep at the window's top (on a maximized window, the screen's top, which the pointer
    // cannot pass), and a little above a window that does not reach the screen's top, so a flick that overshoots still counts.
    // At the screen's top it works on contact; on a window lower down, after a moment (a pointer passing up over it to
    // another window does not bring the bar). Never while going down.
    private const double EdgeDepth = 3;     // DIPs down from the top edge
    private const double EdgeAbove = 10;    // DIPs above a window's top edge (a window below the screen's top)
    private const double ExitXBottom = 76;  // DIPs: where full screen's round X ends (Shell/browser.css #exit-full)
    private const double LeaveMargin = 16;  // DIPs below the bar before the pointer counts as "in the page"
    private const double EdgeDwellMs = 50;  // the edge of a window below the screen's top
    private const double NearTop = 120;     // DIPs: the page's free space is measured once the pointer is this near the top
    private const double GapFreshMs = 700;  // measured again after this (the page may have scrolled or changed)
    private const int HistoryMs = 150;      // the pointer's way of moving is read over this much of its past
    private const double WatchFrom = 250;   // DIPs: nearer the top than this, the pointer is sampled finely

    private readonly BarIntent.Watch _intent = new();
    private readonly List<BarIntent.Sample> _moves = [];
    private double _movesNow;
    private BarIntent.Gap? _gap;            // the free space at the top of the page in front
    private BrowserTab? _gapFor;
    private DateTime _gapAt;
    private bool _gapAsking;
    private int _gapAsks;
    private string? _gapError;
    private string? _revealedFor;

    private DispatcherTimer? _barWatch;
    private DateTime _heldSince = DateTime.MaxValue; // the bar kept down for something in use while the pointer is off it
    private bool _heldLogged;

    /// <summary>The bar kept down a long time while the pointer is in the page: what keeps it is written down once, so a bar
    /// that stays (it pushes the page's bottom off the window) can be traced.</summary>
    private void NoteBarHeld(DateTime now, bool typing)
    {
        if (_heldSince == DateTime.MaxValue) { _heldSince = now; return; }
        if (_heldLogged || (now - _heldSince).TotalSeconds < 20) return;
        _heldLogged = true;
        App.Log($"Top bar kept down 20 s with the pointer off it: address {Address.IsKeyboardFocused} (interface has keys {Input.Focused == Shell}), typing {typing}, menu {_menuOpen}, page info {_pageInfoOpen}, find {_findOpen}, held {now < _holdUntil}", null);
    }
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
        var want = (HidesTopBar || _fullscreen) && IsVisible && WindowState != WindowState.Minimized;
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

    /// <summary>Something comes down from the top edge: the hidden bar, or in full screen (F11 or a page's own) only the
    /// round X that leaves it (Shell/browser.js).</summary>
    private bool BarFoldedNow => HidesTopBar || _fullscreen;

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
        else _inPageSince = DateTime.MaxValue; // kept down by the interface (in use there): asked again after the grace, not at once
    }

    /// <summary>
    /// From RefreshToolbar: the bar shows for a moment only when the window moves to another site (so you see where you are),
    /// never for pages of the same site loading (the next song in a playlist, a video, a mail).
    /// </summary>
    private void NoteLoadingForBar()
    {
        if (_fullscreen || Active is not { IsLoading: true } tab || tab.IsStartPage) return;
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
        var atScreenTop = origin.Y <= screenTop;
        var fromEdge = (c.Y - edgeY) / scale;
        var above = atScreenTop ? 0 : EdgeAbove;
        ReadMoves(c, origin.X, edgeY, scale, wanted: _barWanted || (insideX && fromEdge > -EdgeAbove - 4 && fromEdge < WatchFrom));
        // Only this window's own edge: not where another window lies over it (the pointer is working in that one), and the
        // few pixels above it only while this window is the one in use.
        var mine = PointerOverThisWindow(c);
        var held = (Host.Win32.GetAsyncKeyState(0x01) & 0x8000) != 0;
        var down = BarIntent.MovingDown(_moves, _movesNow);
        var hot = insideX && fromEdge <= EdgeDepth && !_barWanted && !down
            && (fromEdge >= 0 ? mine : fromEdge >= -above && Host.Win32.GetForegroundWindow() == Handle);
        // Full screen: only the very top edge (and only the X comes); the free space above a page's buttons is for the bar.
        if (!_fullscreen && !_barWanted && insideX && mine && fromEdge >= 0 && fromEdge < NearTop) MeasureGapSoon();
        if (!_fullscreen && !hot && !_barWanted && insideX && mine && !held && _intent.Wants(_moves, _movesNow, x => GapDepthAt(new Host.Win32.POINT((int)Math.Round(origin.X + x * scale), c.Y), origin, edgeY, scale)) is { } why)
        {
            _revealedFor = $"{why} at {fromEdge:0.#}";
            RevealBar();
            return;
        }
        if (hot)
        {
            // A button held (dragging the window by its edge, selecting text up to the top): the bar waits until it is let go.
            if (_hotSince == DateTime.MaxValue || held) _hotSince = now;
            if (!held && (atScreenTop || (now - _hotSince).TotalMilliseconds >= EdgeDwellMs)) { _revealedFor = $"edge at {fromEdge:0.#}"; RevealBar(); }
            return;
        }
        _hotSince = DateTime.MaxValue;
        if (!_barWanted) return;
        // Shown and not in use: it folds away once the pointer is off the bar, wherever it went (into the page, another
        // screen, another program) and whether or not this window is in front, so it never stays down by itself. Heading down
        // into the page on purpose folds it at once; drifting off it, after a short grace; heading back up toward it keeps it.
        // In full screen only the round X comes down (Shell/browser.css #exit-full: 32 DIPs from the top, 44 tall).
        var barBottom = _fullscreen ? ExitXBottom : BarHeightPx / scale;
        // On the bar: over it (its top strip included), or in the few pixels above a window lower on the screen, which bring it.
        var onBar = insideX && fromTop <= barBottom + LeaveMargin && c.Y <= bottom
            && (fromTop >= 0 ? mine : fromEdge >= -above - 2 && Host.Win32.GetForegroundWindow() == Handle);
        // The address box counts only while the interface really has the keyboard (not a page that took it).
        var typing = Address.IsKeyboardFocused && Input.Focused == Shell;
        var busy = typing || _menuOpen || _pageInfoOpen || _findOpen || now < _holdUntil;
        if (onBar) { _inPageSince = DateTime.MaxValue; _heldSince = DateTime.MaxValue; return; }
        if (busy) { _inPageSince = DateTime.MaxValue; NoteBarHeld(now, typing); return; }
        _heldSince = DateTime.MaxValue;
        var below = fromTop - barBottom;
        var inPage = insideX && mine && c.Y <= bottom;
        if (inPage && below > LeaveMargin && BarIntent.MovingDown(_moves, _movesNow, BarIntent.DiveSpeed)) { AskBar(false); return; }
        if (inPage && below < BarIntent.ReturnReach && BarIntent.UpwardSpeed(_moves, _movesNow, 2 * BarIntent.Stretch, 0) > BarIntent.ReturnSpeed)
        {
            _inPageSince = DateTime.MaxValue;
            return;
        }
        if (_inPageSince == DateTime.MaxValue) _inPageSince = now;
        else if ((now - _inPageSince).TotalMilliseconds >= BarIntent.FoldGraceMs) AskBar(false);
    }

    /// <summary>
    /// The pointer's recent way of moving, in DIPs from the window's left and below the top edge, times in ms on the
    /// sampler's clock (_movesNow is now). Sampled every 4 ms with exact times (Host/PointerSampler.cs) while the pointer is
    /// near the top or the bar is down; otherwise not at all.
    /// </summary>
    private void ReadMoves(Host.Win32.POINT c, int left, int edgeY, double scale, bool wanted)
    {
        _moves.Clear();
        var sampler = Host.PointerSampler.Shared;
        if (wanted) sampler.Want();
        var nowMs = sampler.Now;
        _movesNow = nowMs;
        foreach (var p in sampler.Recent(HistoryMs)) _moves.Add(new BarIntent.Sample(p.Ms, (p.X - left) / scale, (p.Y - edgeY) / scale));
        // Where it is now, also when the sampler has only just started.
        if (_moves.Count == 0 || _moves[^1].T < _movesNow - 2) _moves.Add(new BarIntent.Sample(_movesNow, (c.X - left) / scale, (c.Y - edgeY) / scale));
    }

    /// <summary>The page's free space under the pointer, in DIPs below the top edge (0: none, or not measured yet).</summary>
    private double GapDepthAt(Host.Win32.POINT c, Host.Win32.POINT origin, int edgeY, double scale)
    {
        if (_gap is null || _gapFor != Active) return 0;
        var page = PageAreaPixels;
        var depth = _gap.DepthAt(c.X - origin.X - page.Left);
        if (depth <= 0) return 0;
        return (origin.Y + page.Top + depth - edgeY) / scale;
    }

    /// <summary>Asks the page in front where its clickable things start along its top (see BarIntent.GapScript); the
    /// answer comes back on its own, the window never waits for it.</summary>
    private void MeasureGapSoon()
    {
        if (_gapAsking || Active is not { } tab || tab.View?.CoreWebView2 is not { } core) return;
        if (_gapFor == tab && (DateTime.UtcNow - _gapAt).TotalMilliseconds < GapFreshMs) return;
        _gapAsking = true;
        _gapAsks++;
        _ = MeasureGapAsync(core, tab);
    }

    private async Task MeasureGapAsync(CoreWebView2 core, BrowserTab tab)
    {
        try
        {
            var gap = BarIntent.ReadGap(await EvaluateQuietlyAsync(core, BarIntent.GapScript));
            _gap = gap;
            _gapFor = tab;
        }
        catch (Exception e) { _gap = null; _gapError = e.GetType().Name + ": " + e.Message; /* the page is going away */ }
        finally { _gapAt = DateTime.UtcNow; _gapAsking = false; }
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
    internal bool BarWantedForTest => _barWanted;
    internal string? RevealedForTest => _revealedFor;
    internal string IntentForTest => $"moves {_moves.Count} ({(_moves.Count > 0 ? _moves[0].T - _movesNow : 0):0}..0 ms, y {(_moves.Count > 0 ? _moves[^1].Y : 0):0.#}), gap {(_gap is null ? "none" : $"{_gap.Depths.Count} cols x {_gap.Column:0.#}, max {_gap.Depths.DefaultIfEmpty().Max():0}")} for {(_gapFor == Active ? "this tab" : "another")}, asked {_gapAsks}x {_gapError}";
    internal double ScaleForTest => Scale;
    /// <summary>The page's top-left corner on the screen, in pixels (for the self-test).</summary>
    internal (int X, int Y) PageOriginForTest()
    {
        var origin = new Host.Win32.POINT(0, 0);
        Host.Win32.ClientToScreen(Handle, ref origin);
        var page = PageAreaPixels;
        return (origin.X + page.Left, origin.Y + page.Top);
    }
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

    internal static bool ScrollbarsHidden => SettingsNow?.ShowScrollbars != true;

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
