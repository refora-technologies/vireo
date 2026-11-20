using Android.App;
using Android.Content;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

public sealed partial class BrowserActivity
{
    // ---- The menu: one sheet from the bottom ----

    private void ShowMenu()
    {
        StopEditing();
        var tab = _active;
        var sheet = new Sheet(this);

        // Back, forward, reload, bookmark: the things a phone has no buttons for.
        var nav = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        nav.SetGravity(GravityFlags.Center);
        void NavButton(string glyph, string label, bool enabled, Action act, Color? color = null)
        {
            var b = IconButton(glyph, () => { sheet.Dismiss(); act(); }, out var icon, out _, label);
            icon.SetImageDrawable(Ui.Glyph(this, glyph, enabled ? color ?? Ui.Icon : Ui.Line, 22));
            b.Enabled = enabled;
            nav.AddView(b, new LinearLayout.LayoutParams(0, Ui.Dp(this, 48), 1));
        }
        var view = tab?.View;
        NavButton(Icons.Back, "Back", view?.CanGoBack() ?? false, () => view?.GoBack());
        NavButton(Icons.Forward, "Forward", view?.CanGoForward() ?? false, () => view?.GoForward());
        NavButton(Icons.Reload, "Reload", tab is not null, () => { if (tab?.View is null && tab is not null) Show(tab); else view?.Reload(); });
        var marked = tab is not null && !tab.IsInternal && App.Library.IsBookmarked(tab.Url);
        NavButton(Icons.Star, marked ? "Remove bookmark" : "Bookmark", tab is not null && !tab.IsInternal && !tab.Private, () =>
        {
            if (tab is null) return;
            var on = App.Library.ToggleBookmark(tab.Url, tab.Title);
            Say(on ? "Bookmarked" : "Bookmark removed");
        }, marked ? Ui.Accent : null);
        sheet.Add(nav);

        var grid = new GridLayout(this) { ColumnCount = 4 };
        grid.SetPadding(0, Ui.Dp(this, 6), 0, Ui.Dp(this, 4));
        void Action(string glyph, string label, Action act, bool accent = false)
        {
            var cell = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
            cell.SetGravity(GravityFlags.CenterHorizontal);
            cell.SetPadding(0, Ui.Dp(this, 8), 0, Ui.Dp(this, 8));
            cell.SetBackgroundDrawable(Ui.Pressable(this, new ColorDrawable(Color.Transparent)));
            var icon = new ImageView(this);
            icon.SetScaleType(ImageView.ScaleType.Center);
            icon.SetImageDrawable(Ui.Glyph(this, glyph, accent ? Ui.Accent : Ui.Icon, 21));
            icon.SetBackgroundDrawable(Ui.Round(this, accent ? Ui.AccentSoft : Ui.Card2, 16));
            cell.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 50), Ui.Dp(this, 50)) { BottomMargin = Ui.Dp(this, 7) });
            var text = Ui.Label(this, label, 11.5f, Ui.Icon, Ui.Medium(this));
            text.Gravity = GravityFlags.Center;
            text.SetMaxLines(1);
            cell.AddView(text);
            cell.Click += (_, _) => { sheet.Dismiss(); act(); };
            var lp = new GridLayout.LayoutParams(GridLayout.InvokeSpec(GridLayout.Undefined), GridLayout.InvokeSpec(GridLayout.Undefined, 1f)) { Width = 0 };
            grid.AddView(cell, lp);
        }
        Action(Icons.Plus, "New tab", () => NewTab(null));
        Action(Icons.Private, "Private tab", () => NewTab(null, isPrivate: true));
        Action(Icons.Download, "Downloads", () => Open(PageAssets.DownloadsPage), accent: App.AllDownloads().Any(i => i.State is Vireo.Downloads.DownloadState.Downloading));
        var videos = tab?.Media.ReadyCount ?? 0;
        Action(Icons.Video, videos > 0 ? $"Videos ({videos})" : "Videos", ShowVideos, accent: videos > 0);
        Action(Icons.Bookmark, "Bookmarks", () => Open(PageAssets.BookmarksPage));
        Action(Icons.History, "History", () => Open(PageAssets.HistoryPage));
        Action(Icons.Grid, "Page Grabber", ShowGrabber);
        Action(Icons.Find, "Find in page", StartFind);
        Action(Icons.Share, "Share", () => { if (tab is not null && !tab.IsInternal) ShareText(tab.Url); });
        Action(Icons.Settings, "Settings", () => Open(PageAssets.SettingsPage));
        sheet.Add(grid);

        // This page: what you change while reading it, in reach.
        if (tab is not null && !tab.IsInternal && tab.Host.Length > 0)
        {
            sheet.Add(TextSizeRow());
            sheet.Add(SwitchRow("Dark pages", App.Settings.DarkPages, true, on => { App.Settings.DarkPages = on; App.Settings.Commit(); ApplyPageLook(); }));
            sheet.Add(SwitchRow("Hide cookie notices", App.Settings.HideCookieNotices, true, on =>
            {
                App.Settings.HideCookieNotices = on; App.Settings.Commit();
                Filters.EnsureFresh(this, rebuild: true);
                Say(on ? "Cookie notices are hidden from the next page on" : "Cookie notices are shown again");
            }));
            sheet.Add(SwitchRow("Desktop site", tab.DesktopSite, true, _ => ToggleDesktop(tab)));
            var allowed = Sites.AdsAllowed(tab.Url);
            sheet.Add(SwitchRow($"Block ads on {Sites.Short(tab.Url)}", App.Settings.BlockAds && !allowed, App.Settings.BlockAds, on => SetSiteBlocking(tab, on)));
        }
        var awake = _tabs.Count(t => t.View is not null);
        var asleep = _tabs.Count - awake;
        var memory = Ui.Label(this, $"{_tabs.Count} tabs · {asleep} asleep", 12, Ui.Muted);
        var free = Ui.Label(this, "Free memory", 12.5f, Ui.Accent, Ui.SemiBold(this));
        free.Click += (_, _) => { sheet.Dismiss(); FreeMemory(); };
        sheet.Add(Row(memory, free));
        sheet.Show();
    }

    /// <summary>The page's video and audio, each quality with its own Download button (the same choices as the player's button).</summary>
    public void ShowVideos()
    {
        if (_active is not { } tab) return;
        var sheet = new Sheet(this);
        var all = tab.Media.Snapshot().Where(m => m.Showable || m.Status is Vireo.Media.MediaStatus.Protected || (m.Status == Vireo.Media.MediaStatus.Failed && !m.Quiet)).ToList();
        var title = Ui.Label(this, "Videos and audio on this page", 16, Ui.Text, Ui.Bold(this));
        title.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 2), 0, Ui.Dp(this, 10));
        sheet.Add(title);
        if (all.Count == 0)
        {
            var none = Ui.Label(this, "Nothing to save yet. Press play for a moment: Vireo sees a video when the page asks for it.", 13.5f, Ui.Muted);
            none.SetPadding(Ui.Dp(this, 4), 0, Ui.Dp(this, 4), Ui.Dp(this, 12));
            sheet.Add(none);
        }
        foreach (var m in all.Take(6))
        {
            var head = Ui.Label(this, $"{(m.Live ? "Live stream" : m.IsAudio ? "Audio" : m.KindLabel)}{(m.DurationSec is { } d && d > 0 ? " · " + Vireo.Services.Format.Duration(d) : "")}", 12, Ui.Muted, Ui.SemiBold(this));
            head.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 10), 0, Ui.Dp(this, 4));
            sheet.Add(head);
            if (m.Status == Vireo.Media.MediaStatus.Probing) { sheet.Add(Note("Reading the stream…")); continue; }
            if (m.Status == Vireo.Media.MediaStatus.Protected) { sheet.Add(Note("Protected (DRM): Vireo does not download protected content.")); continue; }
            if (m.Status == Vireo.Media.MediaStatus.Failed) { sheet.Add(Note(MediaHub.Explain(m))); continue; }
            if (m.Download is { } dl) { sheet.Add(Note($"Saving as {dl.FileName}")); continue; }
            var first = true;
            foreach (var c in m.Choices.Take(8))
            {
                var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 8), 0, Ui.Dp(this, 8));
                var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
                texts.AddView(Ui.Label(this, c.Label, 14.5f, Ui.Text, Ui.SemiBold(this)));
                var size = c.SizeBytes is { } b ? (m.Kind == Vireo.Media.MediaKind.File ? "" : "about ") + Vireo.Services.Format.Bytes(b) : "";
                var detail = Ui.Label(this, string.Join(" · ", new[] { c.Detail, size }.Where(s => s.Length > 0)), 11.5f, Ui.Muted);
                detail.SetPadding(0, Ui.Dp(this, 3), 0, 0);
                texts.AddView(detail);
                row.AddView(texts, Ui.Fill(1));
                var go = Ui.Label(this, "Download", 13, first ? Ui.AccentInk : Ui.Text, Ui.Bold(this));
                go.SetPadding(Ui.Dp(this, 14), Ui.Dp(this, 9), Ui.Dp(this, 14), Ui.Dp(this, 9));
                go.SetBackgroundDrawable(Ui.Round(this, first ? Ui.Accent : Ui.Card2, 12));
                var media = m; var choice = c;
                go.Click += (_, _) => { sheet.Dismiss(); tab.Media.Start(media, choice); };
                row.AddView(go);
                sheet.Add(row);
                first = false;
            }
        }
        var where = Ui.Label(this, "Saved to Download/Vireo", 12, Ui.Muted);
        where.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 12), 0, 0);
        sheet.Add(where);
        sheet.Show();

        TextView Note(string text)
        {
            var n = Ui.Label(this, text, 13, Ui.Muted);
            n.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 6));
            return n;
        }
    }

    /// <summary>A page found new video or audio: nothing to redraw but the menu's count (read when it opens).</summary>
    public void MediaChanged(Tab tab) { }

    /// <summary>Text size: smaller, the size, bigger (60% to 200%), for every page.</summary>
    private LinearLayout TextSizeRow()
    {
        var size = Ui.Label(this, $"{App.Settings.TextZoom}%", 14, Ui.Text, Ui.Bold(this));
        size.Gravity = GravityFlags.Center;
        size.SetMinWidth(Ui.Dp(this, 56));
        TextView Step(string label, int by)
        {
            var b = Dialogs.Button(this, label, false);
            b.SetMinWidth(Ui.Dp(this, 44));
            b.SetPadding(Ui.Dp(this, 10), Ui.Dp(this, 8), Ui.Dp(this, 10), Ui.Dp(this, 8));
            b.Click += (_, _) =>
            {
                App.Settings.TextZoom = Math.Clamp(App.Settings.TextZoom + by, 60, 200);
                App.Settings.Commit();
                size.Text = $"{App.Settings.TextZoom}%";
                ApplyPageLook();
            };
            return b;
        }
        var steps = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        steps.SetGravity(GravityFlags.CenterVertical);
        steps.AddView(Step("A-", -10));
        steps.AddView(size);
        steps.AddView(Step("A+", 10));
        var row = Row(Ui.Label(this, "Text size", 14, Ui.Text), steps);
        row.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 8), Ui.Dp(this, 4), Ui.Dp(this, 4));
        return row;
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

    /// <summary>What the shield stopped on this page.</summary>
    private void ShowShield()
    {
        if (_active is not { } tab) return;
        var sheet = new Sheet(this);
        var title = Ui.Label(this, tab.IsInternal ? "Vireo's own page" : Sites.Short(tab.Url), 17, Ui.Text, Ui.Bold(this));
        title.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 4), 0, Ui.Dp(this, 12));
        sheet.Add(title);
        var on = App.Settings.BlockAds && !Sites.AdsAllowed(tab.Url);
        var stats = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        void Stat(string number, string label)
        {
            var box = new LinearLayout(this) { Orientation = Orientation.Vertical };
            box.SetPadding(Ui.Dp(this, 14), Ui.Dp(this, 12), Ui.Dp(this, 14), Ui.Dp(this, 12));
            box.SetBackgroundDrawable(Ui.Round(this, Ui.Card2, 16));
            box.AddView(Ui.Label(this, number, 22, Ui.Text, Ui.Bold(this)));
            var l = Ui.Label(this, label, 11.5f, Ui.Muted);
            l.SetPadding(0, Ui.Dp(this, 4), 0, 0);
            box.AddView(l);
            stats.AddView(box, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Ui.Dp(this, 8) });
        }
        Stat(tab.Ads.ToString(), "ads");
        Stat(tab.Trackers.ToString(), "trackers");
        Stat(tab.Popups.ToString(), "pop-ups");
        sheet.Add(stats);
        if (!tab.IsInternal && tab.Host.Length > 0)
            sheet.Add(SwitchRow("Block ads and trackers on this site", on, App.Settings.BlockAds, v => SetSiteBlocking(tab, v)));
        var total = Ui.Label(this, $"Since Vireo started: {Tab.TotalAds:N0} ads and {Tab.TotalTrackers:N0} trackers stopped. Lists: {Filters.Describe()}.", 12, Ui.Muted);
        total.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 12), Ui.Dp(this, 4), Ui.Dp(this, 4));
        sheet.Add(total);
        sheet.Show();
    }

    private LinearLayout Row(View left, View right)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 14), Ui.Dp(this, 4), Ui.Dp(this, 6));
        row.AddView(left, Ui.Fill(1));
        row.AddView(right);
        return row;
    }

    private LinearLayout SwitchRow(string label, bool on, bool enabled, Action<bool> changed)
    {
        var sw = new Switch(this) { Checked = on, Enabled = enabled };
        sw.ThumbTintList = Android.Content.Res.ColorStateList.ValueOf(Ui.Text);
        sw.TrackTintList = Android.Content.Res.ColorStateList.ValueOf(on ? Ui.Accent : Ui.Card2);
        sw.CheckedChange += (_, e) =>
        {
            sw.TrackTintList = Android.Content.Res.ColorStateList.ValueOf(e.IsChecked ? Ui.Accent : Ui.Card2);
            changed(e.IsChecked);
        };
        var row = Row(Ui.Label(this, label, 14, Ui.Text), sw);
        row.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 12), Ui.Dp(this, 4), Ui.Dp(this, 4));
        return row;
    }
}
