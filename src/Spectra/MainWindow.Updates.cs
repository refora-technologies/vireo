using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Spectra.Services;

namespace Spectra;

/// <summary>
/// Keeping Spectra current: a quiet check a minute after start and then daily, a background download, and the update installed
/// when Spectra closes (or at once with "Restart to update" in the menu, which brings the tabs back).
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
        if (SelfTesting && Environment.GetEnvironmentVariable("SPECTRA_UPDATE_FEED") is null) return;
        if (s_updater is not null) return;
        // Several profiles are several Spectras: only one of them checks and downloads, so they never fetch the same file twice.
        try
        {
            s_updateLock = new Mutex(initiallyOwned: true, @"Local\Spectra.Updater", out var mine);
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
        foreach (var w in s_windows.ToList())
        {
            w.UpdateDot.Visibility = waiting is null ? Visibility.Collapsed : Visibility.Visible;
            w.UpdateMenuItem.Visibility = waiting is null ? Visibility.Collapsed : Visibility.Visible;
            if (waiting is not null) w.UpdateMenuText.Text = ready is not null ? $"Restart to update to {ready.Label}" : $"Spectra {waiting.Label} is out";
            w._updatesStatus?.Invoke();
        }
        if (ready is not null && !s_toldReady)
        {
            s_toldReady = true;
            var front = LastActive ?? this;
            front.ShowToast($"Spectra {ready.Label} is ready", "", null, actions: [("Restart now", front.RestartToUpdate)]);
        }
    }

    private void OnMenuUpdate(object sender, RoutedEventArgs e)
    {
        MenuPopup.IsOpen = false;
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

    /// <summary>Saves the session, hands over to the installer (which reopens Spectra with the same tabs), and closes.</summary>
    internal void RestartToUpdate()
    {
        if (s_updater is null) return;
        SaveAnySession();
        if (!s_updater.Install(reopen: true, App.ProfileId))
        {
            ShowToast("The update could not start", "It will be tried again when Spectra closes.", isError: true);
            return;
        }
        s_installing = true;
        Application.Current.Shutdown();
    }

    private static bool s_installing;

    /// <summary>Starts Spectra again (for a new look): the session is saved, this one lets go of its place, the new one opens the tabs.</summary>
    internal void RestartForLook()
    {
        SaveAnySession();
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            App.Instance?.Dispose(); // the new one must be the first Spectra of this profile
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (App.ProfileId.Length > 0) { start.ArgumentList.Add("--profile"); start.ArgumentList.Add(App.ProfileId); }
            Process.Start(start);
            Application.Current.Shutdown();
        }
        catch (Exception e) { ShowToast("Spectra could not start again", e.Message, isError: true); }
    }

    /// <summary>
    /// Spectra is closing: a downloaded update installs now, quietly, ready for next time. Not while another Spectra (another profile)
    /// is still open, since installing would close it; the update then waits for the next time.
    /// </summary>
    internal static void InstallUpdateOnExit()
    {
        if (s_installing || s_updater is not { State: UpdateState.Ready } u || s_settings is not { AutoUpdate: true }) return;
        try
        {
            var me = Environment.ProcessId;
            var exe = Environment.ProcessPath;
            var others = Process.GetProcessesByName("Spectra").Count(p => p.Id != me && SameExe(p, exe));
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

    // ---- Settings > About: Spectra's own card ----

    private Action? _updatesStatus;

    /// <summary>
    /// Spectra itself: its version, what the updater is doing, one button; when a new version is out its notes sit under it
    /// (from the release, drawn here: headings, points, bold and code), folded to a few lines with "All notes".
    /// </summary>
    private UIElement UpdatesRow()
    {
        var title = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var sub = UiKit.Muted("", 12);
        sub.Margin = new Thickness(0, 2, 0, 0);
        var button = new Button { Height = 36, Padding = new Thickness(14, 0, 14, 0), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var mark = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Surface3"), Child = new Image { Source = (System.Windows.Media.ImageSource)FindResource("AppMark"), Width = 22, Height = 22 } };
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 14, 0) };
        words.Children.Add(title);
        words.Children.Add(sub);
        var head = new Grid { Margin = new Thickness(14, 12, 12, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(mark);
        Grid.SetColumn(words, 1);
        head.Children.Add(words);
        Grid.SetColumn(button, 2);
        head.Children.Add(button);
        // The download's progress: a thin line under the row.
        var done = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
        var rest = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var meter = new Grid { Height = 3, Margin = new Thickness(16, 0, 16, 14), Visibility = Visibility.Collapsed };
        meter.ColumnDefinitions.Add(done);
        meter.ColumnDefinitions.Add(rest);
        meter.Children.Add(new Border { Background = UiKit.Brush("Surface3"), CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0) });
        Grid.SetColumnSpan(meter.Children[0], 2);
        meter.Children.Add(new Border { Background = UiKit.Brush("AccentFill"), CornerRadius = new CornerRadius(1.5) });
        // The notes, folded until "All notes".
        var notesBody = new StackPanel();
        var fold = new Border { Child = notesBody, MaxHeight = 150, ClipToBounds = true };
        var all = new TextBlock { Text = "All notes", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = UiKit.Brush("Accent"), Cursor = System.Windows.Input.Cursors.Hand, Margin = new Thickness(0, 10, 0, 0) };
        all.MouseLeftButtonUp += (_, _) =>
        {
            var open = !double.IsPositiveInfinity(fold.MaxHeight);
            fold.MaxHeight = open ? double.PositiveInfinity : 150;
            all.Text = open ? "Fewer notes" : "All notes";
        };
        var notes = new StackPanel { Margin = new Thickness(16, 0, 16, 14), Visibility = Visibility.Collapsed };
        notes.Children.Add(new Border { Height = 1, Background = UiKit.Brush("Line"), Margin = new Thickness(-16, 0, -16, 4) });
        notes.Children.Add(fold);
        notes.Children.Add(all);
        string? shownNotes = null;

        void Show()
        {
            var u = s_updater;
            var current = Updater.Label(Updater.Current);
            var latest = u?.Latest;
            var primary = false;
            (string t, string sb, string action) = u?.State switch
            {
                null or UpdateState.Idle => ($"Spectra {current}", "Checked automatically, once a day", "Check now"),
                UpdateState.Checking => ($"Spectra {current}", "Checking…", "Check now"),
                UpdateState.UpToDate => ($"Spectra {current}", $"Up to date{(u.LastChecked is { } at ? $" · checked {(at.Date == DateTime.Today ? "today" : at.ToString("d MMM"))} at {at:HH:mm}" : "")}", "Check now"),
                UpdateState.Available => ($"Spectra {latest?.Label} is out", $"You have {current}{(latest?.InstallerSize > 0 ? $" · {Format.Bytes(latest.InstallerSize)}" : "")}{(u.Error is { } e ? $" · {e}" : "")}", "Download"),
                UpdateState.Downloading => ($"Downloading {latest?.Label}", $"{u.Progress}% · checked against its published checksum", "Download"),
                UpdateState.Ready => ($"Spectra {latest?.Label} is ready", "Installs when you close Spectra, or now (your tabs come back)", "Restart to update"),
                _ => ($"Spectra {current}", u.Error ?? "Could not check", "Try again"),
            };
            primary = u?.State is UpdateState.Available or UpdateState.Ready;
            title.Text = t;
            sub.Text = sb;
            button.Content = action;
            button.Style = (Style)FindResource(primary ? "PrimaryButton" : "SecondaryButton");
            button.Visibility = u?.State == UpdateState.Downloading ? Visibility.Collapsed : Visibility.Visible;
            button.IsEnabled = u?.State is not UpdateState.Checking;
            meter.Visibility = u?.State == UpdateState.Downloading ? Visibility.Visible : Visibility.Collapsed;
            done.Width = new GridLength(Math.Clamp(u?.Progress ?? 0, 0, 100), GridUnitType.Star);
            rest.Width = new GridLength(100 - Math.Clamp(u?.Progress ?? 0, 0, 100), GridUnitType.Star);
            var withNotes = u?.State is UpdateState.Available or UpdateState.Downloading or UpdateState.Ready && latest is { Notes.Length: > 0 };
            notes.Visibility = withNotes ? Visibility.Visible : Visibility.Collapsed;
            if (withNotes && latest!.Notes != shownNotes)
            {
                shownNotes = latest.Notes;
                FillNotes(notesBody, ReleaseNotes.Parse(latest.Notes));
            }
        }
        button.Click += (_, _) =>
        {
            if (s_updater is { State: UpdateState.Ready }) { RestartToUpdate(); return; }
            if (s_updater is { State: UpdateState.Available }) { _ = s_updater.RunAsync(download: true); return; }
            CheckForUpdatesNow();
        };
        _updatesStatus = Show;
        Show();
        var card = new StackPanel();
        card.Children.Add(head);
        card.Children.Add(meter);
        card.Children.Add(notes);
        return card;
    }

    /// <summary>Release notes drawn as Spectra's own text: headings, points (with bold and code), paragraphs.</summary>
    internal void FillNotes(Panel into, IEnumerable<ReleaseNotes.Block> blocks)
    {
        into.Children.Clear();
        foreach (var b in blocks)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19 };
            foreach (var span in b.Spans)
            {
                var run = new System.Windows.Documents.Run(span.Text);
                if (span.Bold || b.Kind == ReleaseNotes.Kind.Heading) run.FontWeight = FontWeights.SemiBold;
                if (span.Code) { run.FontFamily = UiKit.Mono; run.FontSize = 12; }
                text.Inlines.Add(run);
            }
            if (b.Kind == ReleaseNotes.Kind.Heading) { text.Margin = new Thickness(0, 12, 0, 2); into.Children.Add(text); continue; }
            if (b.Kind == ReleaseNotes.Kind.Paragraph) { text.Margin = new Thickness(0, 6, 0, 0); text.Foreground = UiKit.Brush("Text2"); into.Children.Add(text); continue; }
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
            var dot = new TextBlock { Text = "•", Width = 14, FontSize = 13, LineHeight = 19, Foreground = UiKit.Brush("Text3") };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            row.Children.Add(text);
            into.Children.Add(row);
        }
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
        s_updater.SetForTest(state, new UpdateInfo(new Version(9, 9, 0), "v9.9.0", Updater.ReleasesPage, null, "SpectraSetup.exe", 55_000_000, null, notes), progress);
    }

    internal string UpdateMenuWords => UpdateMenuText.Text;

    /// <summary>For tests: the menu's update item is showing.</summary>
    internal bool UpdateOffered => UpdateMenuItem.Visibility == Visibility.Visible && UpdateDot.Visibility == Visibility.Visible;
}
