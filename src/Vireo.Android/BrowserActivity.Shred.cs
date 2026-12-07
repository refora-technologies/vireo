using Android.Animation;
using Android.Graphics;
using Android.Views;
using Android.Views.Animations;
using Android.Webkit;
using Android.Widget;

namespace Vireo.Mobile;

/// <summary>
/// Shred, on the tab screen: all tabs (every tab closes, every site's cookies, storage, cache and permissions go, and one
/// new tab is left: a fresh start), or only the site of the tab you are on (its tabs close, its data goes). History,
/// bookmarks and downloads stay. The cards are pulled down into the bottom row and shredded there, strip by strip, at
/// slightly different speeds; the tabs left close up the gaps. Not on the Private side: nothing is kept there anyway.
/// </summary>
public sealed partial class BrowserActivity
{
    /// <summary>A sheet of paper going into a shredder: the page, the slot, and the strips coming out.</summary>
    private const string ShredGlyph = "M240-520v-360h330l150 150v210h-80v-170H540v-110H320v280h-80Z M120-480h720v80H120v-80Z M260-360h60v240h-60v-240Zm150 0h60v300h-60v-300Zm150 0h60v220h-60v-220Zm150 0h60v280h-60v-280Z";
    private FrameLayout? _shredButton;
    private Android.Graphics.Drawables.GradientDrawable? _chewing;
    private bool _shredding;

    private void BuildShredButton()
    {
        _shredButton = new FrameLayout(this) { Clickable = true, ContentDescription = "Shred" };
        _shredButton.Click += (_, _) => ShowShredSheet();
        _gridFoot.AddView(_shredButton, _gridFoot.IndexOfChild(_newTabButton), new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)) { RightMargin = Ui.Dp(this, 8) });
    }

    private void PaintShredButton()
    {
        if (_shredButton is null) return;
        _shredButton.RemoveAllViews();
        _shredButton.SetBackgroundDrawable(Ui.Pressable(this, null));
        _shredButton.AddView(Ui.IconView(this, ShredGlyph, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _chewing = null;
    }

    /// <summary>The shred button chewing (Into the button): a red disc behind its icon, and a wobble.</summary>
    private void Chew(float amount, float t)
    {
        if (_shredButton is null) return;
        if (amount <= .01f)
        {
            if (_chewing is null) return;
            _chewing = null;
            _shredButton.Rotation = 0;
            _shredButton.SetBackgroundDrawable(Ui.Pressable(this, null));
            return;
        }
        if (_chewing is null)
        {
            _chewing = Ui.Round(this, ShredRed, 24);
            _shredButton.SetBackgroundDrawable(_chewing);
        }
        _chewing.Alpha = (int)(Math.Min(1, amount) * 230);
        _shredButton.Rotation = amount * 7 * MathF.Sin(t * .06f);
    }

    private void ShowShredButton(bool on) { if (_shredButton is not null) _shredButton.Visibility = on ? ViewStates.Visible : ViewStates.Gone; }

    private static Color ShredRed => Ui.P.Light ? Color.ParseColor("#C21A3A") : Color.ParseColor("#D42A4A");

    private static bool SameSite(Tab t, string site) => t.Host.Equals(site, StringComparison.OrdinalIgnoreCase) || t.Host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase) || site.EndsWith("." + t.Host, StringComparison.OrdinalIgnoreCase);

    private void ShowShredSheet()
    {
        if (_shredding) return;
        var tabs = _tabs.Where(t => !t.Private).ToList();
        if (tabs.Count == 0) return;
        var siteTab = _active is { Private: false, IsInternal: false } a && a.Host.Length > 0 ? a : tabs.FirstOrDefault(t => !t.IsInternal && t.Host.Length > 0);
        var site = siteTab?.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) == true ? siteTab.Host[4..] : siteTab?.Host;
        var sites = tabs.Where(t => !t.IsInternal && t.Host.Length > 0).Select(t => t.Host).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var all = true;

        var sheet = new Sheet(this);
        var title = Ui.Label(this, "Shred all tabs?", 22, Ui.Text, Ui.SemiBold(this), 28);
        sheet.Add(title);
        var text = Ui.Label(this, "", 14, Ui.Muted, Ui.Regular(this), 20);
        text.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 8));
        sheet.Add(text);

        View Radio()
        {
            var v = new View(this);
            v.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24));
            return v;
        }
        var allDot = Radio();
        var siteDot = Radio();
        void Paint()
        {
            title.Text = all ? "Shred all tabs?" : $"Shred {site}?";
            text.Text = all ? "Every tab closes and every site's data goes. It cannot be undone." : "Its tabs close and everything it keeps on the phone goes. It cannot be undone.";
            foreach (var (dot, on) in new[] { (allDot, all), (siteDot, !all) })
            {
                var ring = Ui.Round(this, Color.Transparent, 12, on ? Ui.Text : Ui.Muted, 2);
                if (!on) { dot.SetBackgroundDrawable(ring); continue; }
                var both = new Android.Graphics.Drawables.LayerDrawable([ring, Ui.Round(this, Ui.Text, 6)]);
                var i = Ui.Dp(this, 6);
                both.SetLayerInset(1, i, i, i, i);
                dot.SetBackgroundDrawable(both);
            }
        }
        // The dots keep their 24 dp: an empty view left to wrap its content in a row takes the row's whole height.
        void Fixed(View dot) => dot.LayoutParameters = new LinearLayout.LayoutParams(Ui.Dp(this, 24), Ui.Dp(this, 24)) { LeftMargin = Ui.Dp(this, 8) };
        sheet.AddFull(Rows.Row(this, null, "All tabs", $"{tabs.Count} {(tabs.Count == 1 ? "tab" : "tabs")}{(sites > 1 ? $" · {sites} sites" : "")}", end: allDot, click: () => { all = true; Paint(); }));
        Fixed(allDot);
        if (site is not null)
        {
            var n = tabs.Count(t => SameSite(t, site));
            sheet.AddFull(Rows.Row(this, null, $"Only {site}", n == 1 ? "1 tab" : $"{n} tabs", end: siteDot, click: () => { all = false; Paint(); }));
            Fixed(siteDot);
        }
        sheet.AddFull(Rows.Row(this, Icons.Cookie, "Cookies and sign-ins", "Signs you out", iconColor: Ui.Muted));
        sheet.AddFull(Rows.Row(this, Icons.Shield, "Storage, cache and permissions", null, iconColor: Ui.Muted));
        var onExit = new Switch(this) { Checked = App.Settings.ShredOnExit };
        onExit.CheckedChange += (_, e) => { App.Settings.ShredOnExit = e.IsChecked; App.Settings.Commit(); };
        sheet.AddFull(Rows.Row(this, null, "Shred when Vireo closes", "All tabs and site data, every time", end: onExit, click: () => onExit.Toggle()));
        var stay = Ui.Label(this, "History, bookmarks and downloads stay.", 14, Ui.Muted, Ui.Regular(this), 20);
        stay.SetPadding(0, Ui.Dp(this, 4), 0, Ui.Dp(this, 16));
        sheet.Add(stay);
        var go = Dialogs.Button(this, "Shred", primary: true);
        go.SetTextColor(Color.White);
        go.SetBackgroundDrawable(Ui.Pressable(this, Ui.Round(this, ShredRed, 12)));
        go.Click += (_, _) => { var everything = all; sheet.Close(); _root.PostDelayed(() => Shred(everything, site), 120); };
        sheet.Add(go);
        var cancel = Dialogs.Button(this, "Cancel", primary: false);
        cancel.Click += (_, _) => sheet.Close();
        var box = new FrameLayout(this);
        box.SetPadding(0, Ui.Dp(this, 4), 0, 0);
        box.AddView(cancel, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 48)));
        sheet.Add(box);
        Paint();
        sheet.Show();
    }

    /// <summary>Shreds: the cards first (what you see), then the data and the tabs, then the grid closes up.</summary>
    private void Shred(bool all, string? site)
    {
        if (_shredding) return;
        var doomed = _tabs.Where(t => !t.Private && (all || site is not null && SameSite(t, site))).ToList();
        if (doomed.Count == 0) return;
        _shredding = true;
        _root.PerformHapticFeedback(FeedbackConstants.ContextClick);
        ShredCards(doomed, () =>
        {
            // What the site kept: gone (cookies, storage, cache; permissions Vireo remembered for it).
            try
            {
                if (all)
                {
                    CookieManager.Instance?.RemoveAllCookies(null);
                    WebStorage.Instance?.DeleteAllData();
                    GeolocationPermissions.Instance?.ClearAll();
                    ClearCache();
                }
                else if (site is not null)
                {
                    foreach (var t in doomed.Where(t => t.Url.StartsWith("http", StringComparison.Ordinal)).GroupBy(t => t.Host).Select(g => g.First())) ClearSiteData(t, reload: false);
                    foreach (var t in doomed) t.View?.ClearCache(false);
                    foreach (var scheme in new[] { "https", "http" }) { GeolocationPermissions.Instance?.Clear($"{scheme}://{site}"); GeolocationPermissions.Instance?.Clear($"{scheme}://www.{site}"); }
                }
                CookieManager.Instance?.Flush();
            }
            catch (Exception e) { Crash.Log("shredding", e); }
            // The cards left, where they are now, so they can glide into their new places.
            var before = _cards.Where(c => !doomed.Contains(c.Key)).ToDictionary(c => c.Key, c => Where(c.Value.Card));
            var had = _tabs.ToHashSet();
            foreach (var t in doomed) Close(t, quiet: true, keep: false);
            if (!_tabs.Any(t => !t.Private)) NewTab(null, front: false);
            // The fresh tab (made here, or when the last one closed) is the one you are on now: its page waits behind the tab
            // screen, and its card shows it.
            var fresh = _tabs.FirstOrDefault(t => !t.Private && !had.Contains(t));
            if (fresh is not null) Show(fresh);
            RefreshTabGrid();
            if (fresh is not null) PictureWhenDrawn(fresh);
            foreach (var (tab, (card, _)) in _cards)
            {
                if (!before.TryGetValue(tab, out var was)) { card.Alpha = 0; card.ScaleX = card.ScaleY = .92f; card.Animate()!.Alpha(1).ScaleX(1).ScaleY(1).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start(); continue; }
                card.Post(() =>
                {
                    var now = Where(card);
                    card.TranslationX = was.X - now.X;
                    card.TranslationY = was.Y - now.Y;
                    card.Animate()!.TranslationX(0).TranslationY(0).SetDuration(Spring.Default.Ms).SetInterpolator(Spring.Default).Start();
                });
            }
            var n = doomed.Count;
            Say(all ? $"All {n} {(n == 1 ? "tab" : "tabs")} shredded · a fresh start" : $"{site} shredded · {n} {(n == 1 ? "tab" : "tabs")} closed");
            _shredding = false;
        });
    }

    /// <summary>
    /// A new tab's card shows its real page (the start page) as soon as the page has drawn behind the tab screen, instead
    /// of an empty picture: it is looked at every 150 ms, for up to 4 s, and pictured a moment after it has loaded.
    /// </summary>
    private void PictureWhenDrawn(Tab tab, int tries = 0, int loadedFor = 0)
    {
        _tabGrid.PostDelayed(() =>
        {
            if (!_tabs.Contains(tab) || !_cards.TryGetValue(tab, out var c)) return;
            var loaded = !tab.Loading && tab.Progress >= 100 && tab.View is { Width: > 0, Height: > 0 };
            if ((!loaded || loadedFor < 300) && tries < 26) { PictureWhenDrawn(tab, tries + 1, loaded ? loadedFor + 150 : 0); return; }
            tab.TakePicture();
            if (tab.Picture is not { } p || c.Thumb.ChildCount == 0 || c.Thumb.GetChildAt(0) is not ImageView img) return;
            img.Alpha = 0;
            img.SetImageBitmap(p);
            img.Animate()!.Alpha(1).SetDuration(180).Start();
        }, 150);
    }

    /// <summary>"Shred when Vireo closes": every site's cookies, storage and cache go (history, bookmarks and downloads stay).</summary>
    private void ShredOnExit()
    {
        try
        {
            CookieManager.Instance?.RemoveAllCookies(null);
            CookieManager.Instance?.Flush();
            WebStorage.Instance?.DeleteAllData();
            GeolocationPermissions.Instance?.ClearAll();
            ClearCache();
        }
        catch (Exception e) { Crash.Log("shredding on exit", e); }
    }

    private (int X, int Y) Where(View v)
    {
        var at = new int[2];
        v.GetLocationOnScreen(at);
        return (at[0], at[1]);
    }

    /// <summary>
    /// Plays the shred animation picked in Settings (Splash unless changed; a plain fade with Android's animations off)
    /// over the cards on screen, on three layers over the grid: the scene and the liquid end at the bottom row, so what
    /// leaves goes behind it. <paramref name="done"/> runs when the tabs are gone; the last bits finish falling after it.
    /// </summary>
    private void ShredCards(List<Tab> doomed, Action done)
    {
        var (gx, gy) = Where(_tabGrid);
        var mouth = Where(_gridFoot).Y - gy;
        var top = Where(_tabScroll).Y - gy;
        var reduced = Android.Provider.Settings.Global.GetFloat(ContentResolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0f;
        var visible = doomed.Where(t => _cards.ContainsKey(t)).Select(t => _cards[t].Card).Where(c => c.IsShown && c.Width > 0 && c.GetGlobalVisibleRect(new Rect())).OrderBy(c => Where(c).Y).ThenBy(c => Where(c).X).ToList();
        var cards = new List<ShredCard>();
        foreach (var card in visible)
        {
            try
            {
                var picture = Bitmap.CreateBitmap(card.Width, card.Height, Bitmap.Config.Argb8888!)!;
                using (var canvas = new Canvas(picture)) card.Draw(canvas);
                picture.PrepareToDraw(); // on to the graphics chip now, not in the middle of the melt
                var (x, y) = Where(card);
                cards.Add(ShredCard.From(picture, x - gx, y - gy, cards.Count));
                card.Alpha = 0;
            }
            catch (Exception e) { Crash.Log("shred picture", e); }
        }
        if (cards.Count == 0) { done(); return; }
        var button = new Android.Graphics.PointF(_tabGrid.Width / 2f, mouth + Ui.Dp(this, 36));
        if (_shredButton is { Width: > 0 } b) { var (bx, by) = Where(b); button = new Android.Graphics.PointF(bx - gx + b.Width / 2f, by - gy + b.Height / 2f); }
        var scene = new ShredScene { Cards = cards, Width = _tabGrid.Width, Top = top, Mouth = mouth, D = Resources!.DisplayMetrics!.Density, Button = button, Light = Ui.P.Light, Bg = Ui.Bg };
        ShredPlay play;
        try { play = reduced ? new ShredFade(scene) : ShredMotion.Make(App.Settings.ShredMotion, scene); }
        catch (Exception e) { Crash.Log("shred motion", e); play = new ShredFade(scene); }

        var t = 0f;
        var layers = new List<View>();
        void Add(View v) { layers.Add(v); _tabGrid.AddView(v, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)); }
        Add(new ShredLayer(this, c => { c.Save(); c.ClipRect(0, top, scene.Width, mouth); play.Scene(c, t); c.Restore(); }));
        ShredLayer? goo = null;
        if (play.Liquid)
        {
            goo = new ShredLayer(this, c => { c.Save(); c.ClipRect(0, top, scene.Width, mouth); play.Goo(c, t); c.Restore(); });
            // Blurred, then cut back to a hard edge: shapes that come close join with a neck, as water does.
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var blur = Ui.Dp(this, 10);
                var hard = new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 20, -8 * 255]);
                goo.SetRenderEffect(RenderEffect.CreateColorFilterEffect(new ColorMatrixColorFilter(hard), RenderEffect.CreateBlurEffect(blur, blur, Shader.TileMode.Decal!)));
            }
            Add(goo);
        }
        if (play.Liquid2)
        {
            // The splash's own liquid: less blur, so thin strands and small droplets keep their shape and pinch off cleanly.
            var goo2 = new ShredLayer(this, c => { c.Save(); c.ClipRect(0, top, scene.Width, mouth); play.Goo2(c, t); c.Restore(); });
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                var blur = Ui.Dp(this, 4);
                var hard = new ColorMatrix([1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 22, -9 * 255]);
                goo2.SetRenderEffect(RenderEffect.CreateColorFilterEffect(new ColorMatrixColorFilter(hard), RenderEffect.CreateBlurEffect(blur, blur, Shader.TileMode.Decal!)));
            }
            Add(goo2);
        }
        Add(new ShredLayer(this, c => play.Over(c, t)));

        var ticks = play.Ticks.OrderBy(x => x).ToList();
        var next = 0;
        bool ended = false, popped = false;
        var pop = OperatingSystem.IsAndroidVersionAtLeast(30) ? FeedbackConstants.Confirm : FeedbackConstants.ContextClick;
        var anim = ValueAnimator.OfFloat(0, play.Tail)!;
        anim.SetDuration((long)play.Tail);
        anim.SetInterpolator(new LinearInterpolator());
        anim.Update += (_, e) =>
        {
            t = (float)e.Animation.AnimatedValue!;
            foreach (var v in layers) v.Invalidate();
            if (goo is not null) goo.Alpha = play.GooAlpha(t);
            Chew(play.Chew(t), t);
            for (; next < ticks.Count && t >= ticks[next]; next++) _root.PerformHapticFeedback(FeedbackConstants.ClockTick);
            if (!popped && play.Pop >= 0 && t >= play.Pop) { popped = true; _root.PerformHapticFeedback(pop); }
            if (!ended && t >= play.End) { ended = true; done(); }
        };
        anim.AnimationEnd += (_, _) =>
        {
            if (!ended) { ended = true; done(); }
            Chew(0, 0);
            foreach (var v in layers) _tabGrid.RemoveView(v);
            foreach (var c in cards) { try { c.Img.Recycle(); } catch { } }
        };
        anim.Start();
    }
}
