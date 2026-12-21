using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Rpc;
using Microsoft.Data.Sqlite;

namespace DarkLor.Core.Offer;

// ---------------------------------------------------------------------------
// DLBKV1 stream reader (daemon BACKUP_STREAM container, BIG-ENDIAN).
// header: "DLBKV1\x00\n" + >I count
// entry:  >H namelen + name(utf8) + >II (mode, datalen) + data
// ---------------------------------------------------------------------------

public sealed record Dlbkv1Entry(string Name, uint Mode, byte[] Data);

public static class Dlbkv1Reader
{
    private static readonly byte[] MagicBytes = Encoding.ASCII.GetBytes("DLBKV1\x00\n");

    public static IReadOnlyList<Dlbkv1Entry> Read(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 12 || !raw[..8].SequenceEqual(MagicBytes))
            throw new InvalidDataException("DLBKV1_BAD_MAGIC");

        var pos = 8;
        var count = BinaryPrimitives.ReadUInt32BigEndian(raw.Slice(pos, 4));
        pos += 4;
        if (count > 65535) throw new InvalidDataException("DLBKV1_BAD_COUNT");

        var entries = new List<Dlbkv1Entry>((int)count);
        for (var n = 0; n < count; n++)
        {
            if (pos + 2 > raw.Length) throw new InvalidDataException("DLBKV1_TRUNCATED_NAME_LEN");
            var nameLen = BinaryPrimitives.ReadUInt16BigEndian(raw.Slice(pos, 2));
            pos += 2;
            if (pos + nameLen > raw.Length) throw new InvalidDataException("DLBKV1_TRUNCATED_NAME");
            var name = Encoding.UTF8.GetString(raw.Slice(pos, nameLen));
            pos += nameLen;
            if (pos + 8 > raw.Length) throw new InvalidDataException("DLBKV1_TRUNCATED_HEADER");
            var mode = BinaryPrimitives.ReadUInt32BigEndian(raw.Slice(pos, 4));
            var dataLen = BinaryPrimitives.ReadUInt32BigEndian(raw.Slice(pos + 4, 4));
            pos += 8;
            if (dataLen > int.MaxValue - pos || pos + (int)dataLen > raw.Length)
                throw new InvalidDataException("DLBKV1_TRUNCATED_DATA");
            var data = raw.Slice(pos, (int)dataLen).ToArray();
            pos += (int)dataLen;
            entries.Add(new Dlbkv1Entry(name, mode, data));
        }
        return entries;
    }
}

// ---------------------------------------------------------------------------
// Minimal protobuf wire reader (eligibility response_data decode).
// ---------------------------------------------------------------------------

public readonly record struct ProtobufField(int Field, int Wire, ulong Varint, byte[]? Bytes);

public static class ProtobufLite
{
    public static IReadOnlyList<ProtobufField> Parse(ReadOnlySpan<byte> buf)
    {
        var fields = new List<ProtobufField>();
        var i = 0;
        while (i < buf.Length)
        {
            if (!TryReadVarint(buf, ref i, out var tag)) break;
            var field = (int)(tag >> 3);
            var wire = (int)(tag & 7);
            if (field == 0) break;
            switch (wire)
            {
                case 0:
                    if (!TryReadVarint(buf, ref i, out var value)) return fields;
                    fields.Add(new ProtobufField(field, wire, value, null));
                    break;
                case 1:
                    if (i + 8 > buf.Length) return fields;
                    i += 8;
                    fields.Add(new ProtobufField(field, wire, 0, null));
                    break;
                case 2:
                    if (!TryReadVarint(buf, ref i, out var lenV)) return fields;
                    if (lenV > (ulong)(int.MaxValue - i)) return fields;
                    var len = (int)lenV;
                    if (i + len > buf.Length) return fields;
                    fields.Add(new ProtobufField(field, wire, 0, buf.Slice(i, len).ToArray()));
                    i += len;
                    break;
                case 5:
                    if (i + 4 > buf.Length) return fields;
                    i += 4;
                    fields.Add(new ProtobufField(field, wire, 0, null));
                    break;
                default:
                    return fields;
            }
        }
        return fields;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> buf, ref int i, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (i < buf.Length)
        {
            var b = buf[i];
            i++;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
            if (shift > 63) return false;
        }
        return false;
    }
}

// ---------------------------------------------------------------------------
// PartnerOfferEligibilityCache response_data decode.
// f1: 8 = redirect to G1 main (no offer screen), 9 = gate PASSED no promo,
//     13 = gate FAILED offer incompatible (server sends 421B UI).
// f5: reason code. f6: UI payload.
// ---------------------------------------------------------------------------

public sealed record EligibilityDecode(int? F1, int? F5, int? F6Length, string? Email, string? Url)
{
    public string? F1Meaning => F1 switch
    {
        8 => "redirect to G1 main page (no offer screen)",
        9 => "gate PASSED, no promo for this device/account",
        13 => "gate FAILED, offer incompatible (server sends 421B UI)",
        _ => null,
    };

    public static EligibilityDecode? FromResponseData(ReadOnlySpan<byte> raw)
    {
        int? f1 = null;
        int? f5 = null;
        int? f6Length = null;
        string? email = null;
        string? url = null;

        foreach (var field in ProtobufLite.Parse(raw))
        {
            if (field.Wire != 2 || field.Bytes is null) continue;
            switch (field.Field)
            {
                case 1:
                    foreach (var inner in ProtobufLite.Parse(field.Bytes))
                    {
                        if (inner.Field == 1 && inner.Wire == 0) f1 = (int)inner.Varint;
                        else if (inner.Field == 5 && inner.Wire == 0) f5 = (int)inner.Varint;
                        else if (inner.Field == 6 && inner.Wire == 2 && inner.Bytes is not null) f6Length = inner.Bytes.Length;
                    }
                    break;
                case 2:
                    var text = Encoding.UTF8.GetString(field.Bytes);
                    if (text.StartsWith("http", StringComparison.Ordinal))
                        url = text.Split('?')[0];
                    break;
                case 3:
                    email = Encoding.UTF8.GetString(field.Bytes);
                    break;
            }
        }

        if (f1 is null && f5 is null && f6Length is null && email is null && url is null) return null;
        return new EligibilityDecode(f1, f5, f6Length, email, url);
    }
}

// ---------------------------------------------------------------------------
// Official xiaomi_3month_aip_trial eligible model numbers
// (one.google.com/offer/terms-and-conditions/xiaomi_3month_aip_trial).
// ---------------------------------------------------------------------------

public static class OfferModelList
{
    public static IReadOnlyList<string> Models { get; } =
    [
        "25128PNA1G", // Leica Leitzphone powered by Xiaomi
        "2607APCA5G", // Poco F9 Pro
        "26077PC53G", // Poco F9 Ultra
        "24129PN74G", "24129PN74I", // Xiaomi 15
        "25010PN30G", "25010PN30I", // Xiaomi 15 Ultra
        "25069PTEBG",               // Xiaomi 15T
        "2506BPN68G", "2506BPN68R", // Xiaomi 15T Pro
        "25113PN0EG", "25113PN0EI", // Xiaomi 17
        "2512BPNDAG", "2512BPNDAI", // Xiaomi 17 Ultra
        "2602DPT53G", "2602DPT53I", // Xiaomi 17T
        "2602EPTC0G", "2602EPTC0R", // Xiaomi 17T Pro
        "2609BPN61G", "2609BPN61I", // Xiaomi 18 Pro
        "2611FPNFAG", "2611FPNFAR", // Xiaomi 18 Pro Max
    ];

    public static bool IsOfferModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) &&
        Models.Any(m => string.Equals(m, model, StringComparison.OrdinalIgnoreCase));
}

// ---------------------------------------------------------------------------
// Scan results.
// ---------------------------------------------------------------------------

public sealed record OfferTokenHit(string Member, string Kind, string Value);

public sealed record OfferScanPayload(
    IReadOnlyList<string> Tokens,
    IReadOnlyList<OfferTokenHit> Hits,
    EligibilityDecode? Eligibility,
    IReadOnlyList<string> PlanOffers);

public sealed record OfferScanResult(
    string Serial,
    string? Model,
    bool ModelInOfferList,
    long BackupBytes,
    string Sha256,
    IReadOnlyList<string> Tokens,
    string? OfferUrl,
    EligibilityDecode? Eligibility,
    IReadOnlyList<OfferTokenHit> Hits,
    IReadOnlyList<string> PlanOffers,
    DateTimeOffset ScannedAtUtc);

public sealed record OfferFlowResult(
    OfferScanResult Scan,
    bool Triggered,
    string? TriggerUrl,
    bool Opened,
    string? OpenedUrl,
    string? OpenError,
    int WaitSeconds);

// ---------------------------------------------------------------------------
// OfferLinkService — C# port of MiChangerPro OfferLinkService + the no-su
// BACKUP_STREAM grep path from scratch/offer_link.py.
//
// MiChanger greps the G1 app dir with su:
//   grep -aoE "https?://one\.google\.com/partner-eft-onboard/[A-Za-z0-9_-]+"
//       /data/data/com.google.android.apps.subscriptions.red/*
// The SM-G965N has no userspace su, so the token sweep runs over the
// BACKUP_STREAM archive instead (same bytes, host-side), plus a protobuf
// decode of PartnerOfferEligibilityCache.db for the f1/f5 verdict.
// ---------------------------------------------------------------------------

public sealed partial class OfferLinkService
{
    public const string DefaultG1Package = "com.google.android.apps.subscriptions.red";
    // Partner offer redemption flow (DroidGuard google_one_android_offer_redemption gate).
    public const string RedeemOfferUrl = "https://one.google.com/redeemoffer";
    // Google AI Pro trial flow — manifest intent filter one.google.com/ai (in-app AI page,
    // the "Try Google AI Pro" entry; NOT the /redeemoffer partner gate).
    public const string AiTrialUrl = "https://one.google.com/ai";
    public const string OfferUrlPrefix = "https://one.google.com/offer/";

    private const long MaxMemberBytes = 60 * 1024 * 1024;

    private static readonly string[] CacheNameFilters =
    [
        "PartnerOfferEligibilityCache",
        "G1EligibilityCache",
        "SponsoredMembershipEligibility",
        "RedeemedPerks",
        "StorefrontEligibility",
    ];

    [GeneratedRegex("partner-eft-onboard/([A-Za-z0-9_-]+)")]
    private static partial Regex PartnerEftRegex();

    [GeneratedRegex(@"https?://one\.google\.com/[a-z0-9-]+/[A-Za-z0-9_-]+")]
    private static partial Regex OneGoogleUrlRegex();

    [GeneratedRegex("offer[_-]?(?:id|token)[\"'\\s:=]+([A-Za-z0-9_-]{8,})", RegexOptions.IgnoreCase)]
    private static partial Regex OfferIdRegex();

    [GeneratedRegex("\"sku\"\\s*:\\s*\"(g1\\.[A-Za-z0-9._-]+)\"")]
    private static partial Regex PlanSkuRegex();

    [GeneratedRegex("\"offerId\"\\s*:\\s*\"([A-Za-z0-9._-]+)\"")]
    private static partial Regex PlanOfferIdRegex();

    [GeneratedRegex("eft-\\d+(?:mo|month)\\b")]
    private static partial Regex EftOfferRegex();

    private readonly DeviceBackend _backend;
    private readonly string _g1Package;

    public OfferLinkService(DeviceBackend backend, string? g1Package = null)
    {
        _backend = backend;
        _g1Package = string.IsNullOrWhiteSpace(g1Package) ? DefaultG1Package : g1Package;
    }

    public string G1Package => _g1Package;

    public static string BuildOfferUrl(string token) => OfferUrlPrefix + token;

    // Full scan: STATUS (model) + BACKUP_STREAM (G1) + token sweep + cache decode.
    public async Task<OfferScanResult> ScanAsync(string serial, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        await using var client = await _backend.ConnectAsync(serial, ct);

        string? model = null;
        try
        {
            var status = await client.GetStatusAsync(ct);
            status.TryGetValue("model", out model);
        }
        catch (Exception ex) when (ex is DarkLorRpcException or IOException or SocketException or TimeoutException or OperationCanceledException)
        {
            // STATUS is diagnostic only; the scan proceeds without it.
        }

        using var ms = new MemoryStream();
        var proof = await client.BackupStreamAsync(new BackupRequest { Packages = [_g1Package] }, ms, ct);
        var payload = ScanBackup(ms.ToArray());

        return new OfferScanResult(
            serial,
            model,
            OfferModelList.IsOfferModel(model),
            proof.BytesWritten,
            proof.Sha256Hex,
            payload.Tokens,
            payload.Tokens.Count > 0 ? BuildOfferUrl(payload.Tokens[0]) : null,
            payload.Eligibility,
            payload.Hits,
            payload.PlanOffers,
            DateTimeOffset.UtcNow);
    }

    // OPEN_URL on the device — kicks the G1 eligibility RPC for the given flow URL.
    public async Task TriggerEligibilityAsync(string serial, string url = RedeemOfferUrl, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        await using var client = await _backend.ConnectAsync(serial, ct);
        await client.OpenUrlAsync(url, ct);
    }

    // Resolve the flow parameter: "ai" | "redeem" | full URL.
    public static string ResolveFlowUrl(string? flow) => flow?.ToLowerInvariant() switch
    {
        null or "" or "redeem" => RedeemOfferUrl,
        "ai" => AiTrialUrl,
        _ => flow!.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? flow : RedeemOfferUrl,
    };

    // OPEN_URL https://one.google.com/offer/{TOKEN} — EFT redemption page.
    public async Task OpenOfferUrlAsync(string serial, string url, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serial);
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        await using var client = await _backend.ConnectAsync(serial, ct);
        await client.OpenUrlAsync(url, ct);
    }

    // trigger (optional) -> wait -> scan -> open (optional).
    public async Task<OfferFlowResult> RunFlowAsync(
        string serial,
        bool trigger = true,
        bool open = true,
        int waitSeconds = 20,
        string? flow = null,
        CancellationToken ct = default)
    {
        var triggerUrl = ResolveFlowUrl(flow);
        if (trigger)
        {
            await TriggerEligibilityAsync(serial, triggerUrl, ct);
            if (waitSeconds > 0) await Task.Delay(TimeSpan.FromSeconds(waitSeconds), ct);
        }

        var scan = await ScanAsync(serial, ct);
        var opened = false;
        string? openError = null;
        if (open && scan.OfferUrl != null)
        {
            try
            {
                await OpenOfferUrlAsync(serial, scan.OfferUrl, ct);
                opened = true;
            }
            catch (Exception ex)
            {
                openError = ex.Message;
            }
        }

        return new OfferFlowResult(
            scan,
            trigger,
            trigger ? triggerUrl : null,
            opened,
            opened ? scan.OfferUrl : null,
            openError,
            waitSeconds);
    }

    // Pure parse of a BACKUP_STREAM blob (no device) — testable seam.
    public static OfferScanPayload ScanBackup(byte[] blob)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var entries = Dlbkv1Reader.Read(blob);
        var appdata = entries.FirstOrDefault(e => e.Name == "appdata.tar.gz");
        if (appdata is null)
            return new OfferScanPayload([], [], TryDecodeEntries(entries, []), []);

        var tokens = new List<string>();
        var hits = new List<OfferTokenHit>();
        var planOffers = new List<string>();
        var cacheMembers = new List<(string Leaf, byte[] Data)>();

        using var gz = new GZipStream(new MemoryStream(appdata.Data), CompressionMode.Decompress, leaveOpen: true);
        using var tar = new TarReader(gz, leaveOpen: true);
        TarEntry? entry;
        while ((entry = tar.GetNextEntry()) != null)
        {
            if (entry.EntryType != TarEntryType.RegularFile || entry.DataStream is null) continue;
            var name = entry.Name ?? string.Empty;
            if (entry.Length is > MaxMemberBytes) continue;

            byte[] bytes;
            using (var member = new MemoryStream())
            {
                var buf = new byte[64 * 1024];
                int read;
                long total = 0;
                while ((read = entry.DataStream.Read(buf, 0, buf.Length)) > 0)
                {
                    total += read;
                    if (total > MaxMemberBytes) break;
                    member.Write(buf, 0, read);
                }
                bytes = member.ToArray();
            }

            var leaf = name.Replace('\\', '/').Split('/').Last();
            var text = Encoding.Latin1.GetString(bytes);

            foreach (Match m in PartnerEftRegex().Matches(text))
            {
                hits.Add(new OfferTokenHit(leaf, "partner_eft_onboard", m.Value));
                var token = m.Groups[1].Value;
                if (!tokens.Contains(token, StringComparer.Ordinal)) tokens.Add(token);
            }
            foreach (Match m in OneGoogleUrlRegex().Matches(text))
            {
                if (m.Value.Contains("partner-eft-onboard/", StringComparison.Ordinal)) continue;
                hits.Add(new OfferTokenHit(leaf, "one_google_url", m.Value));
            }
            foreach (Match m in OfferIdRegex().Matches(text))
            {
                hits.Add(new OfferTokenHit(leaf, "offer_id_token", m.Value));
            }
            foreach (Match m in PlanSkuRegex().Matches(text))
            {
                var sku = "sku=" + m.Groups[1].Value;
                if (!planOffers.Contains(sku, StringComparer.Ordinal)) planOffers.Add(sku);
            }
            foreach (Match m in PlanOfferIdRegex().Matches(text))
            {
                var offer = "offerId=" + m.Groups[1].Value;
                if (!planOffers.Contains(offer, StringComparer.Ordinal)) planOffers.Add(offer);
            }
            foreach (Match m in EftOfferRegex().Matches(text))
            {
                if (!planOffers.Contains(m.Value, StringComparer.Ordinal)) planOffers.Add(m.Value);
            }

            if (CacheNameFilters.Any(k => name.Contains(k, StringComparison.Ordinal)))
                cacheMembers.Add((leaf, bytes));
        }

        var eligibility = TryDecodeEntries(entries, cacheMembers);
        return new OfferScanPayload(tokens, hits, eligibility, planOffers);
    }

    // Cache decode: write members (incl. -wal siblings) to a temp dir, open
    // each .db with sqlite, walk every table, decode the first BLOB that
    // parses as an eligibility response. PartnerOfferEligibilityCache wins.
    private static EligibilityDecode? TryDecodeEntries(
        IReadOnlyList<Dlbkv1Entry> entries,
        List<(string Leaf, byte[] Data)> cacheMembers)
    {
        if (cacheMembers.Count == 0)
        {
            // Fallback: top-level DLBKV1 entries that look like caches.
            cacheMembers = entries
                .Where(e => CacheNameFilters.Any(k => e.Name.Contains(k, StringComparison.Ordinal)))
                .Select(e => (e.Name.Replace('\\', '/').Split('/').Last(), e.Data))
                .ToList();
            if (cacheMembers.Count == 0) return null;
        }

        var dir = Path.Combine(Path.GetTempPath(), "darklor-offer-scan", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var (leaf, data) in cacheMembers)
            {
                // Daemon names members 'SqliteKeyValueCache:<name>.db' — the colon is
                // invalid on Windows; sanitize consistently so <db> + <db>-wal stay paired.
                var safeLeaf = string.Join('_', leaf.Split(Path.GetInvalidFileNameChars()));
                if (safeLeaf.Length == 0) continue;
                File.WriteAllBytes(Path.Combine(dir, safeLeaf), data);
            }

            var dbs = Directory.GetFiles(dir, "*.db")
                .OrderByDescending(p => p.Contains("PartnerOfferEligibilityCache", StringComparison.Ordinal))
                .ToArray();
            foreach (var db in dbs)
            {
                var decoded = DecodeCacheDb(db);
                if (decoded?.F1 != null) return decoded;
            }
            return null;
        }
        catch (SqliteException)
        {
            return null;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static EligibilityDecode? DecodeCacheDb(string dbPath)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        connection.Open();

        var tables = new List<string>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var table = reader.GetString(0);
                if (table == "android_metadata" || table.StartsWith("sqlite_", StringComparison.Ordinal)) continue;
                tables.Add(table);
            }
        }

        foreach (var table in tables)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    if (reader.GetValue(i) is not byte[] blob) continue;
                    var decoded = EligibilityDecode.FromResponseData(blob);
                    if (decoded?.F1 != null) return decoded;
                }
            }
        }
        return null;
    }
}
