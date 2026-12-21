using System.IO.Compression;
using System.Text;

namespace DarkLor.Core.Offer;

// ---------------------------------------------------------------------------
// Phenotype Shared Storage (Lpog) seeder — C# port of
// Tool_Khua/GeminiTutFinder/pixel11_phenotype_seed.py.
//
// The Xiaomi 17 / Google AI Pro partner offer gate (DroidGuard
// google_one_android_offer_redemption) reads its eligibility config from the
// GMS phenotype shared storage, NOT from the G1 app's own phenotype dir:
//
//   /data/user/0/com.google.android.gms/app_phenotype_shared/<secret>/<cfg>.pb
//   /data/user_de/0/com.google.android.gms/app_phenotype_shared/<secret>/<cfg>.pb
//
// where <cfg> = base64url(murmur3_x64_128(config_pkg + "\0" + account)) + ".pb"
// and <secret> = base64url(storage-info.pb[2:18]).
//
// Two configs matter:
//   red.device  (45643477 DroidGuard attestation ON, 45644319 android_id ON)
//   red.user    (flag 77 = partner client_id allowlist, must contain the
//                PROP_RO_COM_GOOGLE_CLIENTIDBASE value, e.g. android-xiaomi)
//
// The SM-G965N has no userspace su, so the VMOS tool's `cp`+`chown` path is
// replaced by TAR injection: BACKUP_STREAM(gms) -> rewrite appdata.tar.gz with
// the seeded .pb files -> RESTORE_STREAM (daemon restores as root, chowns to
// the package UID, restorecon). See OfferLinkService.SeedPhenotypeAsync.
// ---------------------------------------------------------------------------

public static class PhenotypeSeed
{
    public const string DeviceConfigPkg = "com.google.android.apps.subscriptions.red.device";
    public const string UserConfigPkg = "com.google.android.apps.subscriptions.red.user";
    public const string G1Package = "com.google.android.apps.subscriptions.red";
    public const string GmsPackage = "com.google.android.gms";
    public const int DefaultVersionCode = 685214;

    // Flags forced ON in the device config (from the Python seeder).
    public const int FlagDroidGuardAttestation = 45643477; // Ljar.Q
    public const int FlagAndroidId = 45644319;             // Ljar.R
    // User-config flag 77 = partner client_id allowlist (repeated string).
    public const int FlagClientIdAllowlist = 77;

    public static IReadOnlyList<string> DefaultXiaomiClientIds { get; } =
    [
        "pg-android-orange-gtmp",
        "pg-android-dt-gtmp",
        "pg-android-tef-gtmp",
        "pg-android-vf-gtmp",
        "pg-android-xiaomi-deo3",
        "pg-android-xiaomi",
        "android-xiaomi-terr1-rso3",
        "android-xiaomi",
    ];

    // -----------------------------------------------------------------------
    // murmur3 x64 128 (seed 0) — verbatim port.
    // -----------------------------------------------------------------------

    private static readonly ulong C1 = 0x87C37B91114253D5UL;
    private static readonly ulong C2 = 0x4CF5AD432745937FUL;

    private static ulong Rotl64(ulong x, int r) => (x << r) | (x >> (64 - r));

    private static ulong Fmix64(ulong k)
    {
        k ^= k >> 33;
        k *= 0xFF51AFD7ED558CCDUL;
        k ^= k >> 33;
        k *= 0xC4CEB9FE1A85EC53UL;
        return k;
    }

    public static byte[] Murmur3X64_128(ReadOnlySpan<byte> data, ulong seed = 0)
    {
        ulong h1 = seed, h2 = seed;
        const int BlockLen = 16;
        int blocks = data.Length / BlockLen;

        for (int i = 0; i < blocks; i++)
        {
            ulong k1 = BinaryReaderPrimitives.ReadULongLE(data, i * BlockLen);
            ulong k2 = BinaryReaderPrimitives.ReadULongLE(data, i * BlockLen + 8);

            k1 *= C1; k1 = Rotl64(k1, 31); k1 *= C2;
            h1 ^= k1; h1 = Rotl64(h1, 27); h1 = (h1 * 5) + 0x52DCE729UL;

            k2 *= C2; k2 = Rotl64(k2, 33); k2 *= C1;
            h2 ^= k2; h2 = Rotl64(h2, 31); h2 = (h2 * 5) + 0x38495AB5UL;
        }

        ReadOnlySpan<byte> tail = data[(blocks * BlockLen)..];
        ulong k1t = 0, k2t = 0;
        int tlen = tail.Length;

        if (tlen >= 15) k2t ^= (ulong)tail[14] << 48;
        if (tlen >= 14) k2t ^= (ulong)tail[13] << 40;
        if (tlen >= 13) k2t ^= (ulong)tail[12] << 32;
        if (tlen >= 12) k2t ^= (ulong)tail[11] << 24;
        if (tlen >= 11) k2t ^= (ulong)tail[10] << 16;
        if (tlen >= 10) k2t ^= (ulong)tail[9] << 8;
        if (tlen >= 9)
        {
            k2t ^= tail[8];
            k2t *= C2; k2t = Rotl64(k2t, 33); k2t *= C1;
            h2 ^= k2t;
        }

        if (tlen >= 8) k1t ^= (ulong)tail[7] << 56;
        if (tlen >= 7) k1t ^= (ulong)tail[6] << 48;
        if (tlen >= 6) k1t ^= (ulong)tail[5] << 40;
        if (tlen >= 5) k1t ^= (ulong)tail[4] << 32;
        if (tlen >= 4) k1t ^= (ulong)tail[3] << 24;
        if (tlen >= 3) k1t ^= (ulong)tail[2] << 16;
        if (tlen >= 2) k1t ^= (ulong)tail[1] << 8;
        if (tlen >= 1)
        {
            k1t ^= tail[0];
            k1t *= C1; k1t = Rotl64(k1t, 31); k1t *= C2;
            h1 ^= k1t;
        }

        h1 ^= (ulong)data.Length;
        h2 ^= (ulong)data.Length;
        h1 += h2; h2 += h1;
        h1 = Fmix64(h1); h2 = Fmix64(h2);
        h1 += h2; h2 += h1;

        Span<byte> outBuf = stackalloc byte[16];
        BinaryWriterPrimitives.WriteULongLE(outBuf, 0, h1);
        BinaryWriterPrimitives.WriteULongLE(outBuf, 8, h2);
        return outBuf.ToArray();
    }

    // -----------------------------------------------------------------------
    // Config-file name: base64url(murmur3(pkg + "\0" + account)) + ".pb"
    // -----------------------------------------------------------------------

    public static string PhenoSharedFileName(string configPkg, string accountName)
    {
        byte[] raw = Encoding.UTF8.GetBytes(configPkg + "\0" + accountName);
        byte[] hash = Murmur3X64_128(raw, 0);
        return Base64UrlEncode(hash) + ".pb";
    }

    public static string Base64UrlEncode(ReadOnlySpan<byte> data)
    {
        // Python base64.urlsafe_b64encode keeps '=' padding.
        return Convert.ToBase64String(data).Replace('+', '-').Replace('/', '_');
    }

    public static string Base64UrlDecode(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        int pad = (4 - s.Length % 4) % 4;
        s += new string('=', pad);
        return Encoding.UTF8.GetString(Convert.FromBase64String(s));
    }

    // -----------------------------------------------------------------------
    // storage-info.pb secret extraction: field1(len) field2(varint) ... secret
    // at bytes [2:18] when pb[0]==0x0A && pb[1]==0x10 && len>=18.
    // -----------------------------------------------------------------------

    public static string ExtractSecretB64Url(ReadOnlySpan<byte> storageInfoPb)
    {
        if (storageInfoPb.Length >= 18 && storageInfoPb[0] == 0x0A && storageInfoPb[1] == 0x10)
            return Base64UrlEncode(storageInfoPb[2..18]);
        return string.Empty;
    }

    public const string DefaultCeStorageInfoB64 =
        "ChCf+y/yPGl6uplBHQqx6cbEEAEaFGFwcF9waGVub3R5cGVfc2hhcmVkIKzw4cagNDIjdHJhbnNwb3J0YXRpb25fY29uc3VtZXJfc2RrX2FuZHJvaWQ6AgYEQicKIy9kYXRhL3VzZXIvMC9jb20uZ29vZ2xlLmFuZHJvaWQuZ21zECVQAVgBaAA=";
    public const string DefaultDeStorageInfoB64 =
        "ChD4fZV9zrTSOOBBwftfajd/EAEaFGFwcF9waGVub3R5cGVfc2hhcmVkKiN0cmFuc3BvcnRhdGlvbl9jb25zdW1lcl9zZGtfYW5kcm9pZDoCBgRCKgomL2RhdGEvdXNlcl9kZS8wL2NvbS5nb29nbGUuYW5kcm9pZC5nbXMQJVABWAFoAA==";

    // -----------------------------------------------------------------------
    // varint + protobuf-lite encode
    // -----------------------------------------------------------------------

    public static (ulong Value, int Pos) ReadVarint(ReadOnlySpan<byte> buf, int pos)
    {
        ulong res = 0;
        int shift = 0;
        while (true)
        {
            byte b = buf[pos++];
            res |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return (res, pos);
            shift += 7;
        }
    }

    public static byte[] WriteVarint(ulong val)
    {
        var outBuf = new List<byte>(10);
        while (true)
        {
            byte b = (byte)(val & 0x7F);
            val >>= 7;
            if (val != 0) { outBuf.Add((byte)(b | 0x80)); }
            else { outBuf.Add(b); break; }
        }
        return outBuf.ToArray();
    }

    public static byte[] EncodeFieldVarint(int fnum, ulong val)
    {
        var tag = WriteVarint(((ulong)fnum << 3) | 0);
        var v = WriteVarint(val);
        return [.. tag, .. v];
    }

    public static byte[] EncodeFieldBytes(int fnum, byte[] val)
    {
        var tag = WriteVarint(((ulong)fnum << 3) | 2);
        var len = WriteVarint((ulong)val.Length);
        return [.. tag, .. len, .. val];
    }

    // -----------------------------------------------------------------------
    // LPOF (Phenotype Local Parsed Ordered Format) parse / encode
    // ftype: 0/1 = flag(bool), 2 = varint, 3 = fixed64, 4/5 = bytes
    // -----------------------------------------------------------------------

    public readonly record struct LpofEntry(int Id, int Ftype, bool IsFlag, ulong Varint, byte[]? Bytes);

    public static List<LpofEntry> ParseLpof(ReadOnlySpan<byte> buf)
    {
        var entries = new List<LpofEntry>();
        int i = 0;
        int curId = 0;
        (ulong count, i) = ReadVarint(buf, i);
        for (int n = 0; n < (int)count; n++)
        {
            (ulong hdr, i) = ReadVarint(buf, i);
            int delta = (int)(hdr >> 3);
            int ftype = (int)(hdr & 7);
            curId += delta;
            switch (ftype)
            {
                case 0:
                case 1:
                    entries.Add(new LpofEntry(curId, ftype, ftype == 1, 0, null));
                    break;
                case 2:
                {
                    (ulong v, i) = ReadVarint(buf, i);
                    entries.Add(new LpofEntry(curId, ftype, false, v, null));
                    break;
                }
                case 3:
                {
                    var fixed8 = buf.Slice(i, 8).ToArray();
                    i += 8;
                    entries.Add(new LpofEntry(curId, ftype, false,
                        BinaryReaderPrimitives.ReadULongLE(fixed8, 0), fixed8));
                    break;
                }
                case 4:
                case 5:
                {
                    (ulong ln, i) = ReadVarint(buf, i);
                    var v = buf.Slice(i, (int)ln).ToArray();
                    i += (int)ln;
                    entries.Add(new LpofEntry(curId, ftype, false, 0, v));
                    break;
                }
                default:
                    throw new InvalidDataException($"Unsupported LPOF ftype={ftype}");
            }
        }
        return entries;
    }

    public static byte[] EncodeLpof(IReadOnlyList<LpofEntry> entries)
    {
        var sorted = entries.OrderBy(e => e.Id).ToList();
        var outBuf = new MemoryStream();
        outBuf.Write(WriteVarint((ulong)sorted.Count));
        int prevId = 0;
        foreach (var (id, ftype, isFlag, varint, bytes) in sorted)
        {
            int delta = id - prevId;
            prevId = id;
            outBuf.Write(WriteVarint(((ulong)(uint)delta << 3) | (uint)ftype));
            switch (ftype)
            {
                case 0:
                case 1:
                    break;
                case 2:
                    outBuf.Write(WriteVarint(varint));
                    break;
                case 3:
                    outBuf.Write(bytes ?? new byte[8]);
                    break;
                case 4:
                case 5:
                    outBuf.Write(WriteVarint((ulong)(bytes?.Length ?? 0)));
                    if (bytes is not null) outBuf.Write(bytes);
                    break;
            }
        }
        return outBuf.ToArray();
    }

    // -----------------------------------------------------------------------
    // raw deflate (RFC1951) — matches Python zlib.compressobj(9, DEFLATED, -15)
    // -----------------------------------------------------------------------

    public static byte[] DeflateRaw(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var ds = new DeflateStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            ds.Write(data);
        }
        return ms.ToArray();
    }

    public static byte[] InflateRaw(ReadOnlySpan<byte> data)
    {
        using var input = new MemoryStream(data.ToArray());
        using var ds = new DeflateStream(input, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        ds.CopyTo(ms);
        return ms.ToArray();
    }

    // -----------------------------------------------------------------------
    // Device shared pb — template D_SHARED_PB_B64 with flags forced ON and a
    // clean snapshot header (no stale CAMS token -> avoids opStatusCode=29543).
    // -----------------------------------------------------------------------

    public static byte[] BuildDeviceSharedPb(int versionCode = DefaultVersionCode)
    {
        byte[] dOrig = Convert.FromBase64String(DSharedPbB64);
        (ulong dHln, int dHoff) = ReadVarint(dOrig, 8);
        (ulong dBln, int dBoff) = ReadVarint(dOrig, dHoff + (int)dHln);
        byte[] dLpofRaw = InflateRaw(dOrig[dBoff..(dBoff + (int)dBln)]);

        var ents = ParseLpof(dLpofRaw).ToDictionary(e => e.Id, e => e);
        ents[FlagDroidGuardAttestation] = new LpofEntry(FlagDroidGuardAttestation, 1, true, 0, null);
        ents[FlagAndroidId] = new LpofEntry(FlagAndroidId, 1, true, 0, null);

        byte[] deflated = DeflateRaw(EncodeLpof(ents.Values.ToList()));

        string snapTok =
            $" {DeviceConfigPkg}#{G1Package} {versionCode} 0 0 {DeviceConfigPkg}#{G1Package} 0 0 -1 -1 -1";
        byte[] lpoa = EncodeFieldBytes(1, Encoding.UTF8.GetBytes(snapTok));

        using var outBuf = new MemoryStream();
        outBuf.Write(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
        outBuf.Write(WriteVarint((ulong)lpoa.Length));
        outBuf.Write(lpoa);
        outBuf.Write(WriteVarint((ulong)deflated.Length));
        outBuf.Write(deflated);
        return outBuf.ToArray();
    }

    // -----------------------------------------------------------------------
    // User shared pb — template U_LPOF_DEFLATED_B64 with flag 77 replaced by
    // the partner client_id allowlist.
    // -----------------------------------------------------------------------

    public static byte[] BuildUserSharedPb(
        string accountEmail,
        int versionCode = DefaultVersionCode,
        IReadOnlyList<string>? clientIds = null)
    {
        string uSnapTok =
            $"{accountEmail} {UserConfigPkg}#{G1Package} {versionCode} 0 0 {UserConfigPkg}#{G1Package} 0 0 -1 -1 -1";
        byte[] lpoa = EncodeFieldBytes(1, Encoding.UTF8.GetBytes(uSnapTok));

        byte[] uLpofRaw = InflateRaw(Convert.FromBase64String(ULpofDeflatedB64));
        var ents = ParseLpof(uLpofRaw).ToDictionary(e => e.Id, e => e);

        var allowlist = clientIds ?? DefaultXiaomiClientIds;
        var payload = new MemoryStream();
        foreach (string cid in allowlist)
            payload.Write(EncodeFieldBytes(1, Encoding.UTF8.GetBytes(cid)));
        ents[FlagClientIdAllowlist] = new LpofEntry(
            FlagClientIdAllowlist, 5, false, 0, payload.ToArray());

        byte[] deflated = DeflateRaw(EncodeLpof(ents.Values.ToList()));

        using var outBuf = new MemoryStream();
        outBuf.Write(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 });
        outBuf.Write(WriteVarint((ulong)lpoa.Length));
        outBuf.Write(lpoa);
        outBuf.Write(WriteVarint((ulong)deflated.Length));
        outBuf.Write(deflated);
        return outBuf.ToArray();
    }

    // -----------------------------------------------------------------------
    // Templates (pre-extracted from G1 1.281.893840500 by the Python seeder).
    // -----------------------------------------------------------------------

    public const string DSharedPbB64 = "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";

    public const string ULpofDeflatedB64 = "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";
}

// ---------------------------------------------------------------------------
// Little-endian u64 helpers (unchecked, no span-conditional pitfalls).
// ---------------------------------------------------------------------------

internal static class BinaryReaderPrimitives
{
    public static ulong ReadULongLE(ReadOnlySpan<byte> buf, int offset)
    {
        ulong v = 0;
        for (int i = 7; i >= 0; i--) v = (v << 8) | buf[offset + i];
        return v;
    }
}

internal static class BinaryWriterPrimitives
{
    public static void WriteULongLE(Span<byte> buf, int offset, ulong v)
    {
        for (int i = 0; i < 8; i++) buf[offset + i] = (byte)(v >> (8 * i));
    }
}