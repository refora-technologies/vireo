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

        yield return ui.Text("Open an extension's page in the Chrome Web Store or Edge Add-ons and press Add to Vireo in the address box. Or add one from a folder, or a .zip or .crx file.", 12, color: "Text3", lineHeight: 17).Margin(20, 0, 20, 0);
        yield return ui.Across(
            ui.Button("Load unpacked", () => Install(InstallExtensionFolderAsync), "primary").Margin(0, 0, 8, 6),
            ui.Button("Install from a file", () => Install(InstallExtensionFileAsync)).Margin(0, 0, 8, 6)).With("wrap", true).Margin(20, 10, 20, 10);
        if (_extensionsSaid.Length > 0) yield return ui.Text(_extensionsSaid, 12, color: "Danger").Margin(20, 0, 20, 8);

        var rows = new List<UiNode>();
        if (!ExtensionsAvailable) rows.Add(ui.Empty(0xEA86, "Not in a private window", "Extensions only run in normal windows."));
        else if (InstalledExtensions.Count == 0) rows.Add(ui.Empty(0xEA86, "No extensions yet", "Load one to see its button next to the address bar."));
        else
            foreach (var ext in InstalledExtensions)
            {
                if (rows.Count > 0) rows.Add(ui.Rule());
                // Its picture (36), its name (13.5 semibold), version (11 mono), what it does (12/17, at most 3 lines), Options
                // and Remove under them; its switch on the right. 14 above, 12 below, 10 at the sides.
                var name = ext.Manifest.Name;
                var url = ExtensionIconUrl(ext);
                var picture = url is not null ? ui.Image(url, 36) : ui.LetterTile(name.Length > 0 ? name[..1] : "?", Math.Abs(name.GetHashCode()) % 360, 36);
                var id = ext.Id;
                var actions = ui.Across(
                    ext.OptionsUrl is { } options ? ui.Button("Options", () => _ = OpenTabAsync(options), "ghost").Margin(0, 0, 2, 0) : null,
                    ui.Button("Remove", () => Act(() => CurrentProfile is { } p ? Extensions.RemoveAsync(p, id) : Task.CompletedTask), "ghost")).Margin(-9, 6, 0, 0);
                rows.Add(ui.Columns("auto minmax(0, 1fr) auto",
                    picture.Margin(0, 2, 12, 0).With("self", "start"),
                    ui.Stack(
                        ui.Text(name, 13.5, 600, trim: true),
                        ext.Manifest.Version.Length > 0 ? ui.Number(ext.Manifest.Version, 11).Margin(0, 1, 0, 0) : null,
                        ext.Manifest.Description.Length > 0 ? ui.Text(ext.Manifest.Description, 12, color: "Text2", lineHeight: 17).With("maxh", 52).Margin(0, 5, 0, 0) : null,
                        Extensions.StoreOf(id) is { } from ? ui.Text(from == Services.ExtensionStore.Edge ? "From Edge Add-ons, kept up to date" : "From the Chrome Web Store, kept up to date", 11.5, color: "Text3").Margin(0, 5, 0, 0) : null,
                        _storeUpdateWaiting.TryGetValue(id, out var waiting) && Extensions.StoreOf(id) is { } fromStore
                            ? ui.Across(ui.Text($"Version {waiting} asks for more than you agreed to", 12, color: "Text2"),
                                ui.Button("Review", () => _ = AddFromStoreAsync(fromStore, id)).Margin(8, 0, 0, 0)).Margin(0, 6, 0, 0)
                            : null,
                        actions),
                    ui.Switch(ext.Enabled, on => Act(async () =>
                    {
                        if (CurrentProfile is not { } p) return;
                        await Extensions.SetEnabledAsync(p, id, on);
                    }), name).With("self", "start")).Padding(10, 14, 10, 12).With("align", "start"));
            }
        yield return ui.List(rows).Padding(10, 4, 10, 20);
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
        _extensionButtons = _extensionList.Where(e => e.Enabled && (e.PopupUrl is not null || e.OptionsUrl is not null)).ToList();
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
