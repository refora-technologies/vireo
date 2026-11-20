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
        Action(Icons.Desktop, tab?.DesktopSite == true ? "Mobile site" : "Desktop site", () => { if (tab is not null) ToggleDesktop(tab); });
        Action(Icons.Settings, "Settings", () => Open(PageAssets.SettingsPage));
        sheet.Add(grid);

        if (tab is not null && !tab.IsInternal && tab.Host.Length > 0)
        {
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
        var all = tab.Media.Snapshot().Where(m => m.Showable || m.Status is Vireo.Media.MediaStatus.Protected).ToList();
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

    // ---- Tabs: pictures in a grid ----

    private FrameLayout _tabGrid = null!;
    private LinearLayout _tabList = null!;
    private TextView _segNormal = null!, _segPrivate = null!, _newTabButton = null!;
    private bool _tabsOpen, _gridPrivate;

    private void BuildTabGrid()
    {
        _tabGrid = new FrameLayout(this) { Visibility = ViewStates.Gone, Clickable = true };
        _tabGrid.SetBackgroundColor(Ui.Bg);
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var top = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        top.SetGravity(GravityFlags.CenterVertical);
        top.SetPadding(Ui.Dp(this, 14), Ui.Dp(this, 10), Ui.Dp(this, 14), Ui.Dp(this, 6));
        var seg = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        seg.SetBackgroundDrawable(Ui.Round(this, Ui.Card, 14));
        seg.SetPadding(Ui.Dp(this, 3), Ui.Dp(this, 3), Ui.Dp(this, 3), Ui.Dp(this, 3));
        TextView Seg(string text, bool priv)
        {
            var t = Ui.Label(this, text, 13, Ui.Muted, Ui.SemiBold(this));
            t.SetPadding(Ui.Dp(this, 14), Ui.Dp(this, 8), Ui.Dp(this, 14), Ui.Dp(this, 8));
            t.Clickable = true;
            t.Click += (_, _) => { _gridPrivate = priv; RefreshTabGrid(); };
            seg.AddView(t);
            return t;
        }
        _segNormal = Seg("Tabs", false);
        _segPrivate = Seg("Private", true);
        top.AddView(seg);
        top.AddView(new View(this), Ui.Fill(1));
        var closeAll = Ui.Label(this, "Close all", 13, Ui.Muted, Ui.SemiBold(this));
        closeAll.SetPadding(Ui.Dp(this, 10), Ui.Dp(this, 8), 0, Ui.Dp(this, 8));
        closeAll.Click += (_, _) => Dialogs.Confirm(_gridPrivate ? "Close all private tabs?" : "Close all tabs?", "", ok =>
        {
            if (!ok) return;
            foreach (var t in _tabs.Where(t => t.Private == _gridPrivate).ToList()) CloseTab(t);
            RefreshTabGrid();
        });
        top.AddView(closeAll);
        column.AddView(top);
        var scroll = new ScrollView(this);
        _tabList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabList.SetPadding(Ui.Dp(this, 10), Ui.Dp(this, 4), Ui.Dp(this, 10), Ui.Dp(this, 96));
        scroll.AddView(_tabList);
        column.AddView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));
        _tabGrid.AddView(column);

        _newTabButton = Ui.Label(this, "+  New tab", 15, Ui.AccentInk, Ui.Bold(this));
        _newTabButton.SetPadding(Ui.Dp(this, 22), Ui.Dp(this, 13), Ui.Dp(this, 22), Ui.Dp(this, 13));
        _newTabButton.SetBackgroundDrawable(Ui.Round(this, Ui.Accent, 24));
        _newTabButton.Click += (_, _) => { HideTabGrid(); NewTab(null, isPrivate: _gridPrivate); };
        var fp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal) { BottomMargin = Ui.Dp(this, 22) };
        _tabGrid.AddView(_newTabButton, fp);
        _root.AddView(_tabGrid, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void ShowTabGrid()
    {
        StopEditing();
        _active?.TakePicture();
        _gridPrivate = _active?.Private ?? false;
        _tabsOpen = true;
        RefreshTabGrid();
        _tabGrid.Alpha = 0;
        _tabGrid.Visibility = ViewStates.Visible;
        _tabGrid.Animate()!.Alpha(1).SetDuration(140).Start();
    }

    private void HideTabGrid()
    {
        _tabsOpen = false;
        _tabGrid.Visibility = ViewStates.Gone;
        UpdateTabCount();
    }

    private void RefreshTabGrid()
    {
        _tabList.RemoveAllViews();
        var list = _tabs.Where(t => t.Private == _gridPrivate).ToList();
        _segNormal.Text = $"Tabs {_tabs.Count(t => !t.Private)}";
        _segPrivate.Text = PrivateProfile.Supported ? $"Private {_tabs.Count(t => t.Private)}" : "Private";
        foreach (var (seg, on) in new[] { (_segNormal, !_gridPrivate), (_segPrivate, _gridPrivate) })
        {
            seg.SetTextColor(on ? (_gridPrivate ? Ui.PrivateAccent : Ui.Accent) : Ui.Muted);
            seg.SetBackgroundDrawable(on ? Ui.Round(this, Ui.AccentSoft, 11) : null);
        }
        _newTabButton.Text = _gridPrivate ? "+  New private tab" : "+  New tab";
        if (list.Count == 0)
        {
            var empty = Ui.Label(this, _gridPrivate ? "Private tabs keep no history, cookies or site data. When you close the last one, everything from them is gone." : "No tabs open.", 14, Ui.Muted);
            empty.SetPadding(Ui.Dp(this, 12), Ui.Dp(this, 40), Ui.Dp(this, 12), 0);
            empty.Gravity = GravityFlags.Center;
            _tabList.AddView(empty);
            return;
        }
        LinearLayout? row = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (i % 2 == 0)
            {
                row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                _tabList.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 200)) { BottomMargin = Ui.Dp(this, 10) });
            }
            row!.AddView(TabCard(list[i]), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1) { LeftMargin = i % 2 == 1 ? Ui.Dp(this, 10) : 0 });
        }
        if (list.Count % 2 == 1) row!.AddView(new View(this), new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 1) { LeftMargin = Ui.Dp(this, 10) });
    }

    private View TabCard(Tab tab)
    {
        var card = new FrameLayout(this) { Clickable = true };
        var current = tab == _active;
        card.SetBackgroundDrawable(Ui.Round(this, Ui.Card, 16, current ? (tab.Private ? Ui.PrivateAccent : Ui.Accent) : Ui.Line, current ? 2 : 1));
        card.ClipToOutline = true;
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        head.SetPadding(Ui.Dp(this, 9), Ui.Dp(this, 6), Ui.Dp(this, 2), Ui.Dp(this, 4));
        var fav = new ImageView(this);
        if (tab.Favicon is { } icon) fav.SetImageBitmap(icon); else fav.SetBackgroundDrawable(Ui.Round(this, Ui.Card2, 5));
        head.AddView(fav, new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 7) });
        var title = Ui.Label(this, tab.IsStartPage ? "New tab" : tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url), 12, Ui.Text, Ui.SemiBold(this));
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        head.AddView(title, Ui.Fill(1));
        var close = IconButton(Icons.Close, () => { CloseTab(tab); RefreshTabGrid(); }, out var x, out _, "Close tab");
        x.SetImageDrawable(Ui.Glyph(this, Icons.Close, Ui.Muted, 15));
        head.AddView(close, new LinearLayout.LayoutParams(Ui.Dp(this, 32), Ui.Dp(this, 32)));
        card.AddView(head, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 40), GravityFlags.Top));

        var picture = new ImageView(this);
        picture.SetScaleType(ImageView.ScaleType.CenterCrop);
        if (tab.Picture is { } p) picture.SetImageBitmap(p); else picture.SetBackgroundColor(Ui.Page);
        var pp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent);
        pp.SetMargins(Ui.Dp(this, 6), Ui.Dp(this, 40), Ui.Dp(this, 6), Ui.Dp(this, 6));
        picture.ClipToOutline = true;
        picture.SetBackgroundDrawable(Ui.Round(this, Ui.Page, 10));
        card.AddView(picture, pp);
        if (tab.Life == TabLife.Asleep && !current)
        {
            var asleep = Ui.Label(this, "Asleep", 10.5f, Ui.Muted, Ui.Medium(this));
            asleep.SetPadding(Ui.Dp(this, 7), Ui.Dp(this, 3), Ui.Dp(this, 7), Ui.Dp(this, 3));
            asleep.SetBackgroundDrawable(Ui.Round(this, Color.ParseColor("#99000000"), 8));
            card.AddView(asleep, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Start) { LeftMargin = Ui.Dp(this, 12), BottomMargin = Ui.Dp(this, 12) });
        }
        card.Click += (_, _) => { HideTabGrid(); Show(tab); };
        return card;
    }
}

/// <summary>A panel that slides up from the bottom, over a dimmed page.</summary>
public sealed class Sheet : Dialog
{
    private readonly LinearLayout _body;

    public Sheet(Context context) : base(context, Android.Resource.Style.ThemeMaterialDialog)
    {
        RequestWindowFeature((int)WindowFeatures.NoTitle);
        _body = new LinearLayout(context) { Orientation = Orientation.Vertical };
        _body.SetPadding(Ui.Dp(context, 14), Ui.Dp(context, 10), Ui.Dp(context, 14), Ui.Dp(context, 18));
        var shape = new GradientDrawable();
        shape.SetColor(Android.Graphics.Color.ParseColor("#16211F"));
        var r = Ui.Dp(context, 26);
        shape.SetCornerRadii([r, r, r, r, 0, 0, 0, 0]);
        _body.Background = shape;
        var grab = new View(context);
        grab.SetBackgroundDrawable(Ui.Round(context, Android.Graphics.Color.ParseColor("#3A4B47"), 2));
        _body.AddView(grab, new LinearLayout.LayoutParams(Ui.Dp(context, 38), Ui.Dp(context, 4)) { Gravity = GravityFlags.CenterHorizontal, BottomMargin = Ui.Dp(context, 12) });
        var scroll = new ScrollView(context);
        scroll.AddView(_body);
        SetContentView(scroll);
        SetCanceledOnTouchOutside(true);
        var w = Window!;
        w.SetBackgroundDrawable(new ColorDrawable(Android.Graphics.Color.Transparent));
        w.SetGravity(GravityFlags.Bottom);
        w.SetLayout(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        w.Attributes!.WindowAnimations = Android.Resource.Style.AnimationInputMethod;
        w.SetDimAmount(0.55f);
        w.AddFlags(WindowManagerFlags.DimBehind);
    }

    public void Add(View v) => _body.AddView(v, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
}

/// <summary>Message boxes and choices, drawn by Vireo.</summary>
public sealed class Dialogs(Activity owner)
{
    private AlertDialog.Builder Builder(string title, string message)
    {
        var b = new AlertDialog.Builder(owner, Android.Resource.Style.ThemeMaterialDialogAlert);
        if (title.Length > 0) b.SetTitle(title);
        if (message.Length > 0) b.SetMessage(message);
        return b;
    }

    public void Alert(string title, string message, Action done) =>
        Builder(title, message).SetPositiveButton("OK", (_, _) => done()).SetOnCancelListener(new Cancel(done)).Show();

    public void Confirm(string title, string message, Action<bool> done) =>
        Builder(title, message).SetPositiveButton("OK", (_, _) => done(true)).SetNegativeButton("Cancel", (_, _) => done(false)).SetOnCancelListener(new Cancel(() => done(false))).Show();

    public void Prompt(string title, string message, string value, Action<string?> done)
    {
        var edit = new EditText(owner) { Text = value };
        edit.SetSingleLine(true);
        var box = new FrameLayout(owner);
        box.SetPadding(Ui.Dp(owner, 20), 0, Ui.Dp(owner, 20), 0);
        box.AddView(edit);
        Builder(title, message).SetView(box).SetPositiveButton("OK", (_, _) => done(edit.Text ?? "")).SetNegativeButton("Cancel", (_, _) => done(null)).SetOnCancelListener(new Cancel(() => done(null))).Show();
    }

    public void Choose(string title, List<(string Label, Action Act)> choices)
    {
        var b = new AlertDialog.Builder(owner, Android.Resource.Style.ThemeMaterialDialogAlert);
        b.SetTitle(title.Length > 120 ? title[..120] + "…" : title);
        b.SetItems(choices.Select(c => c.Label).ToArray(), (_, e) => choices[e.Which].Act());
        b.Show();
    }

    private sealed class Cancel(Action done) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => done();
    }
}
