using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Web.WebView2.Core;
using Vireo.Controls;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// Shred, in All tabs (as on the phone's tab screen): all tabs (every tab closes, every site's cookies, storage and cache
/// go, and one new tab is left) or only the site of the tab you are on. History, bookmarks and downloads stay. The cards go
/// with the animation picked in Settings (Bubble unless changed), then the cards left close up the gaps. Not in private
/// windows: nothing is kept there anyway.
/// </summary>
public partial class MainWindow
{
    /// <summary>The shredder: a page going in at the top, the slot, the strips coming out.</summary>
    private const string ShredGlyph = "M240-520v-360h330l150 150v210h-80v-170H540v-110H320v280h-80Z M120-480h720v80H120v-80Z M260-360h60v240h-60v-240Zm150 0h60v300h-60v-300Zm150 0h60v220h-60v-220Zm150 0h60v280h-60v-280Z";
    private Button? _shredButton;
    private ScrollViewer? _overviewScroll;
    private bool _shredding;

    /// <summary>Self-tests: how many frames the last shred drew, its longest wait between two frames, and its speed.</summary>
    internal int ShredFrames { get; private set; }
    internal double ShredWorstGapMs { get; private set; }
    internal double ShredSpeed { get; set; } = 1;
    internal Task? ShredFinished { get; private set; }

    // Self-test hooks for the real-key step.
    internal bool FindShowing => _findPopup?.IsOpen == true;
    internal bool AddressFocused => Address.IsKeyboardFocused;
    internal void FocusAddressForTest() { Address.Focus(); Keyboard.Focus(Address); }
    internal void CloseDrawerForTest() => CloseDrawer();
    internal void CloseFindForTest() => CloseFind();

    private Button ShredButton()
    {
        var glyph = new Path { Data = Geometry.Parse(ShredGlyph), Fill = UiKit.Brush("Text"), Stretch = Stretch.Uniform, Width = 18, Height = 18 };
        var b = new Button { Style = (Style)Look("IconButton"), Content = glyph, Width = 48, Height = 40, ToolTip = "Shred: close tabs and delete their sites' data" };
        System.Windows.Automation.AutomationProperties.SetName(b, "Shred");
        b.Click += (_, _) => AskShred();
        _shredButton = b;
        return b;
    }

    private static bool SameSite(BrowserTab t, string site)
    {
        var host = HostOf(t.Url);
        return host.Length > 0 && (host.Equals(site, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + site, StringComparison.OrdinalIgnoreCase) || site.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));
    }

    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.Host : "";

    private string? ShredSite()
    {
        var host = Active is { } a ? HostOf(a.Url) : "";
        if (host.Length == 0 || host == StartHost) host = _tabs.Select(t => HostOf(t.Url)).FirstOrDefault(h => h.Length > 0 && h != StartHost) ?? "";
        if (host.Length == 0) return null;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    private void AskShred()
    {
        if (_shredding || _private) return;
        var site = ShredSite();
        var sites = _tabs.Select(t => HostOf(t.Url)).Where(h => h.Length > 0 && h != StartHost).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var answer = ShredDialog.Ask(this, _tabs.Count, sites, site, site is null ? 0 : _tabs.Count(t => SameSite(t, site)), _settings, () => _settings.Commit());
        if (answer is { } all) _ = ShredAsync(all, all ? null : site);
    }

    /// <summary>
    /// Shreds: the cards first (what you see), then the data and the tabs, then the grid closes up while the last bits
    /// finish. <paramref name="motion"/> overrides the setting (self-tests).
    /// </summary>
    internal async Task ShredAsync(bool all, string? site, string? motion = null)
    {
        if (_shredding || _private || _overviewRoot is not { } root || _overviewGrid is null) return;
        var doomed = _tabs.Where(t => all || site is not null && SameSite(t, site)).ToList();
        if (doomed.Count == 0) return;
        _shredding = true;
        var finished = new TaskCompletionSource();
        ShredFinished = finished.Task;
        try
        {
            root.UpdateLayout();
            var top = _overviewScroll is { } sc ? sc.TransformToAncestor(root).Transform(new Point(0, 0)).Y : 64;
            var bottom = _overviewScroll is { } sv ? top + sv.ActualHeight : root.ActualHeight;
            var cards = new List<ShredCard>();
            var dpi = VisualTreeHelper.GetDpi(this);
            foreach (var tab in doomed)
            {
                if (!_overviewCards.TryGetValue(tab, out var el) || el.ActualWidth < 1) continue;
                var at = el.TransformToAncestor(root).Transform(new Point(0, 0));
                if (at.Y + el.ActualHeight < top || at.Y > bottom) continue;
                el.BeginAnimation(UIElement.OpacityProperty, null);
                el.Opacity = 1;
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(el.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                var holder = new DrawingVisual();
                using (var dc = holder.RenderOpen()) dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                rtb.Render(holder);
                rtb.Freeze();
                cards.Add(ShredCard.From(rtb, at.X, at.Y, el.ActualWidth, el.ActualHeight));
            }
            foreach (var tab in doomed)
                if (_overviewCards.TryGetValue(tab, out var el))
                {
                    el.Opacity = 0;
                    if (el.ToolTip is System.Windows.Controls.ToolTip { IsOpen: true } tip) tip.IsOpen = false;
                    el.ToolTip = null; // a card's name must not hang in the air while it is shredded
                }

            var button = _shredButton is { ActualWidth: > 0 } b ? b.TransformToAncestor(root).Transform(new Point(b.ActualWidth / 2, b.ActualHeight / 2)) : new Point(48, 32);
            var scene = new ShredScene { Cards = cards, Width = root.ActualWidth, Top = top, Bottom = bottom, Button = button, Light = App.LightLook, Bg = ((SolidColorBrush)UiKit.Brush("Bg")).Color };
            ShredPlay play;
            try { play = Motion.Reduced || cards.Count == 0 ? new ShredFade(scene) : ShredMotion.Make(motion ?? _settings.ShredMotion, scene); }
            catch { play = new ShredFade(scene); }

            var t = 0.0;
            var clip = new RectangleGeometry(new Rect(0, top, scene.Width, Math.Max(0, bottom - top)));
            clip.Freeze();
            var stage = new Grid { IsHitTestVisible = false };
            Grid.SetRowSpan(stage, Math.Max(1, root.RowDefinitions.Count));
            var layers = new List<UIElement> { new ShredLayer(dc => { dc.PushClip(clip); play.Scene(dc, t); dc.Pop(); }) };
            ShredLayer? goo = null;
            Border? gooHost = null;
            if (play.Liquid)
            {
                // Blurred, then cut back to a hard edge: shapes that come close join with a neck, as water does.
                goo = new ShredLayer(dc => { dc.PushClip(clip); play.Goo(dc, t); dc.Pop(); }) { Effect = new BlurEffect { Radius = 14, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } };
                gooHost = new Border { Child = goo, Effect = GooEffect.TryCreate() };
                layers.Add(gooHost);
            }
            layers.Add(new ShredLayer(dc => play.Over(dc, t)));
            foreach (var l in layers) stage.Children.Add(l);
            root.Children.Add(stage);

            var clock = Stopwatch.StartNew();
            var lastFrame = 0.0;
            ShredFrames = 0;
            ShredWorstGapMs = 0;
            EventHandler? tick = null;
            tick = (_, _) =>
            {
                var now = clock.Elapsed.TotalMilliseconds;
                if (ShredFrames > 0) ShredWorstGapMs = Math.Max(ShredWorstGapMs, now - lastFrame);
                lastFrame = now;
                ShredFrames++;
                t = now * ShredSpeed;
                foreach (var l in layers) (l is Border bd ? bd.Child : l)?.InvalidateVisual();
                if (gooHost is not null) gooHost.Opacity = play.GooAlpha(t);
                Chew(play.Chew(t), t);
                if (t >= play.Tail)
                {
                    CompositionTarget.Rendering -= tick;
                    root.Children.Remove(stage);
                    Chew(0, 0);
                    finished.TrySetResult();
                }
            };
            CompositionTarget.Rendering += tick;
            // The tabs close and the grid closes up once the last bits have gone: that work never lands mid-animation.
            await finished.Task;

            await ShredDataAsync(all, site, doomed);
            BrowserTab? fresh = null;
            if (all || doomed.Count == _tabs.Count) fresh = await OpenTabAsync(null);
            foreach (var tab in doomed) await CloseTabAsync(tab, remember: false);
            if (Active?.View is { } v) v.Visibility = Visibility.Collapsed; // still under All tabs
            CloseUpGrid(doomed, fresh);
            var n = doomed.Count;
            ShowToast(all ? "Shredded" : $"{site} shredded", all ? $"All {n} {(n == 1 ? "tab" : "tabs")} · a fresh start" : $"{n} {(n == 1 ? "tab" : "tabs")} closed");
        }
        catch (Exception e) { App.Log("shredding", e); finished.TrySetResult(); }
        finally { _shredding = false; }
    }

    /// <summary>
    /// What the sites kept: all of it (cookies, storage, cache), or one site's (its cookies and stored data, for http and
    /// https, with and without www.).
    /// </summary>
    private async Task ShredDataAsync(bool all, string? site, List<BrowserTab> doomed)
    {
        var core = _tabs.Select(t => t.View?.CoreWebView2).FirstOrDefault(c => c is not null);
        if (core is null) return;
        try
        {
            if (all) { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllSite | CoreWebView2BrowsingDataKinds.DiskCache); return; }
            if (site is null) return;
            foreach (var c in await core.CookieManager.GetCookiesAsync(""))
            {
                var domain = c.Domain.TrimStart('.');
                if (domain.Equals(site, StringComparison.OrdinalIgnoreCase) || domain.EndsWith("." + site, StringComparison.OrdinalIgnoreCase)) core.CookieManager.DeleteCookie(c);
            }
            var hosts = doomed.Select(t => HostOf(t.Url)).Append(site).Append("www." + site).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var host in hosts)
                foreach (var scheme in new[] { "https", "http" })
                    await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", System.Text.Json.JsonSerializer.Serialize(new { origin = $"{scheme}://{host}", storageTypes = "all" }));
        }
        catch (Exception e) { App.Log("shredding site data", e); }
    }

    /// <summary>The cards left glide into their new places; a new tab's card rises in where the first one was.</summary>
    private void CloseUpGrid(List<BrowserTab> doomed, BrowserTab? fresh)
    {
        if (_overviewRoot is not { } root || _overviewGrid is not { } grid) return;
        var before = _overviewCards.Where(c => !doomed.Contains(c.Key)).ToDictionary(c => c.Key, c => c.Value.TransformToAncestor(root).Transform(new Point(0, 0)));
        foreach (var tab in doomed)
        {
            if (_overviewCards.Remove(tab, out var el)) grid.Children.Remove(el);
            _overviewPictures.Remove(tab);
        }
        if (fresh is not null && !_overviewCards.ContainsKey(fresh))
        {
            var card = OverviewCard(fresh, OverviewCardWidth, OverviewGap);
            _overviewCards[fresh] = card;
            grid.Children.Insert(Math.Max(0, grid.Children.Count - 1), card);
            card.Opacity = 0;
            card.RenderTransformOrigin = new Point(.5, .5);
            card.RenderTransform = new ScaleTransform(.92, .92);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(260)));
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, Motion.Ms(360)) { EasingFunction = ease });
            ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, Motion.Ms(360)) { EasingFunction = ease });
        }
        root.UpdateLayout();
        foreach (var (tab, was) in before)
        {
            if (!_overviewCards.TryGetValue(tab, out var el)) continue;
            var now = el.TransformToAncestor(root).Transform(new Point(0, 0));
            if (Math.Abs(now.X - was.X) < .5 && Math.Abs(now.Y - was.Y) < .5) continue;
            var move = new TranslateTransform(was.X - now.X, was.Y - now.Y);
            el.RenderTransform = move;
            var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
            move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Motion.Ms(420)) { EasingFunction = ease });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Motion.Ms(420)) { EasingFunction = ease });
        }
        UpdateOverviewCount();
    }

    /// <summary>The shred button chewing (Into the button): a red disc behind it, and a wobble.</summary>
    private void Chew(double amount, double t)
    {
        if (_shredButton is null) return;
        if (amount <= .01)
        {
            if (_shredButton.Tag is not "chewing") return;
            _shredButton.Tag = null;
            _shredButton.Background = Brushes.Transparent;
            _shredButton.RenderTransform = Transform.Identity;
            return;
        }
        _shredButton.Tag = "chewing";
        _shredButton.Background = new SolidColorBrush(Color.FromArgb((byte)(Math.Min(1, amount) * 230), ShredPlay.Red.R, ShredPlay.Red.G, ShredPlay.Red.B));
        _shredButton.RenderTransformOrigin = new Point(.5, .5);
        _shredButton.RenderTransform = new RotateTransform(amount * 7 * Math.Sin(t * .06));
    }
}
