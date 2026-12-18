using System.IO;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Starting where you left off, and recovering when a page or the whole browser engine crashes.
public partial class MainWindow
{
    private DispatcherTimer? _sessionTimer;
    private string _lastSession = "";
    private bool _noSessionSave;

    private string SessionPath => _private ? Path.Combine(_dataFolder, "session.json") : Profile.PrivatePath("session.json");

    /// <summary>The tabs as they are now (also used by the self-test).</summary>
    internal SessionState CurrentSession() =>
        SessionStore.Snapshot(_tabs.Select(TabMemory), Active is null ? -1 : _tabs.IndexOf(Active), activeIsStart: Active is { IsStartPage: true }, groups: SessionGroups())
            with { Place = CurrentPlace(), Look = CurrentLook() };

    private void StartSession()
    {
        if (_private) return;
        // Every change is on disk within about 2 seconds (only a change is written; the window's own moves save at once).
        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var tick = 0;
        _sessionTimer.Tick += (_, _) =>
        {
            SaveSession(inBackground: true); // the timer's saves write off the window's thread
            if (++tick % 2 == 0 && Places is { } places) _ = Task.Run(places.SaveIfChanged);
        };
        _sessionTimer.Start();
        Closed += (_, _) => _sessionTimer?.Stop();
    }

    /// <summary>
    /// Sync between computers was taken out (profiles are local only). Its key, kept in the profile folder by older versions,
    /// is a secret nothing needs any more, so it goes. Files it wrote into the person's own cloud folder are theirs: untouched.
    /// </summary>
    private void ForgetOldSync()
    {
        if (_private) return;
        foreach (var name in new[] { "sync.key", "removals.json" })
            try { File.Delete(Path.Combine(_dataFolder, name)); } catch { /* next start */ }
    }

    /// <summary>The profile's other browser windows (not apps, not private ones), in the order they opened.</summary>
    private IEnumerable<MainWindow> OtherWindowsOfProfile => s_windows.Where(w => w != this && w.Profile == Profile);

    /// <summary>
    /// Writes the open tabs to disk, but only when they changed. <paramref name="closing"/>: the last of the profile's
    /// windows is closing, or Windows is ending (with "Start fresh", the tabs kept against a crash go now).
    /// </summary>
    internal void SaveSession(bool inBackground = false, bool closing = false, bool now = false)
    {
        using var _crumb = Breadcrumbs.Scope("saving the session");
        if (_private || (SelfTesting && !SessionTest) || _noSessionSave || !IsFirstWindow) return;
        // Quitting closes the windows one by one: the save made as the first closed, with all of them, is the one kept.
        var quitting = s_quitting || s_leaving || EndingSession;
        // (Kept until a window opens again: a window that finishes closing after the quit flag is down must not save over it.)
        if (Profile.SessionKeptForQuit) return;
        // "Forget everything when closing": nothing of the visit is left on disk when it ends.
        if (_settings.ClearDataOnExit && (closing || quitting)) { Profile.SessionKeptForQuit = quitting; SessionStore.Delete(SessionPath); return; }
        var others = OtherWindowsOfProfile.Select(w => w.CurrentSession()).Where(s => s.Tabs.Count > 0)
            .Select(s => new SessionWindow(s.Tabs, s.Active, s.Place, s.Look, s.StartAt, s.Groups)).Take(SessionStore.MaxWindows - 1).ToList();
        var state = CurrentSession() with
        {
            More = others.Count > 0 ? others : null,
            Mini = InMiniMode,
            Tray = InTray && !s_leaving, // Quit Vireo from the tray: the next start is not in the tray
            Closed = _recentlyClosed.Count > 0 ? [.. _recentlyClosed.Take(SessionStore.MaxClosed)] : null,
        };
        // The last tab closed (the visit ended): no tabs come back, but the window's place and the rest do.
        if (_visitEnded) state = state with { Tabs = [], Active = 0, More = null, Mini = false, StartAt = null };
        // "Start fresh": the tabs are kept only against a crash (then offered back), and go when Vireo closes properly.
        else if (!_settings.RestoreTabs)
            state = closing || quitting ? state with { Tabs = [], Active = 0, More = null, Mini = false, Fresh = true, StartAt = null } : state with { Fresh = true };
        if (quitting) Profile.SessionKeptForQuit = true;
        // The browser opened again while Vireo keeps running (closed to the clock, with Apps, a call or downloads) brings back
        // these tabs, not the ones Vireo started with.
        Profile.StartSession = state;
        Profile.StartSessionRead = true;
        var json = SessionStore.ToJson(state);
        var path = SessionPath;
        // Unchanged since the last save, and still on disk (a file removed meanwhile is written again).
        if (json == _lastSession && File.Exists(path)) return;
        _lastSession = json;
        var vault = Profile.Vault;
        var version = Interlocked.Increment(ref s_sessionVersion);
        // Written on the window's thread only as Vireo (or the window) closes, or before an update restarts it: the process
        // may end right after. Every other save is written off the window's thread: a write waits for the disk itself (and for
        // an antivirus looking at the new file), and the window must never wait for that. It waited here, on a lock held by a
        // save already on its way, for seconds at a time.
        if (closing || quitting || now) { lock (s_sessionWrite) SessionStore.Save(path, state, vault); return; }
        // An older save that comes late never overwrites a newer one (the one made when the window closes, above all).
        _ = Task.Run(() => { lock (s_sessionWrite) if (version == Interlocked.Read(ref s_sessionVersion)) SessionStore.Save(path, state, vault); });
    }

    private static readonly object s_sessionWrite = new();
    /// <summary>The crash test (VIREO_SELFTEST_RESTORE=1): a self-test that saves its session and starts the way Vireo does.</summary>
    internal static readonly bool SessionTest = Environment.GetEnvironmentVariable("VIREO_SELFTEST_RESTORE") == "1";
    private static long s_sessionVersion;

    /// <summary>Brings back the tabs of the last visit: the one you were on loads now, the rest wait until you click them (no memory used).</summary>
    internal async Task<bool> RestoreSessionAsync(SessionState? state = null)
    {
        state ??= SessionStore.Load(SessionPath, Profile.Vault);
        if (state is null) return false;
        // Recently closed tabs and windows survive a restart (Ctrl+Shift+T still works).
        if (IsFirstWindow && _recentlyClosed.Count == 0 && state.Closed is { } closed)
            _recentlyClosed.AddRange(closed);
        if (state.Tabs.Count == 0) return false;
        // The other windows of the last visit come back as windows of their own, where they were.
        foreach (var more in state.More ?? [])
        {
            var tabs = more;
            OpenWindow(w => w.RestoreSessionAsync(new SessionState(tabs.Tabs, tabs.Active, Look: tabs.Look, StartAt: tabs.StartAt, Groups: tabs.Groups)), place: tabs.Place);
        }
        // Closed while a new tab was in front: it opens on a new tab again, in that place among the others (not on another tab).
        var startAt = SessionStore.StartPlace(state.StartAt, state.Tabs.Count) ?? -1;
        // The tab groups come back as they were (name, colour, folded); a tab joins its group as it is made.
        var groups = (state.Groups ?? []).Select(SessionStore.CleanGroup).OfType<SessionGroup>().GroupBy(g => g.Id).Select(g => g.First())
            .ToDictionary(g => g.Id, g => new TabGroup { Name = TabGroup.CleanName(g.Name), Color = TabGroup.CleanColor(g.Color), Folded = g.Folded });
        // Smart order: the tab you were on loads now; the others wait asleep (no memory) and load when clicked.
        // A tab opened by hand while they come back (the new tab button, a link) stays in front: the old tabs go behind it,
        // instead of the last one taking the front again (the click looked as if it did nothing).
        var before = _tabs.ToHashSet();
        var restoring = new HashSet<BrowserTab>();
        bool TakenOver() => Active is { } shown && !before.Contains(shown) && !restoring.Contains(shown);
        for (var i = 0; i < state.Tabs.Count; i++)
        {
            if (i == startAt && !TakenOver()) restoring.Add(await OpenTabAsync(null));
            var t = state.Tabs[i];
            var current = startAt < 0 && i == state.Active && !TakenOver();
            restoring.Add(await OpenTabAsync(t.Url, activate: current, lazy: !current, title: t.Title, pinned: t.Pinned, prepare: tab =>
            {
                restoring.Add(tab);
                PrepareMemory(tab, t);
                if (!t.Pinned && t.Group is { } gid && groups.TryGetValue(gid, out var group)) tab.Group = group;
            }));
        }
        if (startAt == state.Tabs.Count && !TakenOver()) await OpenTabAsync(null);
        if (groups.Count > 0) KeepGroupsTogether();
        // The tab in front is never inside a folded group.
        if (Active?.Group is { Folded: true } shown) shown.Folded = false;
        RestoreLook(state.Look);
        return true;
    }

    /// <summary>
    /// History cleared (all of it, or from <paramref name="since"/>, local time): what was closed then, and the earlier
    /// sessions kept from then, go with it. Open tabs stay (they are not history).
    /// </summary>
    internal void ForgetClosedSince(DateTime? since)
    {
        if (_private) return;
        var from = since?.ToUniversalTime();
        if (from is null) _recentlyClosed.Clear();
        else _recentlyClosed.RemoveAll(c => c.At is { } at && at >= from);
        SessionStore.ForgetBackupsSince(SessionPath, from);
        FirstWindowOf(Profile)?.SaveSession();
    }

    /// <summary>
    /// Vireo did not close properly last time and "Start fresh" is set: the tabs are not brought back by themselves, but
    /// offered ("Restore 12 tabs").
    /// </summary>
    private void OfferCrashedSession(SessionState last)
    {
        var count = last.TabCount;
        if (count == 0) return;
        var windows = last.WindowCount;
        ShowToast("Vireo closed unexpectedly", count == 1 ? "1 tab was open." : windows > 1 ? $"{count} tabs were open in {windows} windows." : $"{count} tabs were open.", null,
            actions: [(count == 1 ? "Restore it" : $"Restore {count} tabs", () => _ = RestoreSessionAsync(last with { Closed = null, StartAt = null }))]);
    }

    // ---- Links from other programs ----

    /// <summary>Another start of Vireo (or Windows, for a clicked link) asked this window to open something.</summary>
    internal async void OpenFromOutside(string link)
    {
        await _ready.Task;
        ComeBack();
        if (IsApp && !IsVisible) Show(); // an app window hidden in the tray while it played comes back as it was
        UnminimizeAsItWas();
        // Windows will not let a program take the foreground by itself; a brief "topmost" moves it in front.
        var top = Topmost;
        Topmost = true;
        Activate();
        Topmost = top;
        if (string.IsNullOrWhiteSpace(link)) return;
        var target = UrlInput.Resolve(link.Trim('"'), _settings.SearchTemplate);
        if (target is null) return;
        // A page that is just the start page is used rather than leaving it behind an extra tab.
        if (Active is { IsStartPage: true, } blank && blank.View is not null) Navigate(blank, target);
        else await OpenTabAsync(target);
    }

    // ---- Crashes ----

    private int _renderRecoveries;
    internal int RendererRecoveries => _renderRecoveries;
    internal int BrowserRecoveries { get; private set; }
    private bool _recovering;

    private void OnProcessFailed(BrowserTab tab, CoreWebView2 core, CoreWebView2ProcessFailedEventArgs e)
    {
        // Not one of the tabs (the start page made ahead, MainWindow.Spare.cs): it only goes. Its word that the engine went
        // can come after the tabs' own, and must not start the recovery again (that freed every tab a second time).
        if (!_tabs.Contains(tab)) { SpareFailed(tab); return; }
        // Every engine process that goes is written down (which, how, and whether the computer was online), so a report of
        // "the browser restarted" can be traced (one came after the internet dropped and came back).
        if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
        {
            string detail;
            try { detail = $"{e.ProcessFailedKind}, reason {e.Reason}, exit code {e.ExitCode}, {e.ProcessDescription}"; }
            catch { detail = e.ProcessFailedKind.ToString(); }
            var online = false;
            try { online = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(); } catch { /* unknown */ }
            App.Log($"A page engine process went: {detail}; online {online}", null);
        }
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.BrowserProcessExited:
                _ = Dispatcher.InvokeAsync(RecoverBrowserAsync);
                break;
            case CoreWebView2ProcessFailedKind.RenderProcessExited:
                string code;
                try { code = $"Render process exited ({e.ExitCode})"; } catch { code = "Render process exited"; }
                _ = Dispatcher.InvokeAsync(() => RecoverPage(tab, core, code));
                break;
            // Frames of a page, helper processes and a page that is merely slow are left alone: the engine restarts what it can.
        }
    }

    /// <summary>The page's process died: load it again once. A page that crashes again right away is left for the person to decide.</summary>
    private void RecoverPage(BrowserTab tab, CoreWebView2 core, string code)
    {
        if (tab.View?.CoreWebView2 != core) return;
        var again = DateTime.UtcNow - tab.LastCrash < TimeSpan.FromSeconds(20);
        tab.LastCrash = DateTime.UtcNow;
        if (again)
        {
            // Vireo's own page in place of the engine's (MainWindow.ErrorPages.cs): Reload there tries the page again.
            var asked = tab.StandsInFor ?? tab.Url;
            if (Uri.TryCreate(asked, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "file") ShowErrorPage(tab, core, ErrorKind.Crash, asked, code, new { twice = true });
            else ShowToast("This page keeps crashing", "", null, isError: true, actions: [("Reload", () => { try { core.Reload(); } catch { /* gone */ } })]);
            return;
        }
        _renderRecoveries++;
        try { core.Reload(); } catch { /* the tab was closed meanwhile */ }
    }

    /// <summary>
    /// The whole engine stopped (killed, updated, crashed). Start a new one; the tab being looked at reloads, the others
    /// become sleeping tabs that load when clicked. Without this every tab would stay dead until Vireo was restarted.
    /// </summary>
    private async Task RecoverBrowserAsync()
    {
        if (_recovering) return;
        _recovering = true;
        try
        {
            var active = Active;
            DropSpare(); // it went with the engine; another is made later
            ScheduleSpare(8000);
            foreach (var t in _tabs.ToList())
            {
                DisposeView(t);
                t.IsLoading = false;
                t.IsPlayingAudio = false;
                t.Life = TabLife.Discarded;
            }
            Active = null;
            // Every window lost the same engine: the first to notice starts the new one, the others join it (same options, or it refuses).
            var dead = _env;
            if (Profile.Env is null || await Profile.Env == dead) Profile.Env = null;
            _env = await EnvironmentFor(_dataFolder, _lowEnd);
            // The interface first: without it the window has no tabs, no address box and no buttons.
            await _frame.RestartShellAsync(_env);
            if (active is not null && _tabs.Contains(active)) await ActivateAsync(active);
            BrowserRecoveries++;
            ShowToast("Vireo recovered", "The browser engine restarted", null);
        }
        catch { /* nothing more to try; the person can restart */ }
        finally { _recovering = false; }
    }
}
