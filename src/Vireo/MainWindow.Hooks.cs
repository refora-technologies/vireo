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

    /// <summary>Picks a choice by its label in the Settings page or the open panel (a short list's entry, or a segment).</summary>
    internal bool PickInPanel(string label)
    {
        bool Find(System.Windows.DependencyObject parent)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.RadioButton r && Equals(r.Content, label)) { r.IsChecked = true; return true; }
                if (child is System.Windows.Controls.Button { Tag: UiKit.ChoiceTag tag } && tag.Pick.TryGetValue(label, out var pick)) { pick(); return true; }
                if (Find(child)) return true;
            }
            return false;
        }
        if (SettingsShowing) SettingsHost.UpdateLayout(); // a page just shown is laid out first
        return (SettingsShowing && Find(SettingsHost)) || (_drawer?.Body is { } body && Find(body));
    }

    internal System.Windows.DependencyObject? DrawerBodyForTest => _drawer?.Body;


    internal bool HttpAllowedFor(string host) => _httpAllowed.Contains(host);

    internal MainWindow OpenPrivateWindowForTest()
    {
        var win = new MainWindow(true) { Left = Left + 40, Top = Top + 40, Width = Width, Height = Height };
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
