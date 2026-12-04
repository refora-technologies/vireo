using System.Windows;
using Microsoft.Web.WebView2.Core;
using Spectra.Services;

namespace Spectra;

// Going to the tray, the Windows way: a browser window (or an app window that plays) first minimizes, so Windows plays its own
// shrink-to-the-taskbar animation, then hides a moment later; the tray icon stays and nothing closes. Coming back it is shown
// still minimized and restored (UnminimizeAsItWas), so Windows plays its grow-from-the-taskbar animation, maximized or full
// screen as it was. Clicking its taskbar button during that moment cancels the hide. With fewer animations in Windows it
// simply hides. Alt+M's move to mini mode is the same motion (with the widget fading in), as GoogleAP did it.
public partial class MainWindow
{
    /// <summary>Counts hides to the tray: a newer one, or a cancel, makes an older pending hide do nothing.</summary>
    private int _trayHideRequest;
    /// <summary>Minimized on its way to the tray: the hide comes in a moment (unless the window is brought back first).</summary>
    private bool _trayHidePending;
    private Action? _trayHideCancelled;

    /// <summary>
    /// Hides this window for the tray: with animations it minimizes first (Windows' own animation) and hides once that has
    /// played; otherwise at once. <paramref name="hidden"/> runs once it is hidden, <paramref name="cancelled"/> if it was
    /// brought back during the minimize instead.
    /// </summary>
    private void MinimizeThenHide(bool quiet = false, Action? hidden = null, Action? cancelled = null)
    {
        var request = ++_trayHideRequest;
        if (!TrayMotion.Animate(IsVisible, WindowState == WindowState.Minimized, Motion.Reduced, quiet))
        {
            _trayHidePending = false;
            Hide();
            hidden?.Invoke();
            return;
        }
        _trayHidePending = true;
        _trayHideCancelled = cancelled;
        WindowState = WindowState.Minimized; // Windows animates this (into the taskbar button)
        _ = Task.Delay(TrayMotion.HideAfterMs).ContinueWith(_ => Dispatcher.BeginInvoke(() =>
        {
            if (!TrayMotion.HideNow(request, _trayHideRequest, WindowState == WindowState.Minimized, _trayHidePending)) return;
            _trayHidePending = false;
            _trayHideCancelled = null;
            Hide(); // still minimized: shown again later it restores with Windows' grow animation
            hidden?.Invoke();
        }), TaskScheduler.Default);
    }

    /// <summary>A hide to the tray still waiting is called off (the window is coming back).</summary>
    private void CancelTrayHide()
    {
        if (!_trayHidePending) return;
        _trayHidePending = false;
        _trayHideRequest++;
        var cancelled = _trayHideCancelled;
        _trayHideCancelled = null;
        cancelled?.Invoke();
    }

    /// <summary>The window changed state during the minimize to the tray: restored from its taskbar button, so it stays.</summary>
    private void OnStateChangedDuringTrayHide()
    {
        if (!TrayMotion.Cancels(_trayHidePending, WindowState == WindowState.Minimized)) return;
        CancelTrayHide();
    }

    /// <summary>For tests: a hide to the tray is waiting for the minimize animation.</summary>
    internal bool TrayHidePending => _trayHidePending;

    // ---- Save memory in mini mode ----

    /// <summary>
    /// "Save memory in mini mode" on: the background tabs of the put-away browser windows sleep (freed; they keep their title
    /// and icon and reload when opened), and each window's active tab is asked to use less memory. Never a tab playing sound,
    /// in a call, downloading, loading or pinned, nor an app window. Starts a moment after the windows are out of sight, one tab
    /// at a time, and stops if the browser comes back meanwhile.
    /// </summary>
    private static async void SleepPutAwayTabs(IReadOnlyList<MainWindow> windows)
    {
        if (windows.Count == 0 || !windows[0]._settings.SaveRamInMini) return;
        await Task.Delay(700); // after the windows have gone: the animation stays smooth
        foreach (var w in windows)
        {
            foreach (var tab in w._tabs.ToList())
            {
                if (!Parked || !s_parkedAll.Contains(w)) return; // back in browser mode meanwhile
                var facts = new MiniTabFacts(tab == w.Active, w.IsApp || w._private, tab.Life, tab.Facts, tab.InCall, tab.EngineDownloads > 0);
                switch (MiniSleep.Decide(w._settings.SaveRamInMini, facts))
                {
                    case MiniSleepAction.LowerMemory:
                        if (tab.View?.CoreWebView2 is { } core) TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Low);
                        continue;
                    case MiniSleepAction.Discard:
                        tab.HiddenSince ??= DateTime.UtcNow;
                        w.Discard(tab);
                        break;
                    case MiniSleepAction.Suspend:
                        await w.SuspendAsync(tab);
                        break;
                    default: continue;
                }
                await Task.Delay(30); // a breath between tabs: clicks get in between
            }
        }
    }

    /// <summary>Back in browser mode: each window's active tab uses memory normally again (it never slept).</summary>
    private void WakeActiveTab()
    {
        if (Active?.View?.CoreWebView2 is { } core) TrySetMemory(core, CoreWebView2MemoryUsageTargetLevel.Normal);
    }
}
