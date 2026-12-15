using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>The crash log never names a page; a profile folder made outside AppData is this account's alone.</summary>
public class PrivacyLogTests
{
    [Theory]
    [InlineData("Failed: https://bank.example/account?id=7 refused", "Failed: <address> refused")]
    [InlineData("Invalid (http://a.example/x) here", "Invalid (<address>) here")]
    [InlineData("file:///C:/Users/someone/report.pdf not found", "<address> not found")]
    [InlineData("socket wss://chat.example/live closed", "socket <address> closed")]
    [InlineData("nothing to hide at line 42", "nothing to hide at line 42")]
    public void The_crash_log_blanks_out_addresses(string text, string expected) => Assert.Equal(expected, App.NoAddresses(text));

    [Fact]
    public void Only_a_folder_outside_AppData_is_locked_down()
    {
        Assert.False(PrivateFolder.Needed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vireo", "profile")));
        Assert.False(PrivateFolder.Needed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "x")));
        Assert.True(PrivateFolder.Needed(@"Z:\vireo-data"));
    }

    [Fact]
    public void A_locked_folder_is_open_to_this_account_system_and_administrators_only_and_so_is_what_is_put_in_it()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vireo-private-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            Assert.True(PrivateFolder.Restrict(folder));
            File.WriteAllText(Path.Combine(folder, "history.json"), "x");
            var acl = new DirectoryInfo(folder).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected); // nothing comes down from the folder above
            var who = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).ToHashSet();
            var allowed = new[] { WindowsIdentity.GetCurrent().User!.Value, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value };
            Assert.Subset(allowed.ToHashSet(), who);
            Assert.Empty(who.Except(allowed));
            var fileWho = new FileInfo(Path.Combine(folder, "history.json")).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Select(r => r.IdentityReference.Value).ToHashSet();
            Assert.Empty(fileWho.Except(allowed));
            Assert.Equal("x", File.ReadAllText(Path.Combine(folder, "history.json"))); // and this account still reads it
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }
}
