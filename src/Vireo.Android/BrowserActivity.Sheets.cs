using Android.Views;
using Android.Webkit;
using Android.Widget;
using Vireo.Downloads;
using Vireo.Services;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    // ---- The menu (Signal): back, forward, reload, bookmark, share; "This page" tiles; then where to go ----

    private void ShowMenu()
    {
        StopEditing();
        var tab = _active;
        var sheet = new Sheet(this);
        var view = tab?.View;
        var web = tab is not null && !tab.IsInternal && tab.Host.Length > 0;

        if (tab?.Private == true)
        {
            var tag = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            tag.SetGravity(GravityFlags.CenterVertical);
            tag.SetMinimumHeight(Ui.Dp(this, 40));
            tag.AddView(Ui.IconView(this, Icons.Private, Ui.On, 20), new LinearLayout.LayoutParams(Ui.Dp(this, 20), Ui.Dp(this, 20)) { RightMargin = Ui.Dp(this, 8) });
            tag.AddView(Ui.Label(this, "Private tab: nothing you do here is kept", 14, Ui.Text, Ui.SemiBold(this), 20));
            sheet.Add(tag);
        }

        // A new version waiting (the dot on the menu button says so): first in the menu, leading to its notes.
        if (Updater.Waiting && Updater.LatestVersion is { } next)
            sheet.AddFull(Rows.Row(this, Icons.Download, Updater.State == Updater.Stage.Ready ? $"Install Vireo {Updater.Label(next)}" : $"Vireo {Updater.Label(next)} is out",
                Updater.State == Updater.Stage.Downloading ? $"Downloading · {Updater.Progress}%" : "See what is new, and update", click: () => { sheet.Dismiss(); OpenAbout(); }, iconColor: Ui.SigText));

        // The things a phone has no buttons for, in one row of 48 dp buttons.
        var nav = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        nav.SetGravity(GravityFlags.CenterVertical);
        void Nav(string glyph, string label, bool enabled, Action act)
        {
            var b = Ui.IconButton(this, glyph, Ui.Text, label, () => { sheet.Dismiss(); act(); });
            b.Enabled = enabled;
            if (!enabled) b.Alpha = 0.45f;
            nav.AddView(b, Ui.Box(this, 48, 48));
            if (nav.ChildCount < 9) nav.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        }
        var marked = web && App.Library.IsBookmarked(tab!.Url);
        Nav(Icons.Back, "Back", view?.CanGoBack() ?? false, () => view?.GoBack());
        Nav(Icons.Forward, "Forward", view?.CanGoForward() ?? false, () => view?.GoForward());
        Nav(Icons.Reload, "Reload", tab is not null, () => { if (tab?.View is null && tab is not null) Show(tab); else view?.Reload(); });
        Nav(marked ? Icons.BookmarkFill : Icons.Bookmark, marked ? "Remove bookmark" : "Bookmark", web && !tab!.Private, () =>
        {
            var on = App.Library.ToggleBookmark(tab!.Url, tab.Title);
            Say(on ? "Bookmarked" : "Bookmark removed", "Bookmarks", () => Open(PageAssets.BookmarksPage));
        });
        Nav(Icons.Share, "Share", web, () => ShareText(tab!.Url));
        var navBox = new FrameLayout(this);
        navBox.AddView(nav, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 56)) { LeftMargin = -Ui.Dp(this, 8), RightMargin = -Ui.Dp(this, 8) });
        sheet.Add(navBox);

        // This page: what you change while reading it. On = filled in the text colour.
        if (web)
        {
            sheet.Add(Rows.Head(this, "This page"));
            var tiles = new GridLayout(this) { ColumnCount = 4 };
            void Tile(string glyph, string label, bool on, Action act)
            {
                var cell = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true, ContentDescription = label };
                cell.SetGravity(GravityFlags.Center);
                cell.SetMinimumHeight(Ui.Dp(this, 80));
                cell.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 4));
                cell.SetBackgroundDrawable(Ui.Pressable(this, null));
                var icon = Ui.IconView(this, glyph, on ? Ui.OnInk : Ui.Text);
                icon.SetBackgroundDrawable(Ui.Round(this, on ? Ui.On : Ui.Surface2, 12));
                cell.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)) { BottomMargin = Ui.Dp(this, 4) });
                var text = Ui.Label(this, label, 12, Ui.Text, Ui.Regular(this), 16);
                text.Gravity = GravityFlags.Center;
                text.SetMaxLines(2);
                cell.AddView(text, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
                cell.Click += (_, _) => { sheet.Dismiss(); act(); };
                tiles.AddView(cell, new GridLayout.LayoutParams(GridLayout.InvokeSpec(GridLayout.Undefined), GridLayout.InvokeSpec(GridLayout.Undefined, 1f)) { Width = 0 });
            }
            Tile(Icons.Find, "Find", false, StartFind);
            Tile(Icons.Reader, "Reader", false, () => ToggleReader(tab!));
            Tile(Icons.Desktop, "Desktop site", tab!.DesktopSite, () => { ToggleDesktop(tab); Say(tab.DesktopSite ? "Desktop site" : "Mobile site"); });
            Tile(Icons.Dark, "Dark pages", App.Settings.DarkPages, () =>
            {
                App.Settings.DarkPages = !App.Settings.DarkPages; App.Settings.Commit(); ApplyPageLook();
                Say(App.Settings.DarkPages ? "Pages are darkened" : "Pages in their own colours");
            });
            Tile(Icons.Cookie, "Hide cookie notices", App.Settings.HideCookieNotices, () =>
            {
                App.Settings.HideCookieNotices = !App.Settings.HideCookieNotices; App.Settings.Commit();
                Filters.EnsureFresh(this, rebuild: true);
                Say(App.Settings.HideCookieNotices ? "Cookie notices hidden from the next page on" : "Cookie notices shown again");
            });
            var videos = tab.Media.ReadyCount;
            Tile(Icons.Video, videos > 0 ? $"Videos ({videos})" : "Videos", false, ShowVideos);
            Tile(Icons.Media, "Page Grabber", false, ShowGrabber);
            Tile(Icons.TextSize, $"Text {App.Settings.TextZoom}%", App.Settings.TextZoom != 100, ShowTextSize);
            var blocking = App.Settings.BlockAds && !Sites.AdsAllowed(tab.Url);
            Tile(Icons.Shield, "Block ads here", blocking, () => { SetSiteBlocking(tab, !blocking); Say(!blocking ? "Blocking on for this site" : $"Ads allowed on {Sites.Short(tab.Url)}"); });
            Tile(Icons.Print, "Print or PDF", false, () => PrintPage(tab));
            if (!tab.Private) Tile(Icons.Translate, "Translate", false, () => TranslatePage(tab));
            Tile(Icons.HomeScreen, "Add to Home screen", false, () => AddToHomeScreen(tab));
            var muted = tab.Muted || SiteMuted(tab.Url);
            if (CanMute && (tab.Playing || muted)) Tile(muted ? Icons.Muted : Icons.Sound, muted ? "Muted" : "Mute tab", muted, () => ToggleTabMute(tab));
            if (CanFloat && tab.Playing) Tile(Icons.Pip, "Floating video", false, () => FloatVideo(tab));
            sheet.Add(tiles);
        }

        // Where to go. Downloads says what is running, in teal (live work).
        var rows = new LinearLayout(this) { Orientation = Orientation.Vertical };
        rows.SetPadding(0, Ui.Dp(this, 8), 0, 0);
        var running = App.AllDownloads().Where(i => i.Parent is null && i.State == DownloadState.Downloading).ToList();
        var note = running.Count == 0 ? null : $"{running.Count} active · {Format.Speed(running.Sum(i => i.Speed))}";
        void Go(string glyph, string label, Action act, string? note = null) =>
            rows.AddView(Rows.Row(this, glyph, label, note, click: () => { sheet.Dismiss(); act(); }, noteLive: note is not null));
        Go(Icons.Download, "Downloads", () => Open(PageAssets.DownloadsPage), note);
        Go(Icons.Bookmarks, "Bookmarks", () => Open(PageAssets.BookmarksPage));
        Go(Icons.History, "History", () => Open(PageAssets.HistoryPage));
        if (tab?.Private == true) Go(Icons.Add, "New private tab", () => NewTab(null, isPrivate: true));
        else Go(Icons.Private, "New private tab", () => NewTab(null, isPrivate: true));
        Go(Icons.Settings, "Settings", () => Open(PageAssets.SettingsPage));
        sheet.AddFull(rows);
        sheet.Show();
    }

    /// <summary>Text size for every page: smaller, the size, bigger (60% to 200%).</summary>
    private void ShowTextSize()
    {
        var sheet = new Sheet(this);
        sheet.Add(Ui.Label(this, "Text size", 22, Ui.Text, Ui.SemiBold(this), 28));
        var help = Ui.Label(this, "For every page. Pages that set their own size may not follow.", 14, Ui.Muted, Ui.Regular(this), 20);
        help.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 16));
        sheet.Add(help);
        var size = Ui.Label(this, $"{App.Settings.TextZoom}%", 22, Ui.Text, Ui.MonoMedium(this), 28);
        size.Gravity = GravityFlags.Center;
        FrameLayout Step(string glyph, string label, int by) => Ui.IconButton(this, glyph, Ui.Text, label, () =>
        {
            App.Settings.TextZoom = Math.Clamp(App.Settings.TextZoom + by, 60, 200);
            App.Settings.Commit();
            size.Text = $"{App.Settings.TextZoom}%";
            ApplyPageLook();
        });
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        var smaller = Step(Icons.Down, "Smaller", -10);
        smaller.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Ui.Surface2, 12)));
        var bigger = Step(Icons.Up, "Bigger", 10);
        bigger.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Ui.Surface2, 12)));
        row.AddView(smaller, Ui.Box(this, 56, 48));
        row.AddView(size, Ui.Fill(1));
        row.AddView(bigger, Ui.Box(this, 56, 48));
        sheet.Add(row);
        var reset = Rows.Tonal(this, "Back to 100%", () => { App.Settings.TextZoom = 100; App.Settings.Commit(); size.Text = "100%"; ApplyPageLook(); });
        var box = new FrameLayout(this);
        box.SetPadding(0, Ui.Dp(this, 16), 0, Ui.Dp(this, 4));
        box.AddView(reset, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.CenterHorizontal));
        sheet.Add(box);
        sheet.Show();
    }

    /// <summary>The page's video and audio, each quality with its own Download button (the same choices as the player's button).</summary>
    public void ShowVideos()
    {
        if (_active is not { } tab) return;
        var sheet = new Sheet(this);
        var all = tab.Media.Snapshot().Where(m => m.Showable || m.Status is Vireo.Media.MediaStatus.Protected || (m.Status == Vireo.Media.MediaStatus.Failed && !m.Quiet)).ToList();
        sheet.Add(Ui.Label(this, "Videos and audio", 22, Ui.Text, Ui.SemiBold(this), 28));
        if (all.Count == 0)
        {
            var none = Ui.Label(this, "Nothing to save yet. Press play for a moment: Vireo sees a video when the page asks for it.", 14, Ui.Muted, Ui.Regular(this), 20);
            none.SetPadding(0, Ui.Dp(this, 8), 0, Ui.Dp(this, 8));
            sheet.Add(none);
        }
        var firstButton = true;
        foreach (var m in all.Take(6))
        {
            sheet.Add(Rows.Head(this, $"{(m.Live ? "Live stream" : m.IsAudio ? "Audio" : m.KindLabel)}{(m.DurationSec is { } d && d > 0 ? " · " + Format.Duration(d) : "")}"));
            if (m.Status == Vireo.Media.MediaStatus.Probing) { sheet.Add(Note("Reading the stream…")); continue; }
            if (m.Status == Vireo.Media.MediaStatus.Protected) { sheet.Add(Note("Protected (DRM): Vireo does not download protected content.")); continue; }
            if (m.Status == Vireo.Media.MediaStatus.Failed) { sheet.Add(Note(MediaHub.Explain(m))); continue; }
            if (m.Download is { } dl) { sheet.Add(Note($"Saving as {dl.FileName}")); continue; }
            foreach (var c in m.Choices.Take(8))
            {
                var size = c.SizeBytes is { } b ? (m.Kind == Vireo.Media.MediaKind.File ? "" : "about ") + Format.Bytes(b) : "";
                var media = m; var choice = c;
                // The one primary button (teal: a save is Vireo's live work); the other choices are quiet.
                var go = Ui.Label(this, "Save", 14, firstButton ? Ui.Ink : Ui.Text, Ui.SemiBold(this));
                go.Gravity = GravityFlags.Center;
                go.SetMinHeight(Ui.Dp(this, 40));
                go.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 16), 0);
                go.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, firstButton ? Ui.Sig : Ui.Surface2, 12)));
                go.Clickable = true;
                go.Click += (_, _) => { sheet.Dismiss(); tab.Media.Start(media, choice); };
                sheet.AddFull(Rows.Row(this, null, c.Label, string.Join(" · ", new[] { c.Detail, size }.Where(s => s.Length > 0)), go));
                firstButton = false;
            }
        }
        var where = Ui.Label(this, "Saved to Download/Vireo", 12, Ui.Muted, Ui.Regular(this), 16);
        where.SetPadding(0, Ui.Dp(this, 12), 0, 0);
        sheet.Add(where);
        sheet.Show();

        TextView Note(string text)
        {
            var n = Ui.Label(this, text, 14, Ui.Muted, Ui.Regular(this), 20);
            n.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 4));
            return n;
        }
    }

    private void ToggleDesktop(Tab tab)
    {
        tab.DesktopSite = !tab.DesktopSite;
        if (tab.View is { } v)
        {
            v.Settings.UserAgentString = tab.DesktopSite ? DesktopAgent(Android.Webkit.WebSettings.GetDefaultUserAgent(this) ?? v.Settings.UserAgentString) : null;
            v.Reload();
        }
    }

    private void SetSiteBlocking(Tab tab, bool block)
    {
        var host = Sites.HostOf(tab.Url);
        if (host.StartsWith("www.")) host = host[4..];
        var list = App.Settings.AdAllowSites;
        if (block) list.RemoveAll(d => host == d || host.EndsWith("." + d));
        else if (!list.Contains(host)) list.Add(host);
        App.Settings.Commit();
        tab.View?.Reload();
        UpdateShield();
    }

    // ---- Page info (tap the shield): the site, whether its connection is secure, blocking here, its cookies ----

    private void ShowPageInfo()
    {
        if (_active is not { } tab) return;
        if (tab.IsStartPage) { StartEditing(); return; }
        var sheet = new Sheet(this);
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        head.SetPadding(0, 0, 0, Ui.Dp(this, 8));
        var fav = new ImageView(this) { ClipToOutline = true };
        if (tab.Favicon is { } icon) { fav.SetImageBitmap(icon); fav.SetScaleType(ImageView.ScaleType.FitCenter); }
        else { fav.SetImageDrawable(Ui.Icon(this, Icons.Globe, Ui.Muted, 16)); fav.SetScaleType(ImageView.ScaleType.Center); }
        fav.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 6));
        head.AddView(fav, new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { RightMargin = Ui.Dp(this, 16) });
        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        texts.AddView(Ui.Label(this, tab.IsInternal ? "Vireo" : Sites.Short(tab.Url), 16, Ui.Text, Ui.SemiBold(this), 24));
        var secure = tab.Url.StartsWith("https://", StringComparison.Ordinal);
        var line = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        line.SetGravity(GravityFlags.CenterVertical);
        // A secure connection is not news: no colour. A plain one is a warning: an icon and words.
        line.AddView(Ui.IconView(this, tab.IsInternal ? Icons.Shield : secure ? Icons.Lock : Icons.Warning, tab.IsInternal || secure ? Ui.Text : Ui.Warn, 16), new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 4) });
        line.AddView(Ui.Label(this, tab.IsInternal ? "Vireo's own page, on this phone" : secure ? "Connection is secure" : "Not secure: what you send here can be read on the way", 14, secure || tab.IsInternal ? Ui.Muted : Ui.Warn, Ui.Regular(this), 20));
        texts.AddView(line);
        head.AddView(texts, Ui.Fill(1));
        sheet.Add(head);
        if (tab.IsInternal) { sheet.Show(); return; }

        var on = App.Settings.BlockAds && !Sites.AdsAllowed(tab.Url);
        var sw = new SignalSwitch(this, on) { Enabled = App.Settings.BlockAds, ContentDescription = "Block ads and trackers on this site" };
        sw.Toggled += v => { SetSiteBlocking(tab, v); Say(v ? "Blocking on for this site" : $"Ads allowed on {Sites.Short(tab.Url)}"); };
        var counts = App.Settings.BlockAds ? $"{tab.Ads} {(tab.Ads == 1 ? "ad" : "ads")}, {tab.Trackers} {(tab.Trackers == 1 ? "tracker" : "trackers")}" + (tab.Popups > 0 ? $", {tab.Popups} pop-ups" : "") : "Blocking is off in Settings";
        sheet.AddFull(Rows.Row(this, Icons.Shield, "Block ads and trackers", counts, sw, iconColor: on && tab.Blocked > 0 ? Ui.SigText : Ui.Muted));

        sheet.Add(Rows.Head(this, "This site"));
        sheet.AddFull(Rows.Row(this, Icons.Cookie, "Cookies and site data", "Clearing signs you out", Rows.Tonal(this, "Clear", () =>
            Dialogs.Confirm($"Clear data for {Sites.Short(tab.Url)}?", "Its cookies and what it stored on this phone go. You will be signed out of it.", "Clear", ok =>
            {
                if (!ok) return;
                ClearSiteData(tab);
                sheet.Dismiss();
                Say($"Data for {Sites.Short(tab.Url)} cleared");
            }))));
        if (CanMute)
        {
            var mute = new SignalSwitch(this, SiteMuted(tab.Url)) { ContentDescription = "Mute this site" };
            mute.Toggled += v => { SetSiteMuted(tab.Url, v); Say(v ? $"{Sites.Short(tab.Url)} muted" : $"Sound on for {Sites.Short(tab.Url)}"); };
            sheet.AddFull(Rows.Row(this, Icons.Muted, "Mute this site", "Every tab of it, also next time", mute));
        }
        if (!tab.Private)
            foreach (var (kind, name, choice) in RememberedPermissions(tab.Url))
            {
                var row = Rows.Row(this, kind == Ask.Location ? Icons.Globe : Icons.Visibility, name, choice == SitePermission.Allow ? "Allowed" : "Blocked", null);
                row.AddView(Rows.Tonal(this, "Forget", () => { ForgetPermission(tab.Url, kind); sheet.Dismiss(); Say($"{name}: {Sites.Short(tab.Url)} will ask again"); }));
                sheet.AddFull(row);
            }
        sheet.AddFull(Rows.Row(this, Icons.Copy, "Copy link", null, null, () => { sheet.Dismiss(); Copy(tab.Url); }));

        var week = BlockStats.Week().Sum();
        var total = Ui.Label(this, $"{week:N0} blocked this week.", 12, Ui.Muted, Ui.Regular(this), 16);
        total.SetPadding(0, Ui.Dp(this, 12), 0, 0);
        sheet.Add(total);
        sheet.Show();
    }

    /// <summary>A site's cookies (each one set to expire) and its stored data.</summary>
    private void ClearSiteData(Tab tab, bool reload = true)
    {
        try
        {
            var url = tab.Url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
            var cm = CookieManager.Instance!;
            var cookies = cm.GetCookie(url) ?? "";
            var hosts = new[] { u.Host, "." + u.Host, u.Host.StartsWith("www.") ? "." + u.Host[4..] : null }.OfType<string>();
            foreach (var pair in cookies.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = pair.Split('=')[0];
                foreach (var h in hosts) cm.SetCookie(url, $"{name}=; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/; Domain={h}");
                cm.SetCookie(url, $"{name}=; Expires=Thu, 01 Jan 1970 00:00:00 GMT; Path=/");
            }
            cm.Flush();
            WebStorage.Instance?.DeleteOrigin($"{u.Scheme}://{u.Host}");
            if (reload) tab.View?.Reload();
        }
        catch (Exception e) { Crash.Log("clearing a site's data", e); }
    }
}
