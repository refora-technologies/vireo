using Microsoft.Win32;

namespace Vireo.Services;

/// <summary>
/// "Keep Vireo's icons by the clock": Windows 11 lists each program's tray icons under
/// HKCU\Control Panel\NotifyIconSettings\&lt;number&gt; (with ExecutablePath) and shows one next to the clock when its
/// IsPromoted is 1. There is no official way to ask for that, so Vireo only does it when the person clicks "keep them in
/// view", and only for its own icons (the ones whose path is Vireo's). Windows 10 has no such list: nothing happens there.
/// </summary>
internal static class TrayPromotion
{
    private const string Root = @"Control Panel\NotifyIconSettings";

    /// <summary>Shows Vireo's icons next to the clock. Returns how many it changed (0: Windows keeps no such list).</summary>
    internal static int Promote(string? exe)
    {
        if (string.IsNullOrEmpty(exe)) return 0;
        var changed = 0;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(Root);
            if (root is null) return 0;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name, writable: true);
                if (key?.GetValue("ExecutablePath") is not string path || !string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (key.GetValue("IsPromoted") is int v && v == 1) continue;
                key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                changed++;
            }
        }
        catch { /* not allowed, or an older Windows: the icons stay where Windows put them */ }
        return changed;
    }
}
