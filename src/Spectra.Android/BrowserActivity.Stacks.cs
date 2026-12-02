using Android.Text;
using Android.Views;
using Android.Widget;
using Color = Android.Graphics.Color;

namespace Spectra.Mobile;

/// <summary>
/// Older tabs step back. With more than 12 tabs, some not looked at since yesterday, the tab screen shows the newest group
/// (Today, then Yesterday, This week, Older) and the next older group waits in a stack above it, its newest tab in front,
/// peeking in as the screen opens. Tap the stack, or pull down past the top (its cards fan out; ready at 72 dp): it opens in
/// place, every card flying out of the stack into its place, and the next stack appears above. Each group can be closed at
/// once. Tabs move between groups only when the screen opens. Not on the Private side.
/// </summary>
public sealed partial class BrowserActivity
{
    private sealed record TabGroup(string Label, List<Tab> Tabs);
    private List<TabGroup>? _groups;
    private int _groupsOpen = 1;
    private readonly Dictionary<TabGroup, List<View>> _groupViews = [];
    private View? _deck, _deckFront, _deckLabel;
    private View[] _deckBacks = [];
    private TextView? _deckHint;
    private string _deckHintText = "";
    private float _stackPullFrom = -1, _stretch;
    private bool _stackPulling, _stackPullReady;

    /// <summary>Sorts the tabs into groups by when they were last looked at (only when the screen opens).</summary>
    private void GroupTabs()
    {
        _groups = null;
        _groupsOpen = 1;
        var list = _tabs.Where(t => !t.Private).ToList();
        if (list.Count <= 12) return;
        var today = DateTime.Today;
        string Label(Tab t) => t.LastShown >= today ? "Today" : t.LastShown >= today.AddDays(-1) ? "Yesterday" : t.LastShown >= today.AddDays(-7) ? "This week" : "Older";
        var groups = new[] { "Older", "This week", "Yesterday", "Today" }.Select(l => new TabGroup(l, list.Where(t => Label(t) == l).ToList())).Where(g => g.Tabs.Count > 0).ToList();
        if (groups.Count < 2) return;
        // The tab you are on is always shown: its group and every newer one start open.
        var at = _active is { Private: false } a ? groups.FindIndex(g => g.Tabs.Contains(a)) : -1;
        _groupsOpen = at < 0 ? 1 : groups.Count - at;
        if (_groupsOpen >= groups.Count) return;
        _groups = groups;
    }

    /// <summary>The groups as they are now: closed tabs leave theirs, and a group left empty goes.</summary>
    private List<TabGroup>? ShownGroups(List<Tab> list)
    {
        if (_groups is null) return null;
        var open = _groups.Skip(_groups.Count - _groupsOpen).ToList();
        foreach (var g in _groups) g.Tabs.RemoveAll(t => !list.Contains(t));
        var grouped = _groups.SelectMany(g => g.Tabs).ToHashSet();
        if (list.Where(t => !grouped.Contains(t)).ToList() is { Count: > 0 } extra) _groups[^1].Tabs.AddRange(extra);
        _groups.RemoveAll(g => g.Tabs.Count == 0);
        _groupsOpen = Math.Max(1, open.Count(g => g.Tabs.Count > 0));
        if (_groups.Count < 2) { _groups = null; return null; }
        _groupsOpen = Math.Min(_groupsOpen, _groups.Count);
        return _groups;
    }

    private void BuildGrouped(List<TabGroup> groups, int cardW, int thumbH, int gap, bool rise)
    {
        var waiting = groups.Count - _groupsOpen;
        if (waiting > 0) _tabList.AddView(Deck(groups[waiting - 1], groups.Take(waiting - 1).Sum(g => g.Tabs.Count), cardW), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Ui.Dp(this, 8) });
        var shown = 0;
        for (var gi = waiting; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            var head = GroupHead(g);
            _tabList.AddView(head, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 48)));
            var views = new List<View> { head };
            views.AddRange(AddCardRows(g.Tabs, cardW, thumbH, gap, rise, ref shown));
            _groupViews[g] = views;
        }
    }

    /// <summary>A group's name and count, and "Close N".</summary>
    private View GroupHead(TabGroup g)
    {
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        var name = Ui.Label(this, g.Label, 14, Ui.Text, Ui.SemiBold(this), 20);
        head.AddView(name);
        var count = Ui.Label(this, g.Tabs.Count.ToString(), 12, Ui.Muted, Ui.MonoMedium(this), 16);
        head.AddView(count, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(this, 6) });
        head.AddView(new View(this), new LinearLayout.LayoutParams(0, 1, 1));
        var close = Ui.Label(this, $"Close {g.Tabs.Count}", 14, Ui.Muted, Ui.SemiBold(this));
        close.Gravity = GravityFlags.Center;
        close.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 4), 0);
        close.Clickable = true;
        close.ContentDescription = $"Close the {g.Tabs.Count} tabs from {g.Label.ToLowerInvariant()}";
        close.SetBackgroundDrawable(Ui.Pressable(this, null));
        close.Click += (_, _) => CloseGroup(g);
        head.AddView(close, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        return head;
    }

    private void CloseGroup(TabGroup g)
    {
        var closing = g.Tabs.Where(_tabs.Contains).ToList();
        var kept = closing.Select(t => Close(t, quiet: true)).OfType<ClosedTab>().ToList();
        RefreshTabGrid(animate: true);
        if (kept.Count == 0) return;
        Say(kept.Count == 1 ? "1 tab closed" : $"{kept.Count} tabs closed", "Undo", () =>
        {
            var start = _tabs.Where(t => t.IsStartPage && !t.Private).ToList();
            foreach (var c in kept.AsEnumerable().Reverse()) Reopen(c, front: false);
            foreach (var s in start) if (_tabs.Count > kept.Count) Close(s, quiet: true, keep: false);
            GroupTabs();
            RefreshTabGrid();
        });
    }

    /// <summary>The stack: two cards behind, the group's newest tab in front (its picture), its name, count and a hint.</summary>
    private View Deck(TabGroup g, int older, int cardW)
    {
        var box = new LinearLayout(this) { Orientation = Orientation.Vertical, Clickable = true };
        box.SetGravity(GravityFlags.CenterHorizontal);
        box.SetPadding(0, Ui.Dp(this, 16), 0, Ui.Dp(this, 4));
        box.ContentDescription = $"{g.Label}, {g.Tabs.Count} tabs. Opens them.";
        var frontH = (int)(cardW * .62f);
        var stack = new FrameLayout(this);
        var backs = new List<View>();
        for (var k = 2; k >= 1; k--)
        {
            var back = new View(this);
            back.SetBackgroundDrawable(Ui.Round(this, ShredPlay.Mix(Ui.Surface2, Ui.Bg, k == 2 ? .55f : .25f), 12));
            back.TranslationY = -Ui.Dp(this, 8) * k;
            var inset = Ui.Dp(this, 8) * k;
            stack.AddView(back, new FrameLayout.LayoutParams(cardW - 2 * inset, frontH, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
            backs.Add(back);
        }
        _deckBacks = [backs[1], backs[0]];

        var newest = g.Tabs[^1];
        var front = new LinearLayout(this) { Orientation = Orientation.Vertical, ClipToOutline = true };
        front.SetBackgroundDrawable(Ui.Round(this, Ui.Surface, 12));
        var head = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        head.SetGravity(GravityFlags.CenterVertical);
        head.SetPadding(Ui.Dp(this, 10), 0, Ui.Dp(this, 10), 0);
        var fav = new ImageView(this) { ClipToOutline = true };
        if (newest.Favicon is { } icon) { fav.SetImageBitmap(icon); fav.SetScaleType(ImageView.ScaleType.FitCenter); }
        else fav.SetImageDrawable(Ui.Icon(this, newest.IsStartPage ? Icons.Search : Icons.Globe, Ui.Muted, 14));
        fav.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 4));
        head.AddView(fav, new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 8) });
        var title = Ui.Label(this, newest.IsStartPage ? "New tab" : newest.IsInternal ? InternalName(newest.Url) : newest.Title.Length > 0 ? newest.Title : Sites.Short(newest.Url), 12, Ui.Text, Ui.Medium(this), 16);
        title.SetSingleLine(true);
        title.Ellipsize = TextUtils.TruncateAt.End;
        head.AddView(title, Ui.Fill(1));
        front.AddView(head, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 32)));
        var pic = new FrameLayout(this) { ClipToOutline = true };
        pic.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 8));
        if (newest.Picture is { } p)
        {
            var img = new TopCropImage(this);
            img.SetImageBitmap(p);
            pic.AddView(img, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        }
        front.AddView(pic, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1) { LeftMargin = Ui.Dp(this, 6), RightMargin = Ui.Dp(this, 6), BottomMargin = Ui.Dp(this, 6) });
        stack.AddView(front, new FrameLayout.LayoutParams(cardW, frontH, GravityFlags.Bottom | GravityFlags.CenterHorizontal));
        box.AddView(stack, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, frontH + Ui.Dp(this, 16)));

        var label = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        label.SetGravity(GravityFlags.CenterVertical);
        label.AddView(Ui.Label(this, g.Label, 14, Ui.Text, Ui.SemiBold(this), 20));
        label.AddView(Ui.Label(this, g.Tabs.Count.ToString(), 12, Ui.Muted, Ui.MonoMedium(this), 16), new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { LeftMargin = Ui.Dp(this, 6) });
        box.AddView(label, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(this, 8) });
        _deckHintText = "Tap or pull down" + (older > 0 ? $" · {older} older after this" : "");
        var hint = Ui.Label(this, _deckHintText, 12, Ui.Muted, Ui.Regular(this), 16);
        hint.Gravity = GravityFlags.Center;
        box.AddView(hint, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Ui.Dp(this, 2) });
        box.Click += (_, _) => Unfold();
        _deck = box;
        _deckFront = front;
        _deckLabel = label;
        _deckHint = hint;
        return box;
    }

    /// <summary>
    /// The tab screen opens on the tab you were on. With a stack above, it also keeps the stack's lower edge in sight
    /// (48 dp of it), as long as the tab you were on still fits on the screen.
    /// </summary>
    private void ScrollToActive()
    {
        var y = 0;
        if (_active is { } a && _cards.TryGetValue(a, out var c) && c.Card.Parent is View row)
        {
            y = Math.Max(0, row.Top - Ui.Dp(this, 8));
            if (_deck is { } d)
            {
                var cue = Math.Max(0, d.Bottom - Ui.Dp(this, 48));
                if (cue < y && row.Bottom - cue <= _tabScroll.Height) y = cue;
            }
        }
        else if (_deck is { } d) y = Math.Max(0, d.Bottom - Ui.Dp(this, 48));
        _tabScroll.ScrollTo(0, y);
    }

    /// <summary>
    /// Opens the stack in place: its group appears where the stack's label was, each card flying out of the stack's front
    /// card into its place (24 ms apart), the groups under it moving down to their new places, the next stack fading in.
    /// </summary>
    private void Unfold()
    {
        if (_groups is null || _deckFront is null || _deckLabel is null || _groupsOpen >= _groups.Count) return;
        var front = Where(_deckFront);
        var frontW = _deckFront.Width;
        var labelY = Where(_deckLabel).Y;
        var below = _groups[_groups.Count - _groupsOpen];
        var belowY = _groupViews.TryGetValue(below, out var bv) ? Where(bv[0]).Y : 0;
        var opening = _groups[_groups.Count - _groupsOpen - 1];
        var lift = _tabList.TranslationY;
        _groupsOpen++;
        RefreshTabGrid();
        _root.PerformHapticFeedback(FeedbackConstants.ContextClick);
        OnNextDraw(_tabList, () =>
        {
            if (!_groupViews.TryGetValue(opening, out var views)) return;
            // Its heading where the stack's label was; what scrolling cannot reach is made up by the list's own offset.
            var want = _tabScroll.ScrollY + (Where(views[0]).Y - labelY) - (int)lift;
            var max = Math.Max(0, _tabList.Height - _tabScroll.Height);
            var to = Math.Clamp(want, 0, max);
            _tabScroll.ScrollTo(0, to);
            _tabList.TranslationY = to - want;
            if (_tabList.TranslationY != 0) _tabList.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            if (Android.Provider.Settings.Global.GetFloat(ContentResolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0f) return;
            var k = 0;
            foreach (var tab in opening.Tabs)
            {
                if (!_cards.TryGetValue(tab, out var c)) continue;
                var card = c.Card;
                var at = Where(card);
                card.PivotX = 0;
                card.PivotY = 0;
                var s = card.Width > 0 ? (float)frontW / card.Width : 1;
                card.ScaleX = card.ScaleY = s;
                card.TranslationX = front.X - at.X;
                card.TranslationY = front.Y - at.Y;
                card.Animate()!.TranslationX(0).TranslationY(0).ScaleX(1).ScaleY(1).SetStartDelay(Math.Min(k++, 10) * 24).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            }
            if (_groupViews.TryGetValue(below, out var moved) && moved.Count > 0)
            {
                var dy = belowY - Where(moved[0]).Y;
                var after = false;
                for (var i = 0; i < _tabList.ChildCount; i++)
                {
                    var v = _tabList.GetChildAt(i)!;
                    if (v == moved[0]) after = true;
                    if (!after) continue;
                    v.TranslationY = dy;
                    v.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
                }
            }
            if (_deck is { } d)
            {
                d.Alpha = 0;
                d.TranslationY = Ui.Dp(this, 8);
                d.Animate()!.Alpha(1).TranslationY(0).SetStartDelay(120).SetDuration(300).SetInterpolator(new Android.Views.Animations.DecelerateInterpolator()).Start();
            }
        });
    }

    /// <summary>
    /// Pull down past the top of the tab screen: the list follows at half the finger's distance (up to 130 dp) and the stack's
    /// cards fan out; at 72 dp it says "Release to open" (and ticks); let go there and it opens.
    /// </summary>
    private bool PullStack(MotionEvent ev)
    {
        if (_deck is null || _gridPrivate || _flying) { _stackPullFrom = -1; return false; }
        switch (ev.ActionMasked)
        {
            case MotionEventActions.Down:
                _stackPullFrom = _tabScroll.ScrollY == 0 ? ev.RawY : -1;
                return false;
            case MotionEventActions.Move:
                if (!_stackPulling)
                {
                    if (_tabScroll.ScrollY != 0) { _stackPullFrom = -1; return false; }
                    if (_stackPullFrom < 0 || ev.RawY < _stackPullFrom) { _stackPullFrom = ev.RawY; return false; }
                    if (ev.RawY - _stackPullFrom < Ui.Dp(this, 6)) return false;
                    _stackPulling = true;
                    _stackPullFrom = ev.RawY;
                    _tabScroll.Parent?.RequestDisallowInterceptTouchEvent(true);
                }
                Fan(Math.Clamp((ev.RawY - _stackPullFrom) * .5f, 0, Ui.Dp(this, 130)));
                return true;
            case MotionEventActions.Up or MotionEventActions.Cancel:
                _stackPullFrom = -1;
                if (!_stackPulling) return false;
                _stackPulling = false;
                if (_stretch >= Ui.Dp(this, 72) && ev.ActionMasked == MotionEventActions.Up) { _stretch = 0; Unfold(); }
                else
                {
                    var from = _stretch;
                    Fan(0);
                    _tabList.TranslationY = from;
                    _tabList.Animate()!.TranslationY(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
                }
                return true;
        }
        return false;
    }

    private void Fan(float px)
    {
        _stretch = px;
        _tabList.Animate()?.Cancel();
        _tabList.TranslationY = px;
        for (var k = 0; k < _deckBacks.Length; k++) _deckBacks[k].TranslationY = -Ui.Dp(this, 8) * (k + 1) - (k + 1) * px * .18f;
        var ready = px >= Ui.Dp(this, 72);
        if (ready && !_stackPullReady) _root.PerformHapticFeedback(FeedbackConstants.ClockTick);
        _stackPullReady = ready;
        if (_deckHint is not null) _deckHint.Text = px <= 0 ? _deckHintText : ready ? "Release to open" : "Pull to open";
    }

    /// <summary>Runs once, just before the view next draws (after the layout it is waiting for).</summary>
    private static void OnNextDraw(View v, Action act) => v.ViewTreeObserver!.AddOnPreDrawListener(new NextDraw(v, act));

    private sealed class NextDraw(View v, Action act) : Java.Lang.Object, ViewTreeObserver.IOnPreDrawListener
    {
        public bool OnPreDraw()
        {
            v.ViewTreeObserver?.RemoveOnPreDrawListener(this);
            try { act(); } catch (Exception e) { Crash.Log("tab stacks", e); }
            return true;
        }
    }
}
