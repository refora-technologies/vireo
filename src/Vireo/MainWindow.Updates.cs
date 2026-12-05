using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Keeping Vireo current: a quiet check a minute after start and then daily, a background download, and the update installed
/// when Vireo closes (or at once with "Restart to update" in the menu, which brings the tabs back).
/// </summary>
public partial class MainWindow
{
    private static Updater? s_updater;
    private static DispatcherTimer? s_updateTimer;
    private static Mutex? s_updateLock;
    private static bool s_toldReady;

    /// <summary>The updater this process runs, if it is the one that does (one process per computer, whatever the profiles).</summary>
    internal static Updater? Updates => s_updater;

    private void StartUpdates()
    {
        if (SelfTesting && Environment.GetEnvironmentVariable("VIREO_UPDATE_FEED") is null) return;
        if (s_updater is not null) return;
        // Several profiles are several Vireos: only one of them checks and downloads, so they never fetch the same file twice.
        try
        {
            s_updateLock = new Mutex(initiallyOwned: true, @"Local\Vireo.Updater", out var mine);
            if (!mine) { s_updateLock.Dispose(); s_updateLock = null; return; }
        }
        catch { return; }

        s_updater = new Updater();
        s_updater.Changed += () => Dispatcher.BeginInvoke(ShowUpdateState);
        s_updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(SelfTesting ? 1 : 60) };
        s_updateTimer.Tick += (_, _) =>
        {
            s_updateTimer!.Stop();
            _ = CheckAndScheduleAsync();
        };
        s_updateTimer.Start();
    }

    private async Task CheckAndScheduleAsync()
    {
        if (s_updater is null) return;
        try { await s_updater.RunAsync(download: _settings.AutoUpdate); } catch { }
        if (s_updateTimer is null) return;
        s_updateTimer.Interval = Updater.NextCheckIn(s_updater.FailuresInARow);
        s_updateTimer.Start();
    }

    /// <summary>"Check now" in Settings, and turning automatic updates back on.</summary>
    internal void CheckForUpdatesNow()
    {
        if (s_updater is null) { StartUpdates(); if (s_updater is null) return; }
        s_updateTimer?.Stop();
        _ = CheckAndScheduleAsync();
    }

    /// <summary>Puts the update's state on every window: the dot on the menu button and the menu's "Restart to update".</summary>
    private void ShowUpdateState()
    {
        var ready = s_updater is { State: UpdateState.Ready, Latest: { } latest } ? latest : null;
        // A version that is out but not downloaded (automatic updates off, or a download that failed): the dot says so too,
        // and the menu's item leads to Settings > About, where its notes and Download are.
        var waiting = ready ?? (s_updater is { State: UpdateState.Available, Latest: { } l } ? l : null);
        foreach (var w in EveryWindow)
        {
            w._bar.Update = waiting is not null; // the dot on the menu button
            w.UpdateMenuLine = waiting is null ? null : ready is not null ? $"Restart to update to {ready.Label}" : $"Vireo {waiting.Label} is out";
            w.QueueToolbar();
            w.RedrawSettings("updates");
        }
        if (ready is not null && !s_toldReady)
        {
            s_toldReady = true;
            var front = LastActive ?? this;
            front.ShowToast($"Vireo {ready.Label} is ready", "", null, actions: [("Restart now", front.RestartToUpdate)]);
        }
    }

    private void OnMenuUpdate(object sender, RoutedEventArgs e)
    {
        HideMenu();
        if (s_updater is { State: UpdateState.Ready }) RestartToUpdate();
        else _ = ShowSettingsAsync(); // About, with the notes and Download
    }

    /// <summary>
    /// Back at the computer after a long while (a timer can sleep with the computer): if the last check is over a day old,
    /// check now. Called when a window comes to the front.
    /// </summary>
    private void CheckUpdatesIfStale()
    {
        if (s_updater is not { } u || u.State is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready) return;
        if (u.LastChecked is { } at && DateTime.Now - at < TimeSpan.FromHours(24)) return;
        if (u.LastChecked is null && u.State == UpdateState.Idle) return; // the first check is still on its way
        CheckForUpdatesNow();
    }

    /// <summary>Saves the session, hands over to the installer (which reopens Vireo with the same tabs), and closes.</summary>
    internal void RestartToUpdate()
    {
        if (s_updater is null) return;
        SaveAnySession();
        if (!s_updater.Install(reopen: true, App.ProfileId))
        {
            ShowToast("The update could not start", "It will be tried again when Vireo closes.", isError: true);
            return;
        }
        s_installing = true;
        Application.Current.Shutdown();
    }

    private static bool s_installing;

    /// <summary>Starts Vireo again (for a new look): the session is saved, this one lets go of its place, the new one opens the tabs.</summary>
    internal void RestartForLook()
    {
        SaveAnySession();
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            App.Instance?.Dispose(); // the new one must be the first Vireo of this profile
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (App.ProfileId.Length > 0) { start.ArgumentList.Add("--profile"); start.ArgumentList.Add(App.ProfileId); }
            Process.Start(start);
            Application.Current.Shutdown();
        }
        catch (Exception e) { ShowToast("Vireo could not start again", e.Message, isError: true); }
    }

    /// <summary>
    /// Vireo is closing: a downloaded update installs now, quietly, ready for next time. Not while another Vireo (another profile)
    /// is still open, since installing would close it; the update then waits for the next time.
    /// </summary>
    internal static void InstallUpdateOnExit()
    {
        if (s_installing || s_updater is not { State: UpdateState.Ready } u || s_settings is not { AutoUpdate: true }) return;
        try
        {
            var me = Environment.ProcessId;
            var exe = Environment.ProcessPath;
            var others = Process.GetProcessesByName("Vireo").Count(p => p.Id != me && SameExe(p, exe));
            if (others > 0) return;
        }
        catch { return; }
        s_installing = u.Install(reopen: false);
    }

    private static bool SameExe(Process p, string? exe)
    {
        try { return exe is null || string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
        catch { return true; } // cannot tell: assume it is ours, and do not install under it
    }

    /// <summary>For tests: puts the updater in a state (a made-up 9.9.0 with this version's notes), as if it came from GitHub.</summary>
    internal void ShowUpdateForTest(UpdateState state, int progress = 0)
    {
        if (s_updater is null)
        {
            s_updater = new Updater();
            s_updater.Changed += () => Dispatcher.BeginInvoke(ShowUpdateState);
        }
        var notes = ReleaseNotes.Bundled() ?? "- A test note";
        s_updater.SetForTest(state, new UpdateInfo(new Version(9, 9, 0), "v9.9.0", Updater.ReleasesPage, null, "VireoSetup.exe", 55_000_000, null, notes), progress);
    }

    /// <summary>The menu's first line while an update is out ("Restart to update to 1.3.0"); null when there is none.</summary>
    internal string? UpdateMenuLine { get; private set; }

    internal string UpdateMenuWords => UpdateMenuLine ?? "";

    /// <summary>For tests: the menu's update item is showing.</summary>
    internal bool UpdateOffered => UpdateMenuLine is not null && _bar.Update;
}
