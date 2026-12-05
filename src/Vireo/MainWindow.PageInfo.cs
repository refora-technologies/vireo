using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Microsoft.Web.WebView2.Core;
using Vireo.Blocking;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The page card (the Classic layout's "page info"): a click on the shield in the address field shows the site, whether
/// the connection is secure, blocking with this page's count, its pop-ups, what it may use (camera, microphone, location,
/// notifications, remembered per site), its cookies with Clear, and the way to the blocking details and every setting.
/// </summary>
public partial class MainWindow
{
    private Popup? _pageInfo;

    internal bool PageInfoShowing => _pageInfo?.IsOpen == true;
    internal bool PageInfoOpen => PageInfoShowing;
    internal void ClosePageInfo() { if (_pageInfo is { } p) p.IsOpen = false; }

    private void OnShield(object sender, RoutedEventArgs e)
    {
        if (_pageInfo is { IsOpen: true }) { _pageInfo.IsOpen = false; return; }
        if (Environment.TickCount64 - _pageInfoClosedAt < 300) return; // the click that closed it, not a new one
        ShowPageInfo();
    }

    private long _pageInfoClosedAt;

    internal void ShowPageInfo()
    {
        if (Active is not { } tab || tab.IsStartPage || !tab.Url.StartsWith("http", StringComparison.Ordinal)) { ShowShield(); return; }
        var url = tab.Url;
        var host = HostOnly(url).Replace("www.", "");
        var site = FilterEngine.SiteOf(HostOnly(url));
        var secure = url.StartsWith("https://", StringComparison.Ordinal);
        var local = Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.EndsWith(".local", StringComparison.Ordinal));
        var prefs = SiteSettings.For(_settings, url);
        var origin = OriginOf(url);

        Popup popup = null!; // made below; the rows' clicks refresh it
        var stack = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };

        // The site and its connection.
        var head = new Grid { Margin = new Thickness(16, 10, 16, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = SiteIcons.For(url);
        head.Children.Add(new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Background = UiKit.Brush("Surface3"), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = icon is not null ? new Image { Source = icon, Width = 18, Height = 18 } : UiKit.Icon(0xE774, 16, "Text2"),
        });
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(words, 1);
        words.Children.Add(new TextBlock { Text = host, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var conn = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        var plain = !secure && !local;
        conn.Children.Add(UiKit.Icon(plain ? 0xE7BA : 0xE72E, 13, plain ? "Warn" : "Text2"));
        conn.Children.Add(new TextBlock { Text = secure ? "Connection is secure" : local ? "This computer or your network" : "Not secure: what you send here can be read on the way", FontSize = 12, Foreground = UiKit.Brush(plain ? "Warn" : "Text2"), Margin = new Thickness(6, 0, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 280 });
        words.Children.Add(conn);
        head.Children.Add(words);
        stack.Children.Add(head);
        stack.Children.Add(Rule());

        // What the page is using right now (microphone, camera, screen), with Stop.
        if (tab.Capturing != CaptureKind.None)
        {
            var stop = new Button { Style = (Style)Look("SecondaryButton"), Content = "Stop", Height = 32, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
            stop.Click += (_, _) => { StopCapture(tab); popup.IsOpen = false; };
            stack.Children.Add(CardRow(SoundRules.Using(tab.Capturing), "Now, on this page", "Accent", stop));
            stack.Children.Add(Rule());
        }

        // Blocking on this site, with this page's count.
        var allowed = IsAllowedSite(url);
        var on = _settings.BlockAds && !allowed;
        var count = on ? tab.Blocked : 0;
        stack.Children.Add(CardRow("Block ads and trackers",
            !_settings.BlockAds ? "Off everywhere (Settings)" : !on ? "Off on this site" : count > 0 ? $"{count:N0} blocked on this page" : "Nothing has tried yet",
            on && count > 0 ? "Accent" : "Text2",
            UiKit.Switch(on, v =>
            {
                if (!_settings.BlockAds) { _settings.BlockAds = true; }
                _settings.AdAllowSites.RemoveAll(d => d == site);
                if (!v) _settings.AdAllowSites.Add(site);
                _settings.Commit();
                tab.View?.CoreWebView2?.Reload();
                UpdateShield();
                Refresh();
            })));
        var popupsOn = prefs.Popups == true;
        stack.Children.Add(ChoiceRow("Pop-ups", popupsOn ? "Allowed on this site" : _settings.BlockPopups ? "Blocked" : "Allowed",
            [("Block (the usual)", !popupsOn, () => SetPrefs(p => p with { Popups = null })), ("Allow on this site", popupsOn, () => SetPrefs(p => p with { Popups = true }))]));
        // Sound: "Mute site", for every tab and app window of the site, remembered.
        stack.Children.Add(CardRow("Sound", prefs.Muted ? "Muted on this site" : tab.IsMuted ? "This tab is muted" : "Allowed", "Text2",
            UiKit.Switch(!prefs.Muted, v => { MuteSite(tab, !v); Refresh(); })));
        stack.Children.Add(Rule());

        // What the site may use, remembered for the site.
        foreach (var (label, kind) in new[] { ("Camera", CoreWebView2PermissionKind.Camera), ("Microphone", CoreWebView2PermissionKind.Microphone), ("Location", CoreWebView2PermissionKind.Geolocation), ("Notifications", CoreWebView2PermissionKind.Notifications) })
        {
            var now = PermissionOf(prefs, kind);
            if (now == SitePermission.Ask && EngineChoice(origin, kind) is { } remembered) now = remembered; // answered at the engine's prompt
            var k = kind;
            stack.Children.Add(ChoiceRow(label, now switch { SitePermission.Allow => "Allowed", SitePermission.Block => "Blocked", _ => kind == CoreWebView2PermissionKind.Notifications ? "Blocked" : "Ask" },
                [("Ask", now == SitePermission.Ask, () => SetPermission(k, SitePermission.Ask)), ("Allow", now == SitePermission.Allow, () => SetPermission(k, SitePermission.Allow)), ("Block", now == SitePermission.Block, () => SetPermission(k, SitePermission.Block))]));
        }
        // Reset: what this site was allowed or refused goes back to the usual (as Chrome's "Reset permissions").
        if (prefs.Camera != SitePermission.Ask || prefs.Microphone != SitePermission.Ask || prefs.Location != SitePermission.Ask || prefs.Notifications != SitePermission.Ask || prefs.Popups is not null
            || PermissionKinds.Any(k => EngineChoice(origin, k) is not null))
        {
            var reset = new Button { Style = (Style)Look("SecondaryButton"), Content = "Reset", Height = 32, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
            reset.Click += async (_, _) =>
            {
                foreach (var k in PermissionKinds) await SetEnginePermissionAsync(tab, origin, k, SitePermission.Ask);
                SetPrefs(p => p with { Camera = SitePermission.Ask, Microphone = SitePermission.Ask, Location = SitePermission.Ask, Notifications = SitePermission.Ask, Popups = null });
            };
            stack.Children.Add(CardRow("Reset permissions", "Back to asking, as on a first visit", "Text2", reset));
        }
        stack.Children.Add(Rule());

        // Cookies and site data, and the way to the rest.
        var clear = new Button { Style = (Style)Look("SecondaryButton"), Content = "Clear", Height = 32, Padding = new Thickness(14, 0, 14, 0), FontSize = 12 };
        clear.Click += async (_, _) =>
        {
            if (!Controls.AskDialog.Ask(DialogOwner, $"Clear data for {host}?", "Its cookies and what it stored on this computer go. You will be signed out of it.", "Clear")) return;
            await ClearSiteDataAsync(tab, url);
            ShowToast($"Data for {host} cleared", "The page loads again.");
        };
        stack.Children.Add(CardRow("Cookies and site data", "Clearing signs you out of this site", "Text2", clear));
        var more = new Button { Style = (Style)Look("MenuItem"), Margin = new Thickness(5, 2, 5, 0) };
        more.Content = new DockPanel { Children = { new TextBlock { Style = (Style)Look("MenuGlyph"), Text = "" }, new TextBlock { Text = "Blocking details and all site settings" } } };
        more.Click += (_, _) => { _pageInfo!.IsOpen = false; ShowShield(); };
        stack.Children.Add(more);

        var card = new Border
        {
            Width = 360, Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line2"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            // Room for the shadow all round (more below and to the right, where it falls): a popup cannot draw past its own edge.
            Margin = new Thickness(24, 24, 24, 48), Child = stack, RenderTransformOrigin = new Point(0, 0), Opacity = 0, RenderTransform = new ScaleTransform(0.96, 0.96),
            Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 10, Direction = 270, Opacity = 0.35, Color = Colors.Black },
        };
        TextElement.SetForeground(card, UiKit.Brush("Text"));
        TextElement.SetFontFamily(card, (FontFamily)Look("UiFont"));
        _pageInfo?.SetCurrentValue(Popup.IsOpenProperty, false);
        popup = new Popup { Placement = PlacementMode.Absolute, HorizontalOffset = CommandAnchorOnScreen().X - 24, VerticalOffset = CommandAnchorOnScreen().Y + 6 - 24, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = UiKit.Room(card) };
        popup.Closed += (_, _) => { _pageInfoClosedAt = Environment.TickCount64; if (_pageInfo == popup) _pageInfo = null; };
        _pageInfo = popup;
        // What the engine itself remembered (a camera prompt answered with Allow, say): read afresh, and the card follows.
        _ = ReadEnginePermissionsAsync(tab, origin, () => Refresh());
        Native.KeepWithWindow(popup, Handle);
        popup.IsOpen = true;
        // It grows out of the shield.
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        card.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, Motion.Ms(140)));
        var grow = new DoubleAnimation(1, Motion.Ms(220)) { EasingFunction = ease };
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ((ScaleTransform)card.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, grow);

        void Refresh() { if (_pageInfo == popup && popup.IsOpen) { popup.IsOpen = false; _pageInfoClosedAt = 0; ShowPageInfo(); } }
        void SetPrefs(Func<SitePrefs, SitePrefs> change) { SiteSettings.Change(_settings, url, change); _settings.Commit(); Refresh(); }
        async void SetPermission(CoreWebView2PermissionKind kind, SitePermission to)
        {
            await SetEnginePermissionAsync(tab, origin, kind, to); // the engine's own memory follows, so the two never disagree
            SetPrefsFor(kind, to);
        }
        void SetPrefsFor(CoreWebView2PermissionKind kind, SitePermission to) => SetPrefs(p => kind switch
        {
            CoreWebView2PermissionKind.Camera => p with { Camera = to },
            CoreWebView2PermissionKind.Microphone => p with { Microphone = to },
            CoreWebView2PermissionKind.Geolocation => p with { Location = to },
            _ => p with { Notifications = to },
        });
    }

    private static readonly CoreWebView2PermissionKind[] PermissionKinds =
        [CoreWebView2PermissionKind.Camera, CoreWebView2PermissionKind.Microphone, CoreWebView2PermissionKind.Geolocation, CoreWebView2PermissionKind.Notifications];

    /// <summary>What the engine remembered per site (origin, kind): an answer given at its own prompt.</summary>
    private static readonly Dictionary<(string Origin, CoreWebView2PermissionKind Kind), SitePermission> s_enginePermissions = [];

    private static string OriginOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}".ToLowerInvariant() : "";

    private static SitePermission? EngineChoice(string origin, CoreWebView2PermissionKind kind) =>
        s_enginePermissions.TryGetValue((origin, kind), out var p) ? p : null;

    /// <summary>Reads the engine's remembered answers for <paramref name="origin"/>; <paramref name="changed"/> runs if they differ from what was shown.</summary>
    private static async Task ReadEnginePermissionsAsync(BrowserTab tab, string origin, Action changed)
    {
        if (origin.Length == 0 || tab.View?.CoreWebView2 is not { } core) return;
        try
        {
            var all = await core.Profile.GetNonDefaultPermissionSettingsAsync();
            var fresh = new Dictionary<CoreWebView2PermissionKind, SitePermission>();
            foreach (var setting in all)
            {
                if (!string.Equals(setting.PermissionOrigin.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase) || !PermissionKinds.Contains(setting.PermissionKind)) continue;
                if (setting.PermissionState == CoreWebView2PermissionState.Allow) fresh[setting.PermissionKind] = SitePermission.Allow;
                else if (setting.PermissionState == CoreWebView2PermissionState.Deny) fresh[setting.PermissionKind] = SitePermission.Block;
            }
            var differs = false;
            foreach (var k in PermissionKinds)
            {
                var had = EngineChoice(origin, k);
                fresh.TryGetValue(k, out var now);
                var has = fresh.ContainsKey(k) ? now : (SitePermission?)null;
                if (had == has) continue;
                differs = true;
                if (has is { } v) s_enginePermissions[(origin, k)] = v; else s_enginePermissions.Remove((origin, k));
            }
            if (differs) changed();
        }
        catch { /* an older engine without this, or a page gone: the card shows Vireo's own choice */ }
    }

    /// <summary>Sets the engine's own memory for a site (Ask: forget, so it asks again).</summary>
    private static async Task SetEnginePermissionAsync(BrowserTab tab, string origin, CoreWebView2PermissionKind kind, SitePermission to)
    {
        if (to == SitePermission.Ask) s_enginePermissions.Remove((origin, kind)); else s_enginePermissions[(origin, kind)] = to;
        if (origin.Length == 0 || tab.View?.CoreWebView2 is not { } core) return;
        var state = to switch { SitePermission.Allow => CoreWebView2PermissionState.Allow, SitePermission.Block => CoreWebView2PermissionState.Deny, _ => CoreWebView2PermissionState.Default };
        try { await core.Profile.SetPermissionStateAsync(kind, origin, state); }
        catch { /* an older engine: Vireo's own choice still decides at the next request */ }
    }

    private static SitePermission PermissionOf(SitePrefs p, CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.Camera => p.Camera,
        CoreWebView2PermissionKind.Microphone => p.Microphone,
        CoreWebView2PermissionKind.Geolocation => p.Location,
        CoreWebView2PermissionKind.Notifications => p.Notifications,
        _ => SitePermission.Ask,
    };

    private static Border Rule() => new() { Height = 1, Background = UiKit.Brush("Line"), Margin = new Thickness(0, 6, 0, 6) };

    /// <summary>A label with a note under it and a control on the right.</summary>
    private static Grid CardRow(string label, string note, string noteBrush, FrameworkElement control)
    {
        var g = new Grid { Margin = new Thickness(16, 6, 14, 6), MinHeight = 40 };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        t.Children.Add(new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.Medium });
        t.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = UiKit.Brush(noteBrush), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        g.Children.Add(t);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    /// <summary>A label with its current choice on the right; a click shows the choices.</summary>
    private Button ChoiceRow(string label, string now, (string Text, bool Chosen, Action Pick)[] choices)
    {
        var b = new Button { Style = (Style)Look("MenuItem"), Margin = new Thickness(5, 0, 5, 0) };
        var dock = new DockPanel();
        var value = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(value, Dock.Right);
        value.Children.Add(new TextBlock { Text = now, FontSize = 12, Foreground = UiKit.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center });
        value.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)Look("Icons"), FontSize = 16, Foreground = UiKit.Brush("Text3"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) });
        dock.Children.Add(value);
        dock.Children.Add(new TextBlock { Text = label, FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0) });
        b.Content = dock;
        b.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = b, Placement = PlacementMode.Right };
            foreach (var (text, chosen, pick) in choices)
            {
                // The current choice wears a tick (the menu's own check mark is not drawn by Vireo's menu style); the others keep its
                // room, so the words line up.
                var head = new StackPanel { Orientation = Orientation.Horizontal };
                head.Children.Add(new TextBlock { Text = "", FontFamily = (FontFamily)Look("Icons"), FontSize = 14, Width = 22, VerticalAlignment = VerticalAlignment.Center, Opacity = chosen ? 1 : 0 });
                head.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal });
                var item = new MenuItem { Header = head, IsChecked = chosen };
                System.Windows.Automation.AutomationProperties.SetName(item, chosen ? text + " (current)" : text);
                item.Click += (_, _) => pick();
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        };
        return b;
    }

    /// <summary>A site's cookies and stored data (through the engine's own clearing for that origin), then the page again.</summary>
    private static async Task ClearSiteDataAsync(BrowserTab tab, string url)
    {
        if (tab.View?.CoreWebView2 is not { } core || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        try
        {
            foreach (var c in await core.CookieManager.GetCookiesAsync(url)) core.CookieManager.DeleteCookie(c);
            var origin = $"{u.Scheme}://{u.Authority}";
            await core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", System.Text.Json.JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
        }
        catch { /* a page that went away */ }
        core.Reload();
    }

    /// <summary>What a site asks to use: its remembered choice, else (notifications) no, else the engine asks.</summary>
    private void DecidePermission(BrowserTab tab, CoreWebView2 core, CoreWebView2PermissionRequestedEventArgs e)
    {
        var choice = PermissionOf(SiteSettings.For(_settings, e.Uri.Length > 0 ? e.Uri : core.Source), e.PermissionKind);
        // A call (camera or microphone not refused): "Save memory in mini mode" never puts this tab to sleep.
        if (choice != SitePermission.Block && e.PermissionKind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone) tab.InCall = true;
        if (choice == SitePermission.Allow) { e.State = CoreWebView2PermissionState.Allow; return; }
        if (choice == SitePermission.Block || e.PermissionKind == CoreWebView2PermissionKind.Notifications)
        {
            e.State = CoreWebView2PermissionState.Deny;
            if (e.PermissionKind == CoreWebView2PermissionKind.Notifications) tab.NotificationsRefused++;
        }
    }

    /// <summary>Pop-ups a person allowed for a site open there (the rest follow the setting).</summary>
    private bool BlockPopupsOn(string pageUrl) => _settings.BlockPopups && SiteSettings.For(_settings, pageUrl).Popups != true;
}
