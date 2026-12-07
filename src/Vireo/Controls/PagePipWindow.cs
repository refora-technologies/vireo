using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Vireo.Controls;

/// <summary>
/// A page's own picture-in-picture window (the Document Picture-in-Picture API): Google Meet, for one, opens one with the
/// call while you present, so you still see the people while you are in another program. As in other browsers it is a small
/// window that stays on top, in the corner of the screen the page is on, and it never takes the keyboard when it appears.
/// The page draws into it itself (it is the page's own document), and it closes when the page closes it, or with its close
/// button (the page then takes its content back). Its header is Vireo's (design/v130-mini-header.png): a 32 px strip in the
/// toolbar's colour with the site's icon and name, "Back to the tab" and Close; the strip moves the window.
/// </summary>
internal sealed class PagePipWindow : Window
{
    private static readonly List<PagePipWindow> s_open = [];
    private readonly WebView2 _view;

    /// <summary>The ones open now (self-tests).</summary>
    internal static IReadOnlyList<PagePipWindow> Open => s_open;

    /// <summary>The header strip's height (DIPs).</summary>
    internal const double StripHeight = 32;

    private readonly Action _back;

    /// <summary>For the self-test: what "Back to the tab" does.</summary>
    internal void BackForTest() => _back();

    private PagePipWindow(string site, ImageSource? icon, bool dark, Action back)
    {
        _back = back;
        Title = site;
        Icon = icon;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 200;
        MinHeight = 100 + StripHeight;
        // No Windows title bar: the strip is the caption (it moves the window); the edges still resize it.
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = StripHeight, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
        Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var strip = dark ? C(0xFF1E2321) : C(0xFFF3F5F4);
        var text = dark ? C(0xFFEEF3F1) : C(0xFF1B1F1E);
        var text2 = dark ? C(0xFF9FAAA6) : C(0xFF5F6B67);
        var hover = dark ? C(0x14EEF3F1) : C(0x0F000000);
        Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Colors.White);

        var bar = new DockPanel { Height = StripHeight, Background = new SolidColorBrush(strip), LastChildFill = true };
        Button Btn(string glyph, string tip, bool close, Action act)
        {
            var label = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = close ? 12 : 13, Foreground = new SolidColorBrush(text2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var face = new Border { Width = 40, Height = StripHeight, Background = Brushes.Transparent, Child = label };
            var b = new Button { Content = face, ToolTip = tip, Focusable = false, Cursor = Cursors.Arrow, Template = Plain() };
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            WindowChrome.SetIsHitTestVisibleInChrome(b, true);
            b.MouseEnter += (_, _) => { face.Background = new SolidColorBrush(close ? C(0xFFC42B1C) : hover); label.Foreground = new SolidColorBrush(close ? Colors.White : text); };
            b.MouseLeave += (_, _) => { face.Background = Brushes.Transparent; label.Foreground = new SolidColorBrush(text2); };
            b.Click += (_, _) => act();
            DockPanel.SetDock(b, Dock.Right);
            return b;
        }
        bar.Children.Add(Btn("\uE8BB", "Close", true, Close));
        bar.Children.Add(Btn("\uE8A7", "Back to the tab", false, back));
        var mark = new Image { Source = icon, Width = 16, Height = 16, Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(mark, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(mark, Dock.Left);
        bar.Children.Add(mark);
        bar.Children.Add(new TextBlock { Text = site, Foreground = new SolidColorBrush(text), FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });

        _view = new WebView2 { DefaultBackgroundColor = dark ? System.Drawing.Color.FromArgb(255, 32, 32, 32) : System.Drawing.Color.White };
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(_view);
        Content = root;
        Closed += (_, _) =>
        {
            s_open.Remove(this);
            try { _view.Dispose(); } catch { /* already gone */ }
        };
    }

    /// <summary>A button that draws only its content (the strip's buttons draw their own hover).</summary>
    private static ControlTemplate Plain()
    {
        var t = new ControlTemplate(typeof(Button));
        t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
        return t;
    }

    /// <summary>
    /// Opens the window for the page's request and hands the page this window's view (the page then writes its document into
    /// it). <paramref name="wanted"/> is the size the page asked for, in page pixels (none: a small default).
    /// </summary>
    internal static async Task OpenAsync(CoreWebView2Environment env, bool inPrivate, CoreWebView2NewWindowRequestedEventArgs e,
        IntPtr opener, Host.PageView openerView, CoreWebView2 openerPage, string site, ImageSource? icon, bool dark, Size wanted, Action back)
    {
        var w = new PagePipWindow(site, icon, dark, back) { _openerView = openerView };
        // It belongs to the page that opened it: it closes when that page goes to another document, or goes away (its tab or
        // window closed), as in other browsers.
        void Left(object? _, CoreWebView2NavigationStartingEventArgs __) => w.Dispatcher.BeginInvoke(w.Close);
        openerPage.NavigationStarting += Left;
        var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        watch.Tick += (_, _) =>
        {
            // The page's view was closed (its tab, or its window): it has no engine any more.
            bool gone;
            try { gone = openerView.IsDisposed || openerView.CoreWebView2 is null; } catch { gone = true; }
            if (gone) w.Close();
        };
        watch.Start();
        w.Closed += (_, _) =>
        {
            watch.Stop();
            try { openerPage.NavigationStarting -= Left; } catch { /* the page is gone */ }
        };
        // The size the page asked for (within reason), and the corner of the opener's screen, as other browsers place it.
        var inside = new Size(Math.Clamp(wanted.Width > 0 ? wanted.Width : 400, 200, 800), Math.Clamp(wanted.Height > 0 ? wanted.Height : 240, 120, 600));
        w.Width = inside.Width;
        w.Height = inside.Height + StripHeight;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; // placed in screen pixels once it has a handle
        w.Top = -32000;
        w.SourceInitialized += (_, _) => { Native.StyleWindow(w); PlaceInCorner(w, opener, new Size(inside.Width, inside.Height + StripHeight)); }; // Vireo's frame (dark with the dark look)
        s_open.Add(w);
        w.Show();
        CoreWebView2ControllerOptions? options = null;
        if (inPrivate)
        {
            options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
        }
        await w._view.EnsureCoreWebView2Async(env, options);
        MainWindow.TellVisibilityWhenAnswering(w._view);
        var core = w._view.CoreWebView2;
        core.WindowCloseRequested += (_, _) => w.Dispatcher.BeginInvoke(w.Close); // the page closed it
        core.NewWindowRequested += (_, ne) => ne.Handled = true; // nothing opens from the little window itself
        try { core.Settings.AreDefaultContextMenusEnabled = false; } catch { }
        e.NewWindow = core;
    }

    private static void PlaceInCorner(Window w, IntPtr opener, Size inside)
    {
        var me = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var screen = Native.ScreenOf(opener) ?? Native.Screens().FirstOrDefault(s => s.Primary);
        if (me == IntPtr.Zero || screen is null) return;
        var scale = screen.Dpi / 96.0;
        var (fw, fh) = Native.FrameExtra(me); // the page gets the inside it asked for (the strip is counted in); any frame comes on top
        var pw = (int)Math.Round(inside.Width * scale) + fw;
        var ph = (int)Math.Round(inside.Height * scale) + fh;
        var margin = (int)Math.Round(16 * scale);
        var work = Native.TestScreenWork ?? screen.Work;
        Native.PlaceWindow(me, work.Right - pw - margin, work.Bottom - ph - margin, pw, ph);
    }

    private Host.PageView? _openerView;

    /// <summary>Closes the one of this page, if any (its tab is closing).</summary>
    internal static void CloseFor(Host.PageView openerView)
    {
        foreach (var w in s_open.Where(w => w._openerView == openerView).ToList()) w.Close();
    }
}
