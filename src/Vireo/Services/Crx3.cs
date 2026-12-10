using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Vireo.Services;

/// <summary>What a checked extension file holds: its id, its publisher's public key, and the .zip inside.</summary>
public sealed record CrxPackage(string Id, byte[] PublicKey, byte[] Zip);

/// <summary>
/// Reads a Chrome extension file (CRX3, as the Chrome Web Store and Edge Add-ons serve them) and checks it before anything
/// in it is used: the publisher's signature must be valid over the whole file, and the extension's id must be the one its
/// key makes (so a file cannot claim another extension's id). Anything else is refused.
///
/// The format: "Cr24", version 3, the header's length, the header (a protocol buffer: key proofs, and signed data holding
/// the id), then the .zip. The signature covers "CRX3 SignedData\0", the signed data's length (4 bytes, little-endian), the
/// signed data and the .zip.
/// </summary>
public static class Crx3
{
    private const int MaxHeader = 1 << 20;
    private static readonly byte[] SignedPrefix = Encoding.ASCII.GetBytes("CRX3 SignedData\0");

    /// <summary>The checked package, or <see cref="InvalidDataException"/> saying why it was refused.</summary>
    public static CrxPackage Verify(byte[] file)
    {
        if (file.Length < 12 || file[0] != 'C' || file[1] != 'r' || file[2] != '2' || file[3] != '4')
            throw new InvalidDataException("This is not an extension file.");
        if (BitConverter.ToUInt32(file, 4) != 3) throw new InvalidDataException("This extension file is in an old format Vireo does not accept.");
        var headerLength = BitConverter.ToUInt32(file, 8);
        if (headerLength > MaxHeader || 12 + headerLength > file.Length) throw new InvalidDataException("This extension file is damaged.");
        var header = file.AsSpan(12, (int)headerLength);
        var zip = file.AsSpan(12 + (int)headerLength).ToArray();

        var rsa = new List<(byte[] Key, byte[] Sig)>();
        var ecdsa = new List<(byte[] Key, byte[] Sig)>();
        byte[]? signedData = null;
        foreach (var (field, value) in Fields(header))
        {
            if (field == 2) rsa.Add(Proof(value));
            else if (field == 3) ecdsa.Add(Proof(value));
            else if (field == 10000) signedData = value;
        }
        if (signedData is null) throw new InvalidDataException("This extension file is not signed.");
        byte[]? crxId = null;
        foreach (var (field, value) in Fields(signedData)) if (field == 1) crxId = value;
        if (crxId is not { Length: 16 }) throw new InvalidDataException("This extension file does not say which extension it is.");

        var message = new byte[SignedPrefix.Length + 4 + signedData.Length + zip.Length];
        SignedPrefix.CopyTo(message, 0);
        BitConverter.GetBytes((uint)signedData.Length).CopyTo(message, SignedPrefix.Length);
        signedData.CopyTo(message, SignedPrefix.Length + 4);
        zip.CopyTo(message, SignedPrefix.Length + 4 + signedData.Length);

        // The publisher's key is the one whose hash is the id; its signature must hold (a store's own extra key may sign too).
        foreach (var (key, sig) in rsa.Concat(ecdsa))
        {
            if (!IdOf(key).SequenceEqual(crxId)) continue;
            var valid = rsa.Any(p => p.Key == key) ? VerifyRsa(key, sig, message) : VerifyEcdsa(key, sig, message);
            if (!valid) throw new InvalidDataException("This extension file's signature does not match: it was changed after it was signed.");
            return new CrxPackage(IdText(crxId), key, zip);
        }
        throw new InvalidDataException("This extension file is not signed by its publisher.");
    }

    /// <summary>The extension id a public key makes: the first 16 bytes of its SHA-256, each half-byte as a letter a to p.</summary>
    public static string IdForKey(byte[] publicKey) => IdText(IdOf(publicKey));

    private static byte[] IdOf(byte[] publicKey) => SHA256.HashData(publicKey)[..16];

    private static string IdText(byte[] id)
    {
        var sb = new StringBuilder(32);
        foreach (var b in id) { sb.Append((char)('a' + (b >> 4))); sb.Append((char)('a' + (b & 15))); }
        return sb.ToString();
    }

    private static bool VerifyRsa(byte[] key, byte[] sig, byte[] message)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(key, out _);
            return rsa.VerifyData(message, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException) { return false; }
    }

    private static bool VerifyEcdsa(byte[] key, byte[] sig, byte[] message)
    {
        try
        {
            using var ec = ECDsa.Create();
            ec.ImportSubjectPublicKeyInfo(key, out _);
            return ec.VerifyData(message, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException) { return false; }
    }

    private static (byte[] Key, byte[] Sig) Proof(byte[] proof)
    {
        byte[] key = [], sig = [];
        foreach (var (field, value) in Fields(proof))
        {
            if (field == 1) key = value;
            else if (field == 2) sig = value;
        }
        return (key, sig);
    }

    /// <summary>The length-delimited fields of a protocol buffer message (other kinds are skipped; anything malformed is refused).</summary>
    private static List<(int Field, byte[] Value)> Fields(ReadOnlySpan<byte> data)
    {
        var list = new List<(int, byte[])>();
        var i = 0;
        while (i < data.Length)
        {
            var tag = Varint(data, ref i);
            var field = (int)(tag >> 3);
            switch ((int)(tag & 7))
            {
                case 0: Varint(data, ref i); break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                case 2:
                    var length = Varint(data, ref i);
                    if (length > (ulong)(data.Length - i)) throw new InvalidDataException("This extension file is damaged.");
                    list.Add((field, data.Slice(i, (int)length).ToArray()));
                    i += (int)length;
                    break;
                default: throw new InvalidDataException("This extension file is damaged.");
            }
            if (i > data.Length) throw new InvalidDataException("This extension file is damaged.");
        }
        return list;
    }

    private static ulong Varint(ReadOnlySpan<byte> data, ref int i)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (i >= data.Length) throw new InvalidDataException("This extension file is damaged.");
            var b = data[i++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("This extension file is damaged.");
    }

    // ---- Making one (for the tests: Vireo never signs extensions) ----

    /// <summary>A CRX3 file of <paramref name="zip"/> signed with <paramref name="key"/> (tests only).</summary>
    internal static byte[] Pack(byte[] zip, RSA key)
    {
        var publicKey = key.ExportSubjectPublicKeyInfo();
        var signedData = Message(1, IdOf(publicKey));
        var message = new List<byte>(SignedPrefix);
        message.AddRange(BitConverter.GetBytes((uint)signedData.Length));
        message.AddRange(signedData);
        message.AddRange(zip);
        var sig = key.SignData(message.ToArray(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var proof = Message(1, publicKey).Concat(Message(2, sig)).ToArray();
        var header = Message(2, proof).Concat(Message(10000, signedData)).ToArray();
        var file = new List<byte>(Encoding.ASCII.GetBytes("Cr24"));
        file.AddRange(BitConverter.GetBytes(3u));
        file.AddRange(BitConverter.GetBytes((uint)header.Length));
        file.AddRange(header);
        file.AddRange(zip);
        return file.ToArray();
    }

    private static byte[] Message(int field, byte[] value)
    {
        var bytes = new List<byte>();
        void Write(ulong v) { while (v >= 0x80) { bytes.Add((byte)(v | 0x80)); v >>= 7; } bytes.Add((byte)v); }
        Write(((ulong)field << 3) | 2);
        Write((ulong)value.Length);
        bytes.AddRange(value);
        return bytes.ToArray();
    }
}
