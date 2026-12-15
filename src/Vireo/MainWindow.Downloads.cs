using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Downloads started by pages are taken over by Vireo's own download engine.
public partial class MainWindow
{
    private DownloadEngine? _downloads;
    private readonly Dictionary<DownloadItem, DownloadState> _lastItemStates = new();

    // A private window's list is kept in memory only: no record of what it downloaded is written anywhere.
    public DownloadEngine Downloads => _downloads ??= _private
        ? new DownloadEngine(null, OptionsFromSettings()) { ChooseFolder = PrivateDownloadFolder }
        : SharedDownloads(Profile);

    /// <summary>The profile's own settings (a private window's copy is never saved), for the choices a private window keeps.</summary>
    private Settings SavedSettings => Profile.Settings;
    private Settings? _savedSettings;

    /// <summary>For tests: answers the "where should private downloads go?" question instead of a person.</summary>
    internal static Func<string?>? AnswerPrivateFolderQuestion;
    internal int PrivateFolderQuestionsAsked { get; private set; }

    /// <summary>Where this private window's downloads go: asked the first time ever, then always the same place.</summary>
    private string? PrivateDownloadFolder()
    {
        if (!Dispatcher.CheckAccess()) return Dispatcher.Invoke(PrivateDownloadFolder);
        var saved = SavedSettings;
        var choice = saved.PrivateDownloadFolder;
        if (choice.Length == 0)
        {
            PrivateFolderQuestionsAsked++;
            if (AnswerPrivateFolderQuestion is { } answer) choice = answer() ?? "";
            else
            {
                var ask = new Controls.PrivateFolderDialog(DialogOwner, saved.DownloadFolder);
                ask.ShowDialog();
                choice = ask.Choice ?? "";
            }
            if (choice.Length == 0) return null; // "Not now": the normal folder this time, asked again next time
            saved.PrivateDownloadFolder = choice;
            saved.Commit();
        }
        if (choice == Controls.PrivateFolderDialog.SameAsNormal) return saved.DownloadFolder;
        try { Directory.CreateDirectory(choice); return choice; }
        catch { return saved.DownloadFolder; } // the drive is gone (a USB stick taken out): the normal folder rather than failing
    }

    private DownloadOptions OptionsFromSettings() => OptionsFrom(_settings);

    private void StartDownloads()
    {
        _ = Downloads;
        foreach (var i in Downloads.Items) _lastItemStates[i] = i.State;
        // A private window's own engine follows the settings here; the shared one follows them by itself (SharedDownloads).
        if (_private) _settings.Changed += () => ApplyOptions(Downloads.Options, _settings);
        void Changed(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemChanged(i), DispatcherPriority.Background);
        void Added(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemAdded(i), DispatcherPriority.Background);
        void Removed(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemRemoved(i), DispatcherPriority.Background);
        Downloads.ItemChanged += Changed;
        Downloads.ItemAdded += Added;
        Downloads.ItemRemoved += Removed;
        Closed += (_, _) =>
        {
            Downloads.ItemChanged -= Changed;
            Downloads.ItemAdded -= Added;
            Downloads.ItemRemoved -= Removed;
            if (_private) _downloads?.Dispose(); // a normal window's engine is shared: the last window closes it
        };
        UpdateDownloadsButton();
    }

    private void OnDownloadItemChanged(DownloadItem item)
    {
        using var _crumb = Breadcrumbs.Scope("download changed");
        UpdateDownloadsButton();
        var prev = _lastItemStates.TryGetValue(item, out var s) ? s : DownloadState.Queued;
        _lastItemStates[item] = item.State;
        if (prev != item.State)
        {
            // With several windows open, the notice appears once: in the window in front.
            if (!_private && LastActive is { } front && front != this) return;
            if (item.State == DownloadState.Completed)
            {
                var path = item.FinalPath;
                ShowToast("Saved", item.FileName, ShowDownloads, actions: [("Open", () => Format.Open(path)), ("Show in folder", () => Format.ShowInFolder(path))]);
            }
            else if (item.State == DownloadState.Failed && item.Parent is null)
            {
                ShowToast("Failed", item.FileName.Length > 0 ? item.FileName : item.Url, ShowDownloads, isError: true, actions: [("Try again", () => Downloads.Resume(item))]);
            }
        }
    }

    private void OnDownloadItemAdded(DownloadItem item)
    {
        _lastItemStates[item] = item.State;
        UpdateDownloadsButton();
    }

    private void OnDownloadItemRemoved(DownloadItem item)
    {
        _lastItemStates.Remove(item);
        UpdateDownloadsButton();
    }


    /// <summary>The toolbar button shows how many downloads are running (a ring that fills), and the speed on hover.</summary>
    private void UpdateDownloadsButton()
    {
        if (_downloads is null) return;
        var active = _downloads.Items.Where(i => i.State is DownloadState.Downloading or DownloadState.Queued).ToList();
        var speed = active.Sum(i => i.Speed);
        var b = _bar;
        b.DownloadsActive = active.Count > 0;
        b.DownloadsBadge = 0; // the ring around the button says it
        b.DownloadsTip = active.Count > 0 ? $"Downloads · {active.Count} active · {Format.Speed(speed)}" : Shortcuts.Tip("Downloads", "downloads");
        // The ring: how far all running downloads together have got (spinning while their sizes are not known yet). The
        // interface glides it to each new amount, so it fills evenly instead of in steps.
        var sized = active.Where(i => i.Total > 0).ToList();
        b.DownloadsProgress = sized.Count == 0 ? -1 : sized.Sum(i => (double)i.Downloaded) / Math.Max(1, sized.Sum(i => (double)i.Total));
        QueueToolbar();
    }

    // ---- A page started a download ----

    private readonly List<(string Site, DateTime At)> _autoDownloads = [];

    private void OnDownloadStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        // Only plain web addresses can be fetched again by the engine; leave blob: and data: to the browser.
        if (!Uri.TryCreate(op.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            // The engine runs this one: the tab is downloading until it ends (it is not put to sleep meanwhile).
            tab.EngineDownloads++;
            var counted = true;
            op.StateChanged += (_, _) =>
            {
                if (!counted || op.State == CoreWebView2DownloadState.InProgress) return;
                counted = false;
                tab.EngineDownloads = Math.Max(0, tab.EngineDownloads - 1);
            };
            return;
        }
        // A site that starts download after download by itself is held back after the third in a minute, as other browsers ask first.
        var site = Blocking.FilterEngine.SiteOf(HostOnly(core.Source));
        var now = DateTime.UtcNow;
        _autoDownloads.RemoveAll(x => now - x.At > TimeSpan.FromMinutes(1));
        if (_autoDownloads.Count(x => x.Site == site) >= 3 && !_settings.AutoDownloadSites.Contains(site))
        {
            e.Cancel = true;
            e.Handled = true;
            ShowToast("Downloads blocked", site, null, isError: true, actions: [("Allow", () =>
            {
                _settings.AutoDownloadSites.Add(site);
                _settings.Commit();
            })]);
            return;
        }
        _autoDownloads.Add((site, now));
        e.Cancel = true;
        e.Handled = true;
        var name = Path.GetFileName(e.ResultFilePath);
        var referer = core.Source;
        var agent = core.Settings.UserAgent;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            // The page's own cookies go along, so downloads from signed-in sites work.
            string? cookie = null;
            try { cookie = string.Join("; ", (await core.CookieManager.GetCookiesAsync(uri.ToString())).Select(c => $"{c.Name}={c.Value}")); } catch { /* download without cookies */ }
            var item = Downloads.Add(new DownloadRequest(uri.ToString(), string.IsNullOrWhiteSpace(name) ? null : name, referer, agent, string.IsNullOrEmpty(cookie) ? null : cookie), out var continued);
            // The same file again while it is unfinished: the download carries on, no second copy.
            if (continued) ShowToast("Carrying on", item.FileName, ShowDownloads);
            else ShowToast("Downloading", string.IsNullOrEmpty(name) ? uri.Host : name, ShowDownloads);

            // Clean tab management: if this tab was opened solely to trigger the download (e.g. target="_blank")
            // and has no navigation history, close the orphaned blank tab.
            if (!core.CanGoBack && !core.CanGoForward && _tabs.Count > 1 && (tab.IsStartPage || string.IsNullOrWhiteSpace(tab.Url) || tab.Url == uri.ToString()))
            {
                await CloseTabAsync(tab);
            }
        });
    }

    // ---- A small notice under the toolbar ----

    /// <summary>The latest notice that came while another program was in front: shown when Vireo is brought back.</summary>
    private (string Title, string Detail, Action? Click, bool IsError, (string Label, Action Do)[]? Actions)? _waitingToast;
    private bool _toastHooks;
    /// <summary>For tests: whether a notice is on screen now, and whether one is waiting for the window to come forward.</summary>
    internal bool ToastShowing => _toastShown;
    internal bool ToastWaiting => _waitingToast is not null;
    /// <summary>For tests: the notice's gap to the page's left and bottom edges (from the interface's layout).</summary>
    internal (double Left, double Bottom) ToastGaps()
    {
        if (!_toastShown) return (-1, -1);
        var page = Shell.Layout.Page;
        var s = Shell.Layout.Scale;
        foreach (var r in Shell.Layout.Over)
            if (r.Left >= page.Left && r.Bottom <= page.Bottom && r.Left - page.Left < 40 * s && page.Bottom - r.Bottom < 40 * s && r.Height < 70 * s)
                return ((r.Left - page.Left) / s, (page.Bottom - r.Bottom) / s);
        return (-1, -1);
    }

    internal double ToastHeight => _toastShown ? 48 : 0;
    /// <summary>For tests: behaves as if another program were in front (a test window is not always the foreground one).</summary>
    internal bool? ForegroundForTest;

    private bool IsForeground => ForegroundForTest ?? (IsActive && WindowState != WindowState.Minimized);

    private bool _toastShown;
    private int _toastId;
    private Action? _toastClick;
    private (string Label, Action Do)[]? _toastActions;

    /// <summary>
    /// A one-line notice at the bottom left of the page. <paramref name="click"/> is what clicking it does; <paramref name="actions"/>
    /// are buttons on it ("Open", "Show in folder").
    /// </summary>
    /// <summary>For the self-test: the last notice asked for (shown, or waiting for Vireo to come in front), and its buttons.</summary>
    internal (string Title, string Detail, string[] Actions)? LastToastForTest { get; private set; }
    /// <summary>For the self-test: the buttons of the last notice asked for (shown, or waiting its turn).</summary>
    internal (string Label, Action Do)[]? LastToastActionsForTest { get; private set; }

    internal void ShowToast(string title, string detail, Action? click = null, bool isError = false, (string Label, Action Do)[]? actions = null)
    {
        LastToastForTest = (title, detail, actions?.Select(a => a.Label).ToArray() ?? []);
        LastToastActionsForTest = actions;
        if (!_toastHooks)
        {
            _toastHooks = true;
            // Another program comes in front: the notice goes at once (it must never sit over someone else's window).
            Deactivated += (_, _) => { if (ForegroundForTest is null) HideToast(); };
            // Back to Vireo: what finished meanwhile is shown now.
            Activated += (_, _) => ShowWaitingToast();
        }
        // Vireo is behind another program, or minimized: no popup over their work. The taskbar button lights up instead,
        // and the notice waits until Vireo is brought forward.
        if (!IsForeground)
        {
            _waitingToast = (title, detail, click, isError, actions);
            Native.FlashTaskbar(Handle);
            return;
        }
        // The notice (type A): one line, 48 px, bottom left of the page in the opposite colour of the window. A mark, what
        // happened in bold with its name beside it (the name is cut with "..." first), then a hairline and the actions as
        // real buttons in the ink, each on a faint tone of it. The interface draws it (Shell/toast.js); it says what was clicked.
        var markGlyph = isError ? 0xE7BA : title.StartsWith("Downloading", StringComparison.Ordinal) || title is "Recording" or "Carrying on" ? 0xE896 : 0xE73E;
        _toastId++;
        _toastClick = click;
        _toastActions = actions;
        _toastShown = true;
        Shell.Post("toast", new
        {
            id = _toastId,
            title,
            detail,
            error = isError,
            glyph = ((char)markGlyph).ToString(),
            clickable = click is not null,
            actions = actions?.Select(a => a.Label).ToArray() ?? [],
            seconds = actions is { Length: > 0 } ? 7 : 3.5, // a notice with buttons stays longer, so there is time to use them
        });
    }

    /// <summary>What the notice said: clicked, a button pressed, or gone.</summary>
    private void OnShellToast(string action, int id, int index)
    {
        if (id != _toastId) return;
        switch (action)
        {
            case "click": _toastShown = false; _toastClick?.Invoke(); break;
            case "action": _toastShown = false; if (_toastActions is { } a && index >= 0 && index < a.Length) a[index].Do(); break;
            case "gone": _toastShown = false; break;
        }
    }

    private void HideToast()
    {
        if (!_toastShown) return;
        _toastShown = false;
        Shell.Post("toast-hide", new { id = _toastId });
    }

    internal void ShowWaitingToastForTest() => ShowWaitingToast();

    private void ShowWaitingToast()
    {
        if (_waitingToast is not { } t) return;
        _waitingToast = null;
        // After the window has settled in front (activation comes before it is drawn there).
        Dispatcher.BeginInvoke(() => ShowToast(t.Title, t.Detail, t.Click, t.IsError, t.Actions), DispatcherPriority.ApplicationIdle);
    }
}
