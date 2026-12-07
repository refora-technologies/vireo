using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// All tabs (Ctrl+Shift+A, the menu): the pages themselves in a grid over the page, the phone's header on top (the count
/// in a rounded square with "Tabs", the mask for a private window, the close button). Sleeping tabs are dimmed; a click
/// opens a tab, its cross closes it. Drawn by the window's interface (Shell/overview.js); this side holds the tabs, takes
/// the pictures and does what is asked.
/// </summary>
public partial class MainWindow
{
    private bool _overviewOpen, _overviewMoving, _backAfterOpening, _overviewLeaving;
    /// <summary>The tabs shown as cards, by the id the interface knows them by.</summary>
    private readonly Dictionary<string, BrowserTab> _overviewTabs = [];
    private BrowserTab? _shotOf;
    private string? _overviewShot;
    private TaskCompletionSource<string>? _overviewShown;
    private TaskCompletionSource? _overviewGone;
    /// <summary>The tidy suggestions on show (Close duplicates, Close them), by id.</summary>
    private readonly Dictionary<string, List<BrowserTab>> _tidy = [];

    internal bool OverviewShowing => _overviewOpen;
    internal int OverviewCardCount => _overviewTabs.Count;
    internal string OverviewFlight { get; private set; } = "";

    internal void ShowAllTabs() => _ = ToggleOverviewAsync();

    /// <summary>
    /// Opens All tabs the way the phone does: the page shrinks into its own card (a picture of it, taken now, flies from
    /// the page to the card) while the other cards rise in around it. Again, or Esc, goes back the same way.
    /// </summary>
    internal async Task ToggleOverviewAsync()
    {
        // Asked again while it is still opening (Esc pressed quickly): it goes back as soon as it has landed.
        if (_overviewMoving) { if (OverviewShowing) _backAfterOpening = true; return; }
        if (OverviewShowing) { await ZoomIntoAsync(Active); return; }
        HideMenu();
        CloseDrawer();
        _overviewMoving = true;
        try
        {
            // A picture of the page as it is now, full size (for the flight) and small (for its card).
            _shotOf = Active;
            _overviewShot = Active is { } now ? await CapturePageAsync(now) : null;
            _overviewOpen = true;
            _overviewShown = new TaskCompletionSource<string>();
            PostOverview(update: false);
            OverviewFlight = await Within(_overviewShown.Task, 3000) ?? "no answer";
        }
        finally { _overviewMoving = false; }
        if (_backAfterOpening) { _backAfterOpening = false; await ZoomIntoAsync(Active); }
    }

    private static async Task<T?> Within<T>(Task<T> task, int ms) => await Task.WhenAny(task, Task.Delay(ms)) == task ? await task : default;

    /// <summary>The cards (and the header's count, the tidy suggestions) to the interface.</summary>
    private void PostOverview(bool update)
    {
        _overviewTabs.Clear();
        foreach (var t in _tabs) _overviewTabs[TabId(t)] = t;
        Shell.Post("overview", new
        {
            tabs = _tabs.Select(OverviewCardOf).ToArray(),
            count = _tabs.Count,
            @private = _private,
            privateTip = Shortcuts.Tip("New private window", "private"),
            tidy = TidyItems(),
            shot = update ? null : _overviewShot,
            update,
        });
    }

    private object OverviewCardOf(BrowserTab tab) => new
    {
        id = TabId(tab),
        title = tab.DisplayTitle,
        icon = IconUrl(tab.Favicon),
        picture = tab == _shotOf && _overviewShot is not null ? _overviewShot
            : tab.Picture is { } p && p.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ? p : null,
        active = tab == Active,
        asleep = tab.Life is TabLife.Suspended or TabLife.Discarded,
        start = tab.IsStartPage,
        host = Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : tab.Url,
    };

    /// <summary>What the grid asked: a card opened or closed, a new tab, a private window, Shred, back, tidying, and its own progress.</summary>
    private void OnShellOverview(string a, JsonElement m)
    {
        var tab = _overviewTabs.GetValueOrDefault(Str(m, "id"));
        switch (a)
        {
            case "drawn" when _overviewOpen:
                // The grid is over the page now: the page steps aside, and keys (Esc) come to the window through its interface.
                if (!_overviewLeaving && Active?.View is { } view) view.IsVisible = false;
                Shell.Focus();
                break;
            case "shown": _overviewShown?.TrySetResult(Str(m, "flight")); break;
            case "gone": _overviewGone?.TrySetResult(); break;
            case "open" when tab is not null: _ = OpenFromOverviewAsync(tab); break;
            case "close" when tab is not null: _ = CloseFromOverviewAsync(tab); break;
            case "new": CloseOverview(); _ = OpenTabAsync(null); break;
            case "private": CloseOverview(); OpenPrivateWindow(); break;
            case "shred": AskShred(); break;
            case "back": _ = ZoomIntoAsync(Active); break;
            case "tidy" when _tidy.TryGetValue(Str(m, "id"), out var tabs): _ = TidyAsync(tabs); break;
            case "shred-done": _shredDone?.TrySetResult(((int)Num(m, "frames"), Num(m, "worst"))); break;
        }
    }

    /// <summary>A card's picture grows from the card to the whole page, then that tab is shown.</summary>
    private async Task ZoomIntoAsync(BrowserTab? tab)
    {
        if (_overviewMoving || !OverviewShowing) return;
        _overviewMoving = true;
        try
        {
            // The page goes back under the grid now, so it is there the moment the grid is gone.
            _overviewLeaving = true;
            if (tab is not null && tab != Active) _ = ActivateAsync(tab);
            else if (Active?.View is { } view) view.IsVisible = true;
            _overviewGone = new TaskCompletionSource();
            Shell.Post("overview-zoom", new { id = tab is null ? null : TabId(tab) });
            await Task.WhenAny(_overviewGone.Task, Task.Delay(2000));
            CloseOverview();
        }
        finally { _overviewMoving = false; }
    }

    /// <summary>
    /// A picture of a tab's page: full size for the flight (a data address), and (outside private windows) small for its
    /// card. Shrinking and saving happen off the window's thread.
    /// </summary>
    private async Task<string?> CapturePageAsync(BrowserTab tab, bool forCard = false)
    {
        if (tab.View?.CoreWebView2 is not { } core || !tab.View.IsVisible) return null;
        try
        {
            using var shot = new System.IO.MemoryStream();
            await core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Jpeg, shot);
            var bytes = shot.ToArray();
            var keep = !_private && (!tab.IsStartPage || forCard);
            var small = await Task.Run(() =>
            {
                if (!keep) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new System.IO.MemoryStream(bytes);
                image.EndInit();
                image.Freeze();
                var scaled = new TransformedBitmap(image, new ScaleTransform(480.0 / Math.Max(1, image.PixelWidth), 480.0 / Math.Max(1, image.PixelWidth)));
                var encoder = new JpegBitmapEncoder { QualityLevel = 72 };
                encoder.Frames.Add(BitmapFrame.Create(scaled));
                using var smallStream = new System.IO.MemoryStream();
                encoder.Save(smallStream);
                return "data:image/jpeg;base64," + Convert.ToBase64String(smallStream.ToArray());
            });
            if (small is not null) tab.Picture = small;
            return "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
        }
        catch { return null; }
    }

    /// <summary>All tabs goes at once (no flight): the page it was over is shown again.</summary>
    internal void CloseOverview()
    {
        if (!_overviewOpen) return;
        _overviewOpen = false;
        _overviewLeaving = false;
        _overviewTabs.Clear();
        _tidy.Clear();
        _overviewShot = null;
        _shotOf = null;
        Shell.Post("overview-close");
        if (Active is { } tab)
        {
            if (tab.View is { } view) view.IsVisible = true;
            FocusPage(tab.View);
        }
    }

    /// <summary>Opens a tab from its card (the card grows into the page).</summary>
    internal async Task OpenFromOverviewAsync(BrowserTab tab)
    {
        await ZoomIntoAsync(tab);
        if (tab != Active) await ActivateAsync(tab);
    }

    /// <summary>A card's cross: the tab closes and its card fades away; the last tab closes the grid with it.</summary>
    private async Task CloseFromOverviewAsync(BrowserTab tab)
    {
        if (_tabs.Count == 1) { CloseOverview(); await CloseTabAsync(tab); return; }
        await CloseTabAsync(tab);
        if (OverviewShowing && Active?.View is { } v) v.IsVisible = false; // still under the grid
        var id = TabId(tab);
        _overviewTabs.Remove(id);
        Shell.Post("overview-remove", new { id, count = _tabs.Count });
    }

    /// <summary>A tidy suggestion taken: its tabs close and the grid is drawn again.</summary>
    private async Task TidyAsync(List<BrowserTab> tabs)
    {
        await CloseTabsAsync(tabs);
        if (!OverviewShowing) return;
        if (Active?.View is { } v) v.IsVisible = false; // the grid is still over the page
        PostOverview(update: true);
    }
}
