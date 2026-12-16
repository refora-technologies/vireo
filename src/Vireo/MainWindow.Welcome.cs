using System.Windows;
using System.Windows.Media;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// The welcome page, shown once, to someone new: what Vireo is (blocking, saving video, Page Grabber), its two other
/// programs (Vireo Downloads and Apps) with the choices that matter for each beside it, and the look. Skipping it changes
/// nothing. An update does not bring it back.
/// </summary>
public partial class MainWindow
{
    /// <summary>Which welcome someone saw (kept in the settings). Only a person who never saw one gets it (<see cref="WelcomeIsDue"/>).</summary>
    internal const int WelcomeVersion = 6; // 6: Vireo Downloads and Apps have sections of their own, with their choices
    internal const string WelcomePath = "/welcome.html";

    private bool WelcomeDue => !_private && !SelfTesting && WelcomeIsDue;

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
        string Word(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        switch (type)
        {
            case "welcome-hello":
                // Seen: it is not shown again, even if the tab is simply closed.
                if (_settings.WelcomeSeen < WelcomeVersion) { _settings.WelcomeSeen = WelcomeVersion; _settings.Commit(); }
                TellWelcome(core);
                break;
            case "welcome-set":
                SetFromWelcome(Word("k"), root.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True, Word("v"));
                break;
            case "welcome-folder":
                // After the page's message has returned: a dialog inside it would hold the engine still while it is open.
                Dispatcher.BeginInvoke(() =>
                {
                    var now = SettingsNow;
                    var dialog = new Microsoft.Win32.OpenFolderDialog { InitialDirectory = now.DownloadFolder, Title = "Where should downloads go?" };
                    if (dialog.ShowDialog(DialogOwner) != true) return;
                    now.DownloadFolder = dialog.FolderName;
                    now.Commit();
                    TellWelcome(core);
                });
                break;
            case "welcome-open":
                // The real thing, to try it (it stays open beside the tour).
                if (Word("what") == "apps") Dispatcher.BeginInvoke(() => Controls.PrismWidget.ShowWidget());
                else if (Word("what") == "downloads") Dispatcher.BeginInvoke(() => { HookStudio(); ShowStudio(); });
                break;
            case "welcome-color-preview":
                // Shown, not chosen: the bird changes everywhere; nothing is saved until Continue.
                WearMark(root.TryGetProperty("theme", out var pv) && pv.GetString() == "windows");
                break;
            case "welcome-color":
                var theme = root.TryGetProperty("theme", out var th) && th.GetString() == "windows" ? "windows" : "vireo";
                WearMark(theme == "windows");
                if (_settings.ColorTheme != theme) { _settings.ColorTheme = theme; _settings.Commit(); }
                App.ChangeLook(_settings.Look, theme);
                break;
            case "welcome-look":
                var look = root.TryGetProperty("look", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                if (look is "system" or "light" or "dark" or "black") { _settings.Look = look; _settings.Commit(); App.ChangeLook(look, _settings.ColorTheme); }
                break;
            case "welcome-done":
                core.Navigate(StartPageUrl);
                break;
        }
        return true;
    }

    /// <summary>
    /// The choices of the tour as they are now: where downloads go and what the downloader does, Apps' key and what it shows,
    /// starting with Windows (on by default, see DecideStartWithWindows). Automatic follows Windows: the page shows the side it
    /// will be.
    /// </summary>
    private static void TellWelcome(CoreWebView2 core)
    {
        var s = SettingsNow;
        var key = Shortcuts.Label("apps");
        try
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                t = "welcome", sysLight = App.WindowsAppsUseLight(), startup = AutoStart.IsOn("", AutoStartKey),
                folder = s.DownloadFolder, manager = s.DownloadManager, offer = s.WatchClipboard, torrents = s.Torrents,
                keys = s.GlobalShortcuts, key, keyTaken = s.GlobalShortcuts && Controls.PrismWidget.TakenElsewhere.Contains(key),
                home = Controls.PrismWidget.Home, player = AppsNowPlaying,
            }));
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the page went away */ }
    }

    /// <summary>One of the tour's switches: the same settings as in Settings and in the programs' own options, in effect at once.</summary>
    private void SetFromWelcome(string what, bool on, string value)
    {
        var s = SettingsNow;
        switch (what)
        {
            case "startup": SetStartWithWindows(on); break;
            case "manager": s.DownloadManager = on; s.Commit(); ApplyDownloadManagerChoices(); break;
            case "offer": s.WatchClipboard = on; s.Commit(); ApplyDownloadManagerChoices(); break;
            case "torrents": s.Torrents = on; s.Commit(); break;
            case "keys": s.GlobalShortcuts = on; s.Commit(); Controls.PrismWidget.RegisterHotkeys(); break;
            case "home": Controls.PrismWidget.SetHome(value == "favs" ? "favs" : "all"); break;
            case "player": AppsNowPlaying = value == "open" ? "open" : "island"; break;
        }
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

    /// <summary>Nobody has seen a welcome here yet (someone new).</summary>
    internal bool WelcomeIsDue => _settings.WelcomeSeen <= 0;
    internal Task OpenWelcomeForTestAsync() => OpenWelcomeAsync();
}
