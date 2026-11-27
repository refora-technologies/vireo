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

public sealed partial class BrowserActivity
{
    private FrameLayout _root = null!, _webHost = null!, _pageFrame = null!, _fullscreen = null!;
    private LinearLayout _bar = null!, _suggest = null!, _findBar = null!;
    private View _progress = null!;
    private CornerMask _corners = null!;
    private ImageView _shieldIcon = null!, _lockIcon = null!;
    private TextView _shieldBadge = null!, _address = null!, _tabCount = null!, _menuDot = null!, _findCount = null!;
    private EditText _edit = null!, _findEdit = null!;
    private ScrollView _suggestScroll = null!;
    private LinearLayout _shown = null!;
    private ImageView _clear = null!;
    private View _dimPage = null!;

    private void BuildScreen()
    {
        Window!.SetStatusBarColor(Ui.Bg);
        Window.SetNavigationBarColor(Ui.Bg);
        _root = new FrameLayout(this);
        _root.SetBackgroundColor(Ui.Bg);
        _root.SetFitsSystemWindows(true);

        var column = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _root.AddView(column, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        // The page, as a rounded card floating on the frame (desktop's "soft frame").
        _pageFrame = new FrameLayout(this);
        _pageFrame.SetBackgroundDrawable(Ui.Round(this, Ui.Page, 20, Ui.Line));
        // No ClipToOutline: clipping a web page to a rounded shape makes Android draw it through an extra layer every frame
        // (measured on a budget phone: 30% slow frames with it, 11-15% without). The corners are painted on top instead.
        var pageParams = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1);
        pageParams.SetMargins(Ui.Dp(this, 6), Ui.Dp(this, 4), Ui.Dp(this, 6), 0);
        column.AddView(_pageFrame, pageParams);
        _webHost = new FrameLayout(this);
        _pageFrame.AddView(_webHost, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _corners = new CornerMask(this, Ui.Bg, Ui.Dp(this, 20));
        _pageFrame.AddView(_corners, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _progress = new View(this);
        _progress.SetBackgroundColor(Ui.Accent);
        _progress.PivotX = 0;
        _pageFrame.AddView(_progress, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 2.5f), GravityFlags.Top));

        _findBar = BuildFindBar();
        _findBar.Visibility = ViewStates.Gone;
        column.AddView(_findBar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 60)));
        _bar = BuildBar();
        column.AddView(_bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 64)));

        // While typing, the page dims; a tap on it cancels.
        _dimPage = new View(this) { Visibility = ViewStates.Gone, Clickable = true };
        _dimPage.SetBackgroundColor(Color.ParseColor("#B30A100F"));
        _dimPage.Click += (_, _) => StopEditing();
        _root.AddView(_dimPage, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) { BottomMargin = Ui.Dp(this, 64) });
        // Suggestions while typing: above the bar, over the page.
        _suggest = new LinearLayout(this) { Orientation = Orientation.Vertical };
        _suggestScroll = new ScrollView(this) { Visibility = ViewStates.Gone };
        _suggestScroll.SetBackgroundDrawable(Ui.Round(this, Ui.Card, 18, Ui.Line));
        _suggestScroll.AddView(_suggest);
        var sp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Bottom);
        sp.SetMargins(Ui.Dp(this, 8), 0, Ui.Dp(this, 8), Ui.Dp(this, 68));
        _root.AddView(_suggestScroll, sp);

        _fullscreen = new FrameLayout(this) { Visibility = ViewStates.Gone };
        _fullscreen.SetBackgroundColor(Color.Black);
        _root.AddView(_fullscreen, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        BuildTabGrid();
        SetContentView(_root);
    }

    private FrameLayout IconButton(string glyph, Action click, out ImageView icon, out TextView badge, string description)
    {
        var f = new FrameLayout(this) { Clickable = true, Focusable = true, ContentDescription = description };
        f.SetBackgroundDrawable(Ui.Pressable(this, new Android.Graphics.Drawables.ColorDrawable(Color.Transparent), round: true));
        icon = new ImageView(this);
        icon.SetScaleType(ImageView.ScaleType.Center); // drawn at its own size, not stretched to the button
        icon.SetImageDrawable(Ui.Glyph(this, glyph, Ui.Icon, 22));
        f.AddView(icon, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent, GravityFlags.Center));
        badge = Ui.Label(this, "", 10, Ui.AccentInk, Ui.Bold(this));
        badge.Gravity = GravityFlags.Center;
        badge.SetPadding(Ui.Dp(this, 4), 0, Ui.Dp(this, 4), 0);
        badge.SetBackgroundDrawable(Ui.Round(this, Ui.Accent, 9));
        badge.Visibility = ViewStates.Gone;
        badge.SetMinWidth(Ui.Dp(this, 17));
        var bp = new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Ui.Dp(this, 17), GravityFlags.Top | GravityFlags.End);
        bp.SetMargins(0, Ui.Dp(this, 4), Ui.Dp(this, 2), 0);
        f.AddView(badge, bp);
        f.Click += (_, _) => click();
        return f;
    }

    private LinearLayout BuildBar()
    {
        var bar = new GestureBar(this) { Orientation = Orientation.Horizontal };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Ui.Dp(this, 6), Ui.Dp(this, 8), Ui.Dp(this, 6), Ui.Dp(this, 8));
        // Swipe it sideways for the next or last tab, up for all tabs.
        SwipeBarForTabs(bar);
        bar.AddView(IconButton(Icons.Shield, ShowShield, out _shieldIcon, out _shieldBadge, "Blocked on this page"), new LinearLayout.LayoutParams(Ui.Dp(this, 46), Ui.Dp(this, 46)));

        var pill = new FrameLayout(this);
        pill.SetBackgroundDrawable(Ui.Round(this, Ui.Card2, 23, Ui.AccentLine));
        var shown = _shown = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
        shown.SetGravity(GravityFlags.CenterVertical);
        shown.SetPadding(Ui.Dp(this, 14), 0, Ui.Dp(this, 14), 0);
        shown.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Color.Transparent, 23)));
        _lockIcon = new ImageView(this);
        _lockIcon.SetImageDrawable(Ui.Glyph(this, Icons.Search, Ui.Muted, 16));
        shown.AddView(_lockIcon, new LinearLayout.LayoutParams(Ui.Dp(this, 18), Ui.Dp(this, 18)) { RightMargin = Ui.Dp(this, 8) });
        _address = Ui.Label(this, "Search or type an address", 15, Ui.Muted, Ui.Medium(this));
        _address.SetSingleLine(true);
        _address.Ellipsize = TextUtils.TruncateAt.End;
        shown.AddView(_address, Ui.Fill(1));
        shown.Click += (_, _) => StartEditing();
        pill.AddView(shown, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));

        _edit = new EditText(this) { Visibility = ViewStates.Gone, Hint = "Search or type an address" };
        _edit.SetSingleLine(true);
        _edit.SetTextColor(Ui.Text);
        _edit.SetHintTextColor(Ui.Muted);
        _edit.Typeface = Ui.Medium(this);
        _edit.SetTextSize(Android.Util.ComplexUnitType.Sp, 15);
        _edit.SetBackgroundColor(Color.Transparent);
        _edit.SetPadding(Ui.Dp(this, 18), 0, Ui.Dp(this, 46), 0);
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) { _edit.TextCursorDrawable = Ui.Round(this, Ui.Accent, 1); _edit.TextSelectHandle?.SetTint(Ui.Accent); }
        _edit.SetHighlightColor(Color.ParseColor("#553DDBB9"));
        _edit.ImeOptions = ImeAction.Go;
        _edit.InputType = InputTypes.ClassText | InputTypes.TextVariationUri;
        _edit.SetSelectAllOnFocus(true);
        _edit.EditorAction += (_, e) =>
        {
            if (e.ActionId is ImeAction.Go or ImeAction.Done or ImeAction.Search || e.Event?.KeyCode == Keycode.Enter) { Go(_edit.Text ?? ""); e.Handled = true; }
        };
        _edit.TextChanged += (_, _) => Suggest(_edit.Text ?? "");
        _edit.FocusChange += (_, e) => { if (!e.HasFocus) StopEditing(); };
        pill.AddView(_edit, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        // Clears what is typed (shown only while typing).
        _clear = new ImageView(this) { Visibility = ViewStates.Gone, Clickable = true, ContentDescription = "Clear" };
        _clear.SetScaleType(ImageView.ScaleType.Center);
        _clear.SetImageDrawable(Ui.Glyph(this, Icons.Close, Ui.Muted, 16, stroke: 2.4f));
        _clear.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, Color.Transparent, 20), round: true));
        _clear.Click += (_, _) => { _edit.Text = ""; _edit.RequestFocus(); };
        pill.AddView(_clear, new FrameLayout.LayoutParams(Ui.Dp(this, 40), Ui.Dp(this, 40), GravityFlags.End | GravityFlags.CenterVertical) { RightMargin = Ui.Dp(this, 3) });
        var pp = new LinearLayout.LayoutParams(0, Ui.Dp(this, 46), 1) { LeftMargin = Ui.Dp(this, 4), RightMargin = Ui.Dp(this, 4) };
        bar.AddView(pill, pp);

        var tabs = new FrameLayout(this) { Clickable = true, ContentDescription = "Tabs" };
        tabs.SetBackgroundDrawable(Ui.Pressable(this, new Android.Graphics.Drawables.ColorDrawable(Color.Transparent), round: true));
        _tabCount = Ui.Label(this, "1", 12, Ui.Icon, Ui.Bold(this));
        _tabCount.Gravity = GravityFlags.Center;
        _tabCount.SetBackgroundDrawable(Ui.Round(this, Color.Transparent, 7, Ui.Icon, 2));
        tabs.AddView(_tabCount, new FrameLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24), GravityFlags.Center));
        tabs.Click += (_, _) => ShowTabGrid();
        tabs.LongClick += (_, e) => { ShowTabsMenu(); e.Handled = true; };
        bar.AddView(tabs, new LinearLayout.LayoutParams(Ui.Dp(this, 46), Ui.Dp(this, 46)));

        bar.AddView(IconButton(Icons.Menu, ShowMenu, out var menuIcon, out _menuDot, "Menu"), new LinearLayout.LayoutParams(Ui.Dp(this, 46), Ui.Dp(this, 46)));
        menuIcon.SetImageDrawable(Ui.Glyph(this, Icons.Menu, Ui.Icon, 22, fill: true));
        return bar;
    }

    private void ApplyPrivateLook(bool isPrivate)
    {
        var bg = isPrivate ? Ui.Private : Ui.Bg;
        _root.SetBackgroundColor(bg);
        Window!.SetStatusBarColor(bg);
        Window.SetNavigationBarColor(bg);
        _progress.SetBackgroundColor(isPrivate ? Ui.PrivateAccent : Ui.Accent);
        _corners.SetColor(bg);
    }

    // ---- What the bar shows ----

    public void TabChanged(Tab tab)
    {
        if (Looper.MyLooper() != Looper.MainLooper) { RunOnUiThread(() => TabChanged(tab)); return; }
        if (tab != _active) return;
        var internalPage = tab.IsInternal;
        _address.Text = tab.IsStartPage ? "Search or type an address" : internalPage ? InternalName(tab.Url) : UrlInput.Display(tab.Url) is var d && d.StartsWith("https://") ? HostAndPath(tab.Url) : UrlInput.Display(tab.Url);
        _address.SetTextColor(tab.IsStartPage ? Ui.Muted : Ui.Text);
        var secure = tab.Url.StartsWith("https://", StringComparison.Ordinal) && !internalPage;
        _lockIcon.SetImageDrawable(Ui.Glyph(this, secure ? Icons.Lock : Icons.Search, Ui.Muted, 16));
        ProgressChanged(tab);
    }

    private static string HostAndPath(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return url;
        var host = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host;
        return host;
    }

    private static string InternalName(string url) =>
        url.Contains("downloads.html") ? "Downloads" : url.Contains("settings.html") ? "Settings" : url.Contains("#bookmarks") ? "Bookmarks" : url.Contains("library.html") ? "History" : "Vireo";

    public void ProgressChanged(Tab tab)
    {
        if (Looper.MyLooper() != Looper.MainLooper) { RunOnUiThread(() => ProgressChanged(tab)); return; }
        if (tab != _active) return;
        var p = tab.Progress;
        if (p >= 100)
        {
            EndPull();
            // Finish the line, then fade it out.
            _progress.Animate()!.ScaleX(1).SetDuration(120).WithEndAction(new Java.Lang.Runnable(() => _progress.Animate()!.Alpha(0).SetDuration(220).Start())).Start();
            return;
        }
        if (_progress.Alpha < 1 || _progress.Visibility != ViewStates.Visible) { _progress.Visibility = ViewStates.Visible; _progress.Alpha = 1; _progress.ScaleX = 0.04f; }
        _progress.Animate()!.ScaleX(Math.Max(0.06f, p / 100f)).SetDuration(260).SetInterpolator(new Android.Views.Animations.DecelerateInterpolator()).Start();
    }

    private bool _shieldQueued;
    /// <summary>The shield's count, at most a few times a second however fast a page's ads are refused.</summary>
    public void ShieldChanged(Tab tab)
    {
        if (tab != _active || _shieldQueued) return;
        _shieldQueued = true;
        _root.PostDelayed(() => { _shieldQueued = false; UpdateShield(); }, 250);
    }

    private void UpdateShield()
    {
        if (_active is not { } tab) return;
        var on = App.Settings.BlockAds && !Sites.AdsAllowed(tab.Url) && !tab.IsInternal;
        var n = tab.Blocked + tab.Popups;
        _shieldIcon.SetImageDrawable(Ui.Glyph(this, Icons.Shield, on ? (n > 0 ? Ui.Accent : Ui.Icon) : Ui.Muted, 22));
        _shieldBadge.Visibility = on && n > 0 ? ViewStates.Visible : ViewStates.Gone;
        _shieldBadge.Text = n > 99 ? "99+" : n.ToString();
    }

    private void UpdateTabCount()
    {
        var n = _tabs.Count(t => t.Private == (_active?.Private ?? false));
        _tabCount.Text = n > 99 ? "99+" : n.ToString();
    }

    private void UpdateDownloadDot(List<Vireo.Downloads.DownloadItem> items)
    {
        var running = items.Count(i => i.State is Vireo.Downloads.DownloadState.Downloading or Vireo.Downloads.DownloadState.Queued);
        _menuDot.Visibility = running > 0 ? ViewStates.Visible : ViewStates.Gone;
        _menuDot.Text = running.ToString();
    }

    // ---- The bar hides while reading down a page, and comes back when scrolling up ----

    private float _barShift;
    private void OnPageScrolled(int dy)
    {
        if (_editing || _findBar.Visibility == ViewStates.Visible) return;
        var h = _bar.Height;
        if (h == 0) return;
        _barShift = Math.Clamp(_barShift + dy, 0, h);
        _bar.Animate()!.Cancel();
        _bar.TranslationY = _barShift;
        // When the scrolling stops halfway, the bar settles: fully back, or fully away.
        _root.RemoveCallbacks(_settleBar);
        _root.PostDelayed(_settleBar, 160);
    }

    private Java.Lang.Runnable? _settleRunnable;
    private Java.Lang.Runnable _settleBar => _settleRunnable ??= new Java.Lang.Runnable(() =>
    {
        var h = _bar.Height;
        if (h == 0 || _barShift <= 0 || _barShift >= h) return;
        _barShift = _barShift > h / 2f ? h : 0;
        _bar.Animate()!.TranslationY(_barShift).SetDuration(160).SetInterpolator(new Android.Views.Animations.DecelerateInterpolator()).Start();
    });

    private void ShowBar()
    {
        _barShift = 0;
        _bar.Animate()!.TranslationY(0).SetDuration(150).Start();
    }

    // ---- Typing an address ----

    private bool _editing;

    private void StartEditing()
    {
        _editing = true;
        ShowBar();
        var tab = _active;
        _edit.Text = tab is null || tab.IsStartPage || tab.IsInternal ? "" : tab.Url;
        _shown.Visibility = ViewStates.Invisible; // what the bar showed must not sit under what is typed
        _edit.Visibility = ViewStates.Visible;
        _clear.Visibility = ViewStates.Visible;
        _dimPage.Visibility = ViewStates.Visible;
        _dimPage.Alpha = 0;
        _dimPage.Animate()!.Alpha(1).SetDuration(160).Start();
        _suggestScroll.BringToFront();
        _bar.BringToFront();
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
        _shown.Visibility = ViewStates.Visible;
        _suggestScroll.Visibility = ViewStates.Gone;
        _dimPage.Animate()!.Alpha(0).SetDuration(140).WithEndAction(new Java.Lang.Runnable(() => _dimPage.Visibility = ViewStates.Gone)).Start();
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_edit.WindowToken, 0);
    }

    private void Go(string typed)
    {
        StopEditing();
        if (typed.Trim().Length > 0) Navigate(typed.Trim());
    }

    private int _suggestRound;
    /// <summary>
    /// The list grows upwards from the bar, so the best match is the one nearest the thumb: what was typed first (go there or
    /// search for it), then matching history and bookmarks above it, then (unless switched off, never in private) the search
    /// engine's ideas. With nothing typed: this page's address to copy, share or edit, and pasting what was copied.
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
            foreach (var s in App.Library.Search(kw.Query, 4)) AddSuggestion(s.Title.Length > 0 ? s.Title : s.Url, UrlInput.Display(s.Url), s.Url, Icons.History);
            ShowSuggestions();
            return;
        }
        var resolved = UrlInput.Resolve(q, App.Settings.SearchTemplate) ?? q;
        var isAddress = !resolved.Equals(string.Format(App.Settings.SearchTemplate, Uri.EscapeDataString(q)), StringComparison.Ordinal);
        if (isAddress) AddSuggestion(UrlInput.Display(resolved), "Go to this address", q, Icons.Globe, fill: false);
        else AddSuggestion(q, "Search with " + (SearchEngines.For(App.Settings.SearchTemplate, App.Settings)?.Name ?? "the web"), q, Icons.Search, fill: false);
        foreach (var s in App.Library.Search(q, 5)) AddSuggestion(s.Title.Length > 0 ? s.Title : s.Url, UrlInput.Display(s.Url), s.Url, Icons.History);
        ShowSuggestions();
        if (!App.Settings.SearchSuggestions || (_active?.Private ?? false) || q.Contains("://")) return;
        _ = Task.Run(async () =>
        {
            try
            {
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

    /// <summary>The list is drawn bottom-up, kept scrolled to the bottom (nearest the bar).</summary>
    private void ShowSuggestions()
    {
        if (_suggest.ChildCount == 0) { _suggestScroll.Visibility = ViewStates.Gone; return; }
        // At most about half the screen, so the page behind stays a tap away.
        var max = (int)(Resources!.DisplayMetrics!.HeightPixels * 0.5);
        _suggest.Measure(View.MeasureSpec.MakeMeasureSpec(_root.Width > 0 ? _root.Width : Resources.DisplayMetrics.WidthPixels, MeasureSpecMode.AtMost), View.MeasureSpec.MakeMeasureSpec(0, MeasureSpecMode.Unspecified));
        var lp = _suggestScroll.LayoutParameters!;
        var want = _suggest.MeasuredHeight > max ? max : ViewGroup.LayoutParams.WrapContent;
        if (lp.Height != want) { lp.Height = want; _suggestScroll.LayoutParameters = lp; }
        if (_suggestScroll.Visibility != ViewStates.Visible)
        {
            _suggestScroll.Visibility = ViewStates.Visible;
            _suggestScroll.Alpha = 0;
            _suggestScroll.TranslationY = Ui.Dp(this, 10);
            _suggestScroll.Animate()!.Alpha(1).TranslationY(0).SetDuration(150).Start();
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

    private ImageView SuggestionButton(string glyph, string description, Action click)
    {
        var b = new ImageView(this) { Clickable = true, ContentDescription = description };
        b.SetScaleType(ImageView.ScaleType.Center);
        b.SetImageDrawable(Ui.Glyph(this, glyph, Ui.Icon, 19));
        b.SetBackgroundDrawable(Ui.Pressable(this, new Android.Graphics.Drawables.ColorDrawable(Color.Transparent), round: true));
        b.Click += (_, _) => click();
        b.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, 42), Ui.Dp(this, 42));
        return b;
    }

    /// <summary>One suggestion; each new one goes above the last, so the first (the best) sits nearest the bar.</summary>
    private LinearLayout AddSuggestion(string title, string detail, string go, string glyph, bool fill = true)
    {
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal, Clickable = true };
        row.SetGravity(GravityFlags.CenterVertical);
        row.SetPadding(Ui.Dp(this, 14), Ui.Dp(this, 10), Ui.Dp(this, 14), Ui.Dp(this, 10));
        row.SetBackgroundDrawable(Ui.Pressable(this, new Android.Graphics.Drawables.ColorDrawable(Color.Transparent)));
        var icon = new ImageView(this);
        icon.SetImageDrawable(Ui.Glyph(this, glyph, Ui.Muted, 18));
        row.AddView(icon, new LinearLayout.LayoutParams(Ui.Dp(this, 20), Ui.Dp(this, 20)) { RightMargin = Ui.Dp(this, 12) });
        var texts = new LinearLayout(this) { Orientation = Orientation.Vertical };
        var t = Ui.Label(this, title, 14.5f, Ui.Text, Ui.Medium(this));
        t.SetSingleLine(true); t.Ellipsize = TextUtils.TruncateAt.End;
        texts.AddView(t);
        if (detail.Length > 0)
        {
            var d = Ui.Label(this, detail, 12, Ui.Muted);
            d.SetSingleLine(true); d.Ellipsize = TextUtils.TruncateAt.Middle;
            d.SetPadding(0, Ui.Dp(this, 3), 0, 0);
            texts.AddView(d);
        }
        row.AddView(texts, Ui.Fill(1));
        if (go.Length > 0)
        {
            row.Click += (_, _) => Go(go);
            // The arrow puts the text in the box to change it before going (as other phone browsers do).
            if (fill) row.AddView(SuggestionButton(Icons.FillIn, "Put in the box", () => { _edit.Text = go; _edit.SetSelection(_edit.Text?.Length ?? 0); }));
        }
        _suggest.AddView(row, 0);
        return row;
    }

    // ---- Find in page ----

    private LinearLayout BuildFindBar()
    {
        var bar = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        bar.SetGravity(GravityFlags.CenterVertical);
        bar.SetPadding(Ui.Dp(this, 12), Ui.Dp(this, 6), Ui.Dp(this, 6), Ui.Dp(this, 6));
        _findEdit = new EditText(this) { Hint = "Find in page" };
        _findEdit.SetSingleLine(true);
        _findEdit.SetTextColor(Ui.Text);
        _findEdit.SetHintTextColor(Ui.Muted);
        _findEdit.SetBackgroundDrawable(Ui.Round(this, Ui.Card2, 20, Ui.AccentLine));
        _findEdit.SetPadding(Ui.Dp(this, 14), 0, Ui.Dp(this, 14), 0);
        _findEdit.TextChanged += (_, _) => _active?.View?.FindAllAsync(_findEdit.Text ?? "");
        bar.AddView(_findEdit, new LinearLayout.LayoutParams(0, Ui.Dp(this, 42), 1));
        _findCount = Ui.Label(this, "", 12, Ui.Muted);
        _findCount.SetPadding(Ui.Dp(this, 10), 0, Ui.Dp(this, 4), 0);
        bar.AddView(_findCount);
        bar.AddView(IconButton(Icons.Back, () => _active?.View?.FindNext(false), out var up, out _, "Previous"), new LinearLayout.LayoutParams(Ui.Dp(this, 42), Ui.Dp(this, 42)));
        up.Rotation = 90;
        bar.AddView(IconButton(Icons.Back, () => _active?.View?.FindNext(true), out var down, out _, "Next"), new LinearLayout.LayoutParams(Ui.Dp(this, 42), Ui.Dp(this, 42)));
        down.Rotation = -90;
        bar.AddView(IconButton(Icons.Close, CloseFind, out _, out _, "Close find"), new LinearLayout.LayoutParams(Ui.Dp(this, 42), Ui.Dp(this, 42)));
        return bar;
    }

    public void StartFind()
    {
        if (_active?.View is not { } v) return;
        v.SetFindListener(new FindCounter(this));
        _bar.Visibility = ViewStates.Gone;
        _findBar.Visibility = ViewStates.Visible;
        _findEdit.Text = "";
        _findEdit.RequestFocus();
        ((InputMethodManager)GetSystemService(InputMethodService)!).ShowSoftInput(_findEdit, ShowFlags.Implicit);
    }

    private sealed class FindCounter(BrowserActivity owner) : Java.Lang.Object, AWebView.IFindListener
    {
        public void OnFindResultReceived(int activeMatchOrdinal, int numberOfMatches, bool isDoneCounting) =>
            owner._findCount.Text = (owner._findEdit.Text ?? "").Length == 0 ? "" : numberOfMatches == 0 ? "0" : $"{activeMatchOrdinal + 1}/{numberOfMatches}";
    }

    private void CloseFind()
    {
        if (_active?.View is { } v) { v.ClearMatches(); v.SetFindListener(null); }
        ((InputMethodManager)GetSystemService(InputMethodService)!).HideSoftInputFromWindow(_findEdit.WindowToken, 0);
        _findBar.Visibility = ViewStates.Gone;
        _bar.Visibility = ViewStates.Visible;
    }

    // ---- Full screen video ----

    private WebChromeClient.ICustomViewCallback? _fullscreenDone;
    public void EnterFullscreen(View? view, WebChromeClient.ICustomViewCallback? done)
    {
        if (view is null) return;
        _fullscreenDone = done;
        _fullscreen.AddView(view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _fullscreen.Visibility = ViewStates.Visible;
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
