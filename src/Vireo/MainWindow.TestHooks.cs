using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using Vireo.Host;
using Vireo.Services;

namespace Vireo;

// For the self-test: what the window's interface shows, asked of the interface itself (Shell/*), and what Windows makes of
// points of the window.
public partial class MainWindow
{
    /// <summary>For the README pictures: a start page with nothing left over from the other test steps.</summary>
    internal void ForgetForShowcase()
    {
        ClearLearned();
        _library.ClearHistory();
        foreach (var w in s_windows) w._recentlyClosed.Clear();
    }

    /// <summary>For the self-test: presses a button of the last notice (Undo, Restore...), shown or waiting its turn.</summary>
    internal bool PressToastActionForTest(int i)
    {
        if (LastToastActionsForTest is not { } a || i < 0 || i >= a.Length) return false;
        a[i].Do();
        return true;
    }

    /// <summary>For the self-test: the profile's folder (where session.json and the kept sessions are).</summary>
    internal string DataFolderForTest => _dataFolder;

    /// <summary>For the self-test: this profile's habits (to give the start page something to suggest).</summary>
    internal Habits HabitsForTest => HabitsNow;

    // For the self-test of the picks built 2026-12-15: groups, sleep by hand, the start page's look.
    internal void FoldGroupForTest(Models.TabGroup g, bool? fold = null) => FoldGroup(g, fold);
    internal Task CloseGroupForTestAsync(Models.TabGroup g) => CloseGroupAsync(g);
    internal void UngroupForTest(Models.TabGroup g) => Ungroup(g);
    internal void AddToGroupForTest(Models.BrowserTab t, Models.TabGroup g) => AddToGroup(t, g);
    internal void RemoveFromGroupForTest(Models.BrowserTab t) => RemoveFromGroup(t);
    internal Task ReopenClosedForTestAsync() => ReopenClosedAsync();
    internal bool CanSleepByHandForTest(Models.BrowserTab t) => CanSleepByHand(t);
    internal Task SleepByHandForTestAsync(Models.BrowserTab t) => SleepByHandAsync(t);
    internal Task WakeForTestAsync(Models.BrowserTab t) => WakeAsync(t);
    internal StartLook StartLookForTest => _settings.StartPage;
    internal void SendHomeForTest() { _homeExtrasKey = ""; SendHome(); }

    /// <summary>For the self-test: Recently closed emptied (a test window's close leaves an entry).</summary>
    internal void ClearRecentlyClosedForTest() => _recentlyClosed.Clear();

    /// <summary>Runs a script in the interface and reads its answer (JSON) as <typeparamref name="T"/>.</summary>
    internal void ShowErrorPageForTest(Models.BrowserTab tab, ErrorKind kind, string asked) { if (tab.View?.CoreWebView2 is { } core) ShowErrorPage(tab, core, kind, asked, kind == ErrorKind.Offline ? "ERR_INTERNET_DISCONNECTED" : "HTTPS not offered"); }
    internal async Task<T?> ShellQueryAsync<T>(string script)
    {
        if (Shell.CoreWebView2 is not { } core) { Console.WriteLine("SHELL  query: the interface has no engine"); return default; }
        try { return JsonSerializer.Deserialize<T>(await core.ExecuteScriptAsync(script)); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            Console.WriteLine($"SHELL  query failed: {e.GetType().Name}: {e.Message.Split((char)10)[0]}");
            return default;
        }
    }

    /// <summary>A point of the window's inside (device-independent units) on the screen, in pixels (as WPF's PointToScreen).</summary>
    internal Point PointToScreen(Point inside)
    {
        var p = new Win32.POINT((int)Math.Round(inside.X * Scale), (int)Math.Round(inside.Y * Scale));
        if (Handle != IntPtr.Zero) Win32.ClientToScreen(Handle, ref p);
        return new Point(p.X, p.Y);
    }

    /// <summary>The tabs drawn big enough to be seen (each one, wherever the strip is).</summary>
    internal Task<int> VisibleTabHeadersAsync() => ShellQueryAsync<int>(
        "[...document.querySelectorAll('#tabs .tab')].filter(t => { const r = t.getBoundingClientRect(); return r.width > 20 && r.height > 20; }).length");

    /// <summary>How wide the side list of tabs is (CSS pixels; 0 when it is not shown).</summary>
    internal Task<double> SideWidthAsync() => ShellQueryAsync<double>(
        "(() => { const e = document.getElementById('side-tabs'); return e && !e.hidden ? e.getBoundingClientRect().width : 0; })()");

    /// <summary>The active tab against the strip's visible part: its left and right edges, and the width shown.</summary>
    internal async Task<(double Left, double Right, double Shown)> ActiveTabInRowAsync()
    {
        var r = await ShellQueryAsync<double[]>(
            "(() => { const s = document.getElementById('tabs'), t = s.querySelector('.tab.active'); if (!t) return [0, 0, 0]; const a = s.getBoundingClientRect(), b = t.getBoundingClientRect(); return [b.left - a.left, b.right - a.left, s.clientWidth]; })()");
        return r is { Length: 3 } ? (r[0], r[1], r[2]) : (0, 0, 0);
    }

    /// <summary>The keys the main menu shows for a command (null: no such line).</summary>
    internal string? MainMenuKeyForTest(string id) => MainMenuItems().FirstOrDefault(i => i.Id == id)?.Key;

    /// <summary>The open menu's height (CSS pixels; 0: none open).</summary>
    internal Task<double> MenuHeightAsync() => ShellQueryAsync<double>(
        "(() => { const m = document.querySelector('#layer .menu'); return m ? m.getBoundingClientRect().height : 0; })()");

    /// <summary>
    /// The buttons a screen reader could not name: the window's own and the open menu's (the menu is opened for it). A name
    /// is an aria-label, a label it points to, or words (an icon font's glyph alone is no name).
    /// </summary>
    internal async Task<List<string>> NamelessButtonsAsync()
    {
        ShowMenu();
        await Task.Delay(400);
        var list = await ShellQueryAsync<List<string>>("""
            (() => {
              const words = s => (s || '').replace(/[\uE000-\uF8FF]/g, '').trim();
              const seen = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0 && getComputedStyle(e).visibility !== 'hidden'; };
              const named = e => words(e.getAttribute('aria-label')) || (e.getAttribute('aria-labelledby') || '').split(' ').some(id => words(document.getElementById(id)?.textContent)) || words(e.textContent);
              return [...document.querySelectorAll('button, [role=button], [role=menuitem], [role=menuitemcheckbox], [role=tab]')]
                .filter(e => seen(e) && !named(e)).map(e => `${e.id || e.className || e.tagName} '${e.textContent.trim()}'`);
            })()
            """);
        HideMenu();
        return list ?? ["(the interface did not answer)"];
    }

    /// <summary>
    /// What Windows makes of the window's top pixel over a tab and over the close button (12 = the top edge, which resizes),
    /// and just outside its left, right and bottom edges beside the page (10, 11 and 15 resize).
    /// </summary>
    internal async Task<(int OverTab, int OverClose, int Left, int Right, int Bottom, string Frame)> EdgesAsync()
    {
        var x = await ShellQueryAsync<double[]>(
            "(() => { const t = document.querySelector('#tabs .tab'), c = document.getElementById('close'); const m = e => e ? (e.getBoundingClientRect().left + e.getBoundingClientRect().right) / 2 : -1; return [m(t), m(c)]; })()") ?? [-1, -1];
        var top = PointToScreen(new Point(0, 0)).Y + 1;
        Point TopAt(double cssX) => new(PointToScreen(new Point(cssX, 0)).X, top);
        var page = _frame.PageArea;
        // Asked of this window itself (the test's main window stays on top of the others and may lie over this one).
        var a = new Win32.POINT(page.Left, page.Top);
        var b = new Win32.POINT(page.Right, page.Bottom);
        Win32.ClientToScreen(Handle, ref a);
        Win32.ClientToScreen(Handle, ref b);
        var mid = (a.Y + b.Y) / 2.0;
        return (x[0] < 0 ? 0 : Native.HitTest(Handle, TopAt(x[0])), x[1] < 0 ? 0 : Native.HitTest(Handle, TopAt(x[1])),
            Native.HitTest(Handle, new Point(a.X - 3, mid)), Native.HitTest(Handle, new Point(b.X + 2, mid)),
            Native.HitTest(Handle, new Point((a.X + b.X) / 2.0, b.Y + 2)),
            $"page {a.X},{a.Y}..{b.X},{b.Y}; top {top:0}; window {(Native.TryWindowRect(Handle, out var wr) ? $"{wr.Left},{wr.Top}..{wr.Right},{wr.Bottom}" : "?")}; scale {Scale}; under top {Native.WindowAtForTest(TopAt(x[0]))}; children: " +
            string.Join(" | ", Native.ChildWindowsForTest(Handle).Select(c => $"{c.Class} {(c.Visible ? "shown" : "hidden")} {c.Place.Left},{c.Place.Top}..{c.Place.Right},{c.Place.Bottom}")));
    }

    /// <summary>Where a popup's card sits against a rectangle of the screen (device-independent units): the four gaps.</summary>
    private (double Left, double Top, double Right, double Bottom) CardAgainst(Popup? popup, Rect against)
    {
        if (popup is null || UiKit.CardOf<FrameworkElement>(popup) is not { IsVisible: true } card || PresentationSource.FromVisual(card) is not { } source)
            return (double.NaN, double.NaN, double.NaN, double.NaN);
        var m = source.CompositionTarget!.TransformToDevice;
        var tl = card.PointToScreen(new Point(0, 0));
        var br = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
        return (tl.X / m.M11 - against.Left, tl.Y / m.M22 - against.Top, against.Right - br.X / m.M11, against.Bottom - br.Y / m.M22);
    }

    /// <summary>The page card against the address field (which it hangs under): left and top gaps (NaN: not shown).</summary>
    internal async Task<(double Left, double Top)> PageCardPlaceAsync()
    {
        var r = await ShellQueryAsync<double[]>(
            "(() => { const c = document.querySelector('.c-card'), o = document.getElementById('omnibox'); if (!c || !o) return null; const a = c.getBoundingClientRect(), b = o.getBoundingClientRect(); return [a.left - b.left, a.top - b.top]; })()");
        return r is { Length: 2 } ? (r[0], r[1]) : (double.NaN, double.NaN);
    }

    /// <summary>The Ctrl+K box against the page: left, top and right gaps (NaN: not shown).</summary>
    internal async Task<(double Left, double Top, double Right)> PalettePlaceAsync()
    {
        var r = await ShellQueryAsync<double[]>(
            "(() => { const c = document.getElementById('palette'), p = document.getElementById('page'); if (!c || !p) return null; const a = c.getBoundingClientRect(), b = p.getBoundingClientRect(); return [a.left - b.left, a.top - b.top, b.right - a.right]; })()");
        return r is { Length: 3 } ? (r[0], r[1], r[2]) : (double.NaN, double.NaN, double.NaN);
    }

    /// <summary>For tests: the profile's name and colour band the toolbar shows (null: one profile, nothing shown).</summary>
    internal (string? Name, string? Band) ProfileShown => (_bar.ProfileName, _bar.ProfileBand);

    /// <summary>For tests: whether the window's interface wears a profile colour, and which.</summary>
    internal Task<string?> ProfileBandDrawnAsync() => ShellQueryAsync<string>(
        "document.documentElement.classList.contains('profiled') ? getComputedStyle(document.documentElement).getPropertyValue('--profile').trim() : ''");
}
