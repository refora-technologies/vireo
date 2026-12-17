using Microsoft.Win32;

namespace Vireo.Services;

/// <summary>
/// "Keep Vireo's icons next to the clock": Windows 11 lists each program's tray icons under
/// HKCU\Control Panel\NotifyIconSettings\&lt;number&gt; (ExecutablePath, IconGuid) and shows one next to the clock when its
/// IsPromoted is 1; that is what its own Settings > Taskbar > Other system tray icons switches. There is no official way to
/// ask for it, so Vireo only does it after the person chose it, and only for its own icons (its path and its icon ids).
/// Windows lists an icon only after it was shown once; Windows 10 keeps no such list, and then nothing happens.
/// </summary>
internal static class TrayPromotion
{
    internal const string DefaultRoot = @"Control Panel\NotifyIconSettings";

    /// <summary>
    /// Whether this icon is next to the clock: null when Windows has not listed it (not shown yet, or Windows 10).
    /// </summary>
    internal static bool? IsShown(string? exe, Guid icon, string root = DefaultRoot)
    {
        bool? shown = null;
        Each(exe, [icon], root, writable: false, key => shown = (shown ?? false) || key.GetValue("IsPromoted") is int v && v == 1);
        return shown;
    }

    /// <summary>
    /// Puts these icons next to the clock. Returns the icons Windows lists (now shown, whether or not they already were);
    /// an icon missing from the result is not listed yet, so it can be tried again once it has been shown.
    /// </summary>
    internal static HashSet<Guid> Promote(string? exe, IEnumerable<Guid> icons, string root = DefaultRoot)
    {
        var listed = new HashSet<Guid>();
        Each(exe, icons, root, writable: true, key =>
        {
            if (key.GetValue("IsPromoted") is not int v || v != 1) key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
            if (Guid.TryParse(key.GetValue("IconGuid") as string, out var id)) listed.Add(id);
        });
        return listed;
    }

    /// <summary>Runs <paramref name="act"/> on every entry that is one of these icons of this program.</summary>
    private static void Each(string? exe, IEnumerable<Guid> icons, string rootPath, bool writable, Action<RegistryKey> act)
    {
        if (string.IsNullOrEmpty(exe)) return;
        var wanted = icons.ToHashSet();
        if (wanted.Count == 0) return;
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(rootPath);
            if (root is null) return;
            foreach (var name in root.GetSubKeyNames())
            {
                try
                {
                    using var key = root.OpenSubKey(name, writable);
                    if (key?.GetValue("ExecutablePath") is not string path || !string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Guid.TryParse(key.GetValue("IconGuid") as string, out var id) || !wanted.Contains(id)) continue;
                    act(key);
                }
                catch { /* one entry Vireo may not change: the others still can */ }
            }
        }
        catch { /* not allowed, or an older Windows: the icons stay where Windows put them */ }
    }
}
