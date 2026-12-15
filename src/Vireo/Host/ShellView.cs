using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using static Vireo.Host.Win32;

namespace Vireo.Host;

/// <summary>
/// Vireo's own interface in a window: tabs, toolbar, address box, menus, panels and dialogs, written as a web page (the Shell
/// folder) and drawn by the engine like any page, over the window's pages, with a clear background where the page shows
/// through. It runs from Vireo's own files (https://shell.vireo/), never navigates anywhere else, and talks to the window by
/// messages only: the window sends what to show (<see cref="Post"/>), the interface sends what was asked (<see cref="Message"/>)
/// and where its parts are (<see cref="Layout"/>).
/// </summary>
public sealed class ShellView : WebLayer
{
    public const string Host = "shell.vireo";
    public const string Origin = "https://" + Host + "/";

    public ShellView(Surface owner) : base(owner)
    {
        DefaultBackgroundColor = System.Drawing.Color.FromArgb(0, 0, 0, 0); // clear: the page shows through
    }

    /// <summary>A message from the interface: its type ("t") and the whole message.</summary>
    public event Action<string, JsonElement>? Message;
    /// <summary>The interface has drawn for the first time (the window can show).</summary>
    public event Action? Ready;
    /// <summary>Where the interface's parts are changed (see <see cref="Layout"/>).</summary>
    public event Action? LayoutChanged;

    /// <summary>The engine under the interface went: the window starts a new one and then <see cref="RestartAsync"/>.</summary>
    public event Action? EngineLost;

    public bool IsLoaded { get; private set; }
    public ShellLayout Layout { get; private set; } = ShellLayout.Empty;

    private string _page = "browser.html";

    /// <summary>The interface again, on a new engine, after <see cref="EngineLost"/> (nothing if it still runs).</summary>
    public Task RestartAsync(CoreWebView2Environment env) => CoreWebView2 is null && !IsDisposed ? StartAsync(env, _page) : Task.CompletedTask;

    /// <summary>Starts the interface: <paramref name="page"/> is its page in the Shell folder (browser.html, app.html...).</summary>
    public async Task StartAsync(CoreWebView2Environment env, string page)
    {
        _page = page;
        await EnsureCoreWebView2Async(env);
        if (CoreWebView2 is not { } core) return;
        var s = core.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("VIREO_SHELL_DEVTOOLS") == "1";
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsStatusBarEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false; // Ctrl+R, F5 and the like are the browser's, never the interface's own
        s.IsBuiltInErrorPageEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreHostObjectsAllowed = false;
        s.IsWebMessageEnabled = true;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Shell"), CoreWebView2HostResourceAccessKind.Deny);
        // The interface is Vireo's own page and nothing else: it never goes anywhere, opens nothing, downloads nothing.
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.Ordinal)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.WebMessageReceived += OnMessage;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
            App.Log($"Vireo's interface stopped ({e.ProcessFailedKind}); starting it again", null);
            IsLoaded = false;
            // Its own page's process: load it again. The whole engine: nothing here works any more (a reload of the dead view
            // did nothing, and the window was left without its bar); the window starts a new engine and the interface on it.
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) { try { core.Reload(); } catch { } return; }
            // (The dead view is let go by the restart, not here inside its own event.)
            if (CoreWebView2 == core) EngineLost?.Invoke();
        };
        // The interface's own script errors go to Vireo's log (and the console of a test run): it is Vireo's code.
        try
        {
            core.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, e) =>
            {
                var text = e.ParameterObjectAsJson;
                App.Log("Vireo's interface: script error " + (text.Length > 600 ? text[..600] : text), null);
                Console.WriteLine("SHELL  script error " + (text.Length > 600 ? text[..600] : text));
            };
            _ = core.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}");
        }
        catch { /* no protocol: nothing to log */ }
        core.Navigate(Origin + page);
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return; // only Vireo's own page speaks for it
        JsonElement message;
        try { message = JsonDocument.Parse(e.WebMessageAsJson).RootElement; }
        catch (JsonException) { return; }
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("t", out var t) || t.ValueKind != JsonValueKind.String) return;
        var type = t.GetString()!;
        switch (type)
        {
            case "ready":
                IsLoaded = true;
                Ready?.Invoke();
                return;
            case "layout":
                Layout = ShellLayout.Parse(message, Bounds);
                LayoutChanged?.Invoke();
                return;
        }
        // Handled just after the engine's event returns, in order: the engine raises no other event while one runs (a page's
        // requests wait for the blocker's check), so a dialog a command opens would hold every page still until it closed.
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            try { Message?.Invoke(type, message); }
            catch (Exception ex) { App.Log($"Interface message '{type}'", ex); }
        });
    }

    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Tells the interface something: <paramref name="type"/> and what goes with it (sent as JSON).</summary>
    public void Post(string type, object? data = null)
    {
        if (CoreWebView2 is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = type, d = data }, Json)); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    // ---- Where things are ----

    /// <summary>What Windows should do at a point of the window (pixels): drag it, a window button, or nothing special.</summary>
    public int HitTest(int x, int y)
    {
        var l = Layout;
        if (l.Min.Contains(x, y)) return HTMINBUTTON;
        if (l.Max.Contains(x, y)) return HTMAXBUTTON;
        if (l.Close.Contains(x, y)) return HTCLOSE;
        foreach (var r in l.Interactive) if (r.Contains(x, y)) return HTCLIENT;
        foreach (var r in l.Over) if (r.Contains(x, y)) return HTCLIENT;
        foreach (var r in l.Caption) if (r.Contains(x, y)) return HTCAPTION;
        return HTCLIENT;
    }

    /// <summary>Whether the interface is what is at a point (else the page under it).</summary>
    public bool Covers(int x, int y)
    {
        var l = Layout;
        if (l.Modal) return true;
        foreach (var r in l.Over) if (r.Contains(x, y)) return true;
        return !l.Page.Contains(x, y);
    }
}

/// <summary>
/// Where Vireo's interface has put its parts, in the window's pixels: the page's place, what lies over the page (menus,
/// suggestions, dialogs), the areas that drag the window, the clickable things inside those, and the window buttons.
/// </summary>
public sealed record ShellLayout(RECT Page, RECT[] Over, RECT[] Caption, RECT[] Interactive, RECT Min, RECT Max, RECT Close, bool Modal, double Scale)
{
    public static readonly ShellLayout Empty = new(default, [], [], [], default, default, default, false, 1);

    /// <summary>The room the interface keeps beside the page for the side panel (empty while it is closed).</summary>
    public RECT Drawer { get; init; }

    /// <summary>The whole top bar (tab row, toolbar, bookmarks), where it is laid out now (above the window while folded away).</summary>
    public RECT Bar { get; init; }

    /// <summary>The tab strip (the row of tabs, wherever it is: top, bottom, the side).</summary>
    public RECT Tabs { get; init; }

    /// <summary>How round the page's corners are, in pixels (0: square). The page is a sheet of its own beside a side tab list.</summary>
    public float PageCorner { get; init; }

    /// <summary>Reads the interface's layout message: rectangles in its own units (CSS pixels), with its pixel ratio.</summary>
    public static ShellLayout Parse(JsonElement m, RECT shellBounds)
    {
        var scale = m.TryGetProperty("dpr", out var d) && d.TryGetDouble(out var dv) && dv > 0 ? dv : 1;
        RECT One(string name)
        {
            if (!m.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != 4) return default;
            var v = a.EnumerateArray().Select(e => e.TryGetDouble(out var x) ? x : 0).ToArray();
            // Edges rounded the same way everywhere, so neighbouring parts meet without a gap or an overlap.
            return new RECT(shellBounds.Left + (int)Math.Round(v[0] * scale), shellBounds.Top + (int)Math.Round(v[1] * scale),
                shellBounds.Left + (int)Math.Round((v[0] + v[2]) * scale), shellBounds.Top + (int)Math.Round((v[1] + v[3]) * scale));
        }
        RECT[] Many(string name)
        {
            if (!m.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return [];
            var list = new List<RECT>();
            foreach (var r in a.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Array || r.GetArrayLength() != 4) continue;
                var v = r.EnumerateArray().Select(e => e.TryGetDouble(out var x) ? x : 0).ToArray();
                list.Add(new RECT(shellBounds.Left + (int)Math.Round(v[0] * scale), shellBounds.Top + (int)Math.Round(v[1] * scale),
                    shellBounds.Left + (int)Math.Round((v[0] + v[2]) * scale), shellBounds.Top + (int)Math.Round((v[1] + v[3]) * scale)));
                if (list.Count >= 256) break;
            }
            return [.. list];
        }
        var modal = m.TryGetProperty("modal", out var mo) && mo.ValueKind == JsonValueKind.True;
        var corner = m.TryGetProperty("radius", out var ra) && ra.TryGetDouble(out var rv) && double.IsFinite(rv) ? (float)Math.Clamp(rv * scale, 0, 48) : 0f;
        return new ShellLayout(One("page"), Many("over"), Many("caption"), Many("interactive"), One("min"), One("max"), One("close"), modal, scale)
        { Drawer = One("drawer"), Bar = One("bar"), Tabs = One("tabs"), PageCorner = corner };
    }
}
