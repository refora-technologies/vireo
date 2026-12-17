using System.IO;
using System.Windows;
using System.Windows.Threading;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The downloader on its own. When the last window closes while downloads run, the browser can go away entirely (its
/// windows and the page engine with all its processes) while the download engine carries on in this same process, with an
/// icon in the notification area that shows how they are going. Opening Vireo again brings the browser back in this process,
/// so the downloads never stop; when they are all done, Vireo says so and exits.
///
/// Someone who chose Vireo as their download manager keeps that icon all the time (like other download managers): the
/// downloader starts with Windows if they want ("Vireo.exe --downloads"), stays when the browser closes, offers links they
/// copy, and says when a download is finished, through Windows' own notifications, never over their work.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Two icons by the clock (his pick, 2026-12-14): Apps (s_tray: brings back what was put away, else Apps; the menu) and
    /// Downloads (s_dlTray: while downloads run or wait, always for a download manager and while only the downloader runs;
    /// an arrow whose ring fills with their progress, and how many). Each has a lasting identity, so Windows remembers where
    /// the person put it (none in self-tests: that is kept by Windows, outside the test's folder).
    /// </summary>
    private static TrayIcon? s_tray;
    private static TrayIcon? s_dlTray;
    private static readonly Guid AppsTrayId = new("2fc3dc36-bdc6-49c1-8adc-693f5fc759e9");
    private static readonly Guid DownloadsTrayId = new("104f5965-b0f7-4878-b70f-2f986464375e");
    private static string s_dlMarkKey = "";
    private static double? s_dlProgress;
    private static int s_dlCount;
    /// <summary>The icon that speaks for downloads: Downloads when it is there, else Apps.</summary>
    private static TrayIcon? DlTray => s_dlTray ?? s_tray;
    private static TrayDownloadsWindow? s_trayWindow;
    private static DispatcherTimer? s_trayTimer;
    private static ClipboardWatch? s_clipboard;
    private static bool s_keepDownloading;
    private static bool s_background;
    /// <summary>"Quit" from the notification area while the browser is open: everything closes, the downloader too.</summary>
    private static bool s_quitting;
    private static DateTime? s_idleSince;
    private static readonly HashSet<string> s_offered = new(StringComparer.Ordinal);
    private static readonly Dictionary<DownloadItem, DownloadState> s_trayStates = [];

    /// <summary>Only the downloader is running (no browser windows).</summary>
    internal static bool InBackground => s_background;
    /// <summary>Windows is shutting down or signing out: close without asking, and without staying in the background.</summary>
    internal static bool EndingSession { get; set; }
    /// <summary>For tests: answers the closing question instead of a person.</summary>
    internal static Func<CloseChoice>? AnswerCloseQuestion;
    /// <summary>For tests: how long after the last download finishes Vireo exits by itself.</summary>
    internal static TimeSpan ExitWhenDoneAfter = TimeSpan.FromSeconds(60);

    /// <summary>The person uses Vireo as their download manager: the downloader stays in the notification area.</summary>
    private static bool Resident => SettingsNow is { DownloadManager: true };

    /// <summary>Vireo stays in the notification area when nothing else is open: a download manager, or "When you close the browser" is not "Quit".</summary>
    private static bool StaysInTray => Resident || CloseRules.ToTray(SettingsNow.CloseAction);

    /// <summary>
    /// The last window is closing while downloads run: keep them going in the background, stop them, or stay open.
    /// False means "do not close".
    /// </summary>
    private bool DecideClosingWithDownloads()
    {
        if (_private || IsApp || EndingSession || s_quitting || s_windows.Count > 1 || s_apps.Count > 0 || s_keepDownloading) return true;
        // The last browser window is closing and Vireo stays by the clock ("Free memory" or "Keep running"): the program must
        // not end with the window (WPF would, by default, as its last window closes).
        if ((StaysInTray || Controls.PrismWidget.IsShowing || Controls.PrismWidget.HiddenByClickJustNow) && (!SelfTesting || SelfTestClosesForReal)) App.EndWhen = ShutdownMode.OnExplicitShutdown; // with an app window open, downloads go on there
        // A download manager stays, downloads or not: no question.
        if (Resident) { KeepDownloaderAfterClosing(); return true; }
        var running = Downloads.Items.Count(i => i.State is DownloadState.Downloading or DownloadState.Queued);
        if (running == 0) return true;
        var choice = _settings.CloseWithDownloads switch
        {
            "background" => CloseChoice.Background,
            "stop" => CloseChoice.Stop,
            _ => Ask(running),
        };
        if (choice == CloseChoice.Cancel) return false;
        if (choice == CloseChoice.Background) KeepDownloaderAfterClosing();
        return true;

        CloseChoice Ask(int count)
        {
            if (AnswerCloseQuestion is { } answer) return answer();
            var dialog = new CloseDownloadsDialog(DialogOwner, count);
            dialog.ShowDialog();
            if (dialog.Remember && dialog.Choice != CloseChoice.Cancel)
            {
                _settings.CloseWithDownloads = dialog.Choice == CloseChoice.Background ? "background" : "stop";
                _settings.Commit();
            }
            return dialog.Choice;
        }
    }

    private static void KeepDownloaderAfterClosing()
    {
        s_keepDownloading = true;
        App.EndWhen = ShutdownMode.OnExplicitShutdown;
    }

    /// <summary>
    /// "Vireo.exe --downloads": only the downloader, no browser and no page engine at all. From the Start menu it shows its
    /// window; at Windows start (--quiet) it just takes its place in the notification area.
    /// </summary>
    internal static void StartDownloaderOnly(bool quiet)
    {
        App.EndWhen = ShutdownMode.OnExplicitShutdown;
        var folder = Core.ProfileContext.Default.Folder;
        Directory.CreateDirectory(folder);
        var settings = SettingsNow;
        if (Environment.ProcessPath is { } exe) AutoStart.Refresh(exe, "");
        EnterBackground(SharedDownloads(Core.ProfileContext.Default), announce: false);
        // Every other profile with downloads on its list too: one stopped when Vireo closed is offered again in the same note.
        foreach (var p in Profiles.All().Where(p => p.Id.Length > 0))
        {
            try
            {
                var records = Path.Combine(Core.ProfileContext.FolderFor(p.Id), "downloads");
                if (Directory.Exists(records) && Directory.EnumerateFiles(records, "*.json").Any()) SharedDownloads(Core.ProfileContext.Get(p.Id));
            }
            catch (IOException) { /* that profile's list stays for when it opens */ }
        }
        if (!quiet) ShowStudio(); // the Start menu's Vireo Downloads: its window
    }

    /// <summary>A profile's download engine: its own list and folder, shared by its windows and the downloader (made once).</summary>
    private static DownloadEngine SharedDownloads(Core.ProfileContext profile)
    {
        if (profile.Downloads is { } running) return running;
        var settings = profile.Settings;
        var engine = new DownloadEngine(Path.Combine(profile.Folder, "downloads"), OptionsFrom(settings));
        // Settings changed in any window apply to downloads at once (and stop applying once this engine is gone).
        settings.Changed += () => { if (profile.Downloads == engine) ApplyOptions(engine.Options, settings); };
        profile.Downloads = engine;
        HookStudio();
        // The Downloads window may open by itself as a download starts (Settings > Downloads).
        engine.ItemAdded += item => MaybeOpenStudioFor(item, added: true);
        engine.ItemChanged += item => MaybeOpenStudioFor(item, added: false);
        if (profile.IsDefault) Schedule.Use(engine, settings); // a "start at" time chosen earlier is kept
        else Schedule.Include(profile.Id, engine); // a scheduled start starts this profile's paused downloads too
        return engine;
    }

    private static DownloadOptions OptionsFrom(Settings s)
    {
        var options = new DownloadOptions();
        ApplyOptions(options, s);
        return options;
    }

    private static void ApplyOptions(DownloadOptions o, Settings s)
    {
        o.AutoConnections = s.DownloadConnections == 0;
        o.Connections = s.DownloadConnections == 0 ? Settings.AutoConnectionsUpTo : s.DownloadConnections;
        o.MaxActive = s.MaxActiveDownloads;
        o.SpeedLimitKBps = s.SpeedLimitKBps;
        o.Folder = s.DownloadFolder;
        o.SortByType = s.SortByType;
        o.TorrentShare = ShareFrom(s.TorrentShare);
        TorrentHost.Port = Math.Clamp(s.TorrentPort, 0, 65535);
        TorrentHost.Enabled = s.Torrents;
        ClipboardWatch.Magnets = s.Torrents;
        TorrentHost.UploadKBps = Math.Max(0, s.TorrentUploadKBps);
        TorrentHost.NotOnMetered = s.TorrentNotOnMetered;
    }

    internal static ShareRule ShareFrom(string value) => value switch
    {
        "two" => ShareRule.UntilTwo,
        "hours" or "hour" => ShareRule.TwoHours,
        "none" => ShareRule.None,
        _ => ShareRule.UntilEven,
    };

    /// <summary>The last window has closed and the downloads go on: only the downloader stays, in the notification area.</summary>
    private static void EnterBackground(DownloadEngine engine, bool announce = true)
    {
        // By the clock, Vireo lives on with no window at all: closing Apps (the last window, maybe) must not end it. Unless
        // Vireo is already ending (Windows shutting down, Quit): then there is nothing to stay for.
        try { App.EndWhen = ShutdownMode.OnExplicitShutdown; }
        catch (InvalidOperationException) { return; }
        s_keepDownloading = false;
        s_background = true;
        // The page engine goes with the windows (unless the Apps popup still uses it); a browser opened again starts a new one.
        DropEngineIfUnused();
        s_idleSince = null;
        EnsureTray(engine);
        UpdateTray(engine);
        var running = engine.Items.Any(i => i.IsActive);
        if (announce && running) DlTray!.Balloon("Vireo keeps downloading", "The browser is closed. Click the Downloads icon here to see them.");
        else if (announce && Resident && SettingsNow is { TrayHintShown: false } s)
        {
            // Said once: where the downloader went.
            s.TrayHintShown = true;
            s.Commit();
            DlTray!.Balloon("Vireo Downloads is here", "It stays in the notification area for your downloads. Click the icon to see them.");
        }
        // Give the memory back: the windows, the pages and their engine are gone.
        _ = Task.Delay(TimeSpan.FromSeconds(4)).ContinueWith(_ =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Native.TrimWorkingSet();
        }, TaskScheduler.Default);
    }

    /// <summary>The icon in the notification area, with its timer and (when chosen) the clipboard watch.</summary>
    private static void EnsureTray(DownloadEngine engine)
    {
        if (s_tray is null)
        {
            s_tray = new TrayIcon("Vireo", TrayMarks.Apps, SelfTesting ? null : AppsTrayId);
            // A click brings back what was put away (mini mode, the tray), else the downloads; a right-click opens the menu.
            // (After the click's message is handled: the menu runs a loop of its own.)
            s_tray.Clicked += () => Application.Current.Dispatcher.BeginInvoke(OnTrayClicked);
            s_tray.RightClicked += () => Application.Current.Dispatcher.BeginInvoke(ShowTrayMenu);
            KeepNewTrayIconInView(AppsTrayId);
            s_trayStates.Clear();
            foreach (var i in engine.Items) s_trayStates[i] = i.State;
            s_trayTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1.5) };
            s_trayTimer.Tick += (_, _) => { if (Core.ProfileContext.Default.Downloads is { } e) UpdateTray(e); };
            s_trayTimer.Start();
        }
        UpdateClipboardWatch();
    }

    /// <summary>Called when the download-manager choices change: the icon and the clipboard watch follow them.</summary>
    internal static void ApplyDownloadManagerChoices()
    {
        if (Core.ProfileContext.Default.Downloads is not { } engine) return;
        if (Resident || s_background || SettingsNow is { WatchClipboard: true }) EnsureTray(engine);
        else if (s_tray is not null) LeaveTray();
        UpdateClipboardWatch();
    }

    private static void UpdateClipboardWatch()
    {
        var want = s_tray is not null && SettingsNow is { WatchClipboard: true };
        if (want && s_clipboard is null)
        {
            s_clipboard = new ClipboardWatch();
            s_clipboard.LinkCopied += OfferCopiedLink;
        }
        else if (!want && s_clipboard is not null)
        {
            s_clipboard.Dispose();
            s_clipboard = null;
        }
    }

    /// <summary>
    /// A link to a file was copied in another program: "Download this?" as a Windows notification (it is the person's own
    /// action, so a notification is welcome; nothing ever pops up over their window). Each link is offered once.
    /// </summary>
    private static void OfferCopiedLink(Uri link)
    {
        if (s_tray is null || Core.ProfileContext.Default.Downloads is not { } engine) return;
        if (link.Scheme == "magnet")
        {
            var magnet = link.OriginalString;
            if (!s_offered.Add(magnet)) return;
            DlTray!.Balloon("Download this torrent?", $"{AddLinksSheet.MagnetName(magnet) ?? "A magnet link"}. Click to choose its files in Vireo Downloads.", () => OpenTorrentFromOutside(magnet));
            return;
        }
        var url = FileHosts.DirectAddress(link) ?? link.ToString();
        if (!s_offered.Add(url)) return;
        if (engine.Items.Any(i => i.Url == url && i.State == DownloadState.Downloading)) return;
        var name = FileNaming.FromUrl(link.ToString());
        DlTray!.Balloon("Download this?", $"{name} from {link.Host}. Click to download it with Vireo.", () =>
        {
            var item = engine.Add(new DownloadRequest(url), out var continued);
            UpdateTray(engine); // the Downloads icon appears at once
            DlTray?.Balloon(continued ? "Carrying on" : "Downloading", continued ? $"{item.FileName} carries on from where it stopped." : $"{name} is downloading. Click the Downloads icon to see it.");
        });
    }

    /// <summary>The tooltip, the "done" messages, and leaving once there is nothing left to do.</summary>
    private static void UpdateTray(DownloadEngine engine)
    {
        if (s_tray is null) return;
        NotifyFinished(engine);
        var items = engine.Items.Where(i => i.Parent is null).ToList();
        var active = items.Where(i => i.State is DownloadState.Downloading or DownloadState.Queued).ToList();
        var paused = items.Count(i => i.State == DownloadState.Paused);
        UpdateDownloadsIcon(active, paused > 0);
        var tray = DlTray!;
        if (active.Count > 0)
        {
            s_idleSince = null;
            var total = active.Sum(i => Math.Max(0, i.Total));
            var done = active.Sum(i => i.Downloaded);
            var pct = total > 0 ? $" · {done * 100 / total}%" : "";
            var speed = active.Sum(i => i.Speed);
            tray.Tip = $"Vireo: {active.Count} downloading{pct}{(speed > 0 ? $" · {Format.Speed(speed)}" : "")}";
            if (tray != s_tray) UpdateTrayTip();
            return;
        }
        if (paused > 0) { tray.Tip = $"Vireo: {paused} paused"; s_idleSince = null; if (tray != s_tray) UpdateTrayTip(); return; }
        // A finished torrent still sharing is work too: Vireo stays until its sharing ends (by its rule, or Stop sharing).
        var sharing = items.Count(i => i.Torrent is { Sharing: true });
        if (sharing > 0) { tray.Tip = sharing == 1 ? "Vireo: sharing a torrent" : $"Vireo: sharing {sharing} torrents"; s_idleSince = null; return; }
        if (StaysInTray || !s_background)
        {
            // A download manager waits for the next download; with the browser open its windows say what finished. With
            // only the icon left, the icon itself says so.
            if (s_background && items.Any(i => i.State is DownloadState.Completed or DownloadState.Failed)) tray.Tip = "Vireo: downloads finished";
            else { if (tray != s_tray) tray.Tip = "Vireo Downloads"; UpdateTrayTip(); }
            s_idleSince = null;
            return;
        }
        if (s_idleSince is null)
        {
            s_idleSince = DateTime.Now;
            var failed = items.Count(i => i.State == DownloadState.Failed);
            tray.Tip = "Vireo: downloads finished";
            tray.Balloon(failed > 0 ? "Downloads finished, some with problems" : "Downloads finished",
                failed > 0 ? $"{failed} could not be finished. Open Vireo to retry." : "Everything is saved. Vireo closes in a minute.");
            return;
        }
        // Nothing left to do for a while, and nobody looking: Vireo ends, giving everything back.
        if (DateTime.Now - s_idleSince > ExitWhenDoneAfter && s_trayWindow is not { IsVisible: true } && s_studio is null) QuitFromBackground();
    }

    /// <summary>
    /// A download manager says when each download is finished, with a click to show it in its folder. While a browser
    /// window is in front, the window's own notice does that instead.
    /// </summary>
    private static void NotifyFinished(DownloadEngine engine)
    {
        foreach (var item in engine.Items.Where(i => i.Parent is null))
        {
            var before = s_trayStates.TryGetValue(item, out var b) ? b : DownloadState.Queued;
            s_trayStates[item] = item.State;
            if (before == item.State || !Resident || DlTray is not { } tray) continue;
            if (!s_background && LastActive is { IsForeground: true }) continue;
            if (item.State == DownloadState.Completed)
                tray.Balloon("Download complete", $"{item.FileName}. Click to show it in its folder.", () => Format.ShowInFolder(item.FinalPath));
            else if (item.State == DownloadState.Failed)
                tray.Balloon("Download failed", $"{(item.FileName.Length > 0 ? item.FileName : item.Url)}: {item.Error}", ShowTrayWindow);
        }
    }

    /// <summary>The Apps icon's click: the browser (or Apps) put away comes back; otherwise Apps (the downloads, when Downloads has no icon of its own).</summary>
    private static void OnTrayClicked()
    {
        if (Parked || s_hiddenApps.Count > 0) { RestoreFromTray(); return; }
        if (s_dlTray is null) ShowTrayWindow();
        else Controls.PrismWidget.ShowWidget();
    }

    /// <summary>
    /// The Downloads icon: there while downloads run or wait, for a download manager, and while only the downloader runs.
    /// Its mark is drawn again only when what it shows changes (the ring moves in 2.5% steps).
    /// </summary>
    private static void UpdateDownloadsIcon(List<DownloadItem> active, bool paused)
    {
        var want = s_tray is not null && (s_background || Resident || active.Count > 0 || paused);
        if (!want)
        {
            if (s_dlTray is { } gone) { s_dlTray = null; gone.Dispose(); s_dlMarkKey = ""; }
            return;
        }
        double? progress = null;
        if (active.Count > 0)
        {
            var total = active.Sum(i => Math.Max(0, i.Total));
            progress = total > 0 ? Math.Clamp((double)active.Sum(i => i.Downloaded) / total, 0, 1) : 0;
        }
        var key = $"{(progress is { } p ? Math.Round(p * 40) : -1)}:{active.Count}";
        s_dlProgress = progress;
        s_dlCount = active.Count;
        if (s_dlTray is null)
        {
            s_dlMarkKey = key;
            s_dlTray = new TrayIcon("Vireo Downloads", px => TrayMarks.Downloads(px, s_dlProgress, s_dlCount), SelfTesting ? null : DownloadsTrayId);
            s_dlTray.Clicked += () => Application.Current.Dispatcher.BeginInvoke(ShowTrayWindow);
            s_dlTray.RightClicked += () => Application.Current.Dispatcher.BeginInvoke(ShowDownloadsTrayMenu);
            AskToKeepTrayIcons();
            KeepNewTrayIconInView(DownloadsTrayId);
            return;
        }
        if (key == s_dlMarkKey) return;
        s_dlMarkKey = key;
        s_dlTray.Redraw();
    }

    /// <summary>The Downloads icon's menu: the window, pause or carry on with everything, the browser, quit.</summary>
    /// <summary>For tests: the Downloads icon's menu, as it would show now (without showing it).</summary>
    internal static IReadOnlyList<string> DownloadsMenuForTest =>
        Core.ProfileContext.Default.Downloads is { } e ? DownloadsMenu(e).Where(i => i is not null).Select(i => i!.Value.Text).ToList() : [];

    private static void ShowDownloadsTrayMenu()
    {
        if (s_dlTray is not { } tray || Core.ProfileContext.Default.Downloads is not { } engine) return;
        tray.ShowMenu(DownloadsMenu(engine), firstIsDefault: false);
    }

    private static List<(string Text, Action Do)?> DownloadsMenu(DownloadEngine engine)
    {
        var running = engine.Items.Where(i => i.Parent is null && i.State is DownloadState.Downloading or DownloadState.Queued).ToList();
        var waiting = engine.Items.Where(i => i.Parent is null && i.State == DownloadState.Paused).ToList();
        // As in the prototype: the browser, the window, adding links; pause or resume everything, or start the paused ones
        // tonight; Settings; quit.
        var items = new List<(string Text, Action Do)?>
        {
            ("Open the browser", OpenBrowserFromTray),
            ("Downloads window\tCtrl+Shift+J", () => ShowStudio()),
            ("Add links...", () => ShowStudio().OpenAddLinks(DownloadActions.LinkOnClipboard() ?? "")),
            null,
        };
        if (running.Count > 0) items.Add(($"Pause all ({running.Count})", () => { foreach (var i in running) engine.Pause(i); UpdateTray(engine); }));
        else if (waiting.Count > 0) items.Add(("Resume all", () => { foreach (var i in waiting) engine.Resume(i); UpdateTray(engine); }));
        if (waiting.Count > 0 && Schedule.At is null) items.Add(("Start paused downloads tonight", () => Schedule.Set(Schedule.Next(1))));
        if (items[^1] is not null) items.Add(null);
        items.Add(("Download settings", OpenDownloadSettings));
        if (KeepInViewItem(DownloadsTrayId) is { } keep) items.Add(keep);
        items.Add(("Quit Vireo", QuitAll));
        return items;
    }

    /// <summary>
    /// Windows puts new icons in the overflow (the ^ by the clock). Vireo asks once, by a notification, whether to keep its
    /// icons in view; only a click on it changes anything, never silently, and never in a self-test (that is Windows' own
    /// list, outside the test's folder). Windows 11 keeps the choice per icon under NotifyIconSettings (IsPromoted).
    /// </summary>
    private static void AskToKeepTrayIcons()
    {
        if (SelfTesting || SettingsNow is not { TrayKeepAsked: false, TrayKeepInView: false } s || s_dlTray is not { } tray) return;
        s.TrayKeepAsked = true;
        s.Commit();
        tray.Balloon("Keep Vireo's icons by the clock?", "Click here to keep Downloads and Apps in view, next to the clock.", KeepTrayIconsInView);
    }

    /// <summary>The words of the tray menus' "keep in view" line; shown only while that icon is in the ^ on Windows 11.</summary>
    private const string KeepInViewLabel = "Keep next to the clock";

    private static readonly Guid[] OwnTrayIds = [AppsTrayId, DownloadsTrayId];

    /// <summary>The menu line for this icon, or none (next to the clock already, not listed by Windows, or a self-test).</summary>
    private static (string Text, Action Do)? KeepInViewItem(Guid id) =>
        !SelfTesting && TrayPromotion.IsShown(Environment.ProcessPath, id) == false ? (KeepInViewLabel, KeepTrayIconsInView) : null;

    /// <summary>
    /// The person chose it (the notification or a tray menu): both icons go next to the clock now, and an icon Windows has
    /// not listed yet follows once it has been shown (<see cref="KeepNewTrayIconInView"/>).
    /// </summary>
    private static void KeepTrayIconsInView()
    {
        if (SelfTesting || SettingsNow is not { } s) return;
        s.TrayKeepInView = true;
        s.TrayKeepAsked = true;
        foreach (var id in TrayPromotion.Promote(Environment.ProcessPath, OwnTrayIds))
            if (!s.TrayPromoted.Contains(id.ToString())) s.TrayPromoted.Add(id.ToString());
        s.Commit();
    }

    /// <summary>
    /// After an icon is added: when the person chose to keep the icons in view and this one was never put there, it goes
    /// next to the clock. Windows lists an icon a moment after it appears, so this waits a little and tries a few times.
    /// Each icon only once, so one moved back into the ^ in Windows' settings stays there.
    /// </summary>
    private static void KeepNewTrayIconInView(Guid id)
    {
        if (SelfTesting || SettingsNow is not { TrayKeepInView: true } s || s.TrayPromoted.Contains(id.ToString())) return;
        var tries = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            if (TrayPromotion.Promote(Environment.ProcessPath, [id]).Contains(id))
            {
                timer.Stop();
                if (SettingsNow is { } now && !now.TrayPromoted.Contains(id.ToString())) { now.TrayPromoted.Add(id.ToString()); now.Commit(); }
            }
            else if (++tries >= 5) timer.Stop();
        };
        timer.Start();
    }

    /// <summary>The tooltip when nothing is downloading: "Vireo", and what is playing.</summary>
    private static void UpdateTrayTip()
    {
        if (s_tray is null) return;
        var now = NowPlaying();
        s_tray.Tip = CloseRules.Tip(now is { Playing: true } p ? p.Tab.DisplayTitle : null, now?.Tab.IsMuted == true);
        // Checked often only while something changes by the second (downloads, something playing); calmly otherwise.
        if (s_trayTimer is { } t) t.Interval = TimeSpan.FromSeconds(now is not null || (Core.ProfileContext.Default.Downloads?.Items.Any(i => i.IsActive) ?? false) ? 1.5 : 6);
    }

    private static void ShowTrayWindow()
    {
        if (Core.ProfileContext.Default.Downloads is not { } engine) return;
        if (s_trayWindow is null)
        {
            s_trayWindow = new TrayDownloadsWindow(engine);
            s_trayWindow.OpenBrowserRequested += () =>
            {
                s_trayWindow?.Hide();
                if (s_background) OpenBrowserFromBackground(null);
                else if (LastActive is { } w) w.BringForward();
            };
            s_trayWindow.QuitRequested += () =>
            {
                if (s_background) QuitFromBackground();
                else { s_quitting = true; s_trayWindow?.Hide(); SaveAllSessions(); foreach (var w in EveryWindow) w.Close(); }
            };
            s_trayWindow.AppsRequested += () => { s_trayWindow?.Hide(); Controls.PrismWidget.ShowWidget(); };
            s_trayWindow.WindowRequested += () => ShowStudio();
            s_trayWindow.SettingsRequested += OpenDownloadSettings;
            s_trayWindow.Dropped += data => ShowStudio().AcceptDrop(data);
            s_trayWindow.StartsWithWindows = () => AutoStart.IsOn("", AutoStartKey);
            s_trayWindow.SetStartsWithWindows = on => SetStartWithWindows(on);
        }
        s_trayWindow.ShowProfiles(ProfilesDownloading());
        if (s_trayWindow.IsVisible) s_trayWindow.Hide();
        else s_trayWindow.ShowNearTray(DlTray?.IconRect());
    }

    /// <summary>
    /// A new look or colours: the tray window is made again in them (its parts take their colours when made); if it was open,
    /// it opens again at once.
    /// </summary>
    internal static void TrayWindowLookChanged()
    {
        if (s_trayWindow is not { } old) return;
        var open = old.IsVisible;
        s_trayWindow = null;
        old.Close();
        if (open) ShowTrayWindow();
    }

    /// <summary>For tests: the tray window with every profile's downloads, shown off screen (it does not take the focus).</summary>
    internal static Controls.TrayDownloadsWindow? ShowTrayDownloadsForTest()
    {
        if (Core.ProfileContext.Default.Downloads is null) return null;
        if (s_trayWindow is null) { ShowTrayWindow(); s_trayWindow?.Hide(); }
        if (s_trayWindow is not { } tray) return null;
        tray.ShowProfiles(ProfilesDownloading());
        tray.ShowOffScreenForTest();
        return tray;
    }

    /// <summary>
    /// The profiles whose downloads the downloader by the clock shows: the first profile, and every other profile with
    /// downloads this run (each profile keeps its own list and folder).
    /// </summary>
    internal static List<(string Name, string Color, Downloads.DownloadEngine Engine)> ProfilesDownloading()
    {
        var list = new List<(string, string, Downloads.DownloadEngine)>();
        var all = Profiles.All();
        foreach (var p in all)
            if (Core.ProfileContext.Loaded.FirstOrDefault(c => c.Id == p.Id)?.Downloads is { } engine && (p.Id.Length == 0 || engine.Items.Count > 0))
                list.Add((p.Name, p.Color, engine));
        return list;
    }

    /// <summary>Brings this window in front (from the notification area, or a second start of Vireo).</summary>
    internal void BringForward() => OpenFromOutside("");

    private static void LeaveTray()
    {
        s_trayTimer?.Stop();
        s_trayTimer = null;
        s_clipboard?.Dispose();
        s_clipboard = null;
        s_tray?.Dispose();
        s_tray = null;
        s_dlTray?.Dispose();
        s_dlTray = null;
        s_dlMarkKey = "";
        if (s_trayWindow is { } w) { s_trayWindow = null; w.Close(); }
    }

    /// <summary>Back to the browser, in this process: the downloads keep running and show in its panel as before.</summary>
    internal static void OpenBrowserFromBackground(string? link, string? profile = null)
    {
        if (!InBackground) return;
        s_background = false;
        s_trayWindow?.Hide();
        // A download manager keeps its icon while the browser is open; otherwise it goes.
        if (!Resident && SettingsNow is not { WatchClipboard: true }) LeaveTray();
        App.EndWhen = ShutdownMode.OnLastWindowClose;
        var window = new MainWindow { Profile = Core.ProfileContext.Get(profile ?? LastProfileId) };
        window.Show();
        if (!string.IsNullOrWhiteSpace(link)) window.OpenFromOutside(link);
    }

    /// <summary>
    /// Vireo started again from outside (Start menu, taskbar, a link from another program): the browser comes forward, or
    /// opens (with the tabs you had) when it was closed while an app window or Apps kept Vireo running.
    /// </summary>
    internal static void OpenBrowserFromOutside(string link, string? profile = null)
    {
        // A link of one of your apps (Vireo as the default browser, a link clicked in another program) opens in that app.
        if (profile is null && OpenInApp(link)) return;
        // With two or more profiles: the site's rule, else the chooser (or the profile Settings says).
        if (profile is null && RouteLink(link, canAsk: s_windows.Count > 0 && !InBackground) is var (route, routed))
        {
            if (route == Core.LinkRoute.Ask) { (LastActive is { } a && s_windows.Contains(a) ? a : s_windows[^1]).AskProfileForLink(link); return; }
            profile = routed;
        }
        if (InBackground) { OpenBrowserFromBackground(link, profile); return; }
        // A profile asked for by name ("--profile work", its desktop shortcut): one of its windows; otherwise the window in front.
        var w = LastActive is { } last && s_windows.Contains(last) && (profile is null || last.Profile.Id == profile) ? last
            : s_windows.LastOrDefault(x => profile is null || x.Profile.Id == profile);
        if (w is null)
        {
            w = new MainWindow { Profile = Core.ProfileContext.Get(profile ?? LastProfileId) };
            w.Show();
        }
        w.OpenFromOutside(link);
    }

    /// <summary>
    /// "New window" or "New private window" from the taskbar while Vireo runs: a fresh window of the profile named (or the
    /// one used last), in front.
    /// </summary>
    internal static void NewWindowFromOutside(string? profile, bool inPrivate)
    {
        var id = profile ?? LastProfileId;
        if (Profiles.All().All(p => p.Id != id)) id = "";
        if (InBackground) OpenBrowserFromBackground(null, id);
        if (s_windows.LastOrDefault(w => w.Profile.Id == id) is { } from && (!InBackground || from.IsLoaded))
        {
            if (inPrivate) from.OpenPrivateWindow();
            else from.OpenWindow();
            return;
        }
        var win = new MainWindow { Profile = Core.ProfileContext.Get(id) };
        win.Show();
        if (inPrivate) _ = win.Ready.ContinueWith(_ => win.Dispatcher.BeginInvoke(win.OpenPrivateWindow), TaskScheduler.Default);
    }

    /// <summary>Ends the downloader: unfinished downloads are kept, and carry on the next time Vireo opens.</summary>
    internal static void QuitFromBackground()
    {
        s_background = false;
        LeaveTray();
        Core.ProfileContext.Default.Downloads?.Dispose();
        Core.ProfileContext.Default.Downloads = null;
        Application.Current.Shutdown();
    }

    /// <summary>"Vireo.exe --downloads" while Vireo already runs: its downloads come forward.</summary>
    internal static void ShowDownloadsFromOutside()
    {
        ShowStudio(); // the Start menu's Vireo Downloads, with or without the browser: the Downloads window
    }

    /// <summary>For tests: the page engine's processes for this profile.</summary>
    /// <summary>For tests: the pages an engine still holds (asked again later, also after its windows have closed).</summary>
    internal async Task<Func<Task<string>>> EnginePagesAsync()
    {
        if (Profile.Env is not { } running) return () => Task.FromResult("no engine");
        var env = await running;
        return async () =>
        {
            try
            {
                var infos = await env.GetProcessExtendedInfosAsync();
                return string.Join("; ", infos.Select(i => i.ProcessInfo.Kind + string.Concat(i.AssociatedFrameInfos.Select(f => " " + f.Source))));
            }
            catch (Exception e) { return e.GetType().Name; }
        };
    }
    internal async Task<List<int>> EngineProcessIdsAsync()
    {
        if (Profile.Env is not { } running) return [];
        var env = await running;
        return [.. env.GetProcessInfos().Select(p => p.ProcessId)];
    }

    /// <summary>For tests: the tray's downloads window, opened and closed without a click.</summary>
    internal static void ShowTrayWindowForTest()
    {
        if (Core.ProfileContext.Default.Downloads is null) return;
        if (s_trayWindow is null) { ShowTrayWindow(); s_trayWindow?.Hide(); }
        s_trayWindow?.ShowOffScreenForTest();
    }
    internal static void HideTrayWindowForTest() => s_trayWindow?.Hide();
    internal static Window? TrayWindowForTest => s_trayWindow;

    /// <summary>For tests: what the tray icon says now, and the last notification it showed.</summary>
    internal static string? TrayTip => DlTray?.Tip;
    internal static string? TrayLastBalloon => DlTray?.LastBalloon;
    internal static bool TrayShown => s_tray is not null;
    internal static bool ClipboardWatched => s_clipboard is not null;
    internal static void OfferCopiedLinkForTest(Uri link) => OfferCopiedLink(link);
    internal static void ClickBalloonForTest() => DlTray?.ClickBalloonForTest();
    internal static bool DownloadsTrayShown => s_dlTray is not null;
}
