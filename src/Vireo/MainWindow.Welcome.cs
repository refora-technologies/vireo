using System.Windows;
using System.Windows.Media;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The welcome page, shown once: on the first start, and once to people updating to the version that brings it. A short
/// tour (blocking, saving video, downloads, Page Grabber) and one question, the look. Skipping it changes nothing.
/// </summary>
public partial class MainWindow
{
    /// <summary>Raised when a new welcome should be shown again to everyone who saw the last one.</summary>
    internal const int WelcomeVersion = 5; // 3-5: Start with Windows (now on) and what Apps shows, on the last page
    internal const string WelcomePath = "/welcome.html";

    private bool WelcomeDue => !_private && !SelfTesting && _settings.WelcomeSeen < WelcomeVersion;

    /// <summary>The welcome, in the window's look (after the #, as the start page has it).</summary>
    private string WelcomeUrl => $"https://{StartHost}{WelcomePath}" + (App.LightLook ? "#light" : App.BlackLook ? "#black" : "");

    /// <summary>The welcome as the tab in front, after the restored tabs (or instead of an empty start page).</summary>
    private async Task OpenWelcomeAsync(bool inFront = true)
    {
        if (inFront && _tabs.Count == 1 && _tabs[0].IsStartPage && _tabs[0].View?.CoreWebView2 is { } core) { core.Navigate(WelcomeUrl); return; }
        if (_tabs.Any(t => IsWelcomeAddress(t.Url))) return; // already among the restored tabs
        var tab = await OpenTabAsync(WelcomeUrl, activate: inFront);
        if (!inFront && Active is { } shown) PlaceBeside(tab, shown); // the next tab after the one in front
    }

    internal static bool IsWelcome(CoreWebView2 core) => IsWelcomeAddress(core.Source);

    internal static bool IsWelcomeAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host == StartHost && u.AbsolutePath == WelcomePath;

    /// <summary>The welcome page's messages. Only the welcome page itself (Vireo's own file) is listened to.</summary>
    internal bool HandleWelcomeMessage(BrowserTab tab, CoreWebView2 core, JsonElement root, string type)
    {
        if (!type.StartsWith("welcome-", StringComparison.Ordinal) || !IsWelcome(core)) return false;
        switch (type)
        {
            case "welcome-hello":
                // Seen: it is not shown again, even if the tab is simply closed.
                if (_settings.WelcomeSeen < WelcomeVersion) { _settings.WelcomeSeen = WelcomeVersion; _settings.Commit(); }
                // Automatic follows Windows: the page shows the side it will be.
                // Start with Windows is shown as it is (on by default, see DecideStartWithWindows), and what Apps shows.
                try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "welcome", sysLight = App.WindowsAppsUseLight(), startup = AutoStart.IsOn("", AutoStartKey), appsHome = Controls.PrismWidget.Home })); } catch { /* the page went away */ }
                break;
            case "welcome-startup":
                SetStartWithWindows(root.TryGetProperty("on", out var st) && st.ValueKind == JsonValueKind.True);
                break;
            case "welcome-color-preview":
                // Shown, not chosen: the bird changes everywhere; nothing is saved until Continue.
                WearMark(root.TryGetProperty("theme", out var pv) && pv.GetString() == "windows");
                break;
            case "welcome-color":
                var theme = root.TryGetProperty("theme", out var th) && th.GetString() == "windows" ? "windows" : "vireo";
                WearMark(theme == "windows");
                if (_settings.ColorTheme != theme) { _settings.ColorTheme = theme; _settings.Commit(); }
                break;
            case "welcome-apps":
                Controls.PrismWidget.SetHome(root.TryGetProperty("home", out var h) && h.GetString() == "favs" ? "favs" : "all");
                break;
            case "welcome-look":
                var look = root.TryGetProperty("look", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                if (look is "system" or "light" or "dark" or "black") { _settings.Look = look; _settings.Commit(); }
                break;
            case "welcome-done":
                core.Navigate(StartPageUrl);
                // A new look is put on by starting again (the window's colours are set as it opens). The welcome tab
                // goes to the start page first, so the session brought back does not open the welcome again.
                if (LookNeedsRestart && !SelfTesting)
                {
                    void Gone(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Gone; RestartForLook(); }
                    core.NavigationCompleted += Gone;
                }
                break;
        }
        return true;
    }

    /// <summary>
    /// A pinned Vireo on the taskbar, and its Start menu and desktop shortcuts, wear the colours' bird too: the taskbar draws a
    /// pinned button from its shortcut, so the shortcut's icon is pointed at the grey or the teal one. Off the window's thread.
    /// </summary>
    internal static void ShowMarkOnShortcuts()
    {
        if (SelfTesting || Environment.ProcessPath is not { } exe) return;
        var icon = App.GreyMark && System.IO.File.Exists(App.IconPath) ? App.IconPath : exe;
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try { Services.Shell.RepointVireoShortcuts(exe, icon); }
            catch (Exception e) { App.Log("Shortcut icons", e); }
        });
    }

    /// <summary>
    /// Vireo's bird, teal or black-and-white, on everything at once (the window's corner, its tabs, the taskbar button, the
    /// icon by the clock), each fading softly into the new one. The welcome uses it to show the grey theme before it is chosen.
    /// </summary>
    internal static void WearMark(bool grey)
    {
        if (App.GreyMark == grey) return;
        var app = Application.Current;
        var old = app.Resources["AppMark"] as ImageSource;
        App.GreyMark = grey;
        var mark = (ImageSource)app.Resources[grey ? "AppMarkGrey" : "AppMarkTeal"];
        app.Resources["AppMark"] = mark;
        ImageSource? icon = null;
        try { icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(App.IconPath)); } catch { /* the exe's own */ }
        foreach (var w in EveryWindow)
        {
            foreach (var tab in w._tabs.Where(t => ReferenceEquals(t.Favicon, old))) tab.Favicon = mark;
            if (!w.IsApp && icon is not null) w.Icon = icon;
        }
        s_tray?.RefreshIcon();
        ShowMarkOnShortcuts();

        static void Swap(System.Windows.Controls.Image image, ImageSource mark)
        {
            if (Motion.Reduced) { image.Source = mark; return; }
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140));
            fadeOut.Completed += (_, _) =>
            {
                image.Source = mark;
                image.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(260)));
            };
            image.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }
    }

    /// <summary>Whether the look saved differs from the one this window opened in.</summary>
    internal bool LookNeedsRestart =>
        App.LookFor(_settings.Look) != App.CurrentLook
        || (_settings.ColorTheme == "windows") != App.WindowsTheme;

    /// <summary>For tests: whether the welcome is due for this window's profile.</summary>
    internal bool WelcomeIsDue => _settings.WelcomeSeen < WelcomeVersion;
    internal Task OpenWelcomeForTestAsync() => OpenWelcomeAsync();
}
