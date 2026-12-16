using Microsoft.Win32;

namespace Vireo.Services;

/// <summary>
/// "Start Vireo with Windows": one value per profile in the current user's Run key (no administrator rights, no service, no
/// scheduled task). At sign-in Vireo starts quietly with "--startup": it brings back the last session in the background
/// (minimized if chosen, or behind whatever the person is doing), the widget only if it was showing, and the downloader's
/// icon for someone who uses Vireo as their download manager. Windows' own Startup apps page (Task Manager, Settings) shows
/// it as "Vireo" and can switch it off there too.
///
/// Earlier versions had two separate entries (the downloader's "Vireo Downloads" with --downloads --quiet, and the widget's
/// "Vireo apps" with --widget). They are merged into this one (see <see cref="Migrate"/>), so there is never more than one
/// Vireo starting per profile.
/// </summary>
public static class AutoStart
{
    public const string DefaultRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The value's name; a profile other than the default one gets its own.</summary>
    public static string ValueName(string profile) => profile.Length == 0 ? "Vireo" : $"Vireo ({profile})";

    /// <summary>The names older versions used (the downloader's and the widget's), for this profile.</summary>
    public static IEnumerable<string> LegacyNames(string profile) => profile.Length == 0
        ? ["Vireo Downloads", "Vireo apps"]
        : [$"Vireo Downloads ({profile})", $"Vireo apps ({profile})"];

    /// <summary>What Windows runs at sign-in.</summary>
    public static string Command(string exePath, string profile) =>
        $"\"{exePath}\" --startup" + (profile.Length > 0 ? $" --profile {profile}" : "");

    public static bool IsOn(string profile, string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey);
            return key?.GetValue(ValueName(profile)) is string;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
    }

    /// <summary>Turns it on or off. False when the registry could not be written (a locked-down computer).</summary>
    public static bool Set(bool on, string exePath, string profile, string runKey = DefaultRunKey)
    {
        try
        {
            if (on)
            {
                using var key = Registry.CurrentUser.CreateSubKey(runKey);
                key.SetValue(ValueName(profile), Command(exePath, profile));
                foreach (var old in LegacyNames(profile)) key.DeleteValue(old, throwOnMissingValue: false);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
                if (key is not null)
                {
                    key.DeleteValue(ValueName(profile), throwOnMissingValue: false);
                    foreach (var old in LegacyNames(profile)) key.DeleteValue(old, throwOnMissingValue: false);
                }
            }
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
    }

    /// <summary>
    /// The older entries become the one entry: if either was on, Vireo starts with Windows (with --startup) and the old ones
    /// go. True when there was something to move.
    /// </summary>
    public static bool Migrate(string exePath, string profile, string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey);
            if (key is null || !LegacyNames(profile).Any(n => key.GetValue(n) is string)) return false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
        return Set(true, exePath, profile, runKey);
    }

    /// <summary>
    /// Every profile runs in one Vireo now: the profiles' own entries (1.3 made one per profile) become the one "Vireo"
    /// entry, which is on if any of them was. True when there was something to fold.
    /// </summary>
    public static bool FoldProfiles(string exePath, string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key is null) return false;
            var theirs = key.GetValueNames().Where(IsProfiles).ToList();
            if (theirs.Count == 0) return false;
            foreach (var name in theirs) key.DeleteValue(name, throwOnMissingValue: false);
            key.SetValue(ValueName(""), Command(exePath, ""));
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }

        static bool IsProfiles(string n) => n.StartsWith("Vireo (", StringComparison.Ordinal)
            || n.StartsWith("Vireo Downloads (", StringComparison.Ordinal) || n.StartsWith("Vireo apps (", StringComparison.Ordinal);
    }

    /// <summary>
    /// Setup has just installed <paramref name="exePath"/>: if Vireo starts with Windows at all (any of its entries, old
    /// names and other copies included), it is now the one "Vireo" entry for this install, and every other entry goes. A
    /// copy run from somewhere else (a build folder, an older install) no longer starts at sign-in next to it. Nothing is
    /// turned on that was off. True when something changed.
    /// </summary>
    public static bool Claim(string exePath, string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key is null) return false;
            var ours = key.GetValueNames().Where(IsOurs).ToList();
            var wanted = Command(exePath, "");
            if (ours.Count == 0 || (ours.Count == 1 && ours[0] == "Vireo" && key.GetValue("Vireo") as string == wanted)) return false;
            foreach (var name in ours) key.DeleteValue(name, throwOnMissingValue: false);
            key.SetValue(ValueName(""), wanted);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { return false; }
    }

    private static bool IsOurs(string n) => n is "Vireo" or "Vireo Downloads" or "Vireo apps"
        || n.StartsWith("Vireo (", StringComparison.Ordinal) || n.StartsWith("Vireo Downloads (", StringComparison.Ordinal) || n.StartsWith("Vireo apps (", StringComparison.Ordinal);

    /// <summary>Every profile's entry goes, old names too (uninstalling).</summary>
    public static void RemoveAll(string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key is null) return;
            foreach (var name in key.GetValueNames().Where(IsOurs))
                key.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { /* nothing more to do */ }
    }

    /// <summary>
    /// Vireo moved (installed somewhere else): an entry whose program no longer exists is pointed at this copy. An entry for
    /// another copy that still exists is left alone (a second copy run for a moment must not take over). Never creates one.
    /// </summary>
    public static void Refresh(string exePath, string profile, string runKey = DefaultRunKey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(runKey, writable: true);
            if (key?.GetValue(ValueName(profile)) is string old && old != Command(exePath, profile)
                && old.StartsWith('"') && old.IndexOf('"', 1) is var end and > 1 && !System.IO.File.Exists(old[1..end]))
                key.SetValue(ValueName(profile), Command(exePath, profile));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { /* left as it is */ }
    }
}
