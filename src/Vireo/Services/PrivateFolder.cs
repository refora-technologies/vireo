using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Vireo.Services;

/// <summary>
/// A profile folder Vireo makes outside the user's own AppData (a developer's or a test's VIREO_DATA, another profiles root)
/// is opened only to this Windows account (with SYSTEM and administrators, as AppData is): another account on the computer
/// cannot read the history or the open tabs there. Folders under AppData already are this account's alone.
/// </summary>
public static class PrivateFolder
{
    /// <summary>Whether a folder needs locking down: anywhere but under this account's AppData.</summary>
    public static bool Needed(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            foreach (var mine in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
            {
                var root = Environment.GetFolderPath(mine);
                if (root.Length > 0 && full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Opens the folder (and what is in it, now and later) only to this account, SYSTEM and administrators. Never throws:
    /// a disk that keeps no access lists (a USB stick) is left as it is.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static bool Restrict(string folder)
    {
        try
        {
            var me = WindowsIdentity.GetCurrent().User;
            if (me is null) return false;
            var all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var rules = new DirectorySecurity();
            rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            rules.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rules.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).SetAccessControl(rules);
            return true;
        }
        catch { return false; }
    }
}
