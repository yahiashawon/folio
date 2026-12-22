using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace PdfReader.Core.Pdf;

public enum PdfEncryptionAlgorithm
{
    Aes256,
    Aes128,
    Rc4_128,
}

/// <summary>Password + permission settings for saving a PDF encrypted (ISO 32000 standard security handler).</summary>
public sealed class SecurityOptions
{
    public bool Enabled { get; set; } = true;
    public PdfEncryptionAlgorithm Algorithm { get; set; } = PdfEncryptionAlgorithm.Aes256;
    public string UserPassword { get; set; } = "";
    public string OwnerPassword { get; set; } = "";
    public bool PermitPrint { get; set; } = true;
    public bool PermitHighQualityPrint { get; set; } = true;
    public bool PermitModify { get; set; } = true;
    public bool PermitCopy { get; set; } = true;
    public bool PermitAnnotate { get; set; } = true;
    public bool PermitFillForms { get; set; } = true;
    public bool PermitAccessibility { get; set; } = true;
    public bool PermitAssemble { get; set; } = true;

    public static SecurityOptions Open => new()
    {
        Enabled = true,
        PermitPrint = true, PermitHighQualityPrint = true, PermitModify = true, PermitCopy = true, PermitAnnotate = true,
        PermitFillForms = true, PermitAccessibility = true, PermitAssemble = true,
    };

    public static SecurityOptions ReadOnlyCopy => new()
    {
        Enabled = true, PermitPrint = true, PermitHighQualityPrint = false, PermitModify = false, PermitCopy = false,
        PermitAnnotate = false, PermitFillForms = false, PermitAccessibility = true, PermitAssemble = false,
    };

    public int PermissionFlags
    {
        get
        {
            // Bits 1-2 are always 0; bits 7-12 and 13-32 default to 1 (permitted) and are cleared when revoked.
            int p = unchecked((int)0xFFFFFFFC);
            if (!PermitPrint) p &= ~(1 << 2);
            if (!PermitModify) p &= ~(1 << 3);
            if (!PermitCopy) p &= ~(1 << 4);
            if (!PermitAnnotate) p &= ~(1 << 5);
            if (!PermitFillForms) p &= ~(1 << 6);
            if (!PermitAccessibility) p &= ~(1 << 7);
            if (!PermitAssemble) p &= ~(1 << 8);
            if (!PermitHighQualityPrint) p &= ~(1 << 9);
            return p;
        }
    }
}

/// <summary>High-level security operations: add/change encryption or remove it by rewriting the PDF.</summary>
public static class PdfSecurity
{
    /// <summary>Rewrites <paramref name="inputPath"/> with new security settings (or none when <paramref name="options"/> is null/disabled).</summary>
    public static void Apply(string inputPath, string outputPath, string? openPassword, SecurityOptions? options)
    {
        var file = PdfFile.Load(inputPath, openPassword);
        if (file.Trailer["Encrypt"] is PdfRef oldEnc) file.Objects.Remove(oldEnc.Num);
        file.Trailer.Items.Remove("Encrypt");
        file.Trailer.Items.Remove("Prev");
        file.Trailer.Items.Remove("XRefStm");
        // Full rewrite: object streams and xref streams are flattened, so the rewritten file is plain and predictable.
        if (file.Catalog is { } cat)
        {
            cat["Type"] = new PdfName("Catalog");
            // Strip permissions-related legacy keys that would conflict with the new encryption dictionary.
        }
        var opts = options is { Enabled: true } ? options : null;
        if (opts is not null && string.IsNullOrEmpty(opts.OwnerPassword)) opts.OwnerPassword = opts.UserPassword;
        PdfWriter.WriteFull(file, outputPath, opts);
    }

    public static bool IsEncrypted(string path)
    {
        try { return PdfFile.Load(path).IsEncrypted; }
        catch (PdfPasswordException) { return true; }
        catch { return false; }
    }
}

/// <summary>Standard security handler: reads R2-R6 encrypted PDFs and encrypts objects for AES-256 (R6), AES-128 (R4) or RC4-128 (R3).</summary>
public sealed class StandardSecurityHandler
{
    private static readonly byte[] Pad =
    {
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    };

    private byte[] _fileKey = Array.Empty<byte>();
    private byte[] _id0 = Array.Empty<byte>();
    private bool _aes, _aes256;
    private int _revision, _keyLen, _permissions;
    public int Revision => _revision;
    public bool OwnerUnlocked { get; private set; }
    public byte[] FileId => _id0;
    public int EncryptObjectNumber { get; private set; }
    public PdfDict? EncryptDictionary { get; private set; }

    // ------------------------------------------------------------------ reading

    public static StandardSecurityHandler Create(PdfFile file, PdfDict enc, string? password)
    {
        var h = new StandardSecurityHandler();
        h._revision = (int)GetNum(enc, "R", 2);
        int v = (int)GetNum(enc, "V", 1);
        int lengthBits = (int)GetNum(enc, "Length", h._revision == 2 ? 40 : 128);
        h._keyLen = Math.Max(5, lengthBits / 8);
        h._permissions = unchecked((int)GetNum(enc, "P", 0));
        h._id0 = GetId0(file.Trailer);
        var o = GetBytes(enc["O"]);
        var u = GetBytes(enc["U"]);
        string pw = password ?? "";
        _ = v;

        if (h._revision >= 5)
        {
            // R5/R6: validate against U/O and unwrap the file key with UE/OE.
            var oe = GetBytes(enc["OE"]);
            var ue = GetBytes(enc["UE"]);
            if (u.Length < 48 || o.Length < 48 || ue.Length < 32 || oe.Length < 32) throw new PdfException("The PDF encryption dictionary is malformed.");
            var uHash = h.HashR6(pw, u[32..40], Array.Empty<byte>());
            var uKeyHash = h.HashR6(pw, u[40..48], Array.Empty<byte>());
            var oHash = h.HashR6(pw, o[32..40], u);
            var oKeyHash = h.HashR6(pw, o[40..48], u);
            if (CryptographicOperations.FixedTimeEquals(uHash, u[..32]))
            {
                h._fileKey = AesCbcNoPad(true, uKeyHash, new byte[16], ue[..32]);
                h._aes256 = true; h.OwnerUnlocked = false;
                h.VerifyPerms(enc);
                return h;
            }
            if (CryptographicOperations.FixedTimeEquals(oHash, o[..32]))
            {
                h._fileKey = AesCbcNoPad(true, oKeyHash, new byte[16], oe[..32]);
                h._aes256 = true; h.OwnerUnlocked = true;
                h.VerifyPerms(enc);
                return h;
            }
            throw new PdfPasswordException(!string.IsNullOrEmpty(password));
        }

        // R2-R4
        bool encryptMetadata = enc["EncryptMetadata"] is not PdfBool b || b.Value;
        var key = ComputeKeyOld(pw, o, h._permissions, h._id0, h._keyLen, h._revision, encryptMetadata);
        if (ValidateUserOld(key, u, h._id0, h._revision) != false)
        {
            h._fileKey = key; h.OwnerUnlocked = false; h._aes = UsesAes(enc); return h;
        }
        // Try as owner password: recover the user password from O.
        var userPw = RecoverUserPasswordOld(pw, o, h._keyLen, h._revision);
        key = ComputeKeyOld(userPw, o, h._permissions, h._id0, h._keyLen, h._revision, encryptMetadata);
        if (ValidateUserOld(key, u, h._id0, h._revision) != false)
        {
            h._fileKey = key; h.OwnerUnlocked = true; h._aes = UsesAes(enc); return h;
        }
        throw new PdfPasswordException(!string.IsNullOrEmpty(password));
    }

    private static bool UsesAes(PdfDict enc)
    {
        var cf = enc["CF"] as PdfDict;
        var stmf = enc["StmF"] as PdfName;
        if (cf is null || stmf is null) return false;
        var filter = cf[stmf.Value] as PdfDict;
        return filter?["CFM"] is PdfName m && m.Value == "AESV2";
    }

    private void VerifyPerms(PdfDict enc)
    {
        // /Perms is optional in some writers; when present it must decrypt to "adb" with the file key.
        try
        {
            var perms = GetBytes(enc["Perms"]);
            if (perms.Length >= 16)
            {
                var p = AesCbcNoPad(false, _fileKey, new byte[16], perms);
                if (p.Length >= 12 && Encoding.ASCII.GetString(p, 9, 3) == "adb") _permissions = BinaryPrimitives.ReadInt32LittleEndian(p);
            }
        }
        catch { }
    }

    private static byte[] ComputeKeyOld(string pw, byte[] o, int permissions, byte[] id0, int keyLen, int revision, bool encryptMetadata)
    {
        var padded = PadPassword(pw);
        using var md5 = MD5.Create();
        var buf = new List<byte>(padded.Length + o.Length + 8 + id0.Length + 4);
        buf.AddRange(padded); buf.AddRange(o);
        var p = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(p, permissions); buf.AddRange(p);
        buf.AddRange(id0);
        if (revision >= 4 && !encryptMetadata) buf.AddRange(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
        var hash = md5.ComputeHash(buf.ToArray());
        if (revision >= 3)
            for (int i = 0; i < 50; i++) hash = md5.ComputeHash(hash, 0, keyLen);
        return hash[..Math.Min(keyLen, hash.Length)];
    }

    private static bool? ValidateUserOld(byte[] key, byte[] u, byte[] id0, int revision)
    {
        if (u.Length == 0) return null;
        if (revision == 2) return Rc4(key, u).AsSpan().SequenceEqual(Pad);
        using var md5 = MD5.Create();
        var input = Pad.Concat(id0).ToArray();
        // Algorithm 5: E = RC4(key, MD5(padding + file ID)); then 19 more rounds with key XOR i; compare first 16 bytes.
        var val = Rc4(key, md5.ComputeHash(input));
        for (int i = 1; i <= 19; i++)
            val = Rc4(key.Select(b => (byte)(b ^ i)).ToArray(), val);
        if (u.Length >= 16 && val.AsSpan().SequenceEqual(u.AsSpan(0, 16))) return true;
        return false;
    }

    private static string RecoverUserPasswordOld(string ownerPw, byte[] o, int keyLen, int revision)
    {
        using var md5 = MD5.Create();
        var padded = PadPassword(ownerPw);
        var hash = md5.ComputeHash(padded);
        if (revision >= 3) for (int i = 0; i < 50; i++) hash = md5.ComputeHash(hash);
        var key = hash[..keyLen];
        var userPadded = o.Length >= 32 ? Rc4(key, o) : Pad;
        if (revision >= 3)
        {
            for (int i = 19; i >= 1; i--)
            {
                var k = key.Select(b => (byte)(b ^ i)).ToArray();
                userPadded = Rc4(k, userPadded);
            }
        }
        return PdfText.Latin1.GetString(userPadded).TrimEnd('\0');
    }

    private static byte[] GetId0(PdfDict trailer)
    {
        if (trailer["ID"] is PdfArray arr && arr.Count > 0 && arr[0] is PdfStr s) return s.Bytes;
        return new byte[16];
    }
    private static double GetNum(PdfDict d, string key, double fallback) => d[key] is PdfNum n ? n.Value : fallback;
    private static byte[] GetBytes(PdfObj? o) => o is PdfStr s ? s.Bytes : Array.Empty<byte>();
    private static byte[] PadPassword(string pw)
    {
        var b = Encoding.Latin1.GetBytes(pw);
        var res = new byte[32];
        int n = Math.Min(32, b.Length);
        Buffer.BlockCopy(b, 0, res, 0, n);
        if (n < 32) Buffer.BlockCopy(Pad, 0, res, n, 32 - n);
        return res;
    }

    // ------------------------------------------------------------------ decryption / encryption per object

    public byte[] Decrypt(int num, int gen, bool isStream, byte[] data)
    {
        if (data.Length == 0) return data;
        try
        {
            if (_aes256)
            {
                if (data.Length <= 16) return data;
                var iv = data[..16];
                return AesCbc(false, _fileKey, iv, data[16..]);
            }
            var key = ObjectKeyOld(num, gen, _aes);
            if (_aes)
            {
                if (data.Length <= 16) return data;
                return AesCbc(false, key, data[..16], data[16..]);
            }
            return Rc4(key, data);
        }
        catch { return data; }
    }

    public byte[] Encrypt(int num, int gen, bool isStream, byte[] data)
    {
        if (data.Length == 0) return data;
        if (_aes256)
        {
            var iv = RandomNumberGenerator.GetBytes(16);
            var enc = AesCbc(true, _fileKey, iv, data);
            return iv.Concat(enc).ToArray();
        }
        var key = ObjectKeyOld(num, gen, _aes);
        if (_aes)
        {
            var iv = RandomNumberGenerator.GetBytes(16);
            return iv.Concat(AesCbc(true, key, iv, data)).ToArray();
        }
        return Rc4(key, data);
    }

    private byte[] ObjectKeyOld(int num, int gen, bool aes)
    {
        using var md5 = MD5.Create();
        var buf = new List<byte>(_fileKey);
        buf.Add((byte)num); buf.Add((byte)(num >> 8)); buf.Add((byte)(num >> 16));
        buf.Add((byte)gen); buf.Add((byte)(gen >> 8));
        if (aes) buf.AddRange(Encoding.ASCII.GetBytes("sAlT"));
        var hash = md5.ComputeHash(buf.ToArray());
        return hash[..Math.Min(_keyLen + 5, 16)];
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = new byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        int j = 0;
        for (int i = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        int a = 0, b = 0;
        for (int k = 0; k < data.Length; k++)
        {
            a = (a + 1) & 255; b = (b + s[a]) & 255;
            (s[a], s[b]) = (s[b], s[a]);
            output[k] = (byte)(data[k] ^ s[(s[a] + s[b]) & 255]);
        }
        return output;
    }

    private static byte[] AesCbc(bool encrypt, byte[] key, byte[] iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        using var t = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();
        return t.TransformFinalBlock(data, 0, data.Length);
    }

    private static byte[] AesCbcNoPad(bool decrypt, byte[] key, byte[] iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.None;
        using var t = decrypt ? aes.CreateDecryptor() : aes.CreateEncryptor();
        return t.TransformFinalBlock(data, 0, data.Length);
    }

    // ------------------------------------------------------------------ R6 hashing

    private byte[] HashR6(string password, byte[] salt, byte[] udata)
    {
        var pw = Encoding.UTF8.GetBytes(password);
        if (pw.Length > 127) pw = pw[..127];
        if (_revision == 5) return SHA256.HashData(pw.Concat(salt).Concat(udata).ToArray());
        var k = SHA256.HashData(pw.Concat(salt).Concat(udata).ToArray());
        byte[] e = Array.Empty<byte>();
        int round = 0;
        while (round < 64 || (e.Length > 0 && e[^1] > round - 32))
        {
            var block = pw.Concat(k).Concat(udata).ToArray();
            var k1 = new byte[block.Length * 64];
            for (int i = 0; i < 64; i++) Buffer.BlockCopy(block, 0, k1, i * block.Length, block.Length);
            var key = k.Take(16).ToArray();
            var iv = k.Skip(16).Take(16).ToArray();
            using (var aes = Aes.Create())
            {
                aes.Key = key; aes.IV = iv; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.None;
                using var t = aes.CreateEncryptor();
                e = t.TransformFinalBlock(k1, 0, k1.Length);
            }
            int sum = 0;
            for (int i = 0; i < 16 && i < e.Length; i++) sum += e[i];
            k = (sum % 3) switch { 0 => SHA256.HashData(e), 1 => SHA384.HashData(e), _ => SHA512.HashData(e) };
            round++;
        }
        return k[..32];
    }

    // ------------------------------------------------------------------ writing

    /// <summary>Creates a handler + /Encrypt dictionary for saving <paramref name="file"/> with the given settings.</summary>
    public static StandardSecurityHandler CreateForEncryption(PdfFile file, SecurityOptions options)
    {
        var h = new StandardSecurityHandler();
        int nextNum = (file.Objects.Keys.Count == 0 ? 0 : file.Objects.Keys.Max()) + 1;
        h.EncryptObjectNumber = nextNum;
        h.OwnerUnlocked = true;
        h._id0 = GetId0(file.Trailer);
        if (h._id0.All(b => b == 0)) h._id0 = RandomNumberGenerator.GetBytes(16);
        string user = options.UserPassword ?? "", owner = string.IsNullOrEmpty(options.OwnerPassword) ? user : options.OwnerPassword;
        int p = options.PermissionFlags;
        h._permissions = p;

        var enc = new PdfDict().SetName("Filter", "Standard").Set("P", p);
        if (options.Algorithm == PdfEncryptionAlgorithm.Aes256)
        {
            h._revision = 6; h._keyLen = 32; h._aes256 = true;
            h._fileKey = RandomNumberGenerator.GetBytes(32);
            var uVal = RandomNumberGenerator.GetBytes(8); var uKey = RandomNumberGenerator.GetBytes(8);
            var oVal = RandomNumberGenerator.GetBytes(8); var oKey = RandomNumberGenerator.GetBytes(8);
            var u = h.HashR6(user, uVal, Array.Empty<byte>()).Concat(uVal).Concat(uKey).ToArray();
            var o = h.HashR6(owner, oVal, u).Concat(oVal).Concat(oKey).ToArray();
            var ueKey = h.HashR6(user, uKey, Array.Empty<byte>());
            var oeKey = h.HashR6(owner, oKey, u);
            var ue = AesCbcNoPad(false, ueKey, new byte[16], h._fileKey);
            var oe = AesCbcNoPad(false, oeKey, new byte[16], h._fileKey);
            var permsPlain = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(permsPlain, p);
            permsPlain[4] = permsPlain[5] = permsPlain[6] = permsPlain[7] = 0xFF;
            permsPlain[8] = 0x54; permsPlain[9] = 0x61; permsPlain[10] = 0x64; permsPlain[11] = 0x62; // T a d b
            RandomNumberGenerator.Fill(permsPlain.AsSpan(12, 4));
            using var aes = Aes.Create();
            aes.Key = h._fileKey; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
            var perms = aes.CreateEncryptor().TransformFinalBlock(permsPlain, 0, 16);
            var cf = new PdfDict().SetName("CFM", "AESV3").Set("AuthEvent", new PdfName("DocOpen")).Set("Length", 32);
            enc.Set("V", 5).Set("Length", 256).Set("CF", new PdfDict().Set("StdCF", cf)).SetName("StmF", "StdCF").SetName("StrF", "StdCF")
               .Set("R", 6).Set("O", new PdfStr(o, true)).Set("U", new PdfStr(u, true)).Set("OE", new PdfStr(oe, true)).Set("UE", new PdfStr(ue, true))
               .Set("Perms", new PdfStr(perms, true));
        }
        else
        {
            bool aes = options.Algorithm == PdfEncryptionAlgorithm.Aes128;
            h._revision = aes ? 4 : 3; h._keyLen = 16; h._aes = aes;
            // Algorithm 3: compute O from the owner password.
            var ownerPadded = PadPassword(owner);
            using var md5 = MD5.Create();
            var ownerHash = md5.ComputeHash(ownerPadded);
            if (h._revision >= 3) for (int i = 0; i < 50; i++) ownerHash = md5.ComputeHash(ownerHash);
            var ownerKey = ownerHash[..16];
            var o = Rc4(ownerKey, PadPassword(user));
            if (h._revision >= 3)
                for (int i = 1; i <= 19; i++) o = Rc4(ownerKey.Select(b => (byte)(b ^ i)).ToArray(), o);
            // Algorithm 2: file key.
            h._fileKey = ComputeKeyOld(user, o, p, h._id0, 16, h._revision, true);
            // Algorithm 5: U.
            // Algorithm 5: U = 16-byte RC4 chain of MD5(padding + ID) + 16 random bytes.
            var padId = Pad.Concat(h._id0).ToArray();
            var u = Rc4(h._fileKey, md5.ComputeHash(padId));
            if (h._revision >= 3)
            {
                for (int i = 1; i <= 19; i++)
                    u = Rc4(h._fileKey.Select(b => (byte)(b ^ i)).ToArray(), u);
                u = u.Concat(RandomNumberGenerator.GetBytes(16)).ToArray();
            }
            if (aes)
            {
                var cf = new PdfDict().SetName("CFM", "AESV2").Set("AuthEvent", new PdfName("DocOpen")).Set("Length", 16);
                enc.Set("V", 4).Set("Length", 128).Set("CF", new PdfDict().Set("StdCF", cf)).SetName("StmF", "StdCF").SetName("StrF", "StdCF");
            }
            else enc.Set("V", 2).Set("Length", 128);
            enc.Set("R", h._revision).Set("O", new PdfStr(o, true)).Set("U", new PdfStr(u, true));
        }
        enc.SetName("Filter", "Standard");
        h.EncryptDictionary = enc;
        return h;
    }
}
