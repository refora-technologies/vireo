using System.Runtime.InteropServices;
using System.Text.Json;
using Vireo.Models;
using Vireo.Services;

namespace Vireo;

// Smarter tab sleeping (Services/TabSleepPolicy): hidden tabs pause by how much they are used, and are freed only when
// Windows runs low on memory, one at a time, the least used first, never one holding text you have not sent.
public partial class MainWindow
{
    private SleepMode SleepModeNow => TabSleepPolicy.ModeOf(_settings.TabSleep);

    /// <summary>For the self-test: Windows' memory as the test says (available, total), never the computer's own.</summary>
    internal static Func<(long Available, long Total)>? MemoryForTest;

    private static DateTime s_memoryCheckedAt;

    /// <summary>How much memory Windows has free and in all, read straight from Windows (or the test's stand-in).</summary>
    internal static (long Available, long Total) WindowsMemory()
    {
        if (MemoryForTest is { } test) return test();
        // A self-test never goes by this computer's own memory, even before its first step sets the stand-in.
        if (InSelfTest) return SelfTest.PlentyOfMemory();
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? ((long)status.AvailPhys, (long)status.TotalPhys) : (0, 0);
    }

    /// <summary>Windows' battery saver is on: a reason to pause tabs sooner.</summary>
    private static bool BatterySaverOn()
    {
        try { return Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On; }
        catch (Exception e) when (e is COMException or InvalidOperationException or TypeLoadException) { return false; }
    }

    /// <summary>The host a tab is on, without "www." (what "Never sleep these sites" lists).</summary>
    internal static string SleepHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Length > 0 ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host).ToLowerInvariant() : "";

    private SleepTab SleepFactsOf(BrowserTab tab)
    {
        var f = tab.Facts;
        var host = SleepHost(tab.Url);
        return new SleepTab(tab.Life, tab.HiddenSince is { } since ? DateTime.UtcNow - since : TimeSpan.Zero, tab.ShownCount,
            f.IsPlayingAudio, f.IsLoading, f.HasAddress, f.IsPinned,
            Calling: tab.InCall || tab.Capturing != CaptureKind.None,
            KeptAwake: host.Length > 0 && _settings.KeepAwakeSites.Contains(host),
            Notifier: Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) && TabSleepPolicy.IsNotifier(u.Host));
    }

    /// <summary>The sweep: pauses the hidden tabs whose time has come; then, from the first window, frees one if Windows is low.</summary>
    private async Task SweepSmartAsync()
    {
        var mode = SleepModeNow;
        var saver = BatterySaverOn();
        foreach (var tab in _tabs.ToList())
        {
            if (tab == Active || tab.HiddenSince is null || !TabSleepPolicy.ShouldPause(SleepFactsOf(tab), mode, saver)) continue;
            await SuspendAsync(tab);
            await Task.Delay(30); // one at a time, with a breath for clicks and keys in between
        }
        if (s_windows.FirstOrDefault(w => !w._private && !w.IsApp) == this && DateTime.UtcNow - s_memoryCheckedAt >= TimeSpan.FromSeconds(10))
        {
            s_memoryCheckedAt = DateTime.UtcNow;
            await FreeOneForMemoryAsync(mode);
        }
    }

    /// <summary>
    /// When Windows runs low: the least used hidden tab of any window is freed (one per check, so it stays gentle). A page
    /// holding text you typed and have not sent is passed over.
    /// </summary>
    internal async Task<BrowserTab?> FreeOneForMemoryAsync(SleepMode mode)
    {
        var (available, total) = WindowsMemory();
        var memory = TabSleepPolicy.Memory(available, total, mode);
        if (memory == MemoryState.Plenty) return null;
        var all = s_windows.Where(w => !w._private).SelectMany(w => w._tabs.Where(t => t != w.Active).Select(t => (w, t))).ToList();
        var skip = new HashSet<BrowserTab>();
        for (var tries = 0; tries < 3; tries++)
        {
            var candidates = all.Where(x => !skip.Contains(x.t)).ToList();
            if (TabSleepPolicy.NextToFree([.. candidates.Select(x => x.w.SleepFactsOf(x.t))], memory, mode) is not { } i) return null;
            var (win, tab) = candidates[i];
            if (await HasUnsentTextAsync(tab)) { skip.Add(tab); continue; }
            win.Discard(tab);
            tab.FreedForMemory = true;
            return tab;
        }
        return null;
    }

    /// <summary>Text typed into the page and not sent (a field changed from what the page put there): freeing it would lose it.</summary>
    private static async Task<bool> HasUnsentTextAsync(BrowserTab tab)
    {
        if (tab.View?.CoreWebView2 is not { } core) return false;
        try
        {
            var answer = await core.ExecuteScriptAsync(
                "(()=>{for(const e of document.querySelectorAll('textarea,input:not([type]),input[type=text],input[type=search],input[type=email],input[type=url]'))" +
                "if(e.value&&e.value!==e.defaultValue)return true;" +
                "for(const e of document.querySelectorAll('[contenteditable=\"\"],[contenteditable=true]'))if(e===document.activeElement&&e.textContent.trim())return true;return false})()");
            return answer == "true";
        }
        catch (Exception e) when (e is InvalidOperationException or COMException) { return false; } // the page is gone or restarting: nothing to lose
    }

    /// <summary>What sleeping is doing now: tabs paused and closed to free memory (every window), and Windows' free memory.</summary>
    internal static (int Paused, int Freed, long Free) SleepStatus()
    {
        var tabs = s_windows.Where(w => !w._private).SelectMany(w => w._tabs).ToList();
        return (tabs.Count(t => t.Life == TabLife.Suspended), tabs.Count(t => t.Life == TabLife.Discarded && t.FreedForMemory), WindowsMemory().Available);
    }

    /// <summary>"3 paused, 1 closed to free memory" (empty when nothing sleeps).</summary>
    internal static string SleepSummary(int paused, int freed) =>
        string.Join(", ", new[] { paused > 0 ? $"{paused} paused" : null, freed > 0 ? $"{freed} closed to free memory" : null }.Where(x => x is not null));

    // ---- Never sleep these sites ----

    internal void ShowKeepAwake() => OpenPanel("Never sleep these sites", KeepAwakeBody);

    private static bool IsSiteName(string host) => host.Contains('.') || host == "localhost";

    /// <summary>Adds a site to "Never sleep these sites" (a host or an address; "www." dropped). False when it is not a site.</summary>
    internal bool KeepAwake(string site, bool on)
    {
        var text = site.Trim();
        var host = SleepHost(text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text);
        if (!IsSiteName(host)) return false;
        var list = _settings.KeepAwakeSites;
        if (on && !list.Contains(host)) list.Add(host);
        else if (!on) list.Remove(host);
        _settings.Commit();
        RefreshPanel("Never sleep these sites");
        return true;
    }

    private IEnumerable<UiNode?> KeepAwakeBody(Ui ui)
    {
        var list = _settings.KeepAwakeSites;
        var open = s_windows.Where(w => !w._private).SelectMany(w => w._tabs).Where(t => !t.IsStartPage).Select(t => SleepHost(t.Url))
            .Where(h => IsSiteName(h) && !list.Contains(h)).Distinct().OrderBy(h => h).Take(12).ToList();
        UiNode SiteRow(string host, UiNode action) => ui.Columns("minmax(0, 1fr) auto",
            ui.Text(host, 13, trim: true).With("self", "center"), action).Margin(14, 8, 10, 8);
        yield return ui.Scroll(
            ui.Muted("These sites are never paused or closed to free memory, whatever happens. For mail, chat and music."),
            ui.Card(ui.Stack(
                ui.Text("Add a site", 12, color: "Text2").Margin(0, 0, 0, 6),
                ui.Input("", _ => { }, max: 120, placeholder: "For example, mail.google.com", label: "Site to keep awake",
                    enter: text => { if (!KeepAwake(text, true)) ShowToast("Not a site", "Type a site's name, for example mail.google.com", isError: true); })).Margin(14, 12, 14, 14)).Margin(0, 14, 0, 0),
            list.Count > 0 ? ui.Heading("Kept awake") : null,
            list.Count > 0 ? ui.Card([.. list.Select(h => SiteRow(h, ui.IconButton(0xE711, () => KeepAwake(h, false), $"Let {h} sleep again", size: 30, glyphSize: 12)))]) : null,
            open.Count > 0 ? ui.Heading("Sites open now") : null,
            open.Count > 0 ? ui.Card([.. open.Select(h => SiteRow(h, ui.Button("Keep awake", () => KeepAwake(h, true))))]) : null
        ).Padding(20, 0, 20, 24);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
