using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Small helpers the self-test uses to drive and inspect pages.
public partial class MainWindow
{
    internal async Task<string> EvalAsync(BrowserTab tab, string script) =>
        tab.View?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(script) : "null";

    internal async Task ReloadAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core) return;
        var done = new TaskCompletionSource();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            core.NavigationCompleted -= Handler;
            done.TrySetResult();
        }
        core.NavigationCompleted += Handler;
        core.Reload();
        await Task.WhenAny(done.Task, Task.Delay(10000));
    }

    internal CoreWebView2TrackingPreventionLevel TrackingLevelNow =>
        _tabs.Select(t => t.View?.CoreWebView2?.Profile).FirstOrDefault(p => p is not null)?.PreferredTrackingPreventionLevel ?? CoreWebView2TrackingPreventionLevel.None;

    /// <summary>Picks a choice by its label in the Settings page (its short list's entry), as a click would.</summary>
    internal async Task<bool> PickInSettingsAsync(string label)
    {
        var uses = _settingsUses;
        var picked = await SettingsEvalAsync("(() => { const L = " + JsonSerializer.Serialize(label) + "; for (const b of document.querySelectorAll('.k-choice')) { b.click(); " +
            "const item = [...document.querySelectorAll('.k-list .item')].find(i => i.querySelector('.label').textContent === L); if (item) { item.click(); return true; } } " +
            "document.body.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true })); return false; })()") == "true";
        for (var i = 0; picked && i < 40 && _settingsUses == uses; i++) await Task.Delay(25); // the choice has come to Vireo
        return picked;
    }

    internal bool HttpAllowedFor(string host) => _httpAllowed.Contains(host);

    internal MainWindow OpenPrivateWindowForTest()
    {
        var win = new MainWindow(true) { Profile = Profile, Left = Left + 40, Top = Top + 40, Width = Width, Height = Height };
        win.Show();
        return win;
    }

    internal bool BookmarkFilled => _bar.Bookmarked;
    internal int SuggestionCount => _suggestions.Count;
    internal bool SuggestionsOpen => _suggestShown;
    internal List<Suggestion> Suggestions => [.. _suggestions];
    internal string FirstSuggestionUrl => _suggestions.FirstOrDefault()?.Url ?? "";
    internal bool FirstSuggestionIsBookmark => _suggestions.FirstOrDefault()?.IsBookmark ?? false;

    internal void TypeInAddress(string text)
    {
        Address.Focus();
        _typed = true;
        _inlineArmed = false; // put in, not typed letter by letter: nothing is finished
        Address.Text = text;
    }

    internal void ClearAddressFocus() => FocusPage(Active?.View);

    internal string MediaBadge => _bar.MediaCount > 0 ? _bar.MediaCount.ToString() : "";

    internal async Task ShowMediaAndWait()
    {
        ShowMedia();
        await Task.Delay(900);
    }
}
