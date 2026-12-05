using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace Vireo.Host;

/// <summary>
/// "Vireo.exe --frame-check [address]": one window of the new frame (Vireo's interface and one page, on Windows' compositor),
/// for checking the drawing path on a PC by itself: if this window draws right and takes the mouse and keyboard, the frame
/// works there. It keeps nothing (the profile folder is VIREO_DATA's, as in the self-test).
/// </summary>
internal static class FrameCheck
{
    public static async Task RunAsync(string address)
    {
        try { await RunCoreAsync(address); }
        catch (Exception e) { App.Log("Frame check", e); Application.Current.Shutdown(1); }
    }

    private static void Step(string what) => App.Log("Frame check: " + what, null);

    private static async Task RunCoreAsync(string address)
    {
        // Where it opens: VIREO_FRAME_AT="left,top" (to keep checks off the screen in use), else near the top left.
        var at = (Environment.GetEnvironmentVariable("VIREO_FRAME_AT") ?? "").Split(',');
        var left = at.Length == 2 && double.TryParse(at[0], out var l) ? l : 120;
        var top = at.Length == 2 && double.TryParse(at[1], out var t0) ? t0 : 80;
        var window = new Surface { Title = "Vireo", Width = 1200, Height = 760, Left = left, Top = top };
        var frame = new BrowserFrame(window);
        window.SetBackground(System.Windows.Media.Color.FromRgb(0x0A, 0x0D, 0x0C));
        var env = await MainWindow.SharedEnvironmentAsync();
        Step($"engine {env.BrowserVersionString}");
        var page = new WebLayer(window) { DefaultBackgroundColor = System.Drawing.Color.White };
        var fullscreen = "";

        window.Closed += (_, _) => { page.Dispose(); frame.Shell.Dispose(); Application.Current.Shutdown(0); };
        window.Show();
        Step($"window shown, state {window.WindowState}, client {window.ClientPixels.Width}x{window.ClientPixels.Height}");
        frame.Shell.Ready += async () =>
        {
            Step("interface drawn");
            // The interface's fonts, as the engine loaded them (a font it refuses falls back to Windows' own without a word).
            var fonts = await frame.Shell.CoreWebView2!.ExecuteScriptAsync("JSON.stringify([...document.fonts].map(f => f.family + ' ' + f.weight + ': ' + f.status))");
            Step("fonts " + fonts);
            var probe = await frame.Shell.CoreWebView2!.ExecuteScriptAsync(@"(() => { const b = document.querySelector('#back'); const cs = getComputedStyle(b);
              const c = document.createElement('canvas').getContext('2d'); const w = f => { c.font = f; const m = c.measureText(b.textContent); return [m.width, m.actualBoundingBoxLeft + m.actualBoundingBoxRight, m.actualBoundingBoxAscent + m.actualBoundingBoxDescent].map(x => x.toFixed(1)).join('/'); };
              return [cs.fontFamily, cs.fontSize, b.textContent.charCodeAt(0).toString(16), 'vireo ' + w('20px ""Vireo Icons""'), 'segoe ' + w('20px ""Segoe Fluent Icons""'), b.getBoundingClientRect().width].join(' | '); })()");
            Step("probe " + probe);
        };
        frame.Shell.LayoutChanged += () => Step($"layout: page {frame.Shell.Layout.Page.Left},{frame.Shell.Layout.Page.Top},{frame.Shell.Layout.Page.Right},{frame.Shell.Layout.Page.Bottom}");
        await frame.StartAsync(env);
        Step("interface started");
        frame.Attach(page);
        await page.EnsureCoreWebView2Async(env);
        Step("page started");
        page.IsVisible = true;
        var core = page.CoreWebView2!;

        void State()
        {
            var url = core.Source;
            Uri.TryCreate(url, UriKind.Absolute, out var u);
            frame.Shell.Post("tabs", new { list = new[] { new { id = "1", title = core.DocumentTitle is { Length: > 0 } t ? t : url, active = true, loading = false } } });
            frame.Shell.Post("toolbar", new
            {
                canBack = core.CanGoBack, canForward = core.CanGoForward, web = u?.Scheme is "http" or "https",
                address = new { text = url, before = u is null ? "" : u.Scheme + "://", site = u?.Authority ?? "", rest = u is null ? "" : u.PathAndQuery },
                profile = new { initial = "V" },
            });
        }
        void Window() => frame.Shell.Post("window", new { maximized = window.WindowState == WindowState.Maximized, active = window.IsActive, side = "top", fullscreen });
        void SetFullscreen(string kind)
        {
            fullscreen = kind;
            window.Fullscreen = kind.Length > 0;
            Window();
        }

        frame.Shell.Ready += () => { Window(); State(); };
        window.StateChanged += (_, _) => Window();
        window.Activated += (_, _) => Window();
        window.Deactivated += (_, _) => Window();
        core.SourceChanged += (_, _) => State();
        core.HistoryChanged += (_, _) => State();
        core.DocumentTitleChanged += (_, _) => State();
        core.NavigationCompleted += (_, _) => State();
        core.ContainsFullScreenElementChanged += (_, _) => SetFullscreen(core.ContainsFullScreenElement ? "page" : "");
        page.Controller!.AcceleratorKeyPressed += (_, e) =>
        {
            if (e.KeyEventKind != CoreWebView2KeyEventKind.KeyDown) return;
            if (e.VirtualKey == 0x7A) { e.Handled = true; SetFullscreen(fullscreen.Length > 0 ? "" : "window"); } // F11
        };
        frame.Shell.Controller!.AcceleratorKeyPressed += (_, e) =>
        {
            if (e.KeyEventKind == CoreWebView2KeyEventKind.KeyDown && e.VirtualKey == 0x7A) { e.Handled = true; SetFullscreen(fullscreen.Length > 0 ? "" : "window"); }
        };
        frame.Shell.Message += (type, m) =>
        {
            string S(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            switch (type)
            {
                case "cmd":
                    switch (S("id"))
                    {
                        case "back": if (core.CanGoBack) core.GoBack(); break;
                        case "forward": if (core.CanGoForward) core.GoForward(); break;
                        case "reload": core.Reload(); break;
                        case "focus-page": page.Focus(); break;
                        case "window-min": window.WindowState = WindowState.Minimized; break;
                        case "window-max": if (fullscreen.Length > 0) goto case "exit-fullscreen"; break;
                        case "window-close": window.Close(); break;
                        case "exit-fullscreen":
                            if (fullscreen == "page") _ = core.ExecuteScriptAsync("document.exitFullscreen()");
                            SetFullscreen("");
                            break;
                    }
                    break;
                case "omni" when S("a") == "go":
                    var text = S("text").Trim();
                    if (text.Length > 0) core.Navigate(Uri.TryCreate(text, UriKind.Absolute, out var u) ? u.AbsoluteUri : "https://" + text);
                    break;
            }
        };
        // The bar comes down when the pointer reaches the top edge in full screen.
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        timer.Tick += (_, _) =>
        {
            if (fullscreen.Length == 0 || !Win32.GetCursorPos(out var p)) return;
            var b = window.Bounds;
            if (p.Y <= b.Top + 1 && p.X >= b.Left && p.X < b.Right) frame.Shell.Post("reveal", new { on = true });
        };
        timer.Start();

        core.Navigate(address);
        page.Focus();
    }
}
