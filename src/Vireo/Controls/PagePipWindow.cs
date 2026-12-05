using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Vireo.Controls;

/// <summary>
/// A page's own picture-in-picture window (the Document Picture-in-Picture API): Google Meet, for one, opens one with the
/// call while you present, so you still see the people while you are in another program. As in other browsers it is a small
/// window that stays on top, in the corner of the screen the page is on, and it never takes the keyboard when it appears.
/// The page draws into it itself (it is the page's own document), and it closes when the page closes it, or with its close
/// button (the page then takes its content back).
/// </summary>
internal sealed class PagePipWindow : Window
{
    private static readonly List<PagePipWindow> s_open = [];
    private readonly WebView2 _view;

    /// <summary>The ones open now (self-tests).</summary>
    internal static IReadOnlyList<PagePipWindow> Open => s_open;

    private PagePipWindow(string site, ImageSource? icon, bool dark)
    {
        Title = site;
        Icon = icon;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.ToolWindow;
        ResizeMode = ResizeMode.CanResize;
        MinWidth = 160;
        MinHeight = 100;
        Background = new SolidColorBrush(dark ? Color.FromRgb(32, 32, 32) : Colors.White);
        _view = new WebView2 { DefaultBackgroundColor = dark ? System.Drawing.Color.FromArgb(255, 32, 32, 32) : System.Drawing.Color.White };
        Content = _view;
        Closed += (_, _) =>
        {
            s_open.Remove(this);
            try { _view.Dispose(); } catch { /* already gone */ }
        };
    }

    /// <summary>
    /// Opens the window for the page's request and hands the page this window's view (the page then writes its document into
    /// it). <paramref name="wanted"/> is the size the page asked for, in page pixels (none: a small default).
    /// </summary>
    internal static async Task OpenAsync(CoreWebView2Environment env, bool inPrivate, CoreWebView2NewWindowRequestedEventArgs e,
        Window opener, WebView2 openerView, CoreWebView2 openerPage, string site, ImageSource? icon, bool dark, Size wanted)
    {
        var w = new PagePipWindow(site, icon, dark) { _openerView = openerView };
        // It belongs to the page that opened it: it closes when that page goes to another document, or goes away (its tab or
        // window closed), as in other browsers.
        void Left(object? _, CoreWebView2NavigationStartingEventArgs __) => w.Dispatcher.BeginInvoke(w.Close);
        openerPage.NavigationStarting += Left;
        var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        watch.Tick += (_, _) =>
        {
            // The page's view was closed (its tab, or its window): it has no engine any more.
            bool gone;
            try { gone = openerView.CoreWebView2 is null; } catch { gone = true; }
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
        w.Height = inside.Height;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000; // placed in screen pixels once it has a handle
        w.Top = -32000;
        w.SourceInitialized += (_, _) => { Native.StyleWindow(w); PlaceInCorner(w, opener, inside); }; // Vireo's frame (dark with the dark look)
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

    private static void PlaceInCorner(Window w, Window opener, Size inside)
    {
        var me = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        var screen = Native.ScreenOf(new System.Windows.Interop.WindowInteropHelper(opener).Handle) ?? Native.Screens().FirstOrDefault(s => s.Primary);
        if (me == IntPtr.Zero || screen is null) return;
        var scale = screen.Dpi / 96.0;
        var (fw, fh) = Native.FrameExtra(me); // the page gets the inside it asked for; the frame comes on top
        var pw = (int)Math.Round(inside.Width * scale) + fw;
        var ph = (int)Math.Round(inside.Height * scale) + fh;
        var margin = (int)Math.Round(16 * scale);
        var work = Native.TestScreenWork ?? screen.Work;
        Native.PlaceWindow(me, work.Right - pw - margin, work.Bottom - ph - margin, pw, ph);
    }

    private WebView2? _openerView;

    /// <summary>Closes the one of this page, if any (its tab is closing).</summary>
    internal static void CloseFor(WebView2 openerView)
    {
        foreach (var w in s_open.Where(w => w._openerView == openerView).ToList()) w.Close();
    }
}
