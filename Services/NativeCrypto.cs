using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Astra.Services;

/// <summary>
/// Криптографические примитивы для локального хранилища паролей и импорта из браузеров.
/// Только встроенные средства Windows/.NET: DPAPI, AES-GCM, AES-CBC, PBKDF2.
/// </summary>
public static class NativeCrypto
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int cbData;
        public IntPtr pbData;
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[] Dpapi(byte[] data, byte[]? entropy, bool protect)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        var inBlob = new DATA_BLOB();
        var entBlob = new DATA_BLOB();
        var outBlob = new DATA_BLOB();
        try
        {
            inBlob.cbData = data.Length;
            inBlob.pbData = Marshal.AllocHGlobal(Math.Max(1, data.Length));
            if (data.Length > 0) Marshal.Copy(data, 0, inBlob.pbData, data.Length);

            if (entropy is { Length: > 0 })
            {
                entBlob.cbData = entropy.Length;
                entBlob.pbData = Marshal.AllocHGlobal(entropy.Length);
                Marshal.Copy(entropy, 0, entBlob.pbData, entropy.Length);
            }

            bool ok;
            if (protect)
                ok = CryptProtectData(ref inBlob, null, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob);
            else
                ok = CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out outBlob);

            if (!ok)
            {
                int err = Marshal.GetLastWin32Error();
                throw new CryptographicException("DPAPI error " + err);
            }

            var result = new byte[outBlob.cbData];
            if (result.Length > 0) Marshal.Copy(outBlob.pbData, result, 0, result.Length);
            return result;
        }
        finally
        {
            if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            if (entBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(entBlob.pbData);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
            if (inBlob.pbData != IntPtr.Zero) { /* освобождено выше */ }
        }
    }

    public static byte[] DpapiProtect(byte[] data, byte[]? entropy = null) => Dpapi(data, entropy, true);
    public static byte[] DpapiUnprotect(byte[] data, byte[]? entropy = null) => Dpapi(data, entropy, false);

    // ───────────────────────── Chromium (v10/v11, AES-256-GCM) ─────────────────────────

    public static bool TryDecryptChromiumV10(byte[] blob, byte[] key32, out byte[] plain)
    {
        plain = Array.Empty<byte>();
        if (key32 == null || key32.Length != 32) return false;
        if (blob == null || blob.Length < 3 + 12 + 16) return false;
        if (blob[0] != (byte)'v' || blob[1] != (byte)'1' || (blob[2] != (byte)'0' && blob[2] != (byte)'1')) return false;
        try
        {
            int nonceLen = 12;
            int tagLen = 16;
            int ctLen = blob.Length - 3 - nonceLen - tagLen;
            if (ctLen < 0) return false;
            var nonce = new ReadOnlySpan<byte>(blob, 3, nonceLen);
            var cipher = new ReadOnlySpan<byte>(blob, 3 + nonceLen, ctLen);
            var tag = new ReadOnlySpan<byte>(blob, blob.Length - tagLen, tagLen);
            var output = new byte[ctLen];
            using var aes = new AesGcm(key32, tagLen);
            aes.Decrypt(nonce, cipher, tag, output);
            plain = output;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Устаревший Chromium v10 (AES-128-CBC, ключ из пароля «peanuts») — только как резерв.</summary>
    public static bool TryDecryptChromiumLegacyCbc(byte[] blob, out byte[] plain)
    {
        plain = Array.Empty<byte>();
        try
        {
            if (blob == null || blob.Length < 3 + 16) return false;
            if (!(blob[0] == (byte)'v' && blob[1] == (byte)'1' && (blob[2] == (byte)'0' || blob[2] == (byte)'1'))) return false;
            var cipher = new byte[blob.Length - 3];
            Array.Copy(blob, 3, cipher, 0, cipher.Length);
            if (cipher.Length % 16 != 0) return false;
            using var kdf = new Rfc2898DeriveBytes(Encoding.ASCII.GetBytes("peanuts"), Encoding.ASCII.GetBytes("saltysalt"), 1, HashAlgorithmName.SHA1);
            var key = kdf.GetBytes(16);
            var iv = Enumerable.Repeat((byte)0x20, 16).ToArray();
            var raw = AesCbcDecryptNoPad(key, iv, cipher);
            plain = StripPkcs7(raw, 16);
            return true;
        }
        catch
        {
            plain = Array.Empty<byte>();
            return false;
        }
    }

    // ───────────────────────── Firefox NSS (key4.db / logins.json) ─────────────────────────

    private static readonly byte[] OidPbes2 = { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x05, 0x0d };
    private static readonly byte[] OidPbkdf2 = { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x05, 0x0c };
    private static readonly byte[] OidHmacSha1 = { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x02, 0x07 };
    private static readonly byte[] OidHmacSha256 = { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x02, 0x09 };
    private static readonly byte[] OidAes256Cbc = { 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x01, 0x2a };
    private static readonly byte[] OidDesEde3Cbc = { 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x03, 0x07 };

    public static readonly byte[] FirefoxSdrKeyId =
        { 0xf8, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };

    private sealed class DerNode
    {
        public int Tag;
        public byte[] Raw = Array.Empty<byte>();
        public byte[] Value = Array.Empty<byte>();
        public List<DerNode> Children = new();
    }

    private static bool TryParseDer(byte[] data, int start, int end, out DerNode node)
    {
        node = new DerNode();
        if (end - start < 2) return false;
        int off = start;
        int tag = data[off++];
        int lenByte = data[off++];
        int len;
        if ((lenByte & 0x80) == 0)
        {
            len = lenByte;
        }
        else
        {
            int n = lenByte & 0x7f;
            if (n == 0 || n > 4 || off + n > end) return false;
            len = 0;
            for (int i = 0; i < n; i++) len = (len << 8) | data[off++];
        }
        if (len < 0 || off + len > end) return false;
        node.Tag = tag;
        node.Raw = new byte[off - start + len];
        Array.Copy(data, start, node.Raw, 0, node.Raw.Length);
        node.Value = new byte[len];
        if (len > 0) Array.Copy(data, off, node.Value, 0, len);
        int valueStart = off;
        int valueEnd = off + len;
        if ((tag & 0x20) != 0 || tag == 0x30 || tag == 0x31)
        {
            int p = valueStart;
            int guard = 0;
            while (p < valueEnd && guard++ < 64)
            {
                if (!TryParseDer(data, p, valueEnd, out var child)) break;
                node.Children.Add(child);
                p += child.Raw.Length;
            }
        }
        return true;
    }

    private static DerNode? Der(byte[] data)
    {
        return TryParseDer(data, 0, data.Length, out var n) ? n : null;
    }

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static int DerInt(byte[] b)
    {
        int v = 0;
        for (int i = 0; i < b.Length && i < 4; i++) v = (v << 8) | b[i];
        return v;
    }

    private static byte[] StripPkcs7(byte[] data, int blockSize)
    {
        if (data.Length == 0) throw new CryptographicException("empty plaintext");
        int pad = data[^1];
        if (pad < 1 || pad > blockSize || pad > data.Length) throw new CryptographicException("bad padding");
        for (int i = data.Length - pad; i < data.Length; i++)
            if (data[i] != pad) throw new CryptographicException("bad padding");
        var result = new byte[data.Length - pad];
        Array.Copy(data, result, result.Length);
        return result;
    }

    private static byte[] Sha1Concat(byte[] a, byte[] b)
    {
        using var h = SHA1.Create();
        h.TransformBlock(a, 0, a.Length, null, 0);
        h.TransformFinalBlock(b, 0, b.Length);
        return h.Hash!;
    }

    private static byte[] Pbkdf2(byte[] password, byte[] salt, int iterations, int keyLen, bool sha256)
    {
        using var kdf = new Rfc2898DeriveBytes(password, salt, Math.Max(1, iterations),
            sha256 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        return kdf.GetBytes(keyLen);
    }

    private static byte[] AesCbcDecryptNoPad(byte[] key, byte[] iv, byte[] ciphertext)
    {
        if (ciphertext.Length == 0 || ciphertext.Length % 16 != 0) throw new CryptographicException("bad block length");
        using var aes = Aes.Create();
        aes.KeySize = 256;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        aes.IV = iv;
        using var dec = aes.CreateDecryptor();
        return dec.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }

    private static byte[] TripleDesCbcDecryptNoPad(byte[] key, byte[] iv, byte[] ciphertext)
    {
        if (ciphertext.Length == 0 || ciphertext.Length % 8 != 0) throw new CryptographicException("bad block length");
        using var tdes = TripleDES.Create();
        tdes.Mode = CipherMode.CBC;
        tdes.Padding = PaddingMode.None;
        tdes.Key = key;
        tdes.IV = iv;
        using var dec = tdes.CreateDecryptor();
        return dec.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
    }

    /// <summary>Расшифровка PBE-обёртки из key4.db (PBES2/PBKDF2/AES-256-CBC).</summary>
    public static bool TryDecryptFirefoxPbe(byte[] blob, byte[] globalSalt, byte[] masterPassword, out byte[] plain)
    {
        plain = Array.Empty<byte>();
        try
        {
            var outer = Der(blob);
            if (outer == null || outer.Tag != 0x30 || outer.Children.Count < 2) return false;
            var alg = outer.Children[0];
            var ciphertext = outer.Children[1];
            if (alg.Tag != 0x30 || alg.Children.Count < 2 || ciphertext.Tag != 0x04) return false;
            if (!BytesEqual(alg.Children[0].Value, OidPbes2)) return false;
            var prm = alg.Children[1];
            if (prm.Tag != 0x30 || prm.Children.Count < 2) return false;
            var kdf = prm.Children[0];
            var enc = prm.Children[1];
            if (kdf.Tag != 0x30 || kdf.Children.Count < 2 || enc.Tag != 0x30 || enc.Children.Count < 2) return false;
            if (!BytesEqual(kdf.Children[0].Value, OidPbkdf2)) return false;
            if (!BytesEqual(enc.Children[0].Value, OidAes256Cbc)) return false;

            var kp = kdf.Children[1];
            if (kp.Tag != 0x30 || kp.Children.Count < 2) return false;
            var salt = kp.Children[0].Value;
            int iterations = DerInt(kp.Children[1].Value);
            int keyLen = 32;
            bool hmacSha256 = true;
            for (int i = 2; i < kp.Children.Count; i++)
            {
                var c = kp.Children[i];
                if (c.Tag == 0x02) keyLen = DerInt(c.Value);
                else if (c.Tag == 0x30 && c.Children.Count > 0 && c.Children[0].Tag == 0x06)
                {
                    var prf = c.Children[0].Value;
                    if (BytesEqual(prf, OidHmacSha1)) hmacSha256 = false;
                    else if (BytesEqual(prf, OidHmacSha256)) hmacSha256 = true;
                }
            }
            if (keyLen <= 0 || keyLen > 64) return false;

            var ivRaw = enc.Children[1].Value;
            byte[] iv;
            if (ivRaw.Length == 14)
            {
                iv = new byte[16];
                iv[0] = 0x04;
                iv[1] = 0x0e;
                Array.Copy(ivRaw, 0, iv, 2, 14);
            }
            else iv = ivRaw;
            if (iv.Length != 16) return false;

            var k = Sha1Concat(globalSalt, masterPassword);
            var key = Pbkdf2(k, salt, iterations, keyLen, hmacSha256);
            var pt = AesCbcDecryptNoPad(key, iv, ciphertext.Value);
            plain = StripPkcs7(pt, 16);
            return true;
        }
        catch
        {
            plain = Array.Empty<byte>();
            return false;
        }
    }

    /// <summary>
    /// Расшифровка поля из logins.json (SDR): SEQUENCE { OCTET keyId, SEQUENCE { OID, OCTET IV }, OCTET ciphertext }.
    /// </summary>
    public static bool TryDecryptFirefoxSdr(byte[] blob, byte[] masterKey, out byte[] plain)
    {
        plain = Array.Empty<byte>();
        try
        {
            if (masterKey == null || masterKey.Length < 16) return false;
            var outer = Der(blob);
            if (outer == null || outer.Tag != 0x30 || outer.Children.Count < 3) return false;
            var alg = outer.Children[1];
            var ciphertext = outer.Children[2];
            if (alg.Tag != 0x30 || alg.Children.Count < 2 || ciphertext.Tag != 0x04) return false;
            var oid = alg.Children[0].Value;
            var iv = alg.Children[1].Value;
            byte[] raw;
            if (BytesEqual(oid, OidAes256Cbc))
            {
                if (masterKey.Length < 32) return false;
                if (iv.Length == 14) { var t = new byte[16]; t[0] = 4; t[1] = 14; Array.Copy(iv, 0, t, 2, 14); iv = t; }
                if (iv.Length != 16) return false;
                var key = new byte[32];
                Array.Copy(masterKey, key, 32);
                raw = AesCbcDecryptNoPad(key, iv, ciphertext.Value);
                plain = StripPkcs7(raw, 16);
                return true;
            }
            if (BytesEqual(oid, OidDesEde3Cbc))
            {
                if (masterKey.Length < 24 || iv.Length != 8) return false;
                var key = new byte[24];
                Array.Copy(masterKey, key, 24);
                raw = TripleDesCbcDecryptNoPad(key, iv, ciphertext.Value);
                plain = StripPkcs7(raw, 8);
                return true;
            }
            return false;
        }
        catch
        {
            plain = Array.Empty<byte>();
            return false;
        }
    }
}
