using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The next new tab's start page, made ahead, out of sight: "+" (and Ctrl+T) then shows it at once, the way other browsers keep
// a page process ready. Making a page takes the engine a moment, more when it is busy (a second or more with many heavy tabs).
// One per browser window (none in app windows or on low-memory computers), made once the window has been calm a moment, and
// made again a moment after it is used. Never counted as a tab: it is not in the tab list, the session, the tab overview or
// the sleeping-tabs sweep until it is taken.
public partial class MainWindow
{
    private BrowserTab? _spare;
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
        if (_spare is not null || _spareMaking || _env is null || IsApp || !IsLoaded) return;
        _spareMaking = true;
        var tab = new BrowserTab { IsStartPage = true, Url = "", Owner = this, CountsDays = !_private, Favicon = (ImageSource)FindResource("AppMark"), Life = TabLife.Background };
        try
        {
            var key = SpareKey();
            await EnsureViewAsync(tab, quiet: true); // nobody asked for it: a failure says nothing
            Navigate(tab, null);
            if (tab.View?.CoreWebView2 is { } core) TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
            _spare = tab;
            _spareKey = key;
        }
        catch { DisposeView(tab); }
        finally { _spareMaking = false; }
    }

    /// <summary>The spare start page, taken for a new tab (null: none ready, or made with other settings: a new one is made).</summary>
    private BrowserTab? TakeSpare()
    {
        var spare = _spare;
        if (spare is null) return null;
        _spare = null;
        if (spare.View?.CoreWebView2 is null || !spare.IsStartPage || _spareKey != SpareKey()) { DisposeView(spare); return null; }
        return spare;
    }

    private void DropSpare()
    {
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
}
