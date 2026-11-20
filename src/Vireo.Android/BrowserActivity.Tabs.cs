using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.Animations;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

/// <summary>
/// The tab screen: every tab as a card with a picture of its page, two to a row. Tap a card to go to it, tap its cross or
/// swipe it sideways to close it, "New tab" at the bottom. Private tabs have their side. Back returns to the page.
/// </summary>
public sealed partial class BrowserActivity
{
    private FrameLayout _tabGrid = null!;
    private LinearLayout _tabList = null!;
    private ScrollView _tabScroll = null!;
    private TextView _segNormal = null!, _segPrivate = null!, _newTabButton = null!, _gridTitle = null!;
    private bool _tabsOpen, _gridPrivate;

    private void BuildTabGrid()
    {
        _tabGrid = new FrameLayout(this) { Visibility = ViewStates.Gone, Clickable = true };
        _tabGrid.SetBackgroundColor(Ui.Bg);

        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabGrid.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Header: the title and Close all, then Tabs / Private.
        var header = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(Ui.Dp(this, 20), Ui.Dp(this, 14), Ui.Dp(this, 10), Ui.Dp(this, 4));
        _gridTitle = Ui.Label(this, "Tabs", 24, Ui.Text, Ui.Bold(this));
        header.AddView(_gridTitle, Ui.Fill(1));
        var closeAll = Ui.Label(this, "Close all", 14, Ui.Muted, Ui.SemiBold(this));
        closeAll.SetPadding(Ui.Dp(this, 12), Ui.Dp(this, 10), Ui.Dp(this, 12), Ui.Dp(this, 10));
        closeAll.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Color.Transparent, 12)));
        closeAll.Clickable = true;
        closeAll.Click += (_, _) => Dialogs.Confirm(_gridPrivate ? "Close all private tabs?" : "Close all tabs?",
            _gridPrivate ? "Everything from them is forgotten." : "", ok =>
        {
            if (!ok) return;
            var closing = _tabs.Where(t => t.Private == _gridPrivate).ToList();
            var kept = closing.Select(t => Close(t, quiet: true)).OfType<ClosedTab>().ToList();
            RefreshTabGrid();
            if (kept.Count > 1)
                Say($"{closing.Count} tabs closed", "Undo", () =>
                {
                    // Back as they were, then the empty start page that took their place goes.
                    var start = _tabs.Where(t => t.IsStartPage && !t.Private).ToList();
                    foreach (var c in kept.AsEnumerable().Reverse()) Reopen(c, front: false);
                    if (_tabs.FirstOrDefault(t => !t.Private && !t.IsStartPage) is { } first) Show(first);
                    foreach (var s in start) if (_tabs.Count > 1) Close(s, quiet: true, keep: false);
                    RefreshTabGrid();
                });
        });
        header.AddView(closeAll);
        column.AddView(header);

        var seg = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        seg.SetBackgroundDrawable(Ui.Round(this, Ui.Card, 16));
        seg.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 4));
        TextView Seg(bool priv)
        {
            var t = Ui.Label(this, "", 14, Ui.Muted, Ui.SemiBold(this));
            t.Gravity = GravityFlags.Center;
            t.SetPadding(0, Ui.Dp(this, 10), 0, Ui.Dp(this, 10));
            t.Clickable = true;
            t.Click += (_, _) => { if (_gridPrivate == priv) return; _gridPrivate = priv; RefreshTabGrid(animate: true); };
            seg.AddView(t, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
            return t;
        }
        _segNormal = Seg(false);
        _segPrivate = Seg(true);
        var segParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent);
        segParams.SetMargins(Ui.Dp(this, 16), Ui.Dp(this, 8), Ui.Dp(this, 16), Ui.Dp(this, 6));
        column.AddView(seg, segParams);

        _tabScroll = new ScrollView(this) { FillViewport = true, VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _tabList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabList.SetPadding(Ui.Dp(this, 12), Ui.Dp(this, 8), Ui.Dp(this, 12), Ui.Dp(this, 110));
        _tabScroll.AddView(_tabList, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(_tabScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        _newTabButton = Ui.Label(this, "", 16, Ui.AccentInk, Ui.Bold(this));
        _newTabButton.Gravity = GravityFlags.Center;
        _newTabButton.SetPadding(Ui.Dp(this, 28), Ui.Dp(this, 15), Ui.Dp(this, 28), Ui.Dp(this, 15));
        _newTabButton.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Ui.Accent, 28)));
        _newTabButton.Elevation = Ui.Dp(this, 8);
        _newTabButton.Clickable = true;
        _newTabButton.Click += (_, _) => { HideTabGrid(); NewTab(null, isPrivate: _gridPrivate); };
        _tabGrid.AddView(_newTabButton, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.CenterHorizontal) { BottomMargin = Ui.Dp(this, 24) });

        _root.AddView(_tabGrid, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void ShowTabGrid()
    {
        StopEditing();
        _active?.TakePicture();
        _gridPrivate = _active?.Private ?? false;
        _tabsOpen = true;
        _tabGrid.Visibility = ViewStates.Visible;
        _tabGrid.BringToFront();
        RefreshTabGrid(animate: true);
        _tabGrid.Alpha = 0;
        _tabGrid.ScaleX = _tabGrid.ScaleY = 1.04f;
        _tabGrid.Animate()!.Alpha(1).ScaleX(1).ScaleY(1).SetDuration(200).SetInterpolator(new DecelerateInterpolator(2f)).Start();
        // The card of the tab on screen, in view.
        _tabScroll.Post(() =>
        {
            var at = _tabs.Where(t => t.Private == _gridPrivate).ToList().IndexOf(_active!);
            if (at >= 2 && _tabList.ChildCount > at / 2) _tabScroll.ScrollTo(0, _tabList.GetChildAt(at / 2)!.Top - Ui.Dp(this, 8));
        });
    }

    private void HideTabGrid()
    {
        if (!_tabsOpen) return;
        _tabsOpen = false;
        _tabGrid.Animate()!.Alpha(0).ScaleX(1.03f).ScaleY(1.03f).SetDuration(170).SetInterpolator(new AccelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(() => { _tabGrid.Visibility = ViewStates.Gone; _tabGrid.ScaleX = _tabGrid.ScaleY = 1; })).Start();
        UpdateTabCount();
    }

    private void RefreshTabGrid(bool animate = false)
    {
        _tabList.RemoveAllViews();
        var list = _tabs.Where(t => t.Private == _gridPrivate).ToList();
        var normal = _tabs.Count(t => !t.Private);
        var priv = _tabs.Count(t => t.Private);
        _segNormal.Text = normal == 1 ? "1 tab" : $"{normal} tabs";
        _segPrivate.Text = priv == 0 ? "Private" : $"Private  {priv}";
        var accent = _gridPrivate ? Ui.PrivateAccent : Ui.Accent;
        foreach (var (seg, on) in new[] { (_segNormal, !_gridPrivate), (_segPrivate, _gridPrivate) })
        {
            seg.SetTextColor(on ? accent : Ui.Muted);
            seg.SetBackgroundDrawable(on ? Ui.Round(this, _gridPrivate ? Color.ParseColor("#2BB9A7FF") : Ui.AccentSoft, 12) : null);
        }
        _gridTitle.Text = _gridPrivate ? "Private tabs" : "Tabs";
        _tabGrid.SetBackgroundColor(_gridPrivate ? Ui.Private : Ui.Bg);
        _newTabButton.Text = _gridPrivate ? "+   New private tab" : "+   New tab";
        _newTabButton.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, accent, 28)));

        if (list.Count == 0)
        {
            var empty = new LinearLayout(this) { Orientation = Orientation.Vertical };
            empty.SetGravity(GravityFlags.CenterHorizontal);
            empty.SetPadding(Ui.Dp(this, 24), Ui.Dp(this, 90), Ui.Dp(this, 24), 0);
            var icon = new ImageView(this);
            icon.SetImageDrawable(Ui.Glyph(this, _gridPrivate ? Icons.Private : Icons.Grid, accent, 40));
            empty.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 56), Ui.Dp(this, 56)) { BottomMargin = Ui.Dp(this, 16) });
            var text = Ui.Label(this, _gridPrivate
                ? "Private tabs keep no history, cookies or site data.\nWhen you close the last one, everything from them is gone."
                : "No tabs open.", 14.5f, Ui.Muted);
            text.Gravity = GravityFlags.Center;
            text.SetLineSpacing(Ui.Dp(this, 4), 1);
            empty.AddView(text);
            _tabList.AddView(empty);
            return;
        }

        // Card size from the screen: two columns with even gaps; pages are taller than wide, so are the cards.
        var gap = Ui.Dp(this, 12);
        var width = (_root.Width > 0 ? _root.Width : Resources!.DisplayMetrics!.WidthPixels) - Ui.Dp(this, 24) - gap;
        var cardW = width / 2;
        var cardH = (int)(cardW * 1.32);
        LinearLayout? row = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (i % 2 == 0)
            {
                row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                _tabList.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, cardH) { BottomMargin = gap });
            }
            var card = TabCard(list[i], cardW, cardH);
            row!.AddView(card, new LinearLayout.LayoutParams(cardW, cardH) { LeftMargin = i % 2 == 1 ? gap : 0 });
            if (animate)
            {
                card.Alpha = 0;
                card.TranslationY = Ui.Dp(this, 14);
                card.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(Math.Min(i, 8) * 28).SetDuration(220).SetInterpolator(new DecelerateInterpolator(2f)).Start();
            }
        }
    }

    private View TabCard(Tab tab, int w, int h)
    {
        var current = tab == _active;
        var accent = tab.Private ? Ui.PrivateAccent : Ui.Accent;
        var card = new FrameLayout(this) { Clickable = true, Elevation = Ui.Dp(this, current ? 6 : 2), ClipToOutline = true };
        card.SetBackgroundDrawable(Ui.Round(this, Ui.Card, 18, current ? accent : Color.ParseColor("#1AFFFFFF"), current ? 2.5f : 1));

        // The page's picture fills the card under a slim title row.
        var picture = new TopCropImage(this);
        if (tab.Picture is { } p) picture.SetImageBitmap(p);
        else picture.SetImageDrawable(Ui.Round(this, Ui.Page, 0));
        var pp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { TopMargin = Ui.Dp(this, 40) };
        card.AddView(picture, pp);

        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        head.SetPadding(Ui.Dp(this, 10), 0, Ui.Dp(this, 2), 0);
        head.SetBackgroundColor(Ui.Card);
        var fav = new ImageView(this);
        if (tab.Favicon is { } icon) fav.SetImageBitmap(icon);
        else fav.SetImageDrawable(Ui.Glyph(this, tab.IsStartPage ? Icons.Search : Icons.Desktop, Ui.Muted, 14));
        fav.SetScaleType(ImageView.ScaleType.FitCenter);
        head.AddView(fav, new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 8) });
        var title = Ui.Label(this, tab.IsStartPage ? "New tab" : tab.IsInternal ? InternalName(tab.Url) : tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url), 12.5f, Ui.Text, Ui.SemiBold(this));
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        head.AddView(title, Ui.Fill(1));
        var close = new ImageView(this) { Clickable = true, ContentDescription = "Close tab" };
        close.SetScaleType(ImageView.ScaleType.Center);
        close.SetImageDrawable(Ui.Glyph(this, Icons.Close, Ui.Muted, 15, stroke: 2.4f));
        close.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Color.Transparent, 18), round: true));
        close.Click += (_, _) => DropCard(card, tab, 1);
        head.AddView(close, new LinearLayout.LayoutParams(Ui.Dp(this, 36), Ui.Dp(this, 36)));
        card.AddView(head, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 40), GravityFlags.Top));

        if (tab.Life == TabLife.Asleep && !current)
        {
            var asleep = Ui.Label(this, "Asleep", 11, Ui.Text, Ui.SemiBold(this));
            asleep.SetPadding(Ui.Dp(this, 9), Ui.Dp(this, 4), Ui.Dp(this, 9), Ui.Dp(this, 4));
            asleep.SetBackgroundDrawable(Ui.Round(this, Color.ParseColor("#B3000000"), 10));
            card.AddView(asleep, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom | GravityFlags.Start) { LeftMargin = Ui.Dp(this, 10), BottomMargin = Ui.Dp(this, 10) });
        }
        if (tab.Playing)
        {
            var playing = new ImageView(this);
            playing.SetImageDrawable(Ui.Glyph(this, Icons.Play, Ui.AccentInk, 12, fill: true));
            playing.SetScaleType(ImageView.ScaleType.Center);
            playing.SetBackgroundDrawable(Ui.Round(this, accent, 12));
            card.AddView(playing, new FrameLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24), GravityFlags.Bottom | GravityFlags.End) { RightMargin = Ui.Dp(this, 10), BottomMargin = Ui.Dp(this, 10) });
        }

        card.Click += (_, _) =>
        {
            card.Animate()!.ScaleX(1.04f).ScaleY(1.04f).SetDuration(110).WithEndAction(new Java.Lang.Runnable(() => { HideTabGrid(); Show(tab); })).Start();
        };
        SwipeToClose(card, tab);
        return card;
    }

    /// <summary>A sideways swipe past a third of the card (or a quick flick) closes the tab.</summary>
    private void SwipeToClose(View card, Tab tab)
    {
        float startX = 0, startY = 0; var swiping = false;
        card.Touch += (_, e) =>
        {
            var ev = e.Event!;
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Down: startX = ev.RawX; startY = ev.RawY; swiping = false; e.Handled = false; return;
                case MotionEventActions.Move:
                    var dx = ev.RawX - startX;
                    if (!swiping && Math.Abs(dx) > Ui.Dp(this, 12) && Math.Abs(dx) > Math.Abs(ev.RawY - startY) * 1.5f) { swiping = true; card.Parent?.RequestDisallowInterceptTouchEvent(true); }
                    if (swiping) { card.TranslationX = dx; card.Alpha = Math.Clamp(1 - Math.Abs(dx) / card.Width, 0.2f, 1); }
                    e.Handled = swiping;
                    return;
                case MotionEventActions.Up or MotionEventActions.Cancel:
                    if (!swiping) { e.Handled = false; return; }
                    if (Math.Abs(card.TranslationX) > card.Width / 3f) DropCard(card, tab, Math.Sign(card.TranslationX));
                    else card.Animate()!.TranslationX(0).Alpha(1).SetDuration(160).Start();
                    e.Handled = true;
                    return;
            }
            e.Handled = false;
        };
    }

    private void DropCard(View card, Tab tab, float direction)
    {
        card.Animate()!.TranslationX(direction * card.Width * 1.2f).Alpha(0).SetDuration(180).SetInterpolator(new AccelerateInterpolator())
            .WithEndAction(new Java.Lang.Runnable(() => { CloseTab(tab, quiet: false); RefreshTabGrid(); })).Start();
    }

    // ---- Recently closed ----

    /// <summary>A closed tab as it can come back: where it was, its address and its back-and-forward history.</summary>
    private sealed record ClosedTab(string Url, string Title, Android.OS.Bundle? State, int At, Bitmap? Picture, Bitmap? Favicon)
    {
        /// <summary>The empty tab opened because this was the last one; it goes again when this comes back.</summary>
        public Tab? Replacement { get; set; }
    }
    private readonly List<ClosedTab> _closed = [];

    /// <summary>Keeps the last ten closed tabs (newest first). Private tabs and empty start pages are never kept.</summary>
    private ClosedTab? Remember(Tab tab, int at)
    {
        if (tab.Private || tab.Url.Length == 0) return null;
        if (tab.IsStartPage && tab.View?.CanGoBack() != true) return null;
        Android.OS.Bundle? state = tab.Saved;
        if (tab.View is { } v) { state = new Android.OS.Bundle(); try { v.SaveState(state); } catch { state = null; } }
        var c = new ClosedTab(tab.Url, tab.Title, state, at, tab.Picture, tab.Favicon);
        _closed.Insert(0, c);
        if (_closed.Count > 10) _closed.RemoveRange(10, _closed.Count - 10);
        return c;
    }

    private void Reopen(ClosedTab c, bool front = true)
    {
        _closed.Remove(c);
        var tab = Made(new Tab { Url = c.Url, Title = c.Title, Saved = c.State, Picture = c.Picture, Favicon = c.Favicon });
        _tabs.Insert(Math.Clamp(c.At, 0, _tabs.Count), tab);
        if (c.Replacement is { IsStartPage: true } r && _tabs.Contains(r) && r.View?.CanGoBack() != true)
        {
            if (_active == r) Show(tab);
            Close(r, quiet: true, keep: false);
        }
        // From the tab screen it comes back as a card (it wakes when tapped); from a page it comes to the front.
        if (front && !_tabsOpen) Show(tab);
        UpdateTabCount();
        if (_tabsOpen) RefreshTabGrid();
    }

    private void ShowRecentlyClosed()
    {
        if (_closed.Count == 0) { Say("No recently closed tabs"); return; }
        Dialogs.Choose("Recently closed", _closed.Select(c => (c.Title.Length > 0 ? c.Title : Sites.Short(c.Url), (Action)(() => Reopen(c)))).ToList());
    }

    // ---- The tabs button: tap for the tab screen, hold for a menu ----

    private void ShowTabsMenu()
    {
        var tab = _active;
        var choices = new List<(string, Action)>
        {
            ("New tab", () => NewTab(null)),
            ("New private tab", () => NewTab(null, isPrivate: true)),
        };
        if (tab is not null) choices.Add(("Close this tab", () => CloseTab(tab, quiet: false)));
        var others = _tabs.Where(t => t != tab && t.Private == (tab?.Private ?? false)).ToList();
        if (others.Count > 0) choices.Add((others.Count == 1 ? "Close the other tab" : $"Close the other {others.Count} tabs", () =>
        {
            var kept = others.Select(t => Close(t, quiet: true)).OfType<ClosedTab>().ToList();
            if (kept.Count == 0) return;
            Say(others.Count == 1 ? "1 tab closed" : $"{others.Count} tabs closed", "Undo", () =>
            {
                foreach (var c in kept.AsEnumerable().Reverse()) Reopen(c, front: false);
            });
        }));
        if (_closed.Count > 0) choices.Add(("Recently closed", ShowRecentlyClosed));
        Dialogs.Choose("Tabs", choices);
    }

    // ---- Swiping the bar: sideways to the next or last tab, up for the tab screen ----

    private void SwipeBarForTabs(GestureBar bar)
    {
        float startX = 0, startY = 0;
        var slop = Ui.Dp(this, 14);
        // The bar takes the touch from its buttons only once the finger has clearly moved (a tap stays a tap).
        bar.Intercept = ev =>
        {
            if (_editing) return false;
            if (ev.ActionMasked == MotionEventActions.Down) { startX = ev.RawX; startY = ev.RawY; return false; }
            return ev.ActionMasked == MotionEventActions.Move && (Math.Abs(ev.RawX - startX) > slop || Math.Abs(ev.RawY - startY) > slop);
        };
        bar.Touch += (_, e) =>
        {
            var ev = e.Event!;
            var dx = ev.RawX - startX; var dy = ev.RawY - startY;
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Move:
                    if (Math.Abs(dx) > Math.Abs(dy) && _pageFrame.Width > 0)
                    {
                        _pageFrame.TranslationX = dx * 0.35f;
                        _pageFrame.Alpha = 1 - Math.Min(0.35f, Math.Abs(dx) / _pageFrame.Width);
                    }
                    else if (_pageFrame.TranslationX != 0) { _pageFrame.TranslationX = 0; _pageFrame.Alpha = 1; }
                    break;
                case MotionEventActions.Up:
                    if (-dy > Ui.Dp(this, 48) && -dy > Math.Abs(dx)) { ResetPageFrame(); ShowTabGrid(); }
                    else if (Math.Abs(dx) > Ui.Dp(this, 72) && Math.Abs(dx) > Math.Abs(dy)) SwitchTabBy(dx < 0 ? 1 : -1, dx < 0);
                    else ResetPageFrame();
                    break;
                case MotionEventActions.Cancel:
                    ResetPageFrame();
                    break;
            }
            e.Handled = true;
        };
    }

    private void ResetPageFrame() => _pageFrame.Animate()!.TranslationX(0).Alpha(1).SetDuration(160).Start();

    /// <summary>The next (or last) tab on the same side (normal or private), sliding in from where the finger went.</summary>
    private void SwitchTabBy(int by, bool toLeft)
    {
        var side = _tabs.Where(t => t.Private == (_active?.Private ?? false)).ToList();
        var at = _active is null ? -1 : side.IndexOf(_active);
        var next = at + by;
        if (at < 0 || next < 0 || next >= side.Count)
        {
            ResetPageFrame();
            Say(next < 0 ? "This is the first tab" : "This is the last tab");
            return;
        }
        var w = _pageFrame.Width;
        _pageFrame.Animate()!.TranslationX(toLeft ? -w * 0.5f : w * 0.5f).Alpha(0).SetDuration(110).WithEndAction(new Java.Lang.Runnable(() =>
        {
            Show(side[next]);
            _pageFrame.TranslationX = toLeft ? w * 0.4f : -w * 0.4f;
            _pageFrame.Animate()!.TranslationX(0).Alpha(1).SetDuration(170).SetInterpolator(new DecelerateInterpolator(2f)).Start();
        })).Start();
    }
}

/// <summary>A row that can take a touch from its children once it turns into a swipe (the address bar).</summary>
public sealed class GestureBar(Android.Content.Context c) : LinearLayout(c)
{
    public Func<MotionEvent, bool>? Intercept { get; set; }
    public override bool OnInterceptTouchEvent(MotionEvent? ev) => ev is not null && (Intercept?.Invoke(ev) ?? false);
}

/// <summary>A picture cropped to its top (a page's top is what tells you which page it is), not its middle.</summary>
public sealed class TopCropImage : ImageView
{
    public TopCropImage(Android.Content.Context c) : base(c) => SetScaleType(ScaleType.Matrix);

    protected override bool SetFrame(int l, int t, int r, int b)
    {
        if (Drawable is { } d && d.IntrinsicWidth > 0)
        {
            var scale = (float)(r - l) / d.IntrinsicWidth;
            var m = new Matrix();
            m.SetScale(scale, scale);
            ImageMatrix = m;
        }
        return base.SetFrame(l, t, r, b);
    }
}
