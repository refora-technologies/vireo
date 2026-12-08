using System.IO;
using Microsoft.Win32;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>"Start with Windows", written into a test key of its own: the real Run key is never touched.</summary>
public sealed class AutoStartTests : IDisposable
{
    private readonly string _key = $@"Software\VireoTests\Run-{Guid.NewGuid():N}";

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);

    private string? Value(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_key);
        return key?.GetValue(name) as string;
    }

    [Fact]
    public void Turning_it_on_starts_vireo_quietly_and_off_removes_it()
    {
        Assert.False(AutoStart.IsOn("", _key));
        Assert.True(AutoStart.Set(true, @"C:\Apps\Vireo\Vireo.exe", "", _key));
        Assert.True(AutoStart.IsOn("", _key));
        Assert.Equal("\"C:\\Apps\\Vireo\\Vireo.exe\" --startup", Value("Vireo"));

        Assert.True(AutoStart.Set(false, @"C:\Apps\Vireo\Vireo.exe", "", _key));
        Assert.False(AutoStart.IsOn("", _key));
        Assert.True(AutoStart.Set(false, @"C:\Apps\Vireo\Vireo.exe", "", _key)); // already off: fine
    }

    [Fact]
    public void Each_profile_has_its_own_entry()
    {
        AutoStart.Set(true, @"C:\V\Vireo.exe", "work", _key);
        Assert.Equal("\"C:\\V\\Vireo.exe\" --startup --profile work", Value("Vireo (work)"));
        Assert.False(AutoStart.IsOn("", _key));
    }

    [Fact]
    public void An_entry_for_a_copy_that_is_gone_is_pointed_here_but_another_copy_keeps_its_entry()
    {
        var real = Path.Combine(AppContext.BaseDirectory, "testhost.exe");
        AutoStart.Set(true, @"C:\Nowhere\Old\Vireo.exe", "", _key);
        AutoStart.Refresh(real, "", _key);
        Assert.Equal(AutoStart.Command(real, ""), Value("Vireo"));

        // A copy that still exists (the installed Vireo) is not taken over by a second copy run for a moment.
        var other = Path.Combine(AppContext.BaseDirectory, "Vireo.dll");
        AutoStart.Refresh(other, "", _key);
        Assert.Equal(AutoStart.Command(real, ""), Value("Vireo"));
    }

    [Fact]
    public void Uninstalling_removes_every_profiles_entry_and_nothing_else()
    {
        AutoStart.Set(true, @"C:\V\Vireo.exe", "", _key);
        AutoStart.Set(true, @"C:\V\Vireo.exe", "work", _key);
        using (var key = Registry.CurrentUser.CreateSubKey(_key)) key.SetValue("Other program", "x.exe");
        AutoStart.RemoveAll(_key);
        Assert.False(AutoStart.IsOn("", _key));
        Assert.False(AutoStart.IsOn("work", _key));
        Assert.Equal("x.exe", Value("Other program"));
    }

    [Fact]
    public void Refresh_never_creates_an_entry()
    {
        AutoStart.Refresh(@"C:\V\Vireo.exe", "", _key);
        Assert.False(AutoStart.IsOn("", _key));
    }

    [Fact]
    public void The_old_downloader_and_widget_entries_merge_into_one()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_key))
        {
            key.SetValue("Vireo Downloads", @"""C:\V\Vireo.exe"" --downloads --quiet");
            key.SetValue("Vireo apps", @"""C:\V\Vireo.exe"" --widget");
        }
        Assert.True(AutoStart.Migrate(@"C:\V\Vireo.exe", "", _key));
        Assert.Equal(@"""C:\V\Vireo.exe"" --startup", Value("Vireo"));
        Assert.Null(Value("Vireo Downloads"));
        Assert.Null(Value("Vireo apps"));
        Assert.False(AutoStart.Migrate(@"C:\V\Vireo.exe", "", _key)); // nothing left to move
    }

    [Fact]
    public void The_profiles_own_entries_from_1_3_become_the_one_entry()
    {
        AutoStart.Set(true, @"C:\V\Vireo.exe", "work", _key);
        using (var key = Registry.CurrentUser.CreateSubKey(_key))
        {
            key.SetValue("Vireo apps (home)", "x");
            key.SetValue("Other program", "x.exe");
        }
        Assert.True(AutoStart.FoldProfiles(@"C:\V\Vireo.exe", _key));
        Assert.Equal(@"""C:\V\Vireo.exe"" --startup", Value("Vireo"));
        Assert.Null(Value("Vireo (work)"));
        Assert.Null(Value("Vireo apps (home)"));
        Assert.Equal("x.exe", Value("Other program"));
        Assert.False(AutoStart.FoldProfiles(@"C:\V\Vireo.exe", _key)); // nothing left to fold

        // Turned off by the person (no profile entries left): folding does not turn it back on.
        AutoStart.Set(false, @"C:\V\Vireo.exe", "", _key);
        Assert.False(AutoStart.FoldProfiles(@"C:\V\Vireo.exe", _key));
        Assert.False(AutoStart.IsOn("", _key));
    }

    [Fact]
    public void Turning_it_off_also_removes_an_old_entry()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_key)) key.SetValue("Vireo apps", "x");
        AutoStart.Set(false, @"C:\V\Vireo.exe", "", _key);
        Assert.Null(Value("Vireo apps"));
    }
}
