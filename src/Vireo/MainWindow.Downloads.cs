using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Vireo.Controls;
using Vireo.Downloads;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Downloads started by pages are taken over by Vireo's own download engine.
public partial class MainWindow
{
    private DownloadEngine? _downloads;
    private Popup? _toast;
    private DispatcherTimer? _toastTimer;
    private readonly Dictionary<DownloadItem, DownloadState> _lastItemStates = new();

    // A private window's list is kept in memory only: no record of what it downloaded is written anywhere.
    public DownloadEngine Downloads => _downloads ??= _private
        ? new DownloadEngine(null, OptionsFromSettings()) { ChooseFolder = PrivateDownloadFolder }
        : SharedDownloads(_dataFolder, _settings);

    /// <summary>The profile's own settings (a private window's copy is never saved), for the choices a private window keeps.</summary>
    private Settings SavedSettings => s_settings ?? (_savedSettings ??= Settings.Load(_dataFolder));
    private Settings? _savedSettings;

    /// <summary>For tests: answers the "where should private downloads go?" question instead of a person.</summary>
    internal static Func<string?>? AnswerPrivateFolderQuestion;
    internal int PrivateFolderQuestionsAsked { get; private set; }

    /// <summary>Where this private window's downloads go: asked the first time ever, then always the same place.</summary>
    private string? PrivateDownloadFolder()
    {
        if (!Dispatcher.CheckAccess()) return Dispatcher.Invoke(PrivateDownloadFolder);
        var saved = SavedSettings;
        var choice = saved.PrivateDownloadFolder;
        if (choice.Length == 0)
        {
            PrivateFolderQuestionsAsked++;
            if (AnswerPrivateFolderQuestion is { } answer) choice = answer() ?? "";
            else
            {
                var ask = new Controls.PrivateFolderDialog(this, saved.DownloadFolder);
                ask.ShowDialog();
                choice = ask.Choice ?? "";
            }
            if (choice.Length == 0) return null; // "Not now": the normal folder this time, asked again next time
            saved.PrivateDownloadFolder = choice;
            saved.Commit();
        }
        if (choice == Controls.PrivateFolderDialog.SameAsNormal) return saved.DownloadFolder;
        try { Directory.CreateDirectory(choice); return choice; }
        catch { return saved.DownloadFolder; } // the drive is gone (a USB stick taken out): the normal folder rather than failing
    }

    private DownloadOptions OptionsFromSettings() => OptionsFrom(_settings);

    private void StartDownloads()
    {
        _ = Downloads;
        foreach (var i in Downloads.Items) _lastItemStates[i] = i.State;
        // A private window's own engine follows the settings here; the shared one follows them by itself (SharedDownloads).
        if (_private) _settings.Changed += () => ApplyOptions(Downloads.Options, _settings);
        void Changed(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemChanged(i), DispatcherPriority.Background);
        void Added(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemAdded(i), DispatcherPriority.Background);
        void Removed(DownloadItem i) => Dispatcher.BeginInvoke(() => OnDownloadItemRemoved(i), DispatcherPriority.Background);
        Downloads.ItemChanged += Changed;
        Downloads.ItemAdded += Added;
        Downloads.ItemRemoved += Removed;
        Closed += (_, _) =>
        {
            Downloads.ItemChanged -= Changed;
            Downloads.ItemAdded -= Added;
            Downloads.ItemRemoved -= Removed;
            if (_private) _downloads?.Dispose(); // a normal window's engine is shared: the last window closes it
        };
        UpdateDownloadsButton();
    }

    private void OnDownloadItemChanged(DownloadItem item)
    {
        using var _crumb = Breadcrumbs.Scope("download changed");
        UpdateDownloadsButton();
        var prev = _lastItemStates.TryGetValue(item, out var s) ? s : DownloadState.Queued;
        _lastItemStates[item] = item.State;
        if (prev != item.State)
        {
            // With several windows open, the notice appears once: in the window in front.
            if (!_private && LastActive is { } front && front != this) return;
            if (item.State == DownloadState.Completed)
            {
                var path = item.FinalPath;
                ShowToast("Saved", item.FileName, ShowDownloads, actions: [("Open", () => Format.Open(path)), ("Show in folder", () => Format.ShowInFolder(path))]);
            }
            else if (item.State == DownloadState.Failed && item.Parent is null)
            {
                ShowToast("Failed", item.FileName.Length > 0 ? item.FileName : item.Url, ShowDownloads, isError: true, actions: [("Try again", () => Downloads.Resume(item))]);
            }
        }
    }

    private void OnDownloadItemAdded(DownloadItem item)
    {
        _lastItemStates[item] = item.State;
        UpdateDownloadsButton();
    }

    private void OnDownloadItemRemoved(DownloadItem item)
    {
        _lastItemStates.Remove(item);
        UpdateDownloadsButton();
    }

    internal void ShowDownloads() => OpenDrawer("Downloads", new DownloadsPanel(Downloads));

    /// <summary>The toolbar button shows how many downloads are running, and the speed on hover.</summary>
    private void UpdateDownloadsButton()
    {
        if (_downloads is null) return;
        var active = _downloads.Items.Where(i => i.State is DownloadState.Downloading or DownloadState.Queued).ToList();
        var speed = active.Sum(i => i.Speed);
        DownloadBadge.Text = active.Count.ToString();
        DownloadBadgeHost.Visibility = Visibility.Collapsed; // the ring around the button says it
        // The ring grows in once, when downloads start; after that it only fills.
        var wasHidden = DownloadRing.Visibility != Visibility.Visible;
        DownloadsButton.ToolTip = active.Count > 0 ? $"Downloads · {active.Count} active · {Format.Speed(speed)}" : "Downloads (Ctrl+J)";
        // The ring: how far all running downloads together have got (spinning while their sizes are not known yet)
        var sized = active.Where(i => i.Total > 0).ToList();
        DownloadRing.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (active.Count > 0 && wasHidden) PopIn(DownloadRing);
        var target = sized.Count == 0 ? -1 : sized.Sum(i => (double)i.Downloaded) / Math.Max(1, sized.Sum(i => (double)i.Total));
        var shown = DownloadRing.Value;
        if (target >= 0 && shown >= 0 && target > shown && !wasHidden && !Motion.Reduced)
            // It glides to the new amount in the time until the next update, so it fills evenly instead of in steps.
            DownloadRing.BeginAnimation(ProgressRing.ValueProperty, new DoubleAnimation(target, TimeSpan.FromMilliseconds(900)));
        else
        {
            DownloadRing.BeginAnimation(ProgressRing.ValueProperty, null);
            DownloadRing.Value = target;
        }
        DownloadRing.InvalidateVisual();
    }

    private static void PopIn(FrameworkElement e)
    {
        e.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(0.7, 0.7);
        e.RenderTransform = scale;
        e.Opacity = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(1, Motion.Ms(240)) { EasingFunction = ease };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        e.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Motion.Ms(180)));
    }

    // ---- A page started a download ----

    private readonly List<(string Site, DateTime At)> _autoDownloads = [];

    private void OnDownloadStarting(BrowserTab tab, CoreWebView2 core, CoreWebView2DownloadStartingEventArgs e)
    {
        var op = e.DownloadOperation;
        // Only plain web addresses can be fetched again by the engine; leave blob: and data: to the browser.
        if (!Uri.TryCreate(op.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return;
        // A site that starts download after download by itself is held back after the third in a minute, as other browsers ask first.
        var site = Blocking.FilterEngine.SiteOf(HostOnly(core.Source));
        var now = DateTime.UtcNow;
        _autoDownloads.RemoveAll(x => now - x.At > TimeSpan.FromMinutes(1));
        if (_autoDownloads.Count(x => x.Site == site) >= 3 && !_settings.AutoDownloadSites.Contains(site))
        {
            e.Cancel = true;
            e.Handled = true;
            ShowToast("Downloads blocked", site, null, isError: true, actions: [("Allow", () =>
            {
                _settings.AutoDownloadSites.Add(site);
                _settings.Commit();
            })]);
            return;
        }
        _autoDownloads.Add((site, now));
        e.Cancel = true;
        e.Handled = true;
        var name = Path.GetFileName(e.ResultFilePath);
        var referer = core.Source;
        var agent = core.Settings.UserAgent;
        _ = Dispatcher.InvokeAsync(async () =>
        {
            // The page's own cookies go along, so downloads from signed-in sites work.
            string? cookie = null;
            try { cookie = string.Join("; ", (await core.CookieManager.GetCookiesAsync(uri.ToString())).Select(c => $"{c.Name}={c.Value}")); } catch { /* download without cookies */ }
            var item = Downloads.Add(new DownloadRequest(uri.ToString(), string.IsNullOrWhiteSpace(name) ? null : name, referer, agent, string.IsNullOrEmpty(cookie) ? null : cookie), out var continued);
            // The same file again while it is unfinished: the download carries on, no second copy.
            if (continued) ShowToast("Carrying on", item.FileName, ShowDownloads);
            else ShowToast("Downloading", string.IsNullOrEmpty(name) ? uri.Host : name, ShowDownloads);

            // Clean tab management: if this tab was opened solely to trigger the download (e.g. target="_blank")
            // and has no navigation history, close the orphaned blank tab.
            if (!core.CanGoBack && !core.CanGoForward && _tabs.Count > 1 && (tab.IsStartPage || string.IsNullOrWhiteSpace(tab.Url) || tab.Url == uri.ToString()))
            {
                await CloseTabAsync(tab);
            }
        });
    }

    // ---- A small notice under the toolbar ----

    /// <summary>The latest notice that came while another program was in front: shown when Vireo is brought back.</summary>
    private (string Title, string Detail, Action? Click, bool IsError, (string Label, Action Do)[]? Actions)? _waitingToast;
    private bool _toastHooks;
    /// <summary>For tests: whether a notice is on screen now, and whether one is waiting for the window to come forward.</summary>
    internal bool ToastShowing => _toast is { IsOpen: true };
    internal bool ToastWaiting => _waitingToast is not null;
    /// <summary>For tests: the notice's gap to the page's left and bottom edges, as the screen has it.</summary>
    internal (double Left, double Bottom) ToastGaps()
    {
        if (ToastCard is not { IsVisible: true } card) return (-1, -1);
        var c = card.PointToScreen(new Point(0, card.ActualHeight));
        var p = Pages.PointToScreen(new Point(0, Pages.ActualHeight));
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        return ((c.X - p.X) / scale, (p.Y - c.Y) / scale);
    }

    private FrameworkElement? ToastCard => (_toast?.Child as Border)?.Child as FrameworkElement;
    internal double ToastHeight => ToastCard?.ActualHeight ?? 0;
    /// <summary>For tests: behaves as if another program were in front (a test window is not always the foreground one).</summary>
    internal bool? ForegroundForTest;

    private bool IsForeground => ForegroundForTest ?? (IsActive && WindowState != WindowState.Minimized);

    /// <summary>
    /// A one-line notice at the bottom left of the page. <paramref name="click"/> is what clicking it does; <paramref name="actions"/>
    /// are buttons on it ("Open", "Show in folder").
    /// </summary>
    internal void ShowToast(string title, string detail, Action? click = null, bool isError = false, (string Label, Action Do)[]? actions = null)
    {
        if (!_toastHooks)
        {
            _toastHooks = true;
            // Another program comes in front: the notice goes at once (it must never sit over someone else's window).
            Deactivated += (_, _) => { if (ForegroundForTest is null) HideToast(); };
            // Back to Vireo: what finished meanwhile is shown now.
            Activated += (_, _) => ShowWaitingToast();
        }
        // Vireo is behind another program, or minimized: no popup over their work. The taskbar button lights up instead,
        // and the notice waits until Vireo is brought forward.
        if (!IsForeground)
        {
            _waitingToast = (title, detail, click, isError, actions);
            Native.FlashTaskbar(this);
            return;
        }
        _toastTimer?.Stop();
        // The notice (type A): one line, 48 px, bottom left of the page in the opposite colour of the window. A mark, what
        // happened in bold with its name beside it (the name is cut with "..." first), then a hairline and the actions as
        // real buttons in teal. Everything sits on one centre line.
        _toast ??= new Popup { AllowsTransparency = true, StaysOpen = true, PopupAnimation = PopupAnimation.None, Placement = PlacementMode.Relative, PlacementTarget = Pages };
        var inkColor = ((SolidColorBrush)UiKit.Brush("Bg")).Color;
        var ink = new SolidColorBrush(inkColor);
        Brush Ink(byte alpha) => new SolidColorBrush(Color.FromArgb(alpha, inkColor.R, inkColor.G, inkColor.B));
        var act = new SolidColorBrush(App.LightLook ? Color.FromRgb(0x3D, 0xDB, 0xB9) : Color.FromRgb(0x08, 0x70, 0x5C));
        var danger = new SolidColorBrush(App.LightLook ? Color.FromRgb(0xFF, 0x7A, 0x93) : Color.FromRgb(0xB0, 0x14, 0x34));
        var ui = (FontFamily)FindResource("UiFont");
        var hasActions = actions is { Length: > 0 };

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var markGlyph = isError ? 0xE7BA : title.StartsWith("Downloading", StringComparison.Ordinal) || title is "Recording" or "Carrying on" ? 0xE896 : 0xE73E;
        row.Children.Add(new TextBlock
        {
            Text = ((char)markGlyph).ToString(), FontFamily = (FontFamily)FindResource("Icons"), FontSize = 20, Width = 20, TextAlignment = TextAlignment.Center,
            Foreground = isError ? danger : act, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
        });
        // What happened, and its name: the name gives way first (the title too, only past the whole width).
        var what = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center, MaxWidth = Math.Max(160, Math.Min(hasActions ? 320 : 460, Pages.ActualWidth - (hasActions ? 260 : 80))) };
        var head = new TextBlock { Text = title, FontFamily = ui, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = isError ? danger : ink, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(head, Dock.Left);
        what.Children.Add(head);
        if (!string.IsNullOrWhiteSpace(detail))
            what.Children.Add(new TextBlock { Text = detail, FontFamily = ui, FontSize = 14, Foreground = ink, Margin = new Thickness(6, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = detail });
        row.Children.Add(what);
        if (hasActions)
        {
            row.Children.Add(new Border { Width = 1, Height = 24, Background = Ink(App.LightLook ? (byte)0x24 : (byte)0x1F), Margin = new Thickness(16, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            var first = true;
            foreach (var (label, run) in actions!)
            {
                var b = new Button { Content = label, Style = ToastActionStyle(act, Ink(0x14)), Margin = new Thickness(first ? 0 : 4, 0, 0, 0), FontFamily = ui };
                System.Windows.Automation.AutomationProperties.SetName(b, label);
                b.Click += (_, e) => { e.Handled = true; _toast!.IsOpen = false; run(); };
                row.Children.Add(b);
                first = false;
            }
        }
        var card = new Border
        {
            Padding = new Thickness(14, 0, hasActions ? 6 : 16, 0), Height = 48, CornerRadius = new CornerRadius(12), Background = UiKit.Brush("Text"),
            Cursor = click is null ? null : System.Windows.Input.Cursors.Hand,
            Child = row, Opacity = 0, RenderTransform = new TranslateTransform(0, 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 30, ShadowDepth = 10, Direction = 270, Opacity = 0.35, Color = Colors.Black },
        };
        System.Windows.Automation.AutomationProperties.SetName(card, string.IsNullOrWhiteSpace(detail) ? title : $"{title}: {detail}");
        card.MouseLeftButtonUp += (_, _) => { _toast!.IsOpen = false; click?.Invoke(); }; // a button on it handles its own click
        // The 16 px around the card (room for its shadow) belongs to a plain frame, not the card: a popup lines itself up
        // by where its content starts, so a margin on the card itself (and its slide-in) would move the whole notice.
        var room = new Border { Padding = new Thickness(16), Child = card };
        _toast.Child = room;
        // Measured here, in the window's own units, so the corner is exact whatever the screen's scaling.
        room.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _toast.IsOpen = false;
        _toast.HorizontalOffset = 0; // the bottom left
        _toast.VerticalOffset = Math.Max(0, Pages.ActualHeight - room.DesiredSize.Height);
        _toast.IsOpen = true;
        Native.KeepJustAbove(_toast, this);
        Motion.CacheWhileMoving(card, 280); // its shadow is drawn once while it slides in
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        card.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        // A notice with buttons stays longer, so there is time to use them (and while the pointer is on it).
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(actions is { Length: > 0 } ? 7 : 3.5) };
        card.MouseEnter += (_, _) => _toastTimer?.Stop();
        card.MouseLeave += (_, _) => _toastTimer?.Start();
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer!.Stop();
            var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) => _toast.IsOpen = false;
            Motion.CacheWhileMoving(card, 220);
            card.BeginAnimation(OpacityProperty, fade);
        };
        _toastTimer.Start();
    }

    /// <summary>The notice's buttons: 36 px tall, 10 px at the sides, 8 px corners, teal text, a light tone of the ink under the pointer.</summary>
    private static Style ToastActionStyle(Brush text, Brush hover)
    {
        var bg = new FrameworkElementFactory(typeof(Border), "Bg");
        bg.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        bg.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        bg.SetValue(Border.PaddingProperty, new Thickness(10, 0, 10, 0));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        bg.AppendChild(content);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = bg };
        foreach (var dp in new[] { UIElement.IsMouseOverProperty, UIElement.IsKeyboardFocusedProperty })
        {
            var t = new Trigger { Property = dp, Value = true };
            t.Setters.Add(new Setter(Border.BackgroundProperty, hover, "Bg"));
            template.Triggers.Add(t);
        }
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Setters.Add(new Setter(HeightProperty, 36.0));
        style.Setters.Add(new Setter(Control.ForegroundProperty, text));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 14.0));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Setters.Add(new Setter(CursorProperty, System.Windows.Input.Cursors.Hand));
        style.Setters.Add(new Setter(FocusVisualStyleProperty, null));
        style.Seal();
        return style;
    }

    private void HideToast()
    {
        _toastTimer?.Stop();
        if (_toast is not null) _toast.IsOpen = false;
    }

    internal void ShowWaitingToastForTest() => ShowWaitingToast();

    private void ShowWaitingToast()
    {
        if (_waitingToast is not { } t) return;
        _waitingToast = null;
        // After the window has settled in front (activation comes before it is drawn there).
        Dispatcher.BeginInvoke(() => ShowToast(t.Title, t.Detail, t.Click, t.IsError, t.Actions), DispatcherPriority.ApplicationIdle);
    }
}
