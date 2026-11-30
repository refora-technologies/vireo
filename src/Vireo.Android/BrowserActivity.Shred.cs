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
    private View? _mouth;
    private bool _shredding;

    private void BuildShredButton()
    {
        _shredButton = new FrameLayout(this) { Clickable = true, ContentDescription = "Shred" };
        _shredButton.Click += (_, _) => ShowShredSheet();
        _gridFoot.AddView(_shredButton, _gridFoot.IndexOfChild(_newTabButton), new LinearLayout.LayoutParams(Ui.Dp(this, 48), Ui.Dp(this, 48)) { RightMargin = Ui.Dp(this, 8) });
        // The shredder's mouth: the bottom row's top edge, which lights up while it works.
        _mouth = new View(this) { Alpha = 0 };
        _tabGrid.AddView(_mouth, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Ui.Dp(this, 2)));
    }

    private void PaintShredButton()
    {
        if (_shredButton is null) return;
        _shredButton.RemoveAllViews();
        _shredButton.SetBackgroundDrawable(Ui.Pressable(this, null));
        _shredButton.AddView(Ui.IconView(this, ShredGlyph, Ui.Text), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _mouth?.SetBackgroundColor(Ui.Text);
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
        sheet.AddFull(Rows.Row(this, null, "All tabs", $"{tabs.Count} {(tabs.Count == 1 ? "tab" : "tabs")}{(sites > 1 ? $" · {sites} sites" : "")}", end: allDot, click: () => { all = true; Paint(); }));
        if (site is not null)
        {
            var n = tabs.Count(t => SameSite(t, site));
            sheet.AddFull(Rows.Row(this, null, $"Only {site}", n == 1 ? "1 tab" : $"{n} tabs", end: siteDot, click: () => { all = false; Paint(); }));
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
            foreach (var t in doomed) Close(t, quiet: true, keep: false);
            if (!_tabs.Any(t => !t.Private)) NewTab(null, front: false);
            RefreshTabGrid();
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
    /// The shredder: each card on screen is cut into strips (they part a little, so it reads as cut), then pulled down into
    /// the bottom row's top edge at slightly different speeds, so its lower edge turns into a comb as it is eaten. Cards go
    /// one after another, top to bottom. The mouth lights up and the shred button shivers while it works. With animations
    /// off in Android's settings: a plain fade.
    /// </summary>
    private void ShredCards(List<Tab> doomed, Action done)
    {
        var grid = new int[2];
        _tabGrid.GetLocationOnScreen(grid);
        var foot = new int[2];
        _gridFoot.GetLocationOnScreen(foot);
        var mouth = foot[1] - grid[1];
        // Strips live in a layer that ends at the mouth: whatever passes it is gone.
        var layer = new FrameLayout(this);
        layer.SetClipChildren(true);
        _tabGrid.AddView(layer, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, mouth));
        var reduced = Android.Provider.Settings.Global.GetFloat(ContentResolver, Android.Provider.Settings.Global.AnimatorDurationScale, 1f) == 0f;
        var bitmaps = new List<Bitmap>();
        long last = 0;
        var visible = doomed.Where(t => _cards.ContainsKey(t)).Select(t => _cards[t].Card).Where(c => c.IsShown && c.Width > 0 && c.GetGlobalVisibleRect(new Rect())).OrderBy(c => Where(c).Y).ThenBy(c => Where(c).X).ToList();
        var rnd = new Random();
        for (var ci = 0; ci < visible.Count; ci++)
        {
            var card = visible[ci];
            var (x, y) = Where(card);
            x -= grid[0];
            y -= grid[1];
            Bitmap picture;
            try
            {
                picture = Bitmap.CreateBitmap(card.Width, card.Height, Bitmap.Config.Argb8888!)!;
                using (var canvas = new Canvas(picture)) card.Draw(canvas);
                bitmaps.Add(picture);
            }
            catch { continue; }
            card.Alpha = 0;
            const int strips = 9;
            var w = card.Width / strips;
            var cardDelay = ci * 70L;
            for (var k = 0; k < strips; k++)
            {
                var sw = k == strips - 1 ? card.Width - w * k : w;
                Bitmap slice;
                try { slice = Bitmap.CreateBitmap(picture, w * k, 0, sw, card.Height)!; bitmaps.Add(slice); } catch { continue; }
                var strip = new ImageView(this);
                strip.SetImageBitmap(slice);
                strip.SetScaleType(ImageView.ScaleType.FitXy!);
                layer.AddView(strip, new FrameLayout.LayoutParams(sw, card.Height) { LeftMargin = x + w * k, TopMargin = y });
                if (reduced)
                {
                    strip.Animate()!.Alpha(0).SetDuration(250).Start();
                    last = Math.Max(last, 250);
                    continue;
                }
                // 1: the cut. The strips part (each a little narrower) and jitter, as the blades catch.
                strip.ScaleX = 1;
                var jitter = Ui.Dp(this, rnd.Next(0, 4));
                strip.Animate()!.ScaleX(.88f).TranslationY(jitter).SetStartDelay(cardDelay).SetDuration(90).SetInterpolator(new DecelerateInterpolator()).Start();
                // 2: pulled in. Each strip at its own speed (85-115%), accelerating, a slight turn.
                var drop = mouth - y + Ui.Dp(this, 6);
                var ms = (long)(Math.Max(380, drop * 0.9) * (0.85 + rnd.NextDouble() * 0.3));
                var start = cardDelay + 90 + rnd.Next(0, 60);
                var pull = ObjectAnimator.OfFloat(strip, "translationY", jitter, drop)!;
                pull.SetDuration(ms);
                pull.StartDelay = start;
                pull.SetInterpolator(new AccelerateInterpolator(1.6f));
                var turn = ObjectAnimator.OfFloat(strip, "rotation", 0f, (k % 2 == 0 ? 1 : -1) * (1.5f + (float)rnd.NextDouble() * 2.5f))!;
                turn.SetDuration(ms);
                turn.StartDelay = start;
                pull.Start();
                turn.Start();
                last = Math.Max(last, start + ms);
            }
        }
        if (!reduced && visible.Count > 0)
        {
            // The mouth: a line in the text colour at the bottom row's edge, and the button shivering while it works.
            if (_mouth is not null)
            {
                _mouth.TranslationY = mouth - Ui.Dp(this, 1);
                _mouth.BringToFront();
                _mouth.Animate()!.Alpha(.9f).SetDuration(120).Start();
            }
            if (_shredButton is not null)
            {
                var shiver = ObjectAnimator.OfFloat(_shredButton, "translationX", 0, Ui.Dp(this, 1.5f), -Ui.Dp(this, 1.5f), Ui.Dp(this, 1), -Ui.Dp(this, 1), 0)!;
                shiver.SetDuration(160);
                shiver.RepeatCount = (int)Math.Max(1, last / 160);
                shiver.Start();
            }
        }
        _root.PostDelayed(() =>
        {
            _mouth?.Animate()!.Alpha(0).SetDuration(200).Start();
            _tabGrid.RemoveView(layer);
            foreach (var b in bitmaps) { try { b.Recycle(); } catch { } }
            done();
        }, (visible.Count == 0 ? 0 : last) + 40);
    }
}
