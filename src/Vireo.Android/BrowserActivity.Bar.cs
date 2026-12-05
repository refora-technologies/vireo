using Android.Content;
using Android.OS;
using Android.Graphics;
using Android.Text;
using Android.Views;
using Android.Views.InputMethods;
using Android.Webkit;
using Android.Widget;
using Vireo.Services;
using AWebView = Android.Webkit.WebView;
using Color = Android.Graphics.Color;

namespace Vireo.Mobile;

/// <summary>
/// The browser's screen in Signal: the page full width, and under it the docked bar (64 dp, flat). In the bar: the address
/// field (the shield and its count, the site, a slot for a found video) then the tabs button and the menu. The bar's top
/// edge is a 2 dp line: the page loading (text colour), or downloads (teal). Reading down a page, the bar becomes a 28 dp
/// strip with the site in mono and the count; scrolling up or a tap brings it back.
/// </summary>
public sealed partial class BrowserActivity
{
    private FrameLayout _backstage = null!;
    private FrameLayout _root = null!, _webHost = null!, _pageFrame = null!, _fullscreen = null!, _barBox = null!, _field = null!;
    private LinearLayout _bar = null!, _suggest = null!, _findBar = null!, _shown = null!, _shieldSlot = null!, _ticker = null!, _found = null!;
    private View _meter = null!, _dimPage = null!;
    private FrameLayout _meterLift = null!;
    private ImageView _shieldIcon = null!, _engineIcon = null!, _clear = null!, _foundGlyph = null!, _maskIcon = null!;
    private Odometer _count = null!;
    private TextView _address = null!, _tabCount = null!, _findCount = null!, _tickerText = null!, _tickerCount = null!, _foundText = null!, _foundDetail = null!;
    private FrameLayout _tabsButton = null!, _menuButton = null!, _foundSlot = null!;
    private EditText _edit = null!, _findEdit = null!;
    private ScrollView _suggestScroll = null!;

    private FrameBackground _frameBg = null!;
    private int BarHeight => Ui.Dp(this, 64);
    private int StripHeight => Ui.Dp(this, 28);

    private void BuildScreen()
    {
        Ui.Init(this);
        _root = new FrameLayout(this);
        _root.SetFitsSystemWindows(true);
        _root.SetClipChildren(false); // the bar's top edge may rise onto the found strip
        _root.Background = _frameBg = new FrameBackground(_root);

        // The page, edge to edge, above the bar.
        _pageFrame = new FrameLayout(this);
        _root.AddView(_pageFrame, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = BarHeight });
        // Behind the page on screen: tabs still playing that you left (out of sight, but awake, so their sound goes on).
        _backstage = new Backstage(this);
        _pageFrame.AddView(_backstage, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _webHost = new FrameLayout(this) { Tag = "webhost" };
        _pageFrame.AddView(_webHost, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // A found video: a strip that slides out of the bar's top, one piece with it (made before the bar, so it passes under it).
        _found = BuildFoundStrip();
        _root.AddView(_found, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 48), GravityFlags.Bottom) { BottomMargin = BarHeight });

        // While typing, the page dims; a tap on it cancels.
        _dimPage = new View(this) { Visibility = ViewStates.Gone, Clickable = true };
        _dimPage.Click += (_, _) => StopEditing();
        _root.AddView(_dimPage, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = BarHeight });
        // Suggestions while typing: plain rows on the bar's colour, right above the field, the best one nearest it.
        _suggest = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _suggest.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 4));
        _suggestScroll = new ScrollView(this) { Visibility = ViewStates.Gone, VerticalScrollBarEnabled = false, OverScrollMode = OverScrollMode.Never };
        _suggestScroll.AddView(_suggest);
        _root.AddView(_suggestScroll, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom) { BottomMargin = BarHeight });

        BuildDock();
        _barBox = BuildBar();
        StripGestures();
        _root.AddView(_barBox, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, BarHeight, GravityFlags.Bottom));

        _findBar = BuildFindBar();
        _findBar.Visibility = ViewStates.Gone;
        _root.AddView(_findBar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, BarHeight, GravityFlags.Bottom));

        _fullscreen = new FrameLayout(this) { Visibility = ViewStates.Gone };
        _fullscreen.SetBackgroundColor(Color.Black);
        _root.AddView(_fullscreen, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        BuildTabGrid();
        SetContentView(_root);
        Repaint();
    }

    private FrameLayout BuildBar()
    {
        var box = new FrameLayout(this) { Clickable = true };

        var bar = _bar = new GestureBar(this) { Orientation = Orientation.Horizontal };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 8), Ui.Dp(this, 4), Ui.Dp(this, 8));
        // Swipe it sideways for the next or last tab, pull it up for the dock.
        SwipeBarForTabs((GestureBar)bar);
        box.AddView(bar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, BarHeight));

        // The field: shield slot, the site, the found-video slot (48 each at the ends).
        _field = new FrameLayout(this);
        var shown = _shown = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
        shown.SetGravity(GravityFlags.CenterVertical);
        shown.Click += (_, _) => StartEditing();
        _shieldSlot = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true, ContentDescription = "Page info" };
        _shieldSlot.SetGravity(GravityFlags.CenterVertical);
        _shieldSlot.SetPadding(Ui.Dp(this, 14), 0, Ui.Dp(this, 4), 0);
        _shieldSlot.SetMinimumWidth(Ui.Dp(this, 44));
        _shieldIcon = new ImageView(this);
        _shieldIcon.SetScaleType(ImageView.ScaleType.Center);
        _shieldSlot.AddView(_shieldIcon, new LinearLayout.LayoutParams(Ui.Dp(this, 18), Ui.Dp(this, 18)));
        _count = new Odometer(this, 12, 16) { Visibility = ViewStates.Gone };
        _shieldSlot.AddView(_count, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 16)) { LeftMargin = Ui.Dp(this, 4) });
        _shieldSlot.Click += (_, _) => ShowPageInfo();
        shown.AddView(_shieldSlot, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        _address = Ui.Label(this, "Search or type address", 16, Ui.Muted, Ui.Regular(this), 24);
        _address.SetSingleLine(true);
        _address.Ellipsize = TextUtils.TruncateAt.Start; // a long address is cut from the left: the site's end is what tells it
        _address.SetPadding(Ui.Dp(this, 4), 0, Ui.Dp(this, 8), 0);
        shown.AddView(_address, Ui.Fill(1));
        _foundSlot = new FrameLayout(this) { Clickable = true, ContentDescription = "Videos on this page", Visibility = ViewStates.Gone };
        _foundSlot.SetBackgroundDrawable(Ui.Pressable(this, null));
        _foundGlyph = new ImageView(this);
        _foundGlyph.SetScaleType(ImageView.ScaleType.Center);
        _foundSlot.AddView(_foundGlyph, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _foundSlot.Click += (_, _) => ShowVideos();
        shown.AddView(_foundSlot, new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)));
        _field.AddView(shown, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // Typing: the engine's mark where the shield was, the text, and a clear button.
        _engineIcon = new ImageView(this) { Visibility = ViewStates.Gone };
        _engineIcon.SetScaleType(ImageView.ScaleType.Center);
        _field.AddView(_engineIcon, new FrameLayout.LayoutParams(Ui.Dp(this, 48), ViewGroup.LayoutParams.MatchParent, GravityFlags.Start));
        _edit = new EditText(this) { Visibility = ViewStates.Gone, Hint = "Search or type address" };
        _edit.SetSingleLine(true);
        _edit.Typeface = Ui.Regular(this);
        _edit.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _edit.SetBackgroundColor(Color.Transparent);
        _edit.SetPadding(Ui.Dp(this, 52), 0, Ui.Dp(this, 48), 0);
        _edit.ImeOptions = ImeAction.Go;
        _edit.InputType = InputTypes.ClassText | InputTypes.TextVariationUri;
        _edit.SetSelectAllOnFocus(true);
        _edit.EditorAction += (_, e) =>
        {
            if (e.ActionId is ImeAction.Go or ImeAction.Done or ImeAction.Search || e.Event?.KeyCode == Keycode.Enter) { Go(_edit.Text ?? ""); e.Handled = true; }
        };
        _edit.TextChanged += (_, _) => Suggest(_edit.Text ?? "");
        _edit.FocusChange += (_, e) => { if (!e.HasFocus) StopEditing(); };
        _field.AddView(_edit, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _clear = new ImageView(this) { Visibility = ViewStates.Gone, Clickable = true, ContentDescription = "Clear" };
        _clear.SetScaleType(ImageView.ScaleType.Center);
        _clear.SetBackgroundDrawable(Ui.Pressable(this, null));
        _clear.Click += (_, _) => { _edit.Text = ""; _edit.RequestFocus(); };
        _field.AddView(_clear, new FrameLayout.LayoutParams(Ui.Dp(this, 48), ViewGroup.LayoutParams.MatchParent, GravityFlags.End));
        bar.AddView(_field, new LinearLayout.LayoutParams(0, Ui.Dp(this, 48), 1));

        // Tabs: the count in a 20 dp square (with the mask beside it in a private tab). Hold it for a menu.
        _tabsButton = new FrameLayout(this) { Clickable = true, ContentDescription = "Tabs" };
        _tabsButton.SetBackgroundDrawable(Ui.Pressable(this, null));
        var tabsInner = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        tabsInner.SetGravity(GravityFlags.Center);
        _maskIcon = new ImageView(this) { Visibility = ViewStates.Gone };
        _maskIcon.SetScaleType(ImageView.ScaleType.Center);
        tabsInner.AddView(_maskIcon, new LinearLayout.LayoutParams(Ui.Dp(this, 16), Ui.Dp(this, 16)) { RightMargin = Ui.Dp(this, 2) });
        _tabCount = Ui.Label(this, "1", 11, Ui.Text, Ui.MonoMedium(this));
        _tabCount.Gravity = GravityFlags.Center;
        tabsInner.AddView(_tabCount, new LinearLayout.LayoutParams(Ui.Dp(this, 20), Ui.Dp(this, 20)));
        _tabsButton.AddView(tabsInner, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _tabsButton.Click += (_, _) => ShowTabGrid();
        _tabsButton.LongClick += (_, e) => { ShowTabsMenu(); e.Handled = true; };
        bar.AddView(_tabsButton, new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)));

        _menuButton = Ui.IconButton(this, Icons.More, Ui.Text, "Menu", ShowMenu);
        bar.AddView(_menuButton, new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)));

        // The top edge: loading and downloads. It sits in a holder that rises onto the found strip while that is out.
        _meterLift = new FrameLayout(this);
        _meter = new View(this) { PivotX = 0, Alpha = 0 };
        _meterLift.AddView(_meter, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 2)));
        box.SetClipChildren(false);
        box.AddView(_meterLift, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 2), GravityFlags.Top));

        box.AddView(BuildGrab(), new FrameLayout.LayoutParams(Ui.Dp(this, 32), Ui.Dp(this, 4), GravityFlags.Top | GravityFlags.CenterHorizontal) { TopMargin = Ui.Dp(this, 2) });

        // The 28 dp strip shown while reading down a page.
        _ticker = new LinearLayout(this) { Orientation = Orientation.Horizontal, Visibility = ViewStates.Gone, Clickable = true };
        _ticker.SetGravity(GravityFlags.CenterVertical);
        _tickerText = Ui.Label(this, "", 12, Ui.Muted, Ui.Mono(this));
        _tickerText.Gravity = GravityFlags.Center;
        _tickerText.SetSingleLine(true);
        _tickerText.Ellipsize = TextUtils.TruncateAt.Middle;
        _tickerText.SetPadding(Ui.Dp(this, 56), 0, 0, 0);
        _ticker.AddView(_tickerText, Ui.Fill(1));
        _tickerCount = Ui.Label(this, "", 12, Ui.SigText, Ui.MonoMedium(this));
        _tickerCount.Gravity = GravityFlags.End | GravityFlags.CenterVertical;
        _tickerCount.SetMinWidth(Ui.Dp(this, 40));
        _tickerCount.SetPadding(0, 0, Ui.Dp(this, 16), 0);
        _ticker.AddView(_tickerCount, new LinearLayout.LayoutParams(Ui.Dp(this, 56), ViewGroup.LayoutParams.MatchParent));
        box.AddView(_ticker, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, StripHeight, GravityFlags.Top));
        return box;
    }

    private LinearLayout BuildFoundStrip()
    {
        var strip = new LinearLayout(this) { Orientation = Orientation.Horizontal, Visibility = ViewStates.Invisible, Clickable = true };
        strip.SetGravity(GravityFlags.CenterVertical);
        strip.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 2), 0);
        strip.Tag = "video";
        strip.AddView(new ImageView(this) { Tag = "icon" }, new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { RightMargin = Ui.Dp(this, 12) });
        _foundText = Ui.Label(this, "Video found", 14, Ui.Text, Ui.Regular(this), 20);
        _foundText.SetSingleLine(true);
        strip.AddView(_foundText);
        _foundDetail = Ui.Label(this, "", 13, Ui.Text, Ui.MonoMedium(this));
        _foundDetail.SetSingleLine(true);
        _foundDetail.Ellipsize = TextUtils.TruncateAt.End;
        _foundDetail.SetPadding(Ui.Dp(this, 8), 0, Ui.Dp(this, 8), 0);
        strip.AddView(_foundDetail, Ui.Fill(1));
        var save = Ui.Label(this, "Save", 14, Ui.Ink, Ui.SemiBold(this));
        save.Gravity = GravityFlags.Center;
        save.Tag = "save";
        save.Clickable = true;
        save.SetPadding(Ui.Dp(this, 22), 0, Ui.Dp(this, 22), 0);
        save.Click += (_, _) => SaveFound();
        strip.AddView(save, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 48)));
        strip.Click += (_, _) => ShowVideos();
        return strip;
    }

    /// <summary>Colours on everything the screen keeps (the look changes with a private tab).</summary>
    private void Repaint()
    {
        _root.Background!.InvalidateSelf();
        _root.Invalidate();
        SystemBars();
        _barBox.SetBackgroundColor(Ui.Surface);
        PaintDock();
        _ticker.SetBackgroundColor(Ui.P.Light ? Ui.Surface2 : Ui.Surface);
        _tickerText.SetTextColor(Ui.Muted);
        _tickerCount.SetTextColor(Ui.SigText);
        _found.SetBackgroundDrawable(Ui.Corners(this, Ui.Surface, 12, 12, 0, 0));
        ((ImageView)_found.FindViewWithTag("icon")!).SetImageDrawable(Ui.Icon(this, Icons.Video, Ui.SigText));
        _foundText.SetTextColor(Ui.Text);
        _foundDetail.SetTextColor(Ui.Text);
        var save = (TextView)_found.FindViewWithTag("save")!;
        save.SetTextColor(Ui.Ink);
        save.SetBackgroundDrawable(new Android.Graphics.Drawables.InsetDrawable(Ui.Round(this, Ui.Sig, 10), Ui.Dp(this, 6)));
        save.SetPadding(Ui.Dp(this, 22), 0, Ui.Dp(this, 22), 0); // 36 dp to see, 48 to touch (the inset would take the padding away)
        _foundGlyph.SetImageDrawable(Ui.Icon(this, Icons.Download, Ui.SigText));
        PaintField();
        _address.SetTextColor(_active is { IsStartPage: false } ? Ui.Text : Ui.Muted);
        _edit.SetTextColor(Ui.Text);
        _edit.SetHintTextColor(Ui.Muted);
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) { _edit.TextCursorDrawable = Ui.Cursor(this); _edit.TextSelectHandle?.SetTint(Ui.Sig); }
        _edit.SetHighlightColor(Ui.WithAlpha(Ui.Sig, 0.35f));
        _engineIcon.SetImageDrawable(Ui.Icon(this, Icons.Search, Ui.Muted, 20));
        _clear.SetImageDrawable(Ui.Icon(this, Icons.Close, Ui.Muted));
        _menuButton.RemoveAllViews();
        _menuButton.AddView(Ui.IconView(this, Icons.More, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _menuDot = null;
        PaintMenuDot();
        _menuButton.SetBackgroundDrawable(Ui.Pressable(this, null));
        _tabsButton.SetBackgroundDrawable(Ui.Pressable(this, null));
        var tabColor = Ui.P.Private ? Ui.On : Ui.Text;
        _tabCount.SetTextColor(tabColor);
        _tabCount.SetBackgroundDrawable(Ui.Round(this, Color.Transparent, 4, tabColor, 1.5f));
        _maskIcon.SetImageDrawable(Ui.Icon(this, Icons.Private, tabColor, 16));
        _maskIcon.Visibility = Ui.P.Private ? ViewStates.Visible : ViewStates.Gone;
        _tabsButton.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, Ui.P.Private ? 60 : 48), Ui.Dp(this, 48));
        _suggestScroll.SetBackgroundColor(Ui.Surface);
        _dimPage.SetBackgroundColor(Ui.P.Scrim);
        _findBar.SetBackgroundColor(Ui.Surface);
        PaintFind();
        _count.Color = Ui.SigText;
        UpdateShield();
        UpdateMeter();
    }

    private void PaintField() =>
        _field.SetBackgroundDrawable(_editing ? Ui.Round(this, Ui.Surface2, 12, Ui.Text, 2) : Ui.Round(this, Ui.Surface2, 12));

    /// <summary>The phone's status and navigation bars: dark icons on the light look.</summary>
    private void SystemBars()
    {
        var light = Ui.P.Light;
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && Window!.InsetsController is { } ic)
        {
            var both = (int)(WindowInsetsControllerAppearance.LightStatusBars | WindowInsetsControllerAppearance.LightNavigationBars);
            ic.SetSystemBarsAppearance(light ? both : 0, both);
        }
        else
        {
#pragma warning disable CA1422 // the way before Android 11
            var flags = (int)Window!.DecorView.SystemUiVisibility;
            const int lightStatus = 0x2000, lightNav = 0x10;
            flags = light ? flags | lightStatus | lightNav : flags & ~(lightStatus | lightNav);
            Window.DecorView.SystemUiVisibility = (StatusBarVisibility)flags;
#pragma warning restore CA1422
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
#pragma warning disable CA1422
            Window!.SetStatusBarColor(Ui.Bg);
            Window.SetNavigationBarColor(Ui.Surface);
#pragma warning restore CA1422
        }
    }

    private bool _lookPrivate;
    private void ApplyPrivateLook(bool isPrivate)
    {
        if (_lookPrivate == isPrivate && Ui.P.Private == isPrivate) return;
        _lookPrivate = isPrivate;
        Ui.Use(isPrivate);
        Repaint();
    }

    // ---- What the bar shows ----

    public void TabChanged(Tab tab)
    {
        if (Looper.MyLooper() != Looper.MainLooper) { RunOnUiThread(() => TabChanged(tab)); return; }
        if (tab != _active) return;
        var internalPage = tab.IsInternal;
        // The site only (its name is what tells you where you are); the full address is a tap away.
        _address.Text = tab.IsStartPage ? "Search or type address" : internalPage ? InternalName(tab.Url) : tab.Url.StartsWith("http") ? HostAndPath(tab.Url) : UrlInput.Display(tab.Url);
        _address.SetTextColor(tab.IsStartPage ? Ui.Muted : Ui.Text);
        _address.Typeface = tab.IsStartPage ? Ui.Regular(this) : Ui.Medium(this);
        _tickerText.Text = tab.IsStartPage ? "" : internalPage ? InternalName(tab.Url) : HostAndPath(tab.Url);
        UpdateShield(roll: false);
        UpdateFound(tab);
        ProgressChanged(tab);
    }

    private static string HostAndPath(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        return u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
    }

    private static string InternalName(string url) =>
        url.Contains("downloads.html") ? "Downloads" : url.Contains("settings.html") ? "Settings" : url.Contains("#bookmarks") ? "Bookmarks" : url.Contains("library.html") ? "History" : url.Contains("welcome") ? "Welcome" : url.Contains("reader.html") ? "Reader" : url.Contains("grabber.html") ? "Page Grabber" : "Vireo";

    public void ProgressChanged(Tab tab)
    {
        if (Looper.MyLooper() != Looper.MainLooper) { RunOnUiThread(() => ProgressChanged(tab)); return; }
        if (tab != _active) return;
        PullProgress(tab.Progress);
        if (tab.Progress >= 100) EndPull();
        if (tab.Progress >= 100 && tab == _active) MaybeHintDock();
        UpdateMeter();
    }

    // ---- The top edge: the page loading (text colour), else downloads (teal); a finished download flashes it ----

    private enum MeterShows { Nothing, Page, Downloads, Done }
    private MeterShows _meterShows;
    private double _downloadShare = -1;
    private bool _meterFlashing;

    private void UpdateMeter()
    {
        if (_meterFlashing) return;
        // A reload from a pull shows on the drop's own line instead.
        var loading = _active is { } t && t.Progress < 100 && !t.IsInternal && !DropShowsLoading;
        if (loading)
        {
            var p = Math.Max(0.06f, _active!.Progress / 100f);
            if (_meterShows != MeterShows.Page) { _meter.Animate()!.Cancel(); _meter.Alpha = 1; _meter.ScaleX = 0.04f; _meterShows = MeterShows.Page; }
            _meter.SetBackgroundColor(Ui.Text);
            _meter.Animate()!.ScaleX(p).Alpha(1).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            return;
        }
        if (_downloadShare >= 0)
        {
            if (_meterShows != MeterShows.Downloads) { _meter.Animate()!.Cancel(); _meterShows = MeterShows.Downloads; }
            _meter.SetBackgroundColor(Ui.Sig);
            _meter.Animate()!.ScaleX((float)Math.Max(0.02, _downloadShare)).Alpha(1).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
            return;
        }
        if (_meterShows == MeterShows.Nothing) return;
        _meterShows = MeterShows.Nothing;
        _meter.Animate()!.ScaleX(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => _meter.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).Start())).Start();
    }

    /// <summary>A download finished: the line fills, turns white once and fades; then a notice offers to open the file.</summary>
    private void FlashMeter()
    {
        _meterFlashing = true;
        _meterShows = MeterShows.Done;
        _meter.Animate()!.Cancel();
        _meter.Alpha = 1;
        _meter.Animate()!.ScaleX(1).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).WithEndAction(new Java.Lang.Runnable(() =>
        {
            _meter.SetBackgroundColor(Ui.Text);
            _meter.Animate()!.Alpha(0).SetStartDelay(300).SetDuration(1200).WithEndAction(new Java.Lang.Runnable(() =>
            {
                _meterFlashing = false;
                _meterShows = MeterShows.Nothing;
                _meter.Animate()!.SetStartDelay(0);
                UpdateMeter();
            })).Start();
        })).Start();
    }

    private readonly HashSet<string> _seenDone = [];
    private bool _seenFirst;

    /// <summary>Once a second: how far the running downloads are (the bar's top edge), and which have just finished.</summary>
    private void UpdateDownloads(List<Vireo.Downloads.DownloadItem> items)
    {
        var running = items.Where(i => i.State is Vireo.Downloads.DownloadState.Downloading or Vireo.Downloads.DownloadState.Queued).ToList();
        var sized = running.Where(i => i.Total > 0).ToList();
        _downloadShare = running.Count == 0 ? -1 : sized.Count == 0 ? 0.02 : Math.Clamp((double)sized.Sum(i => i.Downloaded) / sized.Sum(i => i.Total), 0, 1);
        var done = items.Where(i => i.State == Vireo.Downloads.DownloadState.Completed).ToList();
        if (!_seenFirst) { _seenFirst = true; foreach (var i in done) _seenDone.Add(i.Id); }
        var fresh = done.Where(i => _seenDone.Add(i.Id)).ToList();
        if (fresh.Count > 0 && _onScreen)
        {
            FlashMeter();
            var last = fresh[^1];
            var path = System.IO.Path.Combine(last.Folder, last.FileName);
            Say($"Saved {Vireo.Services.Format.Bytes(last.Total > 0 ? last.Total : last.Downloaded)}", "Open", () =>
            {
                try { StartActivity(Files.OpenIntent(this, path, last.ContentType)); } catch { Say("No app here opens this kind of file"); }
            });
        }
        else UpdateMeter();
    }

    // ---- The shield and its count ----

    private bool _shieldQueued;
    /// <summary>The shield's count, at most a few times a second however fast a page's ads are refused.</summary>
    public void ShieldChanged(Tab tab)
    {
        if (tab != _active || _shieldQueued) return;
        _shieldQueued = true;
        _root.PostDelayed(() => { _shieldQueued = false; UpdateShield(); }, 250);
    }

    private void UpdateShield(bool roll = true)
    {
        if (_active is not { } tab) return;
        if (tab.IsStartPage || (_editing && _shown.Visibility != ViewStates.Visible))
        {
            _shieldIcon.SetImageDrawable(Ui.Icon(this, Icons.Search, Ui.Muted, 18));
            _count.Visibility = ViewStates.Gone;
            _tickerCount.Text = "";
            return;
        }
        var on = App.Settings.BlockAds && !Sites.AdsAllowed(tab.Url) && !tab.IsInternal;
        var n = tab.Blocked + tab.Popups;
        var live = on && n > 0;
        _shieldIcon.SetImageDrawable(Ui.Icon(this, Icons.Shield, live ? Ui.SigText : Ui.Muted, 18));
        var text = n > 99 ? "99+" : n.ToString();
        _count.TextSizePx = Android.Util.TypedValue.ApplyDimension(Android.Util.ComplexUnitType.Sp, text.Length >= 3 ? 11 : 12, Resources!.DisplayMetrics);
        _count.Color = Ui.SigText;
        _count.Visibility = live ? ViewStates.Visible : ViewStates.Gone;
        _count.Set(live ? text : "", roll && live);
        _tickerCount.Text = live ? text : "";
    }

    private void UpdateTabCount()
    {
        var n = _tabs.Count(t => t.Private == (_active?.Private ?? false));
        _tabCount.Text = n > 99 ? "99+" : n.ToString();
        _tabCount.SetTextSize(Android.Util.ComplexUnitType.Sp, n > 99 ? 8 : n > 9 ? 10 : 11);
        _tabsButton.ContentDescription = n == 1 ? "1 tab" : $"{n} tabs";
    }

    // ---- A video found on the page: the strip says so for six seconds, then folds into the field's end slot ----

    private Java.Lang.Runnable? _foldFound;

    public void MediaChanged(Tab tab) => RunOnUiThread(() => { if (tab == _active) UpdateFound(tab); });

    private static (Vireo.Media.DetectedMedia Media, Vireo.Media.MediaChoice Choice)? BestFound(Tab tab)
    {
        var m = tab.Media.Snapshot().FirstOrDefault(m => m.Status == Vireo.Media.MediaStatus.Ready && m.Choices.Count > 0);
        return m is null ? null : (m, m.Choices[0]);
    }

    private void UpdateFound(Tab tab)
    {
        var best = tab.IsInternal || tab.IsStartPage ? null : BestFound(tab);
        if (best is null) { HideFound(); _foundSlot.Visibility = ViewStates.Gone; return; }
        var (m, c) = best.Value;
        var size = c.SizeBytes is { } b ? (m.Kind == Vireo.Media.MediaKind.File ? "" : "~") + Vireo.Services.Format.Bytes(b) : "";
        _foundText.Text = m.Live ? "Live stream found" : m.IsAudio ? "Audio found" : "Video found";
        var quality = m.Height is int h && h > 0 ? $"{h}p" : System.Text.RegularExpressions.Regex.IsMatch(c.Label, @"^\d{3,4}p") ? c.Label : "";
        _foundDetail.Text = string.Join("  ", new[] { quality, size }.Where(s => s.Length > 0));
        if (tab.FoundFor == tab.Url || _compact || _editing || m.Download is not null) { if (_found.Visibility != ViewStates.Visible) _foundSlot.Visibility = ViewStates.Visible; return; }
        tab.FoundFor = tab.Url;
        _foundSlot.Visibility = ViewStates.Gone;
        _found.Visibility = ViewStates.Visible;
        _found.TranslationY = Ui.Dp(this, 48);
        _found.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        _meterLift.Animate()!.TranslationY(-Ui.Dp(this, 48)).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        if (_foldFound is not null) _root.RemoveCallbacks(_foldFound);
        _foldFound = new Java.Lang.Runnable(() => { HideFound(); if (_active is { } a && BestFound(a) is not null) _foundSlot.Visibility = ViewStates.Visible; });
        _root.PostDelayed(_foldFound, 6000);
    }

    private void HideFound()
    {
        if (_found.Visibility != ViewStates.Visible) return;
        _meterLift.Animate()!.TranslationY(0).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast).Start();
        _found.Animate()!.TranslationY(Ui.Dp(this, 48)).SetDuration(Spring.Fast.Ms).SetInterpolator(Spring.Fast)
            .WithEndAction(new Java.Lang.Runnable(() => _found.Visibility = ViewStates.Invisible)).Start();
    }

    private void SaveFound()
    {
        if (_active is not { } tab || BestFound(tab) is not { } best) return;
        HideFound();
        tab.Media.Start(best.Media, best.Choice);
        _foundSlot.Visibility = ViewStates.Visible;
    }

    // ---- Reading down a page: the bar becomes a 28 dp strip; scrolling up (or a tap) brings it back ----

    private bool _compact;
    private float _scrollRun;

    private void OnPageScrolled(int dy, int y)
    {
        if (_editing || _findBar.Visibility == ViewStates.Visible || _tabsOpen) return;
        if (y <= 0) { Compact(false); _scrollRun = 0; return; }
        _scrollRun = Math.Sign(dy) == Math.Sign(_scrollRun) ? _scrollRun + dy : dy;
        var step = Ui.Dp(this, 24);
        if (!_compact && _scrollRun > step && y > BarHeight) Compact(true);
        else if (_compact && _scrollRun < -step) Compact(false);
    }

    private void Compact(bool on)
    {
        if (_compact == on) return;
        _compact = on;
        var drop = BarHeight - StripHeight;
        if (on)
        {
            HideFound();
            _ticker.Visibility = ViewStates.Visible;
            _ticker.Alpha = 0;
            _ticker.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
            _bar.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
            if (Ui.P.Light) { _frameBg.Bottom = Ui.Surface2; _root.Invalidate(); }
            _barBox.Animate()!.TranslationY(drop).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default)
                .WithEndAction(new Java.Lang.Runnable(() => { if (_compact) PageBottom(StripHeight); })).Start();
        }
        else
        {
            if (_frameBg.Bottom is not null) { _frameBg.Bottom = null; _root.Invalidate(); }
            PageBottom(BarHeight);
            _bar.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).SetInterpolator(Spring.Fade).Start();
            _ticker.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).WithEndAction(new Java.Lang.Runnable(() => { if (!_compact) _ticker.Visibility = ViewStates.Gone; })).Start();
            _barBox.Animate()!.TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
    }

    /// <summary>The page's bottom edge: changed once, when the bar has finished moving (never every frame: that would lay the page out again and again).</summary>
    private void PageBottom(int px)
    {
        if (_pageFrame.LayoutParameters is FrameLayout.LayoutParams lp && lp.BottomMargin != px) { lp.BottomMargin = px; _pageFrame.LayoutParameters = lp; }
    }

    private void ShowBar()
    {
        Compact(false);
        _barBox.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Fast.Ms).Start();
    }

    // ---- Typing an address: the field widens to the screen's edges, with a 2 dp outline; the tabs and menu step aside ----

    private bool _editing;

    private void StartEditing()
    {
        _dock.Close();
        Compact(false);
        _editing = true;
        HideFound();
        var tab = _active;
        _edit.Text = tab is null || tab.IsStartPage || tab.IsInternal ? "" : tab.Url;
        _shown.Visibility = ViewStates.Invisible; // what the bar showed must not sit under what is typed
        _tabsButton.Visibility = ViewStates.Gone;
        _menuButton.Visibility = ViewStates.Gone;
        _bar.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 8), Ui.Dp(this, 8), Ui.Dp(this, 8));
        _engineIcon.Visibility = ViewStates.Visible;
        _edit.Visibility = ViewStates.Visible;
        _clear.Visibility = ViewStates.Visible;
        PaintField();
        _dimPage.Visibility = ViewStates.Visible;
        _dimPage.Alpha = 0;
        _dimPage.Animate()!.Alpha(1).SetDuration(Spring.Fade.Ms).Start();
        _suggestScroll.BringToFront();
        _barBox.BringToFront();
        _edit.RequestFocus();
        _edit.SelectAll();
        ((InputMethodManager)GetSystemService(InputMethodService)!).ShowSoftInput(_edit, ShowFlags.Implicit);
        Suggest(_edit.Text ?? "");
    }

    private void StopEditing()
    {
        if (!_editing) return;
        _editing = false;
        _edit.Visibility = ViewStates.Gone;
        _clear.Visibility = ViewStates.Gone;
        _engineIcon.Visibility = ViewStates.Gone;
        _shown.Visibility = ViewStates.Visible;
        _tabsButton.Visibility = ViewStates.Visible;
        _menuButton.Visibility = ViewStates.Visible;
        _bar.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 8), Ui.Dp(this, 4), Ui.Dp(this, 8));
        PaintField();
        _suggestScroll.Visibility = ViewStates.Gone;
        _dimPage.Animate()!.Alpha(0).SetDuration(Spring.Fade.Ms).WithEndAction(new Java.Lang.Runnable(() => _dimPage.Visibility = ViewStates.Gone)).Start();
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_edit.WindowToken, 0);
        UpdateShield(roll: false);
    }

    private void Go(string typed)
    {
        StopEditing();
        if (typed.Trim().Length > 0) Navigate(typed.Trim());
    }

    private int _suggestRound;
    /// <summary>
    /// The list grows upwards from the field, so the best match is the one nearest the thumb: what was typed first (go there
    /// or search for it), then matching history and bookmarks above it, then (unless switched off, never in private) the
    /// search engine's ideas. With nothing typed: this page's address to copy, share or edit, and pasting what was copied.
    /// </summary>
    private void Suggest(string text)
    {
        _suggest.RemoveAllViews();
        var q = text.Trim();
        if (!_editing) { _suggestScroll.Visibility = ViewStates.Gone; return; }
        var round = ++_suggestRound;
        // Unchanged address (just tapped the bar): the page itself is offered, not searched for.
        var page = _active is { IsInternal: false, IsStartPage: false } a ? a.Url : null;
        if (q.Length == 0 || q == page) { StartSuggestions(page); return; }
        if (SearchEngines.KeywordOf(q, App.Settings) is { } kw)
        {
            AddSuggestion(kw.Query, "Search with " + kw.Engine.Name, q, Icons.Search, fill: false);
            ShowSuggestions();
            _ = AddHistoryAsync(Task.Run(() => App.Library.Search(kw.Query, 4)), round);
            return;
        }
        var resolved = UrlInput.Resolve(q, App.Settings.SearchTemplate) ?? q;
        var isAddress = !resolved.Equals(string.Format(App.Settings.SearchTemplate, Uri.EscapeDataString(q)), StringComparison.Ordinal);
        if (isAddress) AddSuggestion(UrlInput.Display(resolved), "Go to this address", q, Icons.Globe, fill: false);
        else AddSuggestion(q, "Search with " + (SearchEngines.For(App.Settings.SearchTemplate, App.Settings)?.Name ?? "the web"), q, Icons.Search, fill: false);
        // A sum: its answer, a tap copies it (as desktop's address bar does).
        if (Omni.TryCalculate(q, out var sum))
        {
            var answer = Omni.FormatNumber(sum);
            var row = AddSuggestion("= " + answer, "Tap to copy", "", Icons.Copy);
            row.Click += (_, _) => { Copy(answer.Replace(",", "")); StopEditing(); };
        }
        // Open tabs: "Switch to tab" rather than opening the page twice.
        var open = OpenTabsMatching(q);
        foreach (var t in open)
        {
            var row = AddSuggestion(t.Title.Length > 0 ? t.Title : Sites.Short(t.Url), "Switch to tab · " + UrlInput.Display(t.Url), "", Icons.Tab);
            row.Click += (_, _) => { StopEditing(); if (_tabs.Contains(t)) Show(t); };
        }
        ShowSuggestions();
        // Your own pages, by how often and how lately you open them (the open ones are above already): searched off the main
        // thread (history can hold 20,000 pages), added as soon as they are found.
        var openKeys = open.Select(t => Library.Key(t.Url)).ToHashSet();
        var mine = AddHistoryAsync(Task.Run(() => (IReadOnlyList<Suggestion>)[.. App.Library.Search(q, 5 + openKeys.Count).Where(s => !openKeys.Contains(Library.Key(s.Url))).Take(5)]), round);
        if (!App.Settings.SearchSuggestions || (_active?.Private ?? false) || q.Contains("://")) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await mine; // the search engine's ideas come after your own pages
                await Task.Delay(150);
                if (round != _suggestRound) return;
                var url = SearchEngines.SuggestUrl(App.Settings.SearchTemplate, q);
                if (url is null) return;
                var json = await s_suggestHttp.GetStringAsync(url);
                var ideas = SearchEngines.ParseSuggestions(json, 4);
                RunOnUiThread(() =>
                {
                    if (round != _suggestRound || !_editing) return;
                    foreach (var idea in ideas.Where(i => !string.Equals(i, q, StringComparison.OrdinalIgnoreCase))) AddSuggestion(idea, "", idea, Icons.Search);
                    ShowSuggestions();
                });
            }
            catch { /* offline: only history */ }
        });
    }

    private static readonly HttpClient s_suggestHttp = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>Adds the matching pages from history and bookmarks once found, if nothing newer was typed meanwhile.</summary>
    private async Task AddHistoryAsync(Task<IReadOnlyList<Suggestion>> search, int round)
    {
        IReadOnlyList<Suggestion> found;
        try { found = await search; } catch { return; }
        var shown = new TaskCompletionSource();
        RunOnUiThread(() =>
        {
            if (round == _suggestRound && _editing)
            {
                foreach (var s in found) AddSuggestion(s.Title.Length > 0 ? s.Title : s.Url, UrlInput.Display(s.Url), s.Url, s.IsBookmark ? Icons.Bookmark : Icons.History);
                ShowSuggestions();
            }
            shown.TrySetResult();
        });
        await shown.Task;
    }

    /// <summary>The list is drawn bottom-up, kept scrolled to the bottom (nearest the field).</summary>
    private void ShowSuggestions()
    {
        if (_suggest.ChildCount == 0) { _suggestScroll.Visibility = ViewStates.Gone; return; }
        // Only whole rows, with at least a row's height of dimmed page above them (the page stays a tap away). The farthest
        // rows go first: the best match is the one nearest the field.
        var room = _root.Height - _root.PaddingTop - _root.PaddingBottom - BarHeight - Ui.Dp(this, 64);
        var width = View.MeasureSpec.MakeMeasureSpec(_root.Width > 0 ? _root.Width : Resources!.DisplayMetrics!.WidthPixels, MeasureSpecMode.Exactly);
        var any = View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified);
        _suggest.Measure(width, any);
        while (room > 0 && _suggest.ChildCount > 1 && _suggest.MeasuredHeight > room) { _suggest.RemoveViewAt(0); _suggest.Measure(width, any); }
        var lp = _suggestScroll.LayoutParameters!;
        if (lp.Height != ViewGroup.LayoutParams.WrapContent) { lp.Height = ViewGroup.LayoutParams.WrapContent; _suggestScroll.LayoutParameters = lp; }
        if (_suggestScroll.Visibility != ViewStates.Visible)
        {
            _suggestScroll.Visibility = ViewStates.Visible;
            _suggestScroll.Alpha = 0;
            _suggestScroll.TranslationY = Ui.Dp(this, 8);
            _suggestScroll.Animate()!.Alpha(1).TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
        }
        _suggestScroll.Post(() => _suggestScroll.FullScroll(FocusSearchDirection.Down));
    }

    /// <summary>With nothing typed yet: this page (copy, share, edit) and what was copied (read only when tapped).</summary>
    private void StartSuggestions(string? page)
    {
        var cm = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
        // Whether something is there is known without reading it (reading it makes Android tell you Vireo looked).
        var desc = cm.HasPrimaryClip ? cm.PrimaryClipDescription : null;
        if (desc is not null && (desc.HasMimeType(ClipDescription.MimetypeTextPlain) || desc.HasMimeType(ClipDescription.MimetypeTextUrilist) || desc.HasMimeType(ClipDescription.MimetypeTextHtml)))
        {
            var row = AddSuggestion("Paste and go", "What you copied", "", Icons.Paste);
            row.Click += (_, _) =>
            {
                var text = cm.PrimaryClip is { ItemCount: > 0 } clip ? clip.GetItemAt(0)?.CoerceToText(this)?.ToString()?.Trim() ?? "" : "";
                if (text.Length == 0) { Say("Nothing to paste"); return; }
                Go(text.Length > 2000 ? text[..2000] : text);
            };
        }
        if (page is not null)
        {
            var row = AddSuggestion(_active!.Title.Length > 0 ? _active.Title : Sites.Short(page), UrlInput.Display(page), "", Icons.Globe);
            row.AddView(SuggestionButton(Icons.Copy, "Copy link", () => { Copy(page); StopEditing(); }));
            row.AddView(SuggestionButton(Icons.Share, "Share", () => { StopEditing(); ShareText(page); }));
            row.AddView(SuggestionButton(Icons.Edit, "Edit address", () => { _edit.Text = page; _edit.SetSelection(_edit.Text?.Length ?? 0); }));
            row.Click += (_, _) => { _edit.Text = page; _edit.SetSelection(_edit.Text?.Length ?? 0); };
        }
        ShowSuggestions();
    }

    private FrameLayout SuggestionButton(string glyph, string description, Action click)
    {
        var b = Ui.IconButton(this, glyph, Ui.Muted, description, click);
        b.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48));
        return b;
    }

    /// <summary>One suggestion (56 dp, 64 with a note); each new one goes above the last, so the best sits nearest the field.</summary>
    private LinearLayout AddSuggestion(string title, string detail, string go, string glyph, bool fill = true)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetMinimumHeight(Ui.Dp(this, detail.Length > 0 ? 64 : 56));
        row.SetPadding(Ui.Dp(this, 16), Ui.Dp(this, 4), Ui.Dp(this, 4), Ui.Dp(this, 4));
        row.SetBackgroundDrawable(Ui.Pressable(this, null, radiusDp: 0));
        row.AddView(Ui.IconView(this, glyph, Ui.Muted), new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { RightMargin = Ui.Dp(this, 16) });
        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var t = Ui.Label(this, title, 16, Ui.Text, Ui.Regular(this), 24);
        t.SetSingleLine(true); t.Ellipsize = TextUtils.TruncateAt.End;
        texts.AddView(t);
        if (detail.Length > 0)
        {
            var d = Ui.Label(this, detail, 14, Ui.Muted, Ui.Regular(this), 20);
            d.SetSingleLine(true); d.Ellipsize = TextUtils.TruncateAt.Middle;
            texts.AddView(d);
        }
        row.AddView(texts, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1) { RightMargin = Ui.Dp(this, 8) });
        if (go.Length > 0)
        {
            row.Click += (_, _) => Go(go);
            // The arrow puts the text in the box to change it before going (as other phone browsers do).
            if (fill) row.AddView(SuggestionButton(Icons.FillIn, "Put in the box", () => { _edit.Text = go; _edit.SetSelection(_edit.Text?.Length ?? 0); }));
        }
        _suggest.AddView(row, 0);
        return row;
    }

    // ---- Find in page: in the bar's place ----

    private FrameLayout _findUp = null!, _findDown = null!, _findClose = null!;

    private LinearLayout BuildFindBar()
    {
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Ui.Dp(this, 8), Ui.Dp(this, 8), Ui.Dp(this, 4), Ui.Dp(this, 8));
        _findEdit = new EditText(this) { Hint = "Find in page" };
        _findEdit.SetSingleLine(true);
        _findEdit.Typeface = Ui.Regular(this);
        _findEdit.SetTextSize(Android.Util.ComplexUnitType.Sp, 16);
        _findEdit.SetPadding(Ui.Dp(this, 16), 0, Ui.Dp(this, 16), 0);
        _findEdit.ImeOptions = ImeAction.Search;
        _findEdit.TextChanged += (_, _) => _active?.View?.FindAllAsync(_findEdit.Text ?? "");
        _findEdit.EditorAction += (_, e) => { _active?.View?.FindNext(true); e.Handled = true; };
        bar.AddView(_findEdit, new LinearLayout.LayoutParams(0, Ui.Dp(this, 48), 1));
        _findCount = Ui.Label(this, "", 12, Ui.Muted, Ui.Mono(this));
        _findCount.SetPadding(Ui.Dp(this, 12), 0, Ui.Dp(this, 4), 0);
        bar.AddView(_findCount);
        _findUp = new FrameLayout(this); _findDown = new FrameLayout(this); _findClose = new FrameLayout(this);
        bar.AddView(_findUp, Ui.Box(this, 48, 48));
        bar.AddView(_findDown, Ui.Box(this, 48, 48));
        bar.AddView(_findClose, Ui.Box(this, 48, 48));
        return bar;
    }

    private void PaintFind()
    {
        _findEdit.SetTextColor(Ui.Text);
        _findEdit.SetHintTextColor(Ui.Muted);
        _findEdit.SetBackgroundDrawable(Ui.Round(this, Ui.Surface2, 12));
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) _findEdit.TextCursorDrawable = Ui.Cursor(this);
        _findCount.SetTextColor(Ui.Muted);
        void Fill(FrameLayout f, string icon, string label, Action act)
        {
            f.RemoveAllViews();
            f.ContentDescription = label;
            f.Clickable = true;
            f.SetBackgroundDrawable(Ui.Pressable(this, null));
            f.AddView(Ui.IconView(this, icon, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
            f.SetOnClickListener(new Click(act));
        }
        Fill(_findUp, Icons.Up, "Previous", () => _active?.View?.FindNext(false));
        Fill(_findDown, Icons.Down, "Next", () => _active?.View?.FindNext(true));
        Fill(_findClose, Icons.Close, "Close find", CloseFind);
    }

    private sealed class Click(Action act) : Java.Lang.Object, View.IOnClickListener
    {
        public void OnClick(View? v) => act();
    }

    public void StartFind()
    {
        if (_active?.View is not { } v) return;
        Compact(false);
        HideFound();
        v.SetFindListener(new FindCounter(this));
        _barBox.Visibility = ViewStates.Invisible;
        _findBar.Visibility = ViewStates.Visible;
        _findBar.BringToFront();
        _findEdit.Text = "";
        _findEdit.RequestFocus();
        ((InputMethodManager)GetSystemService(InputMethodService)!).ShowSoftInput(_findEdit, ShowFlags.Implicit);
    }

    private sealed class FindCounter(BrowserActivity owner) : Java.Lang.Object, AWebView.IFindListener
    {
        public void OnFindResultReceived(int activeMatchOrdinal, int numberOfMatches, bool isDoneCounting) =>
            owner._findCount.Text = (owner._findEdit.Text ?? "").Length == 0 ? "" : numberOfMatches == 0 ? "0/0" : $"{activeMatchOrdinal + 1}/{numberOfMatches}";
    }

    private void CloseFind()
    {
        if (_active?.View is { } v) { v.ClearMatches(); v.SetFindListener(null); }
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_findEdit.WindowToken, 0);
        _findBar.Visibility = ViewStates.Gone;
        _barBox.Visibility = ViewStates.Visible;
    }

    // ---- Full screen video ----

    private WebChromeClient.ICustomViewCallback? _fullscreenDone;
    public void EnterFullscreen(View? view, WebChromeClient.ICustomViewCallback? done)
    {
        if (view is null) return;
        _fullscreenDone = done;
        _fullscreen.AddView(view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _fullscreen.Visibility = ViewStates.Visible;
        _fullscreen.BringToFront();
        Window!.InsetsController?.Hide(WindowInsets.Type.SystemBars());
        RequestedOrientation = Android.Content.PM.ScreenOrientation.Sensor;
    }

    public void LeaveFullscreen()
    {
        _fullscreen.RemoveAllViews();
        _fullscreen.Visibility = ViewStates.Gone;
        Window!.InsetsController?.Show(WindowInsets.Type.SystemBars());
        RequestedOrientation = Android.Content.PM.ScreenOrientation.Unspecified;
        _fullscreenDone?.OnCustomViewHidden();
        _fullscreenDone = null;
    }

    // ---- Back ----

    [Obsolete("Android 12 and earlier call this; 13 and later use the callback registered in OnCreate")]
    public override void OnBackPressed()
    {
        if (!HandleBack()) MoveTaskToBack(true);
    }

    // ---- Long press on a link or a picture ----

    private bool OnLongPress(AWebView view)
    {
        var hit = view.GetHitTestResult();
        if (hit is null) return false;
        var extra = hit.Extra;
        if (string.IsNullOrEmpty(extra)) return false;
        var isLink = hit.Type is HitTestResult.SrcAnchorType or HitTestResult.SrcImageAnchorType;
        var isImage = hit.Type is HitTestResult.ImageType or HitTestResult.SrcImageAnchorType;
        if (!isLink && !isImage) return false;
        var link = extra;
        if (hit.Type == HitTestResult.SrcImageAnchorType)
        {
            // The link around a picture is in the message the engine gives, not in the hit result.
            var msg = new Android.OS.Handler(Looper.MainLooper!).ObtainMessage();
            view.RequestFocusNodeHref(msg);
            link = msg.Data?.GetString("url") ?? extra;
        }
        var choices = new List<(string, Action)>();
        if (isLink)
        {
            choices.Add(("Open in new tab", () => NewTab(link, _active?.Private ?? false, _active, front: false)));
            choices.Add(("Open in private tab", () => NewTab(link, true, front: true)));
            choices.Add(("Copy link", () => Copy(link)));
            choices.Add(("Download link with Vireo", () => _ = QuickDownloadAsync(link).ContinueWith(r => Say(r.IsCompletedSuccessfully ? r.Result.Text : "That link could not be read."))));
            choices.Add(("Share link", () => ShareText(link)));
        }
        if (isImage)
        {
            choices.Add(("Download image", () => _ = QuickDownloadAsync(extra).ContinueWith(r => Say(r.IsCompletedSuccessfully ? r.Result.Text : "That picture could not be saved."))));
            choices.Add(("Open image in new tab", () => NewTab(extra, _active?.Private ?? false, _active, front: false)));
        }
        Dialogs.Choose(Sites.Short(link) is var s && s != "This page" ? link : extra, choices);
        return true;
    }

    public void Copy(string text)
    {
        var cm = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
        cm.PrimaryClip = ClipData.NewPlainText("link", text);
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) Say("Copied");
    }

    public void ShareText(string text)
    {
        var share = new Intent(Intent.ActionSend).SetType("text/plain").PutExtra(Intent.ExtraText, text);
        StartActivity(Intent.CreateChooser(share, "Share"));
    }

    // ---- Files a page asks for ----

    private IValueCallback? _pickDone;
    public bool PickFiles(IValueCallback? done, WebChromeClient.FileChooserParams? options)
    {
        _pickDone?.OnReceiveValue(null);
        _pickDone = done;
        try
        {
            var intent = options?.CreateIntent() ?? new Intent(Intent.ActionGetContent).SetType("*/*").AddCategory(Intent.CategoryOpenable);
            if (options?.Mode == ChromeFileChooserMode.OpenMultiple) intent.PutExtra(Intent.ExtraAllowMultiple, true);
            StartActivityForResult(intent, 42);
            return true;
        }
        catch { _pickDone = null; return false; }
    }

    protected override void OnActivityResult(int requestCode, Android.App.Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == 46 && resultCode == Android.App.Result.Ok && data?.Data is { } picked) { FinishImport(picked); return; }
        if (requestCode == 42)
        {
            var result = WebChromeClient.FileChooserParams.ParseResult((int)resultCode, data);
            _pickDone?.OnReceiveValue(result is null ? null : new Java.Lang.Object(Android.Runtime.JNIEnv.NewArray(result), Android.Runtime.JniHandleOwnership.TransferLocalRef));
            _pickDone = null;
        }
    }
}
