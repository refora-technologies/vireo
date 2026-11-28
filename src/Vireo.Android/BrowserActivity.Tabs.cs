using Android.Animation;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

/// <summary>
/// The tab screen (Signal): a plain dark page of cards, two to a row (3:4 pictures, 12 dp corners), "Tabs | Private" at
/// the top as words with a 2 dp line under the one shown, "Close all" and "New tab" at the bottom. Opening it, the page
/// itself shrinks into its card (a shared element); tapping a card grows that card back into the page.
/// </summary>
public sealed partial class BrowserActivity
{
    private FrameLayout _tabGrid = null!;
    private LinearLayout _tabList = null!, _gridHead = null!, _gridFoot = null!;
    private ScrollView _tabScroll = null!;
    private TextView _segNormal = null!, _segPrivate = null!, _newTabButton = null!, _closeAll = null!;
    private View _segLineNormal = null!, _segLinePrivate = null!;
    private FrameLayout _gridClose = null!;
    private bool _tabsOpen, _gridPrivate, _flying;
    private readonly Dictionary<Tab, (View Card, FrameLayout Thumb)> _cards = [];

    private void BuildTabGrid()
    {
        _tabGrid = new FrameLayout(this) { Visibility = ViewStates.Gone, Clickable = true };
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabGrid.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Tabs | Private, and a cross.
        _gridHead = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _gridHead.SetGravity(GravityFlags.CenterVertical);
        _gridHead.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 4), 0);
        (TextView, View) Seg(bool priv)
        {
            // The words, and under them a 2 dp line as wide as they are, 8 dp above the bottom of the 48 dp target.
            var box = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
            var t = Ui.Label(this, "", 16, Ui.Muted, Ui.Medium(this), 24);
            t.Gravity = GravityFlags.CenterVertical;
            box.AddView(t, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, 0, 1));
            var line = new View(this);
            box.AddView(line, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 2)) { BottomMargin = Ui.Dp(this, 8) });
            box.Click += (_, _) => { if (_gridPrivate == priv) return; _gridPrivate = priv; RefreshTabGrid(animate: true); };
            _gridHead.AddView(box, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)) { RightMargin = Ui.Dp(this, 24) });
            return (t, line);
        }
        (_segNormal, _segLineNormal) = Seg(false);
        (_segPrivate, _segLinePrivate) = Seg(true);
        _gridHead.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        _gridClose = new FrameLayout(this);
        _gridHead.AddView(_gridClose, Ui.Box(this, 48, 48));
        column.AddView(_gridHead, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 56)));

        _tabScroll = new ScrollView(this) { VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _tabList = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabList.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 8), Ui.Dp(this, 16), Ui.Dp(this, 8));
        _tabScroll.AddView(_tabList, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
        column.AddView(_tabScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1));

        // Close all, and New tab (filled in the text colour).
        _gridFoot = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _gridFoot.SetGravity(GravityFlags.CenterVertical);
        _gridFoot.SetPadding(Ui.Dp(this, 4), Ui.Dp(this, 12), Ui.Dp(this, 16), Ui.Dp(this, 16));
        _closeAll = Ui.Label(this, "Close all", 14, Ui.Muted, Ui.SemiBold(this));
        _closeAll.Gravity = GravityFlags.Center;
        _closeAll.SetPadding(Ui.Dp(this, 12), 0, Ui.Dp(this, 12), 0);
        _closeAll.Clickable = true;
        _closeAll.Click += (_, _) => CloseAllOnSide();
        _gridFoot.AddView(_closeAll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        _gridFoot.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        _newTabButton = Ui.Label(this, "New tab", 15, Ui.Bg, Ui.SemiBold(this));
        _newTabButton.Gravity = GravityFlags.CenterVertical;
        _newTabButton.SetPadding(Ui.Dp(this, 14), 0, Ui.Dp(this, 20), 0);
        _newTabButton.CompoundDrawablePadding = Ui.Dp(this, 8);
        _newTabButton.Clickable = true;
        _newTabButton.Click += (_, _) => { var priv = _gridPrivate; LeaveGrid(null); NewTab(null, isPrivate: priv); };
        _gridFoot.AddView(_newTabButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        column.AddView(_gridFoot, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        _root.AddView(_tabGrid, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    private void CloseAllOnSide()
    {
        Dialogs.Confirm(_gridPrivate ? "Close all private tabs?" : "Close all tabs?", _gridPrivate ? "Everything from them is forgotten." : "", "Close all", ok =>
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
    }

    private void PaintGrid()
    {
        _tabGrid.SetBackgroundColor(Ui.Bg);
        _gridClose.RemoveAllViews();
        _gridClose.Clickable = true;
        _gridClose.ContentDescription = "Back to the page";
        _gridClose.SetBackgroundDrawable(Ui.Pressable(this, null));
        _gridClose.AddView(Ui.IconView(this, Icons.Close, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _gridClose.SetOnClickListener(new Click(() => LeaveGrid(_active)));
        _closeAll.SetTextColor(Ui.Muted);
        _closeAll.SetBackgroundDrawable(Ui.Pressable(this, null));
        _newTabButton.SetTextColor(Ui.Bg);
        _newTabButton.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Ui.Text, 12)));
        _newTabButton.SetCompoundDrawablesWithIntrinsicBounds(Ui.Icon(this, Icons.Add, Ui.Bg), null, null, null);
    }

    // ---- Opening: the page shrinks into its card ----

    private void ShowTabGrid()
    {
        if (_tabsOpen || _flying) return;
        StopEditing();
        HideFound();
        _active?.TakePicture();
        _gridPrivate = _active?.Private ?? false;
        _tabsOpen = true;
        PaintGrid();
        RefreshTabGrid();
        _tabGrid.Visibility = ViewStates.Visible;
        _tabGrid.BringToFront();
        // The bar leaves at once.
        _barBox.Animate()!.Alpha(0).TranslationY(Ui.Dp(this, 8)).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
        _tabGrid.Alpha = 0;
        _tabGrid.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
        FadeInCards(except: _active);
        // Once the cards have their places: the current one in view, then the page flies into it.
        _tabGrid.Post(() =>
        {
            var at = _tabs.Where(t => t.Private == _gridPrivate).ToList().IndexOf(_active!);
            if (at >= 2 && _tabList.ChildCount > at / 2) _tabScroll.ScrollTo(0, _tabList.GetChildAt(at / 2)!.Top - Ui.Dp(this, 8));
            _tabGrid.Post(() => { if (_active is { } a && _cards.TryGetValue(a, out var c)) Fly(c.Thumb, toCard: true, then: () => Ring(c.Thumb)); });
        });
    }

    private void FadeInCards(Tab? except)
    {
        var rise = Ui.Dp(this, 8);
        var i = 0;
        foreach (var (tab, (card, _)) in _cards)
        {
            if (tab == except) continue;
            card.Alpha = 0;
            card.TranslationY = rise;
            card.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(110 + Math.Min(i++, 10) * 24).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
        foreach (var v in new View[] { _gridHead, _gridFoot })
        {
            v.Alpha = 0;
            v.Animate()!.Alpha(1).SetStartDelay(80).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
        }
    }

    /// <summary>The ring that marks the tab you came from, once the page has landed in its card.</summary>
    private void Ring(FrameLayout thumb)
    {
        var ring = Ui.Round(this, Color.Transparent, 12, Ui.Text, 2);
        thumb.Foreground = ring;
        ring.Alpha = 0;
        var a = ValueAnimator.OfInt(0, 255)!;
        a.SetDuration(Spring.Fade.Ms);
        a.Update += (_, e) => ring.Alpha = (int)e.Animation.AnimatedValue!;
        a.Start();
    }

    /// <summary>
    /// The shared element: the page (its picture over it, so a page that has not drawn yet never shows white) moves and
    /// shrinks onto the card's picture, its corners growing to 12 dp and its bottom cut to the card's 3:4; or back again.
    /// Only the page's transform and clip change while it moves (no layout), so it stays smooth on a cheap phone.
    /// </summary>
    private void Fly(FrameLayout thumb, bool toCard, Action then)
    {
        var page = _pageFrame;
        if (page.Width == 0 || thumb.Width == 0) { then(); return; }
        _flying = true;
        var from = new int[2]; var to = new int[2];
        page.GetLocationInWindow(from);
        thumb.GetLocationInWindow(to);
        float pw = page.Width, ph = page.Height;
        var scale = thumb.Width / pw;
        float dx = to[0] - from[0], dy = to[1] - from[1];
        var clipBottom = thumb.Height / scale; // in the page's own size
        var radius = Ui.Dp(this, 12) / scale;
        var cover = PictureCover();
        thumb.Alpha = 0;
        page.PivotX = 0; page.PivotY = 0;
        page.TranslationZ = Ui.Dp(this, 12);
        if (OperatingSystem.IsAndroidVersionAtLeast(28)) { page.SetOutlineAmbientShadowColor(Color.Transparent); page.SetOutlineSpotShadowColor(Color.Transparent); }
        var shape = new FlyOutline();
        page.OutlineProvider = shape;
        page.ClipToOutline = true;
        page.BringToFront(); // drawn over the tab screen while it moves
        var spring = Spring.Default;
        var anim = ValueAnimator.OfFloat(toCard ? 0 : 1, toCard ? 1 : 0)!;
        anim.SetDuration(spring.Ms);
        anim.SetInterpolator(spring);
        var barBack = false;
        anim.Update += (_, e) =>
        {
            var p = (float)e.Animation.AnimatedValue!;
            var s = 1 + (scale - 1) * p;
            page.ScaleX = s; page.ScaleY = s;
            page.TranslationX = dx * p; page.TranslationY = dy * p;
            shape.Set(pw, ph + (clipBottom - ph) * p, radius * p);
            page.InvalidateOutline();
            // Coming back: the bar returns when the page is 70% of the way.
            if (!toCard && !barBack && p < 0.3f) { barBack = true; _barBox.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start(); }
        };
        anim.AnimationEnd += (_, _) =>
        {
            page.ScaleX = page.ScaleY = 1;
            page.TranslationX = page.TranslationY = 0;
            page.TranslationZ = 0;
            page.ClipToOutline = false;
            page.OutlineProvider = ViewOutlineProvider.Background;
            thumb.Alpha = 1;
            RestoreOrder();
            if (cover is not null)
            {
                if (toCard) _pageFrame.RemoveView(cover);
                else cover.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).WithEndAction(new Java.Lang.Runnable(() => _pageFrame.RemoveView(cover))).Start();
            }
            _flying = false;
            then();
        };
        anim.Start();
    }

    /// <summary>The tab's picture laid over the page while it moves.</summary>
    private ImageView? PictureCover()
    {
        if (_active?.Picture is not { } bmp) return null;
        var img = new TopCropImage(this);
        img.SetImageBitmap(bmp);
        img.SetBackgroundColor(Ui.Bg);
        _pageFrame.AddView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        return img;
    }

    /// <summary>After the page has flown, the screen's layers go back to their order: the page under everything else.</summary>
    private void RestoreOrder()
    {
        foreach (var v in new View[] { _found, _dimPage, _suggestScroll, _barBox, _findBar, _fullscreen, _tabGrid }) v.BringToFront();
        if (_hub is { } h) h.KeepOnTop();
    }

    private sealed class FlyOutline : ViewOutlineProvider
    {
        private float _w, _h, _r;
        public void Set(float w, float h, float r) { _w = w; _h = h; _r = r; }
        public override void GetOutline(View? view, Outline? outline) => outline?.SetRoundRect(0, 0, (int)_w, (int)Math.Max(1, _h), _r);
    }

    // ---- Leaving: the chosen card grows back into the page ----

    private void HideTabGrid() => LeaveGrid(_active);

    /// <summary>Back to a page: <paramref name="to"/> grows out of its card (null: just fade, for a new tab).</summary>
    private void LeaveGrid(Tab? to)
    {
        if (!_tabsOpen || _flying) return;
        _tabsOpen = false;
        _gridFoot.Animate()!.Alpha(0).SetStartDelay(0).SetDuration(Spring.Quick.Ms).Start();
        if (to is not null && _cards.TryGetValue(to, out var c) && c.Thumb.Width > 0)
        {
            if (to != _active) Show(to);
            else { _barBox.Alpha = 0; }
            // Show() brings the bar back at once: it waits here until the page is nearly home.
            _barBox.Animate()!.Cancel();
            _barBox.Alpha = 0;
            _barBox.TranslationY = Ui.Dp(this, 8);
            c.Thumb.Foreground = null;
            // Start from the card, then run back to the full page.
            Fly(c.Thumb, toCard: false, then: () => { _tabGrid.Visibility = ViewStates.Gone; UpdateTabCount(); });
            _tabGrid.Animate()!.Alpha(0).SetStartDelay(Spring.Fast.Ms / 2).SetDuration(Spring.Fade.Ms).Start();
            return;
        }
        _barBox.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
        _tabGrid.Animate()!.Alpha(0).SetStartDelay(0).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade)
            .WithEndAction(new Java.Lang.Runnable(() => { _tabGrid.Visibility = ViewStates.Gone; RestoreOrder(); })).Start();
        UpdateTabCount();
    }

    private void RefreshTabGrid(bool animate = false)
    {
        _tabList.RemoveAllViews();
        _cards.Clear();
        var list = _tabs.Where(t => t.Private == _gridPrivate).ToList();
        var normal = _tabs.Count(t => !t.Private);
        var priv = _tabs.Count(t => t.Private);
        _segNormal.TextFormatted = Counted("Tabs", normal);
        _segPrivate.TextFormatted = Counted("Private", priv);
        foreach (var (seg, line, on) in new[] { (_segNormal, _segLineNormal, !_gridPrivate), (_segPrivate, _segLinePrivate, _gridPrivate) })
        {
            seg.SetTextColor(on ? Ui.Text : Ui.Muted);
            line.SetBackgroundColor(Ui.Text);
            line.Visibility = on ? ViewStates.Visible : ViewStates.Invisible;
        }
        _newTabButton.Text = _gridPrivate ? "New private tab" : "New tab";
        _closeAll.Visibility = list.Count > 0 ? ViewStates.Visible : ViewStates.Invisible;

        if (list.Count == 0)
        {
            var empty = new LinearLayout(this) { Orientation = Orientation.Vertical };
            empty.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 64), Ui.Dp(this, 8), 0);
            empty.AddView(Ui.IconView(this, _gridPrivate ? Icons.Private : Icons.Tab, Ui.Muted, 32), new LinearLayout.LayoutParams(Ui.Dp(this, 32), Ui.Dp(this, 32)) { BottomMargin = Ui.Dp(this, 16) });
            empty.AddView(Ui.Label(this, _gridPrivate ? "No private tabs" : "No tabs", 22, Ui.Text, Ui.SemiBold(this), 28));
            var text = Ui.Label(this, _gridPrivate
                ? "Private tabs keep no history, cookies or site data. When you close the last one, everything from them is gone."
                : "Open one with New tab.", 14, Ui.Muted, Ui.Regular(this), 20);
            text.SetPadding(0, Ui.Dp(this, 8), 0, 0);
            empty.AddView(text);
            _tabList.AddView(empty);
            return;
        }

        // Two columns, 8 dp apart; 3:4 pictures with a 40 dp title row under them.
        var gap = Ui.Dp(this, 8);
        var width = (_root.Width > 0 ? _root.Width : Resources!.DisplayMetrics!.WidthPixels) - Ui.Dp(this, 32) - gap;
        var cardW = width / 2;
        var thumbH = (int)(cardW * 4 / 3f);
        LinearLayout? row = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (i % 2 == 0)
            {
                row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                _tabList.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = gap });
            }
            var (card, thumb) = TabCard(list[i], cardW, thumbH);
            row!.AddView(card, new LinearLayout.LayoutParams(cardW, ViewGroup.LayoutParams.WrapContent) { LeftMargin = i % 2 == 1 ? gap : 0 });
            _cards[list[i]] = (card, thumb);
            if (animate)
            {
                card.Alpha = 0;
                card.TranslationY = Ui.Dp(this, 8);
                card.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(Math.Min(i, 8) * 24).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            }
        }
    }

    /// <summary>"Tabs 4": the word, then the number in mono.</summary>
    private Java.Lang.ICharSequence Counted(string word, int n)
    {
        var s = new SpannableString(n > 0 ? $"{word} {n}" : word);
        if (n > 0 && OperatingSystem.IsAndroidVersionAtLeast(28))
            s.SetSpan(new Android.Text.Style.TypefaceSpan(Ui.MonoMedium(this)), word.Length + 1, s.Length(), SpanTypes.ExclusiveExclusive);
        return s;
    }

    private (View Card, FrameLayout Thumb) TabCard(Tab tab, int w, int thumbH)
    {
        var card = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };

        // The page's picture, 3:4, cropped to its top.
        var thumb = new FrameLayout(this) { ClipToOutline = true };
        thumb.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 12));
        var picture = new TopCropImage(this);
        if (tab.Picture is { } p) picture.SetImageBitmap(p);
        thumb.AddView(picture, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        if (tab.Picture is null && !tab.IsStartPage)
        {
            // No picture yet (a tab brought back from last time, not opened since): its icon and site, in the middle.
            var stand = new LinearLayout(this) { Orientation = Orientation.Vertical };
            stand.SetGravity(GravityFlags.Center);
            var big = new ImageView(this) { ClipToOutline = true };
            if (tab.Favicon is { } fi) { big.SetImageBitmap(fi); big.SetScaleType(ImageView.ScaleType.FitCenter); }
            else big.SetImageDrawable(Ui.Icon(this, Icons.Globe, Ui.Muted, 24));
            big.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 6));
            stand.AddView(big, new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { BottomMargin = Ui.Dp(this, 8) });
            var site = Ui.Label(this, tab.IsInternal ? InternalName(tab.Url) : Sites.Short(tab.Url), 12, Ui.Muted, Ui.Regular(this), 16);
            site.Gravity = GravityFlags.Center;
            site.SetSingleLine(true);
            site.Ellipsize = TextUtils.TruncateAt.End;
            stand.AddView(site, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { Gravity = GravityFlags.CenterHorizontal });
            stand.SetPadding(Ui.Dp(this, 8), 0, Ui.Dp(this, 8), Ui.Dp(this, 28));
            thumb.AddView(stand, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        }
        if (tab.Life == TabLife.Asleep && tab != _active)
        {
            picture.Alpha = 0.4f;
            var asleep = Ui.Label(this, "Asleep · uses no memory", 12, Ui.Text, Ui.Medium(this));
            asleep.Gravity = GravityFlags.CenterVertical;
            asleep.SetPadding(Ui.Dp(this, 8), 0, Ui.Dp(this, 8), 0);
            asleep.SetBackgroundColor(Ui.Surface);
            thumb.AddView(asleep, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 28), GravityFlags.Bottom));
        }
        if (tab.Playing)
        {
            var playing = Ui.IconView(this, Icons.Music, Ui.Ink, 16);
            playing.SetBackgroundDrawable(Ui.Round(this, Ui.Sig, 12));
            thumb.AddView(playing, new FrameLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24), GravityFlags.Top | GravityFlags.End) { TopMargin = Ui.Dp(this, 8), RightMargin = Ui.Dp(this, 8) });
        }
        card.AddView(thumb, new LinearLayout.LayoutParams(w, thumbH));

        // Its title: a 16 dp icon, the name, and a close.
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        head.SetPadding(Ui.Dp(this, 4), 0, 0, 0);
        var fav = new ImageView(this);
        if (tab.Favicon is { } icon) { fav.SetImageBitmap(icon); fav.SetScaleType(ImageView.ScaleType.FitCenter); }
        else fav.SetImageDrawable(Ui.Icon(this, tab.Private ? Icons.Private : tab.IsStartPage ? Icons.Search : Icons.Globe, Ui.Muted, 14));
        fav.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 4));
        fav.ClipToOutline = true;
        head.AddView(fav, new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 8) });
        var title = Ui.Label(this, tab.IsStartPage ? "New tab" : tab.IsInternal ? InternalName(tab.Url) : tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url), 12, Ui.Text, Ui.Medium(this), 16);
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        head.AddView(title, Ui.Fill(1));
        var close = new FrameLayout(this) { Clickable = true, ContentDescription = "Close tab" };
        close.SetBackgroundDrawable(Ui.Pressable(this, null));
        close.AddView(Ui.IconView(this, Icons.Close, Ui.Muted, 18), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        close.Click += (_, _) => DropCard(card, tab, 1);
        head.AddView(close, new LinearLayout.LayoutParams(Ui.Dp(this, 32), Ui.Dp(this, 40)));
        card.AddView(head, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 40)));

        card.Click += (_, _) => LeaveGrid(tab);
        SwipeToClose(card, tab);
        return (card, thumb);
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
                    else card.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
                    e.Handled = true;
                    return;
            }
            e.Handled = false;
        };
    }

    private void DropCard(View card, Tab tab, float direction)
    {
        card.Animate()!.TranslationX(direction * card.Width * 1.2f).Alpha(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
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
        Dialogs.Choose("", choices);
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

    private void ResetPageFrame() => _pageFrame.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();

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
        _pageFrame.Animate()!.TranslationX(toLeft ? -w * 0.5f : w * 0.5f).Alpha(0).SetDuration(Spring.Quick.Ms).WithEndAction(new Java.Lang.Runnable(() =>
        {
            Show(side[next]);
            _pageFrame.TranslationX = toLeft ? w * 0.4f : -w * 0.4f;
            _pageFrame.Animate()!.TranslationX(0).Alpha(1).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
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
