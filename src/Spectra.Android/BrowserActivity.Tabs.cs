using Android.Animation;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Spectra.Mobile;

/// <summary>
/// The tab screen (Signal): a plain dark page of cards, two to a row (3:4 pictures, 12 dp corners), Tabs and Private at
/// the top in the middle as icons (the one shown says its name), "Close all" and "New tab" at the bottom. Opening it, the page
/// itself shrinks into its card (a shared element); tapping a card grows that card back into the page.
/// </summary>
public sealed partial class BrowserActivity
{
    private FrameLayout _tabGrid = null!;
    private LinearLayout _tabList = null!, _gridHead = null!, _gridFoot = null!;
    private ScrollView _tabScroll = null!;
    private TextView _segCount = null!, _segPrivCount = null!, _segNormalWord = null!, _segPrivateWord = null!, _closeAll = null!;
    // New tab: the plus, and the words in a clipped box (two labels, so one can roll out as the other rolls in).
    private LinearLayout _newTabButton = null!;
    private ImageView _newTabPlus = null!;
    private FrameLayout _newTabWords = null!;
    private TextView _newTabLabel = null!, _newTabOld = null!;
    private ValueAnimator? _newTabAnim;
    private LinearLayout _segs = null!, _segNormal = null!, _segPrivate = null!;
    private ImageView _segMask = null!;
    private bool? _segShown;
    private FrameLayout _gridClose = null!;
    private bool _tabsOpen, _gridPrivate, _flying;
    private readonly Dictionary<Tab, (View Card, FrameLayout Thumb)> _cards = [];

    private void BuildTabGrid()
    {
        _tabGrid = new FrameLayout(this) { Visibility = ViewStates.Gone, Clickable = true };
        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _tabGrid.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Tabs and Private as two icons in the middle; the one shown opens up to say its name. No close button: Back, or
        // a tab, leaves the screen (48 dp kept free at each side, so the pair sits in the true middle).
        _gridHead = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _gridHead.SetGravity(GravityFlags.CenterVertical);
        _gridHead.SetPadding(Ui.Dp(this, 4), 0, Ui.Dp(this, 4), 0);
        _gridHead.AddView(new View(this), new LinearLayout.LayoutParams(Ui.Dp(this, 48), 1));
        _gridHead.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        _segs = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        _segs.SetGravity(GravityFlags.CenterVertical);
        LinearLayout Seg(bool priv, View icon, TextView word)
        {
            var pill = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
            pill.SetGravity(GravityFlags.CenterVertical);
            pill.AddView(icon);
            pill.AddView(word, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(this, 8) });
            pill.Click += (_, _) =>
            {
                if (_gridPrivate == priv) return;
                // No private tabs yet: Private opens one at once (an empty list would only ask you to press New).
                if (priv && !_tabs.Any(t => t.Private)) { LeaveGrid(null); NewTab(null, isPrivate: true); return; }
                SwitchGridSide(priv);
            };
            // 40 dp to see, 48 to touch: the margins give the rest.
            _segs.AddView(pill, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 40)) { LeftMargin = Ui.Dp(this, priv ? 4 : 0), RightMargin = Ui.Dp(this, priv ? 0 : 4), TopMargin = Ui.Dp(this, 4), BottomMargin = Ui.Dp(this, 4) });
            return pill;
        }
        // The tabs icon is the bar's counted square, so it reads as "your tabs" at once.
        _segCount = Ui.Label(this, "", 11, Ui.Text, Ui.MonoMedium(this));
        _segCount.Gravity = GravityFlags.Center;
        _segCount.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, 20), Ui.Dp(this, 20)) { LeftMargin = Ui.Dp(this, 2), RightMargin = Ui.Dp(this, 2) };
        _segNormalWord = Ui.Label(this, "Tabs", 14, Ui.Text, Ui.SemiBold(this), 20);
        _segNormal = Seg(false, _segCount, _segNormalWord);
        var maskBox = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        maskBox.SetGravity(GravityFlags.CenterVertical);
        _segMask = new ImageView(this);
        maskBox.AddView(_segMask, new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)));
        _segPrivCount = Ui.Label(this, "", 12, Ui.Muted, Ui.MonoMedium(this), 16);
        maskBox.AddView(_segPrivCount, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(this, 4) });
        _segPrivateWord = Ui.Label(this, "Private", 14, Ui.Text, Ui.SemiBold(this), 20);
        _segPrivate = Seg(true, maskBox, _segPrivateWord);
        _gridHead.AddView(_segs, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        _gridHead.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        _gridClose = new FrameLayout(this);
        _gridHead.AddView(_gridClose, Ui.Box(this, 48, 48));
        column.AddView(_gridHead, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 56)));

        _tabScroll = new ScrollView(this) { VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _tabScroll.Touch += (_, e) => e.Handled = PullStack(e.Event!);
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
        _newTabButton = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true, ContentDescription = "New tab" };
        _newTabButton.SetGravity(GravityFlags.CenterVertical);
        _newTabButton.SetPadding(Ui.Dp(this, 14), 0, Ui.Dp(this, 20), 0);
        _newTabPlus = new ImageView(this);
        _newTabPlus.SetScaleType(ImageView.ScaleType.Center);
        _newTabButton.AddView(_newTabPlus, new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { RightMargin = Ui.Dp(this, 8) });
        _newTabWords = new FrameLayout(this);
        _newTabWords.SetClipChildren(true);
        _newTabLabel = Ui.Label(this, "New tab", 15, Ui.Bg, Ui.SemiBold(this));
        _newTabOld = Ui.Label(this, "", 15, Ui.Bg, Ui.SemiBold(this));
        foreach (var l in new[] { _newTabLabel, _newTabOld }) { l.SetSingleLine(true); l.Gravity = GravityFlags.CenterVertical; }
        _newTabOld.Visibility = ViewStates.Invisible;
        _newTabWords.AddView(_newTabOld, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent));
        _newTabWords.AddView(_newTabLabel, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.MatchParent));
        // One line tall, so the words leave and arrive through its edges (never two lines on the button at once).
        _newTabButton.AddView(_newTabWords, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 24)));
        _newTabButton.Click += (_, _) => { var priv = _gridPrivate; LeaveGrid(null); NewTab(null, isPrivate: priv); };
        _gridFoot.AddView(_newTabButton, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        BuildShredButton();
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
        _closeAll.SetTextColor(Ui.Muted);
        _closeAll.SetBackgroundDrawable(Ui.Pressable(this, null));
        _newTabLabel.SetTextColor(Ui.Bg);
        _newTabOld.SetTextColor(Ui.Bg);
        _newTabButton.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Ui.Text, 12)));
        _newTabPlus.SetImageDrawable(Ui.Icon(this, Icons.Add, Ui.Bg));
        PaintShredButton();
    }

    // ---- Opening: the page shrinks into its card ----

    private void ShowTabGrid()
    {
        if (_tabsOpen || _flying) return;
        StopEditing();
        _dock.Close();
        HideFound();
        // Background play off: the tab screen pauses what is playing.
        if (!App.Settings.BackgroundPlay) PauseAll(except: null);
        _active?.TakePicture();
        _gridPrivate = _active?.Private ?? false;
        _tabsOpen = true;
        GroupTabs();
        PaintGrid();
        RefreshTabGrid();
        _tabScroll.Animate()?.Cancel();
        _tabScroll.TranslationX = 0;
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
            ScrollToActive();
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
        // Every layer that sits over the page, in its place (the dock and its dim too, or the page would cover them).
        foreach (var v in new View?[] { _found, _dimPage, _suggestScroll, _dockScrim, _dock, _barBox, _hint, _findBar, _fullscreen, _tabGrid }) v?.BringToFront();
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

    private void RefreshTabGrid(bool animate = false, bool slide = false)
    {
        _tabList.RemoveAllViews();
        _cards.Clear();
        _groupViews.Clear();
        _deck = _deckFront = _deckLabel = null;
        _deckHint = null;
        _deckBacks = [];
        var list = _tabs.Where(t => t.Private == _gridPrivate).ToList();
        var normal = _tabs.Count(t => !t.Private);
        var priv = _tabs.Count(t => t.Private);
        PaintSegs(normal, priv, animate);
        NewTabWords(_gridPrivate ? "New private tab" : "New tab", animate && slide);
        _closeAll.Visibility = list.Count > 0 ? ViewStates.Visible : ViewStates.Invisible;
        ShowShredButton(!_gridPrivate && list.Count > 0);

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
        var shown = 0;
        if (!_gridPrivate && ShownGroups(list) is { } groups) { BuildGrouped(groups, cardW, thumbH, gap, animate && !slide); return; }
        AddCardRows(list, cardW, thumbH, gap, animate && !slide, ref shown);
    }

    /// <summary>The cards two to a row; returns the rows it added.</summary>
    private List<View> AddCardRows(List<Tab> list, int cardW, int thumbH, int gap, bool rise, ref int shown)
    {
        var rows = new List<View>();
        LinearLayout? row = null;
        for (var i = 0; i < list.Count; i++)
        {
            if (i % 2 == 0)
            {
                row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
                _tabList.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = gap });
                rows.Add(row);
            }
            var (card, thumb) = TabCard(list[i], cardW, thumbH);
            row!.AddView(card, new LinearLayout.LayoutParams(cardW, ViewGroup.LayoutParams.WrapContent) { LeftMargin = i % 2 == 1 ? gap : 0 });
            _cards[list[i]] = (card, thumb);
            if (rise)
            {
                card.Alpha = 0;
                card.TranslationY = Ui.Dp(this, 8);
                card.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(Math.Min(shown, 8) * 24).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            }
            shown++;
        }
        return rows;
    }

    /// <summary>
    /// Changing between Tabs and Private, the whole grid moves sideways like turning a page: what was shown slides out
    /// (a picture of it) while the other side slides in after it, 24 dp behind, on the default spring. Private is to the
    /// right of Tabs, so going to Private moves everything left.
    /// </summary>
    private void SwitchGridSide(bool priv)
    {
        int w = _tabScroll.Width, h = _tabScroll.Height;
        ImageView? old = null;
        Bitmap? picture = null;
        if (w > 0 && h > 0)
        {
            try
            {
                picture = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;
                using (var canvas = new Canvas(picture))
                {
                    canvas.Translate(-_tabScroll.ScrollX, -_tabScroll.ScrollY);
                    _tabScroll.Draw(canvas);
                }
                old = new ImageView(this);
                old.SetScaleType(ImageView.ScaleType.FitXy!);
                old.SetImageBitmap(picture);
                _tabGrid.AddView(old, new FrameLayout.LayoutParams(w, h) { TopMargin = _tabScroll.Top, LeftMargin = _tabScroll.Left });
            }
            catch { old = null; picture?.Recycle(); picture = null; }
        }
        _gridPrivate = priv;
        RefreshTabGrid(animate: true, slide: true);
        _tabScroll.ScrollTo(0, 0);
        var dir = priv ? 1 : -1;
        var dist = Math.Max(w, Resources!.DisplayMetrics!.WidthPixels) + Ui.Dp(this, 24);
        _tabScroll.Animate()?.Cancel();
        _tabScroll.TranslationX = dir * dist;
        _tabScroll.Animate()!.TranslationX(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        if (old is null) return;
        old.Animate()!.TranslationX(-dir * dist).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default)
            .WithEndAction(new Java.Lang.Runnable(() => { _tabGrid.RemoveView(old); old.SetImageDrawable(null); picture?.Recycle(); }))!.Start();
    }

    /// <summary>
    /// The two icons at the top: the side shown is lit (a 40 dp pill in the knob colour) and says its name; the other is
    /// only its icon. Switching sides, the lit pill widens to show its name while the other narrows (its name fading),
    /// on the default spring, and the lit colour moves across. The pills clip their names, so nothing spills.
    /// </summary>
    private void PaintSegs(int normal, int priv, bool animate)
    {
        var move = animate && _segShown is { } was && was != _gridPrivate;
        _segShown = _gridPrivate;

        var nc = _gridPrivate ? Ui.Muted : Ui.Text;
        var pc = _gridPrivate ? Ui.Text : Ui.Muted;
        _segCount.Text = normal > 99 ? "99+" : normal.ToString();
        _segCount.SetTextSize(Android.Util.ComplexUnitType.Sp, normal > 99 ? 8 : normal > 9 ? 10 : 11);
        _segCount.SetTextColor(nc);
        _segCount.SetBackgroundDrawable(Ui.Round(this, Color.Transparent, 4, nc, 1.5f));
        _segMask.SetImageDrawable(Ui.Icon(this, Icons.Private, pc));
        // The number of private tabs shows beside the mask while that side is not shown (and there are some).
        _segPrivCount.Text = priv.ToString();
        _segPrivCount.SetTextColor(pc);
        _segPrivCount.Visibility = priv > 0 && !_gridPrivate ? ViewStates.Visible : ViewStates.Gone;
        _segPrivateWord.TextFormatted = Counted("Private", priv);
        _segNormal.ContentDescription = normal == 1 ? "Tabs, 1 open" : $"Tabs, {normal} open";
        _segPrivate.ContentDescription = priv == 1 ? "Private tabs, 1 open" : $"Private tabs, {priv} open";

        foreach (var (pill, word, on) in new[] { (_segNormal, _segNormalWord, !_gridPrivate), (_segPrivate, _segPrivateWord, _gridPrivate) })
        {
            word.SetTextColor(Ui.Text);
            var icon = pill.GetChildAt(0)!;
            var u = View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified);
            icon.Measure(u, u);
            word.Measure(u, u);
            // The name keeps its full width while the pill opens or closes over it (the pill clips it), so it is never
            // squeezed into the room it has so far, which made it wrap and jump mid-way.
            word.SetMaxLines(1);
            word.LayoutParameters = new LinearLayout.LayoutParams(word.MeasuredWidth, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(this, 8) };
            // A fixed-size icon (the counted square) has its size in its layout, not in an unbounded measure.
            var iconW = (icon.LayoutParameters is { Width: > 0 } fixedLp ? fixedLp.Width : icon.MeasuredWidth) + (icon.LayoutParameters is ViewGroup.MarginLayoutParams m ? m.LeftMargin + m.RightMargin : 0);
            var to = on ? Ui.Dp(this, 12 + 8 + 16) + iconW + word.MeasuredWidth : Ui.Dp(this, 24) + iconW;
            pill.SetPadding(Ui.Dp(this, 12), 0, 0, 0);
            pill.Selected = on;
            var lp = (LinearLayout.LayoutParams)pill.LayoutParameters!;

            var lit = Ui.Round(this, Ui.Knob, 20);
            pill.SetBackgroundDrawable(Ui.Pressable(this, lit, radiusDp: 20));
            if (move && lp.Width > 0)
            {
                var from = lp.Width;
                lit.Alpha = on ? 0 : 255;
                word.Alpha = on ? 0 : 1;
                var a = ValueAnimator.OfFloat(0, 1)!;
                a.SetDuration(Spring.Default.Ms);
                a.SetInterpolator(Spring.Default);
                a.Update += (_, e) =>
                {
                    var f = (float)e.Animation.AnimatedValue!;
                    lp.Width = (int)Math.Round(from + (to - from) * f);
                    pill.LayoutParameters = lp;
                    lit.Alpha = (int)Math.Round(255 * (on ? f : 1 - f));
                    word.Alpha = on ? f : 1 - f;
                };
                a.Start();
            }
            else
            {
                lp.Width = to;
                pill.LayoutParameters = lp;
                lit.Alpha = on ? 255 : 0;
                word.Alpha = on ? 1 : 0;
            }
        }
    }

    /// <summary>
    /// The New tab button's words change with the side: the old words roll out (up toward Private, down coming back)
    /// as the new ones roll in from the other edge, the plus stays where it is, and the button's width glides to fit,
    /// all on the default spring. The words are clipped to their box, so nothing spills over the button's edge.
    /// </summary>
    private void NewTabWords(string text, bool animate)
    {
        if (_newTabLabel.Text == text && _newTabAnim is null) return;
        _newTabAnim?.Cancel();
        _newTabAnim = null;
        var u = View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified);
        var oldText = _newTabLabel.Text ?? "";
        var from = _newTabWords.Width > 0 ? _newTabWords.Width : (int)_newTabLabel.Paint!.MeasureText(oldText);
        _newTabLabel.Text = text;
        _newTabButton.ContentDescription = text;
        _newTabLabel.Measure(u, u);
        var to = _newTabLabel.MeasuredWidth;
        var lp = (LinearLayout.LayoutParams)_newTabWords.LayoutParameters!;
        if (!animate || from <= 0 || oldText.Length == 0)
        {
            lp.Width = to; _newTabWords.LayoutParameters = lp;
            _newTabLabel.TranslationY = 0; _newTabLabel.Alpha = 1;
            _newTabOld.Visibility = ViewStates.Invisible;
            return;
        }
        _newTabOld.Text = oldText;
        _newTabOld.Visibility = ViewStates.Visible;
        var dir = text.Contains("private") ? -1 : 1; // toward Private the words go up; back, they come down
        var shift = Ui.Dp(this, 24);
        var a = ValueAnimator.OfFloat(0, 1)!;
        a.SetDuration(Spring.Default.Ms);
        a.SetInterpolator(Spring.Default);
        a.Update += (_, e) =>
        {
            var f = (float)e.Animation.AnimatedValue!;
            lp.Width = (int)Math.Round(from + (to - from) * f);
            _newTabWords.LayoutParameters = lp;
            _newTabOld.TranslationY = dir * shift * f;
            _newTabOld.Alpha = Math.Clamp(1 - f * 1.6f, 0, 1);
            _newTabLabel.TranslationY = -dir * shift * (1 - f);
            _newTabLabel.Alpha = Math.Clamp((f - 0.15f) / 0.85f, 0, 1);
        };
        a.AnimationEnd += (_, _) =>
        {
            if (_newTabAnim != a) return;
            _newTabAnim = null;
            _newTabOld.Visibility = ViewStates.Invisible;
            _newTabLabel.TranslationY = 0; _newTabLabel.Alpha = 1;
        };
        _newTabAnim = a;
        a.Start();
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

    // ---- The bar's gestures: pull it up for the dock, sideways for the next or last tab ----

    private void SwipeBarForTabs(GestureBar bar)
    {
        float startX = 0, startY = 0;
        var mode = 0; // 0 not yet known, 1 up (the dock), 2 sideways (tabs)
        var openAtStart = false;
        VelocityTracker? vt = null;
        var slop = Ui.Dp(this, 10);
        // The bar takes the touch from its buttons only once the finger has clearly moved (a tap stays a tap).
        bar.Intercept = ev =>
        {
            if (_editing || _compact) return false;
            if (ev.ActionMasked == MotionEventActions.Down) { startX = ev.RawX; startY = ev.RawY; mode = 0; return false; }
            return ev.ActionMasked == MotionEventActions.Move && (Math.Abs(ev.RawX - startX) > slop || Math.Abs(ev.RawY - startY) > slop);
        };
        bar.Touch += (_, e) =>
        {
            var ev = e.Event!;
            var dx = ev.RawX - startX; var dy = ev.RawY - startY;
            vt ??= VelocityTracker.Obtain();
            vt!.AddMovement(ev);
            switch (ev.ActionMasked)
            {
                case MotionEventActions.Move:
                    if (mode == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > slop)
                    {
                        mode = Math.Abs(dy) > Math.Abs(dx) ? 1 : 2;
                        openAtStart = _dock.IsOpen;
                        HintUsed();
                        if (mode == 1) HideFound();
                    }
                    if (mode == 1) _dock.Drag(-dy + (openAtStart ? Ui.Dp(this, 88) : 0), ev.RawX);
                    else if (mode == 2) SideDrag(dx);
                    break;
                case MotionEventActions.Up or MotionEventActions.Cancel:
                    vt.ComputeCurrentVelocity(1000);
                    var cancel = ev.ActionMasked == MotionEventActions.Cancel;
                    if (mode == 1) _dock.Release(cancel ? 1 : vt.YVelocity);
                    else if (mode == 2) { if (cancel) SideCancel(); else SideRelease(dx, vt.XVelocity); }
                    vt.Recycle(); vt = null;
                    mode = 0;
                    break;
            }
            e.Handled = true;
        };
    }
}

/// <summary>Where tabs still playing wait behind the page on screen: never touched, never focused.</summary>
public sealed class Backstage : FrameLayout
{
    public Backstage(Android.Content.Context c) : base(c) => DescendantFocusability = DescendantFocusability.BlockDescendants;
    public override bool OnInterceptTouchEvent(MotionEvent? ev) => true;
    public override bool OnTouchEvent(MotionEvent? e) => false;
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
