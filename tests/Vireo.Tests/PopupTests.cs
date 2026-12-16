using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class PopupTests
{
    private static PopupRequest Click(bool frame = false, bool other = false, bool ad = false) => new(true, frame, other, ad);
    private static PopupRequest NoClick(bool frame = false, bool other = false, bool ad = false) => new(false, frame, other, ad);

    [Fact]
    public void A_window_the_person_clicked_for_opens_even_with_a_sized_sign_in_window()
    {
        var policy = new PopupPolicy();
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(), blockPopups: true, blockAds: true));
    }

    [Fact]
    public void A_window_nobody_clicked_for_is_blocked_when_popups_are_blocked()
    {
        var policy = new PopupPolicy();
        Assert.Equal(PopupVerdict.BlockedNoClick, policy.Decide(NoClick(), true, true));
        Assert.Equal(PopupVerdict.Open, policy.Decide(NoClick(), blockPopups: false, blockAds: false));
    }

    [Fact]
    public void A_listed_ad_address_is_blocked_even_when_it_was_clicked_for()
    {
        var policy = new PopupPolicy();
        Assert.Equal(PopupVerdict.BlockedAd, policy.Decide(Click(ad: true), blockPopups: false, blockAds: true));
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(ad: true), blockPopups: true, blockAds: false));
    }

    [Fact]
    public void One_click_in_another_sites_frame_opens_one_window_not_a_chain_of_them()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var policy = new PopupPolicy(() => now);
        var request = Click(frame: true, other: true);
        Assert.Equal(PopupVerdict.Open, policy.Decide(request, true, true));
        now = now.AddMilliseconds(400);
        Assert.Equal(PopupVerdict.BlockedChain, policy.Decide(request, true, true));
        now = now.AddMilliseconds(400);
        Assert.Equal(PopupVerdict.BlockedChain, policy.Decide(request, true, true));
        now = now.Add(PopupPolicy.ChainWindow).AddMilliseconds(500);
        Assert.Equal(PopupVerdict.Open, policy.Decide(request, true, true)); // a fresh click later
    }

    [Fact]
    public void The_page_s_own_windows_are_never_treated_as_a_chain()
    {
        var policy = new PopupPolicy();
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(), true, true));
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(), true, true));
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(frame: true, other: false), true, true));
        Assert.Equal(PopupVerdict.Open, policy.Decide(Click(frame: true, other: false), true, true));
    }

    /// <summary>
    /// A script run with ExecuteScriptAsync counts as a click in the page, which may then open windows. What Vireo looks at by
    /// itself goes through EvaluateQuietlyAsync; only these files may use the other one (Vireo's own pages, what the person
    /// asked for, and the self-test's helpers).
    /// </summary>
    [Fact]
    public void Nothing_Vireo_does_by_itself_counts_as_a_click_in_a_page()
    {
        string[] allowed =
        [
            "PrismWidget.cs", "FrameCheck.cs", "PageView.cs", "MainWindow.EngineCalls.cs", "MainWindow.Grabber.cs", "MainWindow.Hooks.cs", "MainWindow.Layout.cs",
            "MainWindow.Look.cs", "MainWindow.Reader.cs", "MainWindow.SettingsPage.cs", "MainWindow.TestHooks.cs", "MainWindow.xaml.cs",
        ];
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(dir, "src", "Vireo"))) dir = System.IO.Path.GetDirectoryName(dir);
        var source = System.IO.Path.Combine(dir!, "src", "Vireo");
        var users = System.IO.Directory.EnumerateFiles(source, "*.cs", System.IO.SearchOption.AllDirectories)
            .Where(f => !f.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar) && !System.IO.Path.GetFileName(f).StartsWith("SelfTest", StringComparison.Ordinal))
            .Where(f => System.IO.File.ReadAllText(f).Contains(".ExecuteScriptAsync(", StringComparison.Ordinal))
            .Select(f => System.IO.Path.GetFileName(f)).Except(allowed).ToList();
        Assert.Empty(users);
        // Going Back past a restart is the only one in the window's main file.
        Assert.Equal(1, System.IO.File.ReadAllText(System.IO.Path.Combine(source, "MainWindow.xaml.cs")).Split(".ExecuteScriptAsync(").Length - 1);
    }
}
