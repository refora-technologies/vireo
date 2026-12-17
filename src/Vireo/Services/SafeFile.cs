using System.IO;

namespace Vireo.Services;

/// <summary>
/// Reading Vireo's own files (bookmarks, history, profiles, apps, settings) without ever losing them. A file that cannot be
/// read is not taken as empty: that empty list would be saved over the real one at the next change, and the bookmarks (or
/// profiles, or apps) would be gone for good.
/// <list type="bullet">
/// <item>Locked for a moment (an antivirus or backup program reading it as Vireo starts): read again, a few times.</item>
/// <item>Damaged, or still locked: a copy is kept beside it ("bookmarks.json.damaged-20261209-1830"), then the caller starts
/// fresh. The copy is never written over, so what was there can always be brought back by hand.</item>
/// </list>
/// </summary>
public static class SafeFile
{
    /// <summary>How long a locked file is waited for, in all.</summary>
    internal static TimeSpan LockWait = TimeSpan.FromMilliseconds(600);

    /// <summary>The file's text; null when there is no such file. Throws when it stays unreadable (the caller then calls <see cref="KeepDamaged"/>).</summary>
    public static string? ReadText(string path)
    {
        var until = DateTime.UtcNow + LockWait;
        while (true)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && DateTime.UtcNow < until)
            {
                Thread.Sleep(40);
            }
        }
    }

    /// <summary>
    /// Reads and turns the text into a value. On any failure the file is kept aside (<see cref="KeepDamaged"/>) and
    /// <paramref name="fallback"/> is returned; a missing file is simply the fallback.
    /// </summary>
    public static T Read<T>(string path, Func<string, T?> parse, Func<T> fallback, Vault? vault = null)
    {
        if (vault is not null && Vault.PlainStandIn(path) is { } plain) path = plain; // not moved to its vault name yet
        try
        {
            return (vault is null ? ReadText(path) : vault.ReadText(path)) is { } text ? parse(text) ?? fallback() : fallback();
        }
        catch
        {
            KeepDamaged(path);
            return fallback();
        }
    }

    /// <summary>
    /// Writes a file safely: a new file first, flushed to the disk itself, then put in place; locked by the profile's
    /// <paramref name="vault"/> when there is one.
    /// </summary>
    public static void Write(string path, string text, Vault? vault)
    {
        if (vault is not null) vault.WriteText(path, text);
        else Vault.WriteBytes(path, System.Text.Encoding.UTF8.GetBytes(text));
    }

    /// <summary>Keeps a copy of a file that could not be read, beside it with the time in its name. Returns the copy's path, or null.</summary>
    public static string? KeepDamaged(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var copy = $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}";
            for (var i = 2; File.Exists(copy); i++) copy = $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}-{i}";
            File.Copy(path, copy);
            return copy;
        }
        catch { return null; } // still locked: it stays where it is, and the caller's next save is the only risk left
    }
}
