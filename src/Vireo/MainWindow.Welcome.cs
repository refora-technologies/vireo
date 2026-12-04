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
    internal const int WelcomeVersion = 4; // 3-4: Start with Windows (now on) and what Apps shows, on the last page
    internal const string WelcomePath = "/welcome.html";

    private bool WelcomeDue => !_private && !SelfTesting && _settings.WelcomeSeen < WelcomeVersion;

    /// <summary>The welcome, in the window's look (after the #, as the start page has it).</summary>
    private string WelcomeUrl => $"https://{StartHost}{WelcomePath}" + (App.LightLook ? "#light" : "");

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
                try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "welcome", sysLight = App.WindowsAppsUseLight(), startup = AutoStart.IsOn(App.ProfileId, AutoStartKey), appsHome = Controls.PrismWidget.Home })); } catch { /* the page went away */ }
                break;
            case "welcome-startup":
                SetStartWithWindows(root.TryGetProperty("on", out var st) && st.ValueKind == JsonValueKind.True);
                break;
            case "welcome-color":
                var theme = root.TryGetProperty("theme", out var th) && th.GetString() == "windows" ? "windows" : "vireo";
                if (_settings.ColorTheme != theme) { _settings.ColorTheme = theme; _settings.Commit(); }
                break;
            case "welcome-apps":
                Controls.PrismWidget.SetHome(root.TryGetProperty("home", out var h) && h.GetString() == "favs" ? "favs" : "all");
                break;
            case "welcome-look":
                var look = root.TryGetProperty("look", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                if (look is "system" or "light" or "dark") { _settings.Look = look; _settings.Commit(); }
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

    /// <summary>Whether the look saved differs from the one this window opened in.</summary>
    internal bool LookNeedsRestart =>
        (_settings.Look == "light" || (_settings.Look == "system" && App.WindowsAppsUseLight())) != App.LightLook
        || (_settings.ColorTheme == "windows") != App.WindowsTheme;

    /// <summary>For tests: whether the welcome is due for this window's profile.</summary>
    internal bool WelcomeIsDue => _settings.WelcomeSeen < WelcomeVersion;
    internal Task OpenWelcomeForTestAsync() => OpenWelcomeAsync();
}
