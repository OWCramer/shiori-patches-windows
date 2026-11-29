// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// If a copy of the MPL was not distributed with this file, You can obtain one at
// https://mozilla.org/MPL/2.0/.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ShioriPatches.Core;

/// <summary>MEGA's link format and file encryption: AES-128-CTR content, a CBC-MAC check.</summary>
public static partial class Mega
{
    /// <summary>(file id, key) from mega.nz/file/ID#KEY or the older mega.nz/#!ID!KEY.</summary>
    public static (string Id, string Key)? ParseLink(string url)
    {
        var m = NewLink().Match(url);
        if (!m.Success) m = OldLink().Match(url);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    public static byte[] Base64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/').Replace(",", "");
        return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
    }

    /// <summary>(AES key, CTR nonce, meta-MAC) from the 32-byte key in a MEGA link.</summary>
    public static (byte[] Key, byte[] Nonce, byte[] MetaMac) SplitKey(byte[] keyData)
    {
        var w = new uint[8];
        for (var i = 0; i < 8; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(keyData.AsSpan(i * 4));
        return (Words(w[0] ^ w[4], w[1] ^ w[5], w[2] ^ w[6], w[3] ^ w[7]), Words(w[4], w[5]), Words(w[6], w[7]));
    }

    private static byte[] Words(params uint[] words)
    {
        var bytes = new byte[words.Length * 4];
        for (var i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), words[i]);
        return bytes;
    }

    public static byte[] CbcEncrypt(byte[] data, byte[] key, byte[]? iv = null)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, iv ?? new byte[16], PaddingMode.None);
    }

    public static byte[] CbcDecrypt(byte[] data, byte[] key, byte[]? iv = null)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, iv ?? new byte[16], PaddingMode.None);
    }

    /// <summary>MEGA's condensed MAC: a CBC-MAC per chunk (128 KB, 256 KB, ... up to 1 MB) seeded
    /// with the nonce twice, CBC-chained over the chunks, then folded to 8 bytes.</summary>
    public static byte[] FileMac(string path, byte[] key, byte[] nonce)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var seed = nonce.Concat(nonce).ToArray();
        var fileMac = new byte[16];
        var chunkSize = 128 * 1024;
        using var stream = File.OpenRead(path);
        var buffer = new byte[1024 * 1024 + 16];
        while (true)
        {
            var read = stream.ReadAtLeast(buffer.AsSpan(0, chunkSize), chunkSize, throwOnEndOfStream: false);
            if (read == 0) break;
            var padded = (read + 15) / 16 * 16;
            Array.Clear(buffer, read, padded - read);
            var encrypted = aes.EncryptCbc(buffer.AsSpan(0, padded), seed, PaddingMode.None);
            var chunkMac = encrypted.AsSpan(padded - 16, 16);
            var mixed = new byte[16];
            for (var i = 0; i < 16; i++) mixed[i] = (byte)(fileMac[i] ^ chunkMac[i]);
            fileMac = aes.EncryptEcb(mixed, PaddingMode.None);
            if (chunkSize < 1024 * 1024) chunkSize += 128 * 1024;
        }
        var w = new uint[4];
        for (var i = 0; i < 4; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(fileMac.AsSpan(i * 4));
        return Words(w[0] ^ w[1], w[2] ^ w[3]);
    }

    [GeneratedRegex(@"mega\.(?:co\.)?nz/file/([\w-]+)#([\w-]+)")]
    private static partial Regex NewLink();

    [GeneratedRegex(@"mega\.(?:co\.)?nz/#!([\w-]+)!([\w-]+)")]
    private static partial Regex OldLink();
}

/// <summary>AES-128-CTR from any byte offset (counter = 8-byte nonce + big-endian block number).
/// Keystream is made a chunk at a time: one ECB call over all the chunk's counter blocks.</summary>
public sealed class AesCtr : IDisposable
{
    private readonly Aes _aes = Aes.Create();
    private readonly byte[] _nonce;
    private long _offset;

    public AesCtr(byte[] key, byte[] nonce, long offset = 0)
    {
        _aes.Key = key;
        _nonce = nonce;
        _offset = offset;
    }

    /// <summary>XORs the keystream into `data` in place, continuing from where the last call stopped.</summary>
    public void Transform(Span<byte> data)
    {
        if (data.IsEmpty) return;
        var first = (ulong)(_offset / 16);
        var skip = (int)(_offset % 16);
        var blocks = (skip + data.Length + 15) / 16;
        var counters = new byte[blocks * 16];
        for (var b = 0; b < blocks; b++)
        {
            _nonce.CopyTo(counters, b * 16);
            BinaryPrimitives.WriteUInt64BigEndian(counters.AsSpan(b * 16 + 8), first + (ulong)b);
        }
        var keystream = _aes.EncryptEcb(counters, PaddingMode.None);
        for (var i = 0; i < data.Length; i++) data[i] ^= keystream[skip + i];
        _offset += data.Length;
    }

    public void Dispose() => _aes.Dispose();
}
