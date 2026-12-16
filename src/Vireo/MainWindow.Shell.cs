using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Vireo.Host;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// The window's interface is a page of Vireo's own (Shell/browser.html), drawn by the engine over this window's pages
// (Host/BrowserFrame). This file is the window's side of it: the state the interface shows (tabs, toolbar, the window), sent
// as messages and gathered so many changes in one turn make one message; and what the interface sends back (a button, a key,
// what was typed), handed to the window's own handlers.
public partial class MainWindow
{
    private BrowserFrame _frame = null!;

    /// <summary>The window's interface (tabs, toolbar, menus, panels).</summary>
    internal ShellView Shell => _frame.Shell;

    /// <summary>The address box: what is in it, what is selected, whether it has the keyboard.</summary>
    internal readonly OmniboxModel Address;

    /// <summary>What the toolbar shows for the tab on screen.</summary>
    private readonly ToolbarState _bar = new();

    private void BuildFrame()
    {
        _frame = new BrowserFrame(this);
        Shell.Message += OnShellMessage;
        Shell.Ready += OnShellReady;
        // The engine went under the interface: the same recovery as when a tab notices it (one runs; the others are ignored).
        Shell.EngineLost += () => _ = Dispatcher.InvokeAsync(RecoverBrowserAsync);
        _frame.PageAreaChanged += () => PageAreaChanged?.Invoke();
        // The window gone, its pages and its interface go with it: their engine processes end, and whatever belonged to a
        // page (its picture in picture) closes. A tab moved to another window belongs to that one and stays.
        Closed += (_, _) =>
        {
            foreach (var tab in _tabs.Where(t => t.Owner is null || t.Owner == this).ToList()) DisposeView(tab);
            try { Shell.Dispose(); } catch { /* already gone */ }
        };
    }

    /// <summary>The page's place in the window changed (pages follow it; the overview and the side panels too).</summary>
    internal event Action? PageAreaChanged;

    /// <summary>A rectangle of the window's inside (pixels) on the screen, in device-independent units (for WPF popups).</summary>
    internal Rect ScreenRectOf(Win32.RECT r)
    {
        var p = new Win32.POINT(r.Left, r.Top);
        if (Handle != IntPtr.Zero) Win32.ClientToScreen(Handle, ref p);
        var s = Scale;
        return new Rect(p.X / s, p.Y / s, r.Width / s, r.Height / s);
    }

    /// <summary>Where the button of the last command from the interface sits (its CSS pixels: left, bottom, width).</summary>
    private (double X, double Y, double W) _cmdAnchor;

    /// <summary>The bottom left corner of the last command's button on the screen (device-independent units).</summary>
    internal Point CommandAnchorOnScreen()
    {
        var r = ScreenRectOf(new Win32.RECT(0, 0, 0, 0));
        return new Point(r.X + _cmdAnchor.X, r.Y + _cmdAnchor.Y);
    }

    /// <summary>The page's place on the screen (device-independent units).</summary>
    internal Rect PageScreenRect() => ScreenRectOf(_frame.PageArea);

    /// <summary>The window's inside under the top bar on the screen (the page, the side tabs, the side panel).</summary>
    internal Rect BodyScreenRect()
    {
        var c = ClientPixels;
        var top = Math.Max(0, Shell.Layout.Bar.Bottom);
        return ScreenRectOf(new Win32.RECT(0, top, c.Width, c.Height));
    }

    /// <summary>The page's place in the window, in pixels.</summary>
    internal Win32.RECT PageAreaPixels => _frame.PageArea;


    /// <summary>The page's place in the window, in device-independent units.</summary>
    internal Rect PageRect
    {
        get { var r = _frame.PageArea; var s = Scale; return new Rect(r.Left / s, r.Top / s, r.Width / s, r.Height / s); }
    }

    private void OnShellReady()
    {
        // A new interface starts with the hidden bar folded: whatever was asked before it could hear is asked again.
        _barDown = false;
        if (_barWanted && DateTime.UtcNow < _holdUntil) Shell.Post("reveal", new { on = true });
        else _barWanted = false;
        PushTheme();
        PushWindow();
        PushTabs();
        PushToolbar();
        PushTips();
        ShellReady?.Invoke();
    }

    /// <summary>The interface has drawn (and is told everything again: it started, or started again after a crash).</summary>
    internal event Action? ShellReady;

    // ---- Gathering: many changes in one turn are one message ----

    private bool _tabsQueued, _toolbarQueued, _windowQueued;

    internal void QueueTabs()
    {
        if (_tabsQueued) return;
        _tabsQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { _tabsQueued = false; PushTabs(); });
    }

    internal void QueueToolbar()
    {
        if (_toolbarQueued) return;
        _toolbarQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { _toolbarQueued = false; PushToolbar(); });
    }

    internal void QueueWindow()
    {
        if (_windowQueued) return;
        _windowQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, () => { _windowQueued = false; PushWindow(); });
    }

    // ---- The look ----

    /// <summary>The look's colours (the palette Vireo loaded: Palette.*.xaml) as the interface's colour variables.</summary>
    private void PushTheme()
    {
        Shell.Post("theme", new { vars = ThemeVars(), light = App.LightLook, mica = Mica, reduced = Motion.Reduced });
        PostSettingsTheme();
    }

    /// <summary>The look's colours as CSS variables (--Name: #RRGGBB[AA]): the interface's and Vireo's own pages'.</summary>
    internal Dictionary<string, string> ThemeVars()
    {
        var vars = new Dictionary<string, string>();
        void From(ResourceDictionary root)
        {
            foreach (var dict in root.MergedDictionaries.Prepend(root))
                foreach (var key in dict.Keys)
                    if (key is string name && dict[key] is Color c)
                        vars["--" + name] = Css(c);
        }
        From(Application.Current.Resources);
        if (_privateLook is not null) From(_privateLook.Resources); // a private window's own colours over Vireo's
        // The private window's frame colour is a brush in the palette.
        if (Look("PrivateFrameBrush") is SolidColorBrush pf) vars["--PrivateFrame"] = Css(pf.Color);
        return vars;
    }

    // ---- The window ----

    internal void PushWindow()
    {
        Shell.Post("window", new
        {
            maximized = WindowState == WindowState.Maximized,
            active = IsActive,
            @private = _private,
            app = IsApp,
            side = _settings.TabSide.ToString().ToLowerInvariant(),
            compact = Compact,
            bookmarksBar = BookmarksBarShown,
            fullscreen = _fullscreen ? (_fullscreenFromPage ? "page" : "window") : "",
            barHidden = BarFolded,
            sideWidth = Math.Clamp(_settings.SideTabsWidth, 200, 380),
        });
    }

    // ---- Tabs ----

    private void PushTabs()
    {
        Shell.Post("tabs", new
        {
            list = _tabs.Select(t => new
            {
                id = TabId(t),
                title = TabTitle(t),
                icon = IconUrl(t.Favicon),
                active = t == Active,
                pinned = t.IsPinned,
                loading = t.IsLoading,
                audible = t.IsPlayingAudio && !t.IsMuted,
                muted = t.IsMuted,
                asleep = t.Life is TabLife.Discarded or TabLife.Suspended,
                capture = t.Capturing != CaptureKind.None,
                badge = TabBadge(t),
                g = t.Group?.Id,
            }).ToArray(),
            groups = GroupsForShell(),
        });
    }

    /// <summary>
    /// The tab's mark: recording first (camera, else screen, else microphone), then muted, playing, pinned. A sleeping tab
    /// has no mark of its own: it is drawn dimmed, which costs no room.
    /// </summary>
    private static object TabBadge(BrowserTab t)
    {
        var sound = SoundRules.Mark(t.IsPlayingAudio, t.IsMuted, t.Capturing);
        var glyph = sound switch
        {
            TabSound.Recording => t.Capturing.HasFlag(CaptureKind.Camera) ? Glyph.Camera : t.Capturing.HasFlag(CaptureKind.Screen) ? Glyph.Screen : Glyph.Mic,
            TabSound.Muted => Glyph.Muted,
            TabSound.Playing => Glyph.Speaker,
            _ => t.IsPinned ? ((char)0xE718).ToString() : "",
        };
        var kind = sound switch { TabSound.Recording => "capture", TabSound.Muted => "muted", TabSound.Playing => "audible", _ => t.IsPinned ? "pinned" : "" };
        var tip = sound switch
        {
            TabSound.Recording => $"{SoundRules.Using(t.Capturing)}. Click for this site's controls.",
            TabSound.Muted => "Unmute tab",
            TabSound.Playing => "Mute tab",
            _ => null,
        };
        return new { g = glyph, k = kind, tip };
    }

    internal static string TabId(BrowserTab tab) => tab.Id.ToString("N");

    private BrowserTab? TabById(string? id) => id is null ? null : _tabs.FirstOrDefault(t => TabId(t) == id);

    private static string TabTitle(BrowserTab t) => t.Title is { Length: > 0 } title ? title : t.IsStartPage ? "New tab" : t.Url;

    /// <summary>A tab's changes (title, icon, loading, sound) show in the strip.</summary>
    /// <summary>The tabs this window already listens to (a start page kept for the next new tab comes back: once is enough).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<BrowserTab, object> _watched = new();

    private void WatchTab(BrowserTab tab)
    {
        if (_watched.TryGetValue(tab, out _)) return;
        _watched.Add(tab, this);
        tab.PropertyChanged += (_, e) =>
        {
            if (tab.Owner is { } owner && owner != this) return; // it moved to another window: that one shows it
            QueueTabs();
            if (tab == Active && e.PropertyName is nameof(BrowserTab.CanGoBack) or nameof(BrowserTab.CanGoForward) or nameof(BrowserTab.IsLoading) or nameof(BrowserTab.Url)
                or nameof(BrowserTab.IsMuted) or nameof(BrowserTab.IsPlayingAudio) or nameof(BrowserTab.Capturing))
                RefreshToolbar();
        };
    }

    // ---- Pictures for the interface ----

    private static readonly ConditionalWeakTable<ImageSource, string> s_iconUrls = new();

    /// <summary>
    /// A picture Vireo holds (a site's icon, Vireo's mark) as an address the interface can show: a small PNG written into the
    /// address itself (data:), made once per picture.
    /// </summary>
    internal static string? IconUrl(ImageSource? image)
    {
        if (image is null) return null;
        if (s_iconUrls.TryGetValue(image, out var known)) return known;
        try
        {
            BitmapSource bitmap;
            if (image is BitmapSource b) bitmap = b;
            else
            {
                // A drawn picture (Vireo's mark): drawn at 32 px, sharp on any screen's scaling up to 200%.
                const int Size = 32;
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) dc.DrawImage(image, new Rect(0, 0, Size, Size));
                var target = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                bitmap = target;
            }
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            var url = "data:image/png;base64," + Convert.ToBase64String(stream.ToArray());
            s_iconUrls.AddOrUpdate(image, url);
            return url;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException) { return null; }
    }

    // ---- The toolbar ----

    private void PushToolbar()
    {
        var b = _bar;
        Shell.Post("toolbar", new
        {
            canBack = b.CanBack,
            canForward = b.CanForward,
            loading = b.Loading,
            bookmarked = b.Bookmarked,
            reader = b.Reader,
            install = b.Install,
            installLabel = b.InstallLabel,
            installCmd = b.InstallCmd,
            web = b.Web,
            shieldOff = b.ShieldOff,
            blocked = b.Blocked,
            address = new { text = Address.ShownText, parts = b.AddressParts },
            icon = b.Icon,
            media = new { hidden = b.MediaHidden, count = b.MediaCount, text = b.MediaText, quality = b.MediaQuality, found = b.MediaFound, glyph = b.MediaGlyph },
            downloads = new { active = b.DownloadsActive, progress = b.DownloadsProgress, badge = b.DownloadsBadge },
            update = b.Update,
            profile = new { initial = b.ProfileInitial, color = b.ProfileColor, ink = b.ProfileInk, name = b.ProfileName, band = b.ProfileBand },
            capture = b.Capture,
            sound = b.Sound,
            app = IsApp ? new { title = b.AppTitle, icon = b.AppIcon } : null,
            appOffSite = b.AppOffSite,
            readOnly = Address.IsReadOnly,
            tips = new { reload = b.ReloadTip, bookmark = b.BookmarkTip, shield = b.ShieldTip, media = b.MediaTip, downloads = b.DownloadsTip, install = b.InstallTip, sound = b.SoundTip, capture = b.CaptureTip, profile = b.ProfileTip },
        });
        // "Found" is said once: the Save button lands like a droplet when more is found. Left on, every later update of the
        // toolbar (a running download sends many) played the landing again, and the button flashed the whole time.
        b.MediaFound = false;
    }

    private static string Css(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";
    private static string? Css(Brush? brush) => brush is SolidColorBrush s ? Css(s.Color) : null;

    // ---- Tips: the words and keys of the interface's buttons, as Settings has them ----

    private static string? KeyText(string id) => Shortcuts.Label(id) is { Length: > 0 } k ? k : null;

    private void PushTips()
    {
        (string Label, string? Key) Tip(string label, string id) => (label, KeyText(id));
        var tips = new Dictionary<string, object>();
        void Add(string name, string label, string? id = null)
        {
            var key = id is null ? null : KeyText(id);
            tips[name] = new { label, key };
        }
        Add("back", "Back", "back");
        Add("forward", "Forward", "forward");
        Add("reload", "Reload", "reload");
        Add("newtab", "New tab", "newtab");
        Add("bookmark", "Bookmark this page", "bookmark");
        Add("reader", "Reader view", "reader");
        Add("downloads", "Downloads", "downloads");
        Add("menu", "Menu");
        Add("apps", "Apps", "apps");
        Add("collapse", Compact ? "Expand the tab panel" : "Collapse the tab panel");
        Shell.Post("tips", tips);
    }

    // ---- What the interface sends ----

    private static string Str(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static double Num(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : 0;
    private static bool Flag(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    private static int? Index(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;

    /// <summary>A point the interface gave (its CSS pixels) on the screen, in device-independent units (for menus and popups).</summary>
    internal Point ShellPointToScreen(double x, double y)
    {
        var s = Scale;
        var p = new Win32.POINT((int)Math.Round(x * Shell.Layout.Scale), (int)Math.Round(y * Shell.Layout.Scale));
        if (Handle != IntPtr.Zero) Win32.ClientToScreen(Handle, ref p);
        return new Point(p.X / s, p.Y / s);
    }

    private void OnShellMessage(string type, JsonElement m)
    {
        switch (type)
        {
            case "cmd": OnShellCommand(Str(m, "id"), m); break;
            case "tab": OnShellTab(Str(m, "a"), TabById(Str(m, "id")), m); break;
            case "omni": Address.FromShell(Str(m, "a"), m); break;
            case "menu": OnShellMenu(Str(m, "menu"), Str(m, "item"), Flag(m, "closed"), Flag(m, "keep")); break;
            case "bookmark": OnShellBookmark(Str(m, "a"), Str(m, "id"), m); break;
            case "extension": OnShellExtension(Str(m, "a"), Str(m, "id"), m); break;
            case "reveal": OnShellReveal(Flag(m, "on")); break;
            case "zoom-note": OnShellZoomNote(Str(m, "a")); break;
            case "find": OnShellFind(Str(m, "a"), m); break;
            case "card": OnShellCard(Str(m, "id"), Str(m, "a"), m); break;
            case "panel": OnShellPanel(Str(m, "id"), Str(m, "a"), m); break;
            case "dl": OnShellDownloads(m); break;
            case "overview": OnShellOverview(Str(m, "a"), m); break;
            case "palette": OnShellPalette(Str(m, "a"), m); break;
            case "push":
            {
                _frame.Push(Flag(m, "down"), (float)(Num(m, "dy") * Scale), TimeSpan.FromMilliseconds(Num(m, "ms")), Ease(m), Flag(m, "cancel"));
                break;
            }
            case "fold":
            {
                // The side list folds or opens: the page slides beside it and is resized once, at the end (Host/BrowserFrame).
                if (!m.TryGetProperty("page", out var fp) || fp.ValueKind != JsonValueKind.Array || fp.GetArrayLength() != 4) break;
                var r = fp.EnumerateArray().Select(v => v.TryGetDouble(out var d) ? d : 0).ToArray();
                var dpr = Num(m, "dpr") is > 0 and var said ? said : Scale;
                int At(double v) => (int)Math.Round(v * dpr); // rounded as the layout is, so the page ends where it will be put
                _frame.Fold(new Host.Win32.RECT(At(r[0]), At(r[1]), At(r[0] + r[2]), At(r[1] + r[3])), TimeSpan.FromMilliseconds(Math.Clamp(Num(m, "ms"), 0, 1000)), Ease(m));
                break;
            }
            case "key": if (Str(m, "k") == "Escape") HandleShortcut(System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None); break;
            case "toast": OnShellToast(Str(m, "a"), Index(m, "id") ?? 0, Index(m, "i") ?? -1); break;
        }
    }

    /// <summary>The curve a movement of the interface goes by (four numbers, as in CSS).</summary>
    private static System.Numerics.Vector4 Ease(JsonElement m) =>
        m.TryGetProperty("ease", out var ez) && ez.ValueKind == JsonValueKind.Array && ez.GetArrayLength() == 4
            ? new System.Numerics.Vector4((float)ez[0].GetDouble(), (float)ez[1].GetDouble(), (float)ez[2].GetDouble(), (float)ez[3].GetDouble())
            : new System.Numerics.Vector4(0.215f, 0.61f, 0.355f, 1f);

    private void OnShellCommand(string id, JsonElement m)
    {
        var none = new RoutedEventArgs();
        if (m.TryGetProperty("x", out _)) _cmdAnchor = (Num(m, "x"), Num(m, "y"), Num(m, "w"));
        // A middle click on back, forward or reload: in a new tab, as in other browsers.
        if (Flag(m, "newTab") && Active is { } from)
        {
            _ = OpenBesideAsync(id, from);
            return;
        }
        switch (id)
        {
            case "back": OnBack(this, none); break;
            case "forward": OnForward(this, none); break;
            case "reload": OnReload(this, none); break;
            case "stop": try { Active?.View?.CoreWebView2?.Stop(); } catch (InvalidOperationException) { } break;
            case "back-list": ShowHistoryList(back: true, Num(m, "x"), Num(m, "y")); break;
            case "forward-list": ShowHistoryList(back: false, Num(m, "x"), Num(m, "y")); break;
            case "newtab": _ = OpenTabAsync(null); break;
            case "bookmark": OnBookmark(this, none); break;
            case "reader": OnReader(this, none); break;
            case "shield": OnShield(this, none); break;
            case "install-app": OnMenuInstallApp(this, none); break;
            case "store-add": OnStoreAdd(); break;
            case "capture": OnCaptureButton(this, none); break;
            case "sound": OnSoundButton(this, none); break;
            case "media": OnMedia(this, none); break;
            case "apps": OnPrism(this, none); break;
            case "downloads": OnDownloads(this, none); break;
            case "profiles": OnProfiles(this, none); break;
            case "menu": OnMenu(this, none); break;
            case "collapse-tabs": OnCollapseTabs(this, none); break;
            case "side-width":
                // The side list's edge was dragged: its new width is kept (every window takes it).
                var width = (int)Math.Round(Math.Clamp(Num(m, "w"), 200, 380));
                if (width == _settings.SideTabsWidth) break;
                _settings.SideTabsWidth = width;
                _settings.Commit();
                foreach (var w in s_windows) if (w != this && !w.IsApp) w.QueueWindow();
                break;
            case "recent": ShowShellMenu("recent", _cmdAnchor.X, _cmdAnchor.Y, RecentlyClosedEntries(), OnMainMenu); break;
            case "alltabs": ShowAllTabs(); break;
            case "focus-page": if (Active?.View is { } page) FocusPage(page); break;
            case "window-min": WindowState = WindowState.Minimized; break;
            case "window-max": if (_fullscreen) SetFullscreen(false); else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break;
            case "window-close": Close(); break;
            case "exit-fullscreen": SetFullscreen(false); break;
        }
    }

    /// <summary>Back, forward or reload with the middle button: the page they lead to in a new tab beside this one.</summary>
    private async Task OpenBesideAsync(string id, BrowserTab from)
    {
        var core = from.View?.CoreWebView2;
        string? url = id switch
        {
            "reload" => from.Url,
            "back" or "forward" when core is not null => await HistoryNeighbourAsync(core, id == "back" ? -1 : 1),
            _ => null,
        };
        // Past the engine's own history: the page Vireo kept (from before a restart or the tab's sleep).
        if (string.IsNullOrEmpty(url) && id is "back" or "forward") url = (id == "back" ? from.Trail.Back(1) : from.Trail.Forward(1))?.FirstOrDefault()?.Url;
        if (!string.IsNullOrEmpty(url)) await OpenTabAsync(url, activate: false, from: from);
    }

    private void OnShellTab(string action, BrowserTab? tab, JsonElement m)
    {
        if (action.StartsWith("group-", StringComparison.Ordinal)) { OnShellGroup(action, m); return; }
        if (tab is null) return;
        switch (action)
        {
            case "activate": _ = ActivateAsync(tab); break;
            case "warm": WarmTab(tab); break;
            case "close": _ = CloseTabAsync(tab); break;
            case "mute": ToggleMute(tab); break;
            case "capture": _ = ShowCaptureOfAsync(tab); break;
            case "menu": ShowTabMenu(tab, Num(m, "x"), Num(m, "y"), ChosenTabs(m)); break;
            case "move": if (Index(m, "index") is { } index) { MoveTab(tab, index); AfterDragMove(tab); } break;
            case "detach":
                // Pulled out of the strip: the tab goes to a window of its own, under the pointer (see MainWindow.Windows).
                _ = DetachTabAsync(tab, new Point(Num(m, "sx"), Num(m, "sy")), Num(m, "ox"));
                break;
        }
    }

    private async Task ShowCaptureOfAsync(BrowserTab tab)
    {
        await ActivateAsync(tab);
        ShowPageInfo();
    }
}

/// <summary>What the toolbar shows: the window sets it; the interface draws it (see MainWindow.PushToolbar).</summary>
internal sealed class ToolbarState
{
    public bool CanBack, CanForward, Loading, Bookmarked, Reader, Install, Web, ShieldOff, Update, AppOffSite;
    public int Blocked;
    public object[] AddressParts = [];
    public string Icon = "";
    public bool MediaHidden = true, MediaFound;
    public int MediaCount;
    public string MediaText = "", MediaQuality = "", MediaGlyph = "";
    public bool DownloadsActive;
    public double DownloadsProgress;
    public int DownloadsBadge;
    public string ProfileInitial = "P";
    public string? ProfileColor, ProfileInk, ProfileName, ProfileBand;
    public string Capture = "";
    public string Sound = "";
    public string AppTitle = "";
    public string? AppIcon;
    public string? ReloadTip, BookmarkTip, ShieldTip, MediaTip, DownloadsTip, InstallTip, SoundTip, CaptureTip, ProfileTip;
    /// <summary>The chip in the address box: "Install app" (a site), or "Add to Vireo" (an extension's page in a store).</summary>
    public string InstallLabel = "Install app", InstallCmd = "install-app";
}
