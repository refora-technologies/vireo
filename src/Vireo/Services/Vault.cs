using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Vireo.Services;

/// <summary>
/// Keeps a profile's private files (history, habits, the session and its backups, places in pages) unreadable outside
/// Vireo's own Windows account. One random 256-bit key per profile, locked with Windows' data protection for the person
/// signed in (DPAPI) in "vault.key"; each file is AES-GCM (a changed or damaged file is noticed, never read as something
/// else).
/// <para>What it stops: another Windows account on the computer, a copied or stolen disk, backups and cloud copies of the
/// folder, and programs that only copy browser files. What it cannot stop: a program already running as the same person
/// (no browser can; Chrome's stronger 2024 scheme was got round within weeks). Vireo says so, and claims no more.</para>
/// <para>Files written before the vault (plain text) are still read, and written locked from then on. A key that cannot be
/// opened (the folder was copied to another computer or account) is put aside with the files it locked: those start
/// afresh, and <see cref="KeyWasLost"/> says so once.</para>
/// </summary>
public sealed class Vault
{
    private static readonly byte[] Magic = "VRV1"u8.ToArray();
    private static readonly byte[] Entropy = "Vireo profile vault 1"u8.ToArray();
    private const int NonceSize = 12, TagSize = 16;
    private readonly byte[] _key;

    /// <summary>The key could not be opened and a new one was made (the old files it locked are kept aside, unread).</summary>
    public bool KeyWasLost { get; }

    private Vault(byte[] key, bool lost) { _key = key; KeyWasLost = lost; }

    /// <summary>The profile's vault: its key opened, or made the first time.</summary>
    public static Vault Open(string folder)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "vault.key");
        var lost = false;
        if (File.Exists(path))
        {
            try { return new Vault(Unprotect(File.ReadAllBytes(path)), false); }
            catch
            {
                // Not this account's key: kept aside (never written over), and a new one made.
                try { File.Move(path, $"{path}.lost-{DateTime.Now:yyyyMMdd-HHmmss}"); } catch { /* left where it is */ }
                lost = true;
            }
        }
        // The first key of a profile made outside AppData: the folder is opened to this account only (see PrivateFolder).
        if (!lost && OperatingSystem.IsWindows() && PrivateFolder.Needed(folder)) PrivateFolder.Restrict(folder);
        var key = RandomNumberGenerator.GetBytes(32);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Protect(key));
        File.Move(tmp, path, overwrite: true);
        return new Vault(key, lost);
    }

    /// <summary>A vault with a given key, for the tests (no file, no Windows protection).</summary>
    internal static Vault ForTests(byte[] key) => new(key, false);

    /// <summary>Whether the bytes are a locked file (else an older plain one).</summary>
    public static bool IsLocked(ReadOnlySpan<byte> bytes) => bytes.Length >= Magic.Length && bytes[..Magic.Length].SequenceEqual(Magic);

    /// <summary>Whether a file on disk is already locked (else it is an older plain one, to be written locked next time).</summary>
    public static bool IsLockedFile(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            Span<byte> head = stackalloc byte[4];
            return f.Read(head) == 4 && IsLocked(head);
        }
        catch { return true; } // missing or unreadable: nothing to bring over
    }

    public byte[] Lock(string text)
    {
        var plain = Encoding.UTF8.GetBytes(text);
        var output = new byte[Magic.Length + NonceSize + TagSize + plain.Length];
        Magic.CopyTo(output, 0);
        var nonce = output.AsSpan(Magic.Length, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var gcm = new AesGcm(_key, TagSize);
        gcm.Encrypt(nonce, plain, output.AsSpan(Magic.Length + NonceSize + TagSize), output.AsSpan(Magic.Length + NonceSize, TagSize), Magic);
        return output;
    }

    /// <summary>The text of a locked file, or of an older plain one. Throws when a locked file was changed or is not this vault's.</summary>
    public string Unlock(byte[] bytes)
    {
        if (!IsLocked(bytes)) return Encoding.UTF8.GetString(bytes);
        if (bytes.Length < Magic.Length + NonceSize + TagSize) throw new CryptographicException("Too short to be a locked file.");
        var nonce = bytes.AsSpan(Magic.Length, NonceSize);
        var tag = bytes.AsSpan(Magic.Length + NonceSize, TagSize);
        var cipher = bytes.AsSpan(Magic.Length + NonceSize + TagSize);
        var plain = new byte[cipher.Length];
        using var gcm = new AesGcm(_key, TagSize);
        gcm.Decrypt(nonce, cipher, tag, plain, Magic);
        return Encoding.UTF8.GetString(plain);
    }

    /// <summary>A file's text (null when there is none). Waits briefly for a file another program holds (as <see cref="SafeFile"/>).</summary>
    public string? ReadText(string path)
    {
        var until = DateTime.UtcNow + SafeFile.LockWait;
        while (true)
        {
            try { return File.Exists(path) ? Unlock(File.ReadAllBytes(path)) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && DateTime.UtcNow < until) { Thread.Sleep(40); }
        }
    }

    /// <summary>Writes locked: to a new file first, onto the disk itself (not left in a cache a power cut loses), then in place.</summary>
    public void WriteText(string path, string text) => WriteBytes(path, Lock(text));

    /// <summary>The same for any bytes (used for plain files that must also survive a power cut).</summary>
    public static void WriteBytes(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            f.Write(bytes);
            f.Flush(true);
        }
        File.Move(tmp, path, overwrite: true);
    }

    // ---- Windows' data protection for the signed-in person (crypt32), called directly: no extra package ----

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, ref Blob entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    private const int UiForbidden = 0x1;

    private static byte[] Protect(byte[] data) => Call(data, protect: true);
    private static byte[] Unprotect(byte[] data) => Call(data, protect: false);

    private static byte[] Call(byte[] data, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        var extra = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new Blob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var entropy = new Blob { Size = Entropy.Length, Data = extra.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref inBlob, "Vireo", ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob);
            if (!ok) throw new CryptographicException(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally { LocalFree(outBlob.Data); }
        }
        finally { input.Free(); extra.Free(); }
    }
}
