using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Vireo.Services;

namespace Vireo;

/// <summary>
/// "What's new", a page of its own (Assets/whatsnew.html): each bigger thing a version brings, at work in a small picture, with
/// a way to try the real one, and the rest as a list. Shown once: after the update to the version it is about, and, to someone
/// new, right after the welcome. A version it is not about (a patch) has the start page's small card instead
/// (<see cref="WhatsNew"/>).
/// </summary>
public partial class MainWindow
{
    /// <summary>The version the page is about (major.minor), the same as the page's own vireo-version mark.</summary>
    internal const string WhatsNewPageFor = "1.3";
    internal const string WhatsNewPath = "/whatsnew.html";

    private string WhatsNewUrl => $"https://{StartHost}{WhatsNewPath}" + (App.LightLook ? "#light" : App.BlackLook ? "#black" : "");

    internal static bool IsWhatsNewAddress(string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host == StartHost && u.AbsolutePath == WhatsNewPath;

    /// <summary>Is the page about this Vireo?</summary>
    internal static bool HasWhatsNewPage => MinorOf(Updater.Label(Updater.Current)) == WhatsNewPageFor;

    /// <summary>"1.3" of "1.3.2".</summary>
    internal static string MinorOf(string version) => string.Join('.', version.Split('.').Take(2));

    /// <summary>
    /// Is the page to be shown at this start? <paramref name="seen"/>: the version (major.minor) whose page was shown last, kept
    /// apart from the small card's (<see cref="Settings.WhatsNewSeen"/>), so a Vireo that had this version before the page
    /// was made shows it too. Someone new gets it after the welcome instead. A patch of the same version does not bring it again.
    /// </summary>
    internal static bool WhatsNewPageIsDue(string current, string seen, bool someoneNew) =>
        !someoneNew && MinorOf(current) == WhatsNewPageFor && seen != WhatsNewPageFor;

    private bool WhatsNewPageDue => !_private && WhatsNewPageIsDue(Updater.Label(Updater.Current), _settings.WhatsNewPageSeen, _settings.IsNew || WelcomeIsDue);

    /// <summary>The page as the tab in front (or the next one, when a link was being opened or Windows started Vireo).</summary>
    internal async Task OpenWhatsNewAsync(bool inFront = true)
    {
        if (_tabs.FirstOrDefault(t => IsWhatsNewAddress(t.View?.CoreWebView2?.Source)) is { } there) { if (inFront) await ActivateAsync(there); return; }
        if (inFront && Active is { IsStartPage: true } blank && blank.View?.CoreWebView2 is { } core && IsOwnStartPage(blank, core.Source)) { core.Navigate(WhatsNewUrl); return; }
        var tab = await OpenTabAsync(WhatsNewUrl, activate: inFront);
        if (!inFront && Active is { } shown) PlaceBeside(tab, shown);
    }

    private bool _freshFromWelcome;

    /// <summary>The welcome is over: what is new in this version comes next, then the start page.</summary>
    private void AfterWelcome(CoreWebView2 core)
    {
        _freshFromWelcome = HasWhatsNewPage;
        core.Navigate(HasWhatsNewPage ? WhatsNewUrl : StartPageUrl);
    }

    /// <summary>The page's messages (only from the page itself, in the top frame: see OnPageMessage).</summary>
    private void HandleWhatsNewMessage(CoreWebView2 core, JsonElement root, string type)
    {
        string Word(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        switch (type)
        {
            case "new-hello":
                // Seen: it does not come again, even if the tab is simply closed.
                var version = Updater.Label(Updater.Current);
                if (_settings.WhatsNewSeen != version || _settings.WhatsNewPageSeen != WhatsNewPageFor)
                {
                    (_settings.WhatsNewSeen, _settings.WhatsNewPageSeen) = (version, WhatsNewPageFor);
                    _settings.Commit();
                }
                var notes = ReleaseNotes.Parse(ReleaseNotes.Bundled(), ReleaseNotes.Platform.Desktop);
                try
                {
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(new
                    {
                        t = "new", version, fresh = _freshFromWelcome, playerStyle = AppsNowPlayingStyle,
                        sideTabs = _settings.TabSide is TabSide.Left or TabSide.Right, notes = notes.Count == 0 ? null : ReleaseNotes.ToHtml(notes),
                    }));
                }
                catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the page went away */ }
                _freshFromWelcome = false;
                break;
            case "new-set":
                // The real settings, at once, as in Settings.
                if (Word("k") == "playerStyle") AppsNowPlayingStyle = Word("v");
                else if (Word("k") == "sideTabs") SetTabSide(root.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True ? TabSide.Left : TabSide.Top);
                break;
            case "new-open":
                // After the page's message has returned (what opens may wait on the engine).
                var what = Word("what");
                Dispatcher.BeginInvoke(() =>
                {
                    switch (what)
                    {
                        case "downloads": HookStudio(); ShowStudio(); break;
                        case "apps": Controls.PrismWidget.ShowWidget(); break;
                        case "start": _ = OpenTabAsync(null); break;
                        case "extensions": ShowExtensions(); break;
                        case "profiles": ShowProfiles(); break;
                    }
                });
                break;
            case "new-done":
                core.Navigate(StartPageUrl);
                break;
        }
    }
}
