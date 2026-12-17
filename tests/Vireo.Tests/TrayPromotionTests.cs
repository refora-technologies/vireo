using Microsoft.Win32;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// "Keep next to the clock", written into a test key of its own shaped like Windows 11's NotifyIconSettings list: the real
/// list is never touched.
/// </summary>
public sealed class TrayPromotionTests : IDisposable
{
    private const string Exe = @"C:\Apps\Vireo\Vireo.exe";
    private static readonly Guid Apps = new("2fc3dc36-bdc6-49c1-8adc-693f5fc759e9");
    private static readonly Guid Downloads = new("104f5965-b0f7-4878-b70f-2f986464375e");
    private readonly string _root = $@"Software\VireoTests\NotifyIconSettings-{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);

    private void Entry(string name, string exe, Guid? icon, int? promoted)
    {
        using var key = Registry.CurrentUser.CreateSubKey($@"{_root}\{name}");
        key.SetValue("ExecutablePath", exe);
        if (icon is { } id) key.SetValue("IconGuid", id.ToString("B").ToUpperInvariant());
        else key.SetValue("UID", 1, RegistryValueKind.DWord);
        if (promoted is { } p) key.SetValue("IsPromoted", p, RegistryValueKind.DWord);
    }

    private object? Promoted(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{_root}\{name}");
        return key?.GetValue("IsPromoted");
    }

    [Fact]
    public void Only_vireos_own_icons_go_next_to_the_clock()
    {
        Entry("1", Exe, Apps, 0);
        Entry("2", Exe.ToUpperInvariant(), Downloads, null);   // the path's case does not matter; no value yet
        Entry("3", @"C:\Other\App.exe", Apps, 0);               // another program with the same id: left alone
        Entry("4", Exe, Guid.NewGuid(), 0);                     // Vireo's path, not one of the icons asked for
        Entry("5", Exe, null, 0);                               // an old icon without an id

        var listed = TrayPromotion.Promote(Exe, [Apps, Downloads], _root);

        Assert.Equal([Apps, Downloads], listed.OrderBy(g => g == Downloads).ToArray());
        Assert.Equal(1, Promoted("1"));
        Assert.Equal(1, Promoted("2"));
        Assert.Equal(0, Promoted("3"));
        Assert.Equal(0, Promoted("4"));
        Assert.Equal(0, Promoted("5"));
    }

    [Fact]
    public void An_icon_windows_has_not_listed_yet_is_reported_missing()
    {
        Entry("1", Exe, Apps, 0);
        var listed = TrayPromotion.Promote(Exe, [Apps, Downloads], _root);
        Assert.Contains(Apps, listed);
        Assert.DoesNotContain(Downloads, listed);
    }

    [Fact]
    public void Shown_reads_the_icons_place()
    {
        Assert.Null(TrayPromotion.IsShown(Exe, Apps, _root));           // no list at all (Windows 10)
        Entry("1", Exe, Apps, 0);
        Assert.False(TrayPromotion.IsShown(Exe, Apps, _root));
        Assert.Null(TrayPromotion.IsShown(Exe, Downloads, _root));      // not listed yet
        TrayPromotion.Promote(Exe, [Apps], _root);
        Assert.True(TrayPromotion.IsShown(Exe, Apps, _root));
    }

    [Fact]
    public void Nothing_happens_without_a_path_or_icons()
    {
        Entry("1", Exe, Apps, 0);
        Assert.Empty(TrayPromotion.Promote(null, [Apps], _root));
        Assert.Empty(TrayPromotion.Promote(Exe, [], _root));
        Assert.Equal(0, Promoted("1"));
    }
}
