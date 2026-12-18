using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// A site asking to use something (download several files at once, the camera, the microphone, the location...) that it has
// no answer for yet: Vireo asks in its own small card under the address field (the site card's look), not the engine's
// box with another browser's look. Block or Allow is remembered for the site, as other browsers do; closing the card
// answers "not now" (refused this time, asked again next time). One question at a time; a tab left or a page left takes
// its question away (refused this time).
public partial class MainWindow
{
    private sealed record PermissionAsk(BrowserTab Tab, CoreWebView2PermissionRequestedEventArgs Args, CoreWebView2Deferral Deferral, string Host, string Url);

    private readonly Queue<PermissionAsk> _asks = new();
    private PermissionAsk? _asking;
    private int _askRun;

    /// <summary>What a kind of request is, in words for the card ("wants to ...") and its glyph.</summary>
    private static (string What, string Glyph) PermissionWords(CoreWebView2PermissionKind kind) => kind switch
    {
        CoreWebView2PermissionKind.MultipleAutomaticDownloads => ("download several files", "\uE896"),
        CoreWebView2PermissionKind.Camera => ("use your camera", "\uE722"),
        CoreWebView2PermissionKind.Microphone => ("use your microphone", "\uE720"),
        CoreWebView2PermissionKind.Geolocation => ("know your location", "\uE707"),
        CoreWebView2PermissionKind.ClipboardRead => ("see what you copy", "\uE774"),
        CoreWebView2PermissionKind.OtherSensors => ("use this computer's motion sensors", "\uE774"),
        CoreWebView2PermissionKind.LocalFonts => ("use the fonts on this computer", "\uE774"),
        CoreWebView2PermissionKind.MidiSystemExclusiveMessages => ("control your MIDI devices", "\uE774"),
        CoreWebView2PermissionKind.WindowManagement => ("manage windows on your screens", "\uE774"),
        CoreWebView2PermissionKind.FileReadWrite => ("change files on this computer", "\uE774"),
        _ => ("use something on this computer", "\uE774"),
    };

    /// <summary>
    /// Asks in Vireo's own card. False: not asked here (the tab is not the one on screen, or the engine gave no way to wait
    /// for the answer): the engine then decides as before.
    /// </summary>
    private bool AskPermission(BrowserTab tab, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (tab != Active || !IsVisible || SelfTesting && !PermissionCardForTest) return false;
        var url = e.Uri.Length > 0 ? e.Uri : tab.Url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        CoreWebView2Deferral deferral;
        try { deferral = e.GetDeferral(); } catch { return false; }
        _asks.Enqueue(new PermissionAsk(tab, e, deferral, u.IsDefaultPort ? u.Host : $"{u.Host}:{u.Port}", url));
        if (_asking is null) AskNext();
        return true;
    }

    private void AskNext()
    {
        while (_asks.Count > 0)
        {
            var ask = _asks.Dequeue();
            if (ask.Tab != Active || !_tabs.Contains(ask.Tab)) { Answer(ask, CoreWebView2PermissionState.Deny, remember: false); continue; }
            _asking = ask;
            var (what, glyph) = PermissionWords(ask.Args.PermissionKind);
            // Opening the site card meanwhile takes this card's place: the question is then answered "not now".
            _pageInfoOpen = false;
            Shell.Post("card", new
            {
                id = "perm#" + ++_askRun,
                update = false,
                label = $"{ask.Host} wants to {what}",
                anchor = "#omnibox, #app-shield",
                dx = 0,
                dy = 6,
                width = 360,
                rows = new object[]
                {
                    new { k = "head", title = ask.Host, glyph, lineGlyph = glyph, line = $"Wants to {what}" },
                    new { k = "foot", buttons = new object[] { new { id = "block", text = "Block", style = "secondary" }, new { id = "allow", text = "Allow", style = "secondary" } } },
                },
            });
            return;
        }
        _asking = null;
    }

    /// <summary>The card's answer: Block or Allow (remembered for the site), or closed (not now).</summary>
    private void OnPermissionCard(string id, string action, System.Text.Json.JsonElement m)
    {
        if (_asking is not { } ask || id != "perm#" + _askRun) return;
        _asking = null;
        if (action == "closed") { Answer(ask, CoreWebView2PermissionState.Deny, remember: false); AskNext(); return; }
        if (action != "button") { _asking = ask; return; }
        var allow = Str(m, "row") == "allow";
        Shell.Post("card-close");
        Answer(ask, allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny, remember: true);
        AskNext();
    }

    /// <summary>A question whose tab is no longer the one on screen, or whose page went: refused this time, not remembered.</summary>
    private void DropPermissionAsk(BrowserTab? onScreen)
    {
        if (_asking is { } ask && ask.Tab != onScreen)
        {
            _asking = null;
            Shell.Post("card-close");
            Answer(ask, CoreWebView2PermissionState.Deny, remember: false);
            AskNext();
        }
    }

    private void Answer(PermissionAsk ask, CoreWebView2PermissionState state, bool remember)
    {
        try
        {
            ask.Args.State = state;
            try { ask.Args.SavesInProfile = remember; } catch { /* an older engine: remembered by Vireo below where it can */ }
            ask.Deferral.Complete();
        }
        catch (Exception x) when (x is InvalidOperationException or System.Runtime.InteropServices.COMException) { /* the page went away */ }
        var kind = ask.Args.PermissionKind;
        if (state == CoreWebView2PermissionState.Allow && kind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone) ask.Tab.InCall = true;
        // The kinds the site card shows keep Vireo's own record too, so the card and the engine agree.
        if (remember && kind is CoreWebView2PermissionKind.Camera or CoreWebView2PermissionKind.Microphone or CoreWebView2PermissionKind.Geolocation)
        {
            var to = state == CoreWebView2PermissionState.Allow ? SitePermission.Allow : SitePermission.Block;
            SiteSettings.Change(_settings, ask.Url, p => kind switch
            {
                CoreWebView2PermissionKind.Camera => p with { Camera = to },
                CoreWebView2PermissionKind.Microphone => p with { Microphone = to },
                _ => p with { Location = to },
            });
            _settings.Commit();
        }
    }

    /// <summary>For the self-test: its own permission checks use the card (other steps keep the engine's answers).</summary>
    internal static bool PermissionCardForTest;
    internal static readonly List<string> PermissionRequestsForTest = [];
    internal string? PermissionCardHostForTest => _asking?.Host;
    internal void AnswerPermissionCardForTest(bool allow) =>
        OnPermissionCard("perm#" + _askRun, "button", System.Text.Json.JsonDocument.Parse($"{{\"row\":\"{(allow ? "allow" : "block")}\"}}").RootElement);
}
