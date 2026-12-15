using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Vireo.Controls;
using Vireo.Services;

namespace Vireo;

// Extensions: the engine runs them, Vireo draws their buttons and popups.
public partial class MainWindow
{
    private ExtensionManager? _extensions;
    private Popup? _extensionPopup;
    private List<ExtensionInfo> _extensionList = [];

    internal ExtensionManager Extensions => _extensions ??= new ExtensionManager(_dataFolder);
    internal IReadOnlyList<ExtensionInfo> InstalledExtensions => _extensionList;
    /// <summary>The profile of the first tab whose engine is still there (one going away while its engine restarts is skipped).</summary>
    internal CoreWebView2Profile? CurrentProfile
    {
        get
        {
            foreach (var t in _tabs)
            {
                try { if (t.View?.CoreWebView2?.Profile is { } p) return p; }
                catch (InvalidOperationException) { /* its engine has gone (it is being made again) */ }
            }
            return null;
        }
    }
    private string? _extensionPopupId;
    private List<ExtensionInfo> _extensionButtons = [];
    internal int ExtensionStripCount => _extensionButtons.Count;
    internal ExtensionInfo? ExtensionStripFirst => _extensionButtons.FirstOrDefault();
    internal bool ExtensionsAvailable => !_private && CurrentProfile is not null;

    /// <summary>
    /// The Extensions panel: how to add one (from a folder, or a downloaded .zip or .crx), what an install said, and every
    /// installed extension with its switch, Options and Remove. Drawn by the interface (Shell/panel.js).
    /// </summary>
    internal void ShowExtensions()
    {
        _extensionsSaid = "";
        OpenPanel("Extensions", ExtensionsPanelBody);
        _ = RefillExtensionsPanelAsync();
    }

    /// <summary>What the last install said (shown in red under the buttons until the panel opens again).</summary>
    private string _extensionsSaid = "";

    private async Task RefillExtensionsPanelAsync()
    {
        await RefreshExtensionsAsync();
        RefreshPanel("Extensions");
    }

    private const string ChromeStore = "https://chromewebstore.google.com/category/extensions";
    private const string EdgeStore = "https://microsoftedge.microsoft.com/addons/Microsoft-Edge-Extensions-Home";

    /// <summary>
    /// The panel (his pick from the prototype, 2026-12-14): the stores first ("Get extensions", or a welcome when there are
    /// none yet), then what is added, one quiet row each (picture, name, where it is from or Turned off; pin to the toolbar,
    /// its switch, and a menu with Options, Remove and a waiting update), then "More ways to add" folded away: a folder, a
    /// file, and Developer mode (ids, Reload and the folder on each row).
    /// </summary>
    private IEnumerable<UiNode?> ExtensionsPanelBody(Ui ui)
    {
        async void Install(Func<Task<string>> install)
        {
            try { _extensionsSaid = await install(); await RefillExtensionsPanelAsync(); }
            catch (Exception e) { App.Log("extensions panel", e); }
        }
        async void Act(Func<Task> what)
        {
            try { await what(); await RefillExtensionsPanelAsync(); }
            catch (Exception e) { App.Log("extensions panel", e); }
        }
        void OpenStore(string url) { CloseDrawer(); _ = OpenTabAsync(url); }

        if (!ExtensionsAvailable)
        {
            yield return ui.List(ui.Empty(0xEA86, "Not in a private window", "Extensions only run in normal windows.")).Padding(10, 4, 10, 20);
            yield break;
        }
        var list = InstalledExtensions;
        if (list.Count == 0)
        {
            // None yet: what extensions are for, the two stores, and that an ad blocker is not needed.
            yield return ui.Stack(
                ui.Icon(0xEA86, 40, "Text3").Margin(0, 0, 0, 10),
                ui.Text("Add what you are missing", 16, 600),
                ui.Text("Dark pages, password managers, translators: Chrome extensions work in Vireo.", 13, color: "Text2", lineHeight: 19).With("maxw", 300).With("class", "center").Margin(0, 6, 0, 0),
                ui.Button("Open the Chrome Web Store", () => OpenStore(ChromeStore), "primary").Margin(0, 14, 0, 0),
                ui.Button("Open Edge Add-ons", () => OpenStore(EdgeStore), "ghost").Margin(0, 4, 0, 0),
                ui.Frame(ui.Across(ui.Icon(0xEA18, 16, "Accent"),
                        ui.Text("Vireo already blocks ads and trackers on its own, so you do not need an ad blocker.", 12, color: "Text2", lineHeight: 17).Margin(10, 0, 0, 0)).With("align", "center"),
                    radius: 10, fill: "Surface2").Padding(12, 10, 12, 10).Margin(0, 16, 0, 0)).With("align", "center").Padding(24, 24, 24, 8);
        }
        else
        {
            yield return ui.Frame(ui.Stack(
                    ui.Text("Get extensions", 14, 600),
                    ui.Text("Chrome extensions work in Vireo. Pick one in a store and press Add to Vireo.", 12, color: "Text2", lineHeight: 17).Margin(0, 2, 0, 0),
                    ui.Across(ui.Button("Chrome Web Store", () => OpenStore(ChromeStore), "primary"),
                        ui.Button("Edge Add-ons", () => OpenStore(EdgeStore)).Margin(8, 0, 0, 0)).With("wrap", true).Margin(0, 12, 0, 0)),
                radius: 12, fill: "AccentSoft").Padding(14, 14, 14, 14).Margin(16, 4, 16, 12);
            var waitingCount = list.Count(e => _storeUpdateWaiting.ContainsKey(e.Id));
            yield return ui.Across(ui.Text($"Added ({list.Count})", 12, 600, "Text2"),
                    ui.Text(waitingCount > 0 ? (waitingCount == 1 ? "1 update waits for you" : $"{waitingCount} updates wait for you") : "Kept up to date", 12, color: "Text3"))
                .With("justify", "space-between").With("align", "baseline").Padding(20, 6, 20, 4);
        }
        if (_extensionsSaid.Length > 0) yield return ui.Text(_extensionsSaid, 12, color: "Danger").Margin(20, 0, 20, 8);

        var dev = _settings.ExtensionsDeveloper;
        var rows = new List<UiNode>();
        foreach (var ext in list)
        {
            var name = ext.Manifest.Name;
            var id = ext.Id;
            var url = ExtensionIconUrl(ext);
            var picture = url is not null ? ui.Image(url, 28, 7) : ui.LetterTile(name.Length > 0 ? name[..1] : "?", Math.Abs(name.GetHashCode()) % 360, 28);
            var store = Extensions.StoreOf(id);
            var waiting = _storeUpdateWaiting.TryGetValue(id, out var w) ? w : null;
            var where = !ext.Enabled ? "Turned off"
                : waiting is not null ? $"Version {waiting} asks for more"
                : store == Services.ExtensionStore.Edge ? "Edge Add-ons" : store is not null ? "Chrome Web Store" : "Added from your computer";
            if (ext.Manifest.Version.Length > 0) where += $" \u00b7 {ext.Manifest.Version}";
            if (dev) where += $" \u00b7 {id}";
            var pinned = !_settings.ExtensionsUnpinned.Contains(id);
            var hasButton = ext.PopupUrl is not null || ext.OptionsUrl is not null;
            var menu = new List<(string Label, Action Do)>();
            if (ext.OptionsUrl is { } options) menu.Add(("Options", () => { CloseDrawer(); _ = OpenTabAsync(options); }));
            if (waiting is not null && store is { } fromStore) menu.Add(($"Review version {waiting}", () => _ = AddFromStoreAsync(fromStore, id)));
            if (dev) menu.Add(("Show its folder", () => { try { if (Directory.Exists(ext.Folder)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", ext.Folder) { UseShellExecute = true }); } catch { } }));
            menu.Add(("Remove", () => Act(() => CurrentProfile is { } p ? Extensions.RemoveAsync(p, id) : Task.CompletedTask)));
            rows.Add(ui.Columns("auto minmax(0, 1fr) auto",
                picture.Margin(0, 0, 12, 0),
                ui.Stack(
                    ui.Text(name, 13, 500, ext.Enabled ? null : "Text3", wrap: false, trim: true),
                    ui.Text(where, 12, color: waiting is not null ? "Text2" : "Text3", wrap: false, trim: true)).With("hover", ext.Manifest.Description.Length > 0 ? ext.Manifest.Description : null),
                ui.Across(
                    dev ? ui.IconButton(0xE72C, () => Act(async () =>
                    {
                        if (CurrentProfile is not { } p) return;
                        await Extensions.SetEnabledAsync(p, id, false);
                        await Extensions.SetEnabledAsync(p, id, true);
                        _extensionsSaid = "";
                    }), $"Reload {name}", 32, 16) : null,
                    hasButton && ext.Enabled ? ui.IconButton(pinned ? 0xE718 : 0xE77A, () =>
                    {
                        if (pinned) _settings.ExtensionsUnpinned.Add(id); else _settings.ExtensionsUnpinned.Remove(id);
                        _settings.Commit();
                        foreach (var win in s_windows) if (!win.IsApp) _ = win.RefreshExtensionsAsync();
                        RefreshPanel("Extensions");
                    }, pinned ? "Unpin from the toolbar" : "Pin to the toolbar", 32, 16) : null,
                    ui.IconMenu(0xE712, menu, $"More for {name}"),
                    ui.Switch(ext.Enabled, on => Act(async () =>
                    {
                        if (CurrentProfile is not { } p) return;
                        await Extensions.SetEnabledAsync(p, id, on);
                    }), name).Margin(4, 0, 0, 0)).With("align", "center")).With("align", "center").Padding(10, 8, 8, 8));
        }
        if (rows.Count > 0) yield return ui.List(rows).Padding(10, 0, 10, 0);

        // More ways to add, folded away: they are for people making extensions.
        UiNode Way(string title, string hint, string button, Action click) =>
            ui.Columns("minmax(0, 1fr) auto", ui.Stack(ui.Text(title, 13, 500), ui.Text(hint, 12, color: "Text3")), ui.Button(button, click))
                .With("align", "center").Padding(4, 8, 4, 8);
        yield return ui.Fold(0, "More ways to add (for developers)", "Fewer ways",
            Way("From a folder", "An unpacked extension you are making", "Choose folder", () => Install(InstallExtensionFolderAsync)),
            Way("From a file", "A .crx or .zip you downloaded", "Choose file", () => Install(InstallExtensionFileAsync)),
            ui.Columns("minmax(0, 1fr) auto", ui.Stack(ui.Text("Developer mode", 13, 500), ui.Text("Shows ids, Reload and the folder on each row", 12, color: "Text3")),
                ui.Switch(dev, on => { _settings.ExtensionsDeveloper = on; _settings.Commit(); RefreshPanel("Extensions"); }, "Developer mode")).With("align", "center").Padding(4, 8, 4, 8))
            .Margin(20, 14, 20, 16);
    }

    /// <summary>Reads what is installed and redraws the buttons next to the address bar.</summary>
    internal async Task RefreshExtensionsAsync()
    {
        if (!ExtensionsAvailable) _extensionList = [];
        else
        {
            try { _extensionList = await Extensions.ListAsync(CurrentProfile!); }
            catch { _extensionList = []; }
        }
        _extensionButtons = _extensionList.Where(e => e.Enabled && (e.PopupUrl is not null || e.OptionsUrl is not null) && !_settings.ExtensionsUnpinned.Contains(e.Id)).ToList();
        Shell.Post("extensions", new
        {
            items = _extensionButtons.Select(info => new
            {
                id = info.Id, title = info.Manifest.Name, icon = ExtensionIconUrl(info),
                letter = info.Manifest.Name.Length > 0 ? info.Manifest.Name[..1].ToUpperInvariant() : "?",
                hue = Math.Abs(info.Manifest.Name.GetHashCode()) % 360,
            }).ToArray(),
        });
    }

    /// <summary>The extension's own picture as a data address (none: the interface draws its first letter on a tile).</summary>
    private static string? ExtensionIconUrl(ExtensionInfo info)
    {
        try
        {
            if (info.IconFile is not { } file || !File.Exists(file)) return null;
            var mime = Path.GetExtension(file).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".ico" => "image/x-icon",
                _ => null, // an SVG is not shown (it could carry script into the interface)
            };
            if (mime is null || new FileInfo(file).Length > 512 * 1024) return null;
            return $"data:{mime};base64,{Convert.ToBase64String(File.ReadAllBytes(file))}";
        }
        catch { return null; }
    }

    /// <summary>The interface's extension buttons: a click opens the popup under it.</summary>
    private void OnShellExtension(string action, string id, System.Text.Json.JsonElement m)
    {
        if (_extensionButtons.FirstOrDefault(e => e.Id == id) is not { } info) return;
        if (action == "open") _ = OpenExtensionAsync(info, Num(m, "x") + Num(m, "w"), Num(m, "y"));
    }

    /// <summary>The popup of an extension, under the right end of its button (for the self-test: the first button's place).</summary>
    internal Task OpenExtensionAsync(ExtensionInfo info) => OpenExtensionAsync(info, Shell.Layout.Bar.Width / Scale - 60, Shell.Layout.Bar.Height / Scale);

    /// <summary>The extension's own picture, or its first letter on a coloured tile.</summary>
    internal static UIElement ExtensionIcon(ExtensionInfo info, double size)
    {
        try
        {
            if (info.IconFile is { } file && File.Exists(file) && !file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri(file);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = (int)(size * 2);
                image.EndInit();
                image.Freeze();
                return new Image { Source = image, Width = size, Height = size, Stretch = Stretch.Uniform };
            }
        }
        catch { /* a broken picture: use the letter */ }
        var hue = Math.Abs(info.Manifest.Name.GetHashCode()) % 360;
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 4), Background = new SolidColorBrush(Hsl(hue, 0.45, 0.42)),
            Child = new TextBlock { Text = info.Manifest.Name[..1].ToUpperInvariant(), Foreground = Brushes.White, FontSize = size * 0.55, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
    }

    private static Color Hsl(double h, double s, double l)
    {
        double C(double n) { var k = (n + h / 30) % 12; var a = s * Math.Min(l, 1 - l); return l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)); }
        return Color.FromRgb((byte)(C(0) * 255), (byte)(C(8) * 255), (byte)(C(4) * 255));
    }

    /// <summary>A click on an extension's button: its popup (a small page of its own) opens under it.</summary>
    internal async Task OpenExtensionAsync(ExtensionInfo info, double right, double bottom)
    {
        // The same button again closes its popup.
        if (_extensionPopup is not null && _extensionPopupId == info.Id) { CloseExtensionPopup(); return; }
        CloseExtensionPopup();
        _extensionPopupId = info.Id;
        var origin = ScreenRectOf(new Host.Win32.RECT(0, 0, 0, 0));
        var url = info.PopupUrl ?? info.OptionsUrl;
        if (url is null || _env is null) return;

        var view = new WebView2 { Width = 360, Height = 300, DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 22, 29, 28) };
        var card = new Border
        {
            Background = UiKit.Brush("Surface1"), BorderBrush = UiKit.Brush("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Child = new Border { CornerRadius = new CornerRadius(9), ClipToBounds = true, Child = view }, Margin = new Thickness(0, 6, 0, 18),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
        };
        var popup = new Popup { AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.None, Placement = PlacementMode.Absolute, HorizontalOffset = origin.X + right - 360, VerticalOffset = origin.Y + bottom, Child = card };
        _extensionPopup = popup;
        Native.KeepWithWindow(popup, Handle);
        popup.IsOpen = true;
        try
        {
            await view.EnsureCoreWebView2Async(_env);
            TellVisibilityWhenAnswering(view);
            var core = view.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.NewWindowRequested += (_, e) => { e.Handled = true; _ = Dispatcher.InvokeAsync(() => OpenTabAsync(e.Uri)); CloseExtensionPopup(); };
            core.WindowCloseRequested += (_, _) => CloseExtensionPopup();
            core.NavigationCompleted += async (_, _) =>
            {
                // fit the popup to what it shows, as other browsers do
                try
                {
                    var json = await EvaluateQuietlyAsync(core, "JSON.stringify([Math.ceil(Math.max(document.documentElement.scrollWidth, document.body ? document.body.scrollWidth : 0)), Math.ceil(Math.max(document.documentElement.scrollHeight, document.body ? document.body.scrollHeight : 0))])");
                    var sizes = System.Text.Json.JsonSerializer.Deserialize<int[]>(System.Text.Json.JsonSerializer.Deserialize<string>(json)!);
                    if (sizes is { Length: 2 } && popup.IsOpen)
                    {
                        view.Width = Math.Clamp(sizes[0], 280, 800);
                        view.Height = Math.Clamp(sizes[1], 120, 600);
                    }
                }
                catch { /* keep the default size */ }
            };
            core.Navigate(url);
        }
        catch { CloseExtensionPopup(); }
    }

    internal void CloseExtensionPopup()
    {
        if (_extensionPopup is null) return;
        var popup = _extensionPopup;
        _extensionPopup = null;
        _extensionPopupId = null;
        popup.IsOpen = false;
        if (popup.Child is Border { Child: Border { Child: WebView2 view } }) { try { view.Dispose(); } catch { /* gone */ } }
    }

    private static bool IsWithin(DependencyObject? node, UIElement? ancestor)
    {
        for (var d = node; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d == ancestor) return true;
        return false;
    }

    internal WebView2? ExtensionPopupView => _extensionPopup?.Child is Border { Child: Border { Child: WebView2 view } } ? view : null;

    // ---- Install from a person's files ----

    internal async Task<string> InstallExtensionFolderAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the extension's folder (the one with manifest.json)" };
        if (dialog.ShowDialog(DialogOwner) != true) return "";
        return await InstallExtensionAsync(() => Extensions.InstallFolderAsync(CurrentProfile!, dialog.FolderName));
    }

    internal async Task<string> InstallExtensionFileAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose an extension file", Filter = "Extension files (*.zip;*.crx)|*.zip;*.crx" };
        if (dialog.ShowDialog(DialogOwner) != true) return "";
        return await InstallExtensionAsync(() => Extensions.InstallFileAsync(CurrentProfile!, dialog.FileName));
    }

    internal async Task<string> InstallExtensionAsync(Func<Task<ExtensionInfo>> install)
    {
        if (!ExtensionsAvailable) return "Extensions are not available in a private window.";
        try
        {
            var info = await install();
            await RefreshExtensionsAsync();
            ShowToast("Extension added", info.Manifest.Name, null);
            return "";
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Runtime.InteropServices.COMException or ArgumentException or UnauthorizedAccessException)
        {
            return e is InvalidDataException ? e.Message : $"The browser engine could not load that extension. {e.Message} ({e.GetType().Name} 0x{e.HResult:X8})";
        }
    }
}
