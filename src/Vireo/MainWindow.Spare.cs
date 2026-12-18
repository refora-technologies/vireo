using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The next new tab's start page, made ahead, out of sight: "+" (and Ctrl+T) then shows it at once, the way other browsers keep
// a page process ready. Making a page takes the engine a moment, more when it is busy (a second or more with many heavy tabs).
// One per browser window (none in app windows or on low-memory computers), made once the window has been calm a moment, and
// made again a moment after it is used; a start page closed unused becomes the spare at once (KeepAsSpare). Never counted as a tab: it is not in the tab list, the session, the tab overview or
// the sleeping-tabs sweep until it is taken.
public partial class MainWindow
{
    private BrowserTab? _spare;
    private BrowserTab? _spareComing; // a closed start page loading afresh: the spare once it has drawn
    private int _spareComingRun;       // which keeping is current: an older one's wait never acts on the page again
    private string _spareKey = "";
    private bool _spareMaking;
    private DispatcherTimer? _spareTimer;

    /// <summary>What a page is made with (look, scripts, settings for pages): a spare made with other settings is not used.</summary>
    private string SpareKey() => string.Join("|", App.LightLook, App.BlackLook, WindowsAccentScript?.Length ?? 0, ScrollbarsHidden, YouTubeAdsBlocked,
        SmoothStyle(_settings), _settings.SavePasswords, _settings.FillForms, _private);

    /// <summary>A spare start page is made after <paramref name="ms"/> of calm (only when nothing else is waiting to be done).</summary>
    private void ScheduleSpare(int ms = 2500)
    {
        if (IsApp || _lowEnd) return;
        if (_spareTimer is null)
        {
            _spareTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, Dispatcher);
            _spareTimer.Tick += async (_, _) => { _spareTimer!.Stop(); await MakeSpareAsync(); };
            Closed += (_, _) => { _spareTimer.Stop(); DropSpare(); };
        }
        _spareTimer.Stop();
        _spareTimer.Interval = TimeSpan.FromMilliseconds(ms);
        _spareTimer.Start();
    }

    private async Task MakeSpareAsync()
    {
        if (_spare is not null || _spareComing is not null || _spareMaking || _env is null || IsApp || !IsLoaded) return;
        _spareMaking = true;
        var tab = new BrowserTab { IsStartPage = true, Url = "", Owner = this, CountsDays = !_private, Favicon = (ImageSource)Look("AppMark"), Life = TabLife.Background };
        try
        {
            var key = SpareKey();
            await EnsureViewAsync(tab, quiet: true); // nobody asked for it: a failure says nothing
            Navigate(tab, null);
            // A closed start page became the spare meanwhile, or the window closed while it was made: not needed.
            if (_spare is not null || _spareComing is not null || IsClosed || !IsLoaded) { DisposeView(tab); return; }
            _spare = tab;
            _spareKey = key;
            DrawAhead(tab);
        }
        catch { DisposeView(tab); }
        finally { _spareMaking = false; }
    }

    /// <summary>
    /// A start page closed without being used (nothing was opened in it) becomes the spare, if there is none: making a page
    /// takes the engine a second or more when many heavy tabs are open, and this one is already made. It is loaded afresh
    /// (nothing typed into it stays) and it is out of sight until it is taken.
    /// </summary>
    private bool KeepAsSpare(BrowserTab tab)
    {
        if (_spare is not null || _spareComing is not null || IsApp || _lowEnd || !IsLoaded || !tab.IsStartPage || tab.CanGoBack || tab.CanGoForward
            || (tab.Owner is { } owner && owner != this) || tab.MadeWith != SpareKey() || tab.View?.CoreWebView2 is not { } core) return false;
        try
        {
            core.IsMuted = false;
            tab.View.IsVisible = false;
            tab.IsPinned = false;
            tab.OpenedFrom = null;
            tab.HiddenSince = null;
            tab.StandsInFor = null;
            tab.Life = TabLife.Background;
            tab.Owner = this;
            TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
            // Ready once it has loaded afresh (taken half-loaded, it would show late).
            _spareComing = tab;
            var run = ++_spareComingRun;
            var key = tab.MadeWith;
            void Loaded(object? s, CoreWebView2NavigationCompletedEventArgs e)
            {
                core.NavigationCompleted -= Loaded;
                if (_spareComing != tab || run != _spareComingRun) return;
                _spareComing = null;
                if (_spare is null && e.IsSuccess && IsLoaded && !IsClosed) { _spare = tab; _spareKey = key; DrawAhead(tab); }
                else DisposeView(tab);
            }
            core.NavigationCompleted += Loaded;
            Navigate(tab, null);
            // Never left waiting: a load that does not finish in a few seconds lets it go (a fresh spare is made instead).
            _ = Task.Delay(5000).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
            {
                if (_spareComing != tab || run != _spareComingRun) return;
                core.NavigationCompleted -= Loaded;
                _spareComing = null;
                DisposeView(tab);
                ScheduleSpare(400);
            }), TaskScheduler.Default);
        }
        catch { _spareComing = null; return false; }
        return true;
    }

    /// <summary>
    /// The spare is drawn once it has loaded, out of sight (the engine draws it; its visual is not on screen, and it takes no
    /// clicks), so the first frame of a new tab is already made: the first new tab of a run held every page's frames still
    /// for a third of a second (the page's first drawing, its picture included), later ones a tenth.
    /// </summary>
    private void DrawAhead(BrowserTab tab)
    {
        if (tab.View is not { } view || view.CoreWebView2 is not { } core || BatterySaverOn()) return; // nothing drawn ahead on battery saver
        void Draw()
        {
            if (_spare != tab || view.IsDisposed) return;
            view.Bounds = PageAreaPixels;
            view.IsVisible = true;
            view.Shown = false;
            // While it waits, its own movement (an animated background) stands still: drawn once, not every frame.
            _ = HoldStill(core, true);
        }
        if (!tab.IsLoading) { Draw(); return; }
        void Loaded(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Loaded; Dispatcher.BeginInvoke(Draw, DispatcherPriority.ApplicationIdle); }
        core.NavigationCompleted += Loaded;
    }

    /// <summary>The page's own movement held still while it waits, or let go (said quietly: never counted as a click in it).</summary>
    private static async Task HoldStill(CoreWebView2? core, bool on)
    {
        if (core is null) return;
        try { await EvaluateQuietlyAsync(core, $"document.documentElement.classList.toggle('parked', {(on ? "true" : "false")})"); }
        catch { /* the page went away */ }
    }

    /// <summary>The spare start page, taken for a new tab (null: none ready, or made with other settings: a new one is made).</summary>
    private BrowserTab? TakeSpare()
    {
        var spare = _spare;
        // A closed start page still loading afresh: still far quicker than making a page (seconds with heavy tabs open).
        if (spare is null && _spareComing is { } coming && coming.View?.CoreWebView2 is not null && coming.MadeWith == SpareKey())
        {
            _spareComing = null;
            _spareComingRun++; // its wait for the load lets go of it: it is a tab now
            _spareKey = coming.MadeWith;
            spare = coming;
        }
        if (spare is null) return null;
        _spare = null;
        // Drawn ahead out of sight: it stays shown to the engine (no hiding and showing again, slow when the engine is busy);
        // the way a tab comes on screen (Swap, Glide) puts its visual on screen (WebLayer.IsVisible), and it moves again.
        if (spare.View is { IsVisible: true, Shown: false } ahead)
            _ = HoldStill(ahead.CoreWebView2, false);
        if (spare.View?.CoreWebView2 is null || !spare.IsStartPage || _spareKey != SpareKey()) { DisposeView(spare); return null; }
        return spare;
    }

    private void DropSpare()
    {
        if (_spareComing is { } coming) { _spareComing = null; _spareComingRun++; DisposeView(coming); }
        if (_spare is not { } spare) return;
        _spare = null;
        DisposeView(spare);
    }

    /// <summary>The spare's page process went (it is not shown, so nobody misses it): another is made later.</summary>
    private bool SpareFailed(BrowserTab tab)
    {
        if (tab != _spare) return false;
        DropSpare();
        ScheduleSpare(5000);
        return true;
    }

    internal bool HasSpareForTest => _spare is not null;
    internal void RemakeSpareForTest() { DropSpare(); ScheduleSpare(300); }
    internal bool SpareMakingForTest => _spareMaking;
}
