using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DarkLor.Core.Catalog;

namespace DarkLor.Core.Profiles;

public sealed record AuditGateEntryFailure(int Index, string Model, string Fingerprint, IReadOnlyList<string> Errors);

public sealed record CatalogAuditReport(
    bool Passed,
    int TotalCount,
    int PassedCount,
    int FailedCount,
    IReadOnlyList<AuditGateEntryFailure> Failures);

/// <summary>
/// Hard provenance & coherence gate for device catalog records and PIF payloads.
/// Rejects synthetic records, duplicate fingerprints, placeholder -0-g0 kernels,
/// fabricated baseband/bootloader strings, SDK-vs-BuildID mismatches, SoC/CPU mismatches,
/// and stale PIF security patches (> 11 months).
/// </summary>
public static partial class ProfileAuditGate
{
    public static readonly IReadOnlySet<string> AllowedProvenances =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "official_ota",
            "pixel_beta",
            "real_device_dump",
        };

    private static readonly Dictionary<int, string[]> SdkAospBuildPrefixes = new()
    {
        [31] = ["SP", "SQ", "SD"],
        [32] = ["SP", "SQ", "SD"],
        [33] = ["TP", "TQ", "TD"],
        [34] = ["UP", "UQ", "UD"],
        [35] = ["AP", "AQ", "AD"],
        [36] = ["BP", "BQ", "BD"],
        [37] = ["CP", "CQ", "CD", "DP"],
        [38] = ["DP", "DQ", "DD"],
    };

    [GeneratedRegex(@"^([^/]+)/([^/]+)/([^:]+):([^/]+)/([^/]+)/([^:]+):([^/]+)/(.+)$")]
    private static partial Regex FingerprintRegex();

    [GeneratedRegex(@"^[A-Z]{2}\d[A-Z]\.")]
    private static partial Regex AospBuildIdRegex();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex IsoDateRegex();

    public static IReadOnlyList<string> AuditEntry(DeviceCatalogEntry entry, bool requireProvenance = true)
    {
        var errors = new List<string>();
        if (entry == null)
        {
            errors.Add("entry is null");
            return errors;
        }

        var prov = (entry.Provenance ?? string.Empty).Trim();
        if (requireProvenance)
        {
            if (string.IsNullOrWhiteSpace(prov) || !AllowedProvenances.Contains(prov))
                errors.Add($"provenance '{prov}' is rejected; allowed: official_ota, pixel_beta, real_device_dump");
        }
        else if (prov.Equals("synthetic", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("provenance 'synthetic' is forbidden");
        }

        var fp = (entry.Fingerprint ?? string.Empty).Trim();
        var match = FingerprintRegex().Match(fp);
        if (!match.Success)
        {
            errors.Add($"invalid fingerprint format: '{fp}'");
        }
        else
        {
            var fpBrand = match.Groups[1].Value;
            var fpDev = match.Groups[3].Value;
            var fpRel = match.Groups[4].Value;
            var fpId = match.Groups[5].Value;
            var fpInc = match.Groups[6].Value;
            var fpType = match.Groups[7].Value;
            var fpTags = match.Groups[8].Value;

            if (!fpType.Equals("user", StringComparison.Ordinal) || !fpTags.Equals("release-keys", StringComparison.Ordinal))
                errors.Add($"fingerprint must be :user/release-keys (got :{fpType}/{fpTags})");
            if (!fpBrand.Equals(entry.Brand, StringComparison.OrdinalIgnoreCase))
                errors.Add($"brand '{entry.Brand}' != fingerprint brand '{fpBrand}'");
            if (!fpDev.Equals(entry.Device, StringComparison.Ordinal))
                errors.Add($"device '{entry.Device}' != fingerprint device '{fpDev}'");
            if (!fpRel.Equals(entry.Release, StringComparison.Ordinal))
                errors.Add($"release '{entry.Release}' != fingerprint release '{fpRel}'");
            if (!fpId.Equals(entry.BuildId, StringComparison.Ordinal))
                errors.Add($"build_id '{entry.BuildId}' != fingerprint id '{fpId}'");
            if (!fpInc.Equals(entry.Incremental, StringComparison.Ordinal))
                errors.Add($"incremental '{entry.Incremental}' != fingerprint incremental '{fpInc}'");
        }

        var kernel = (entry.KernelRelease ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(kernel) || kernel.Contains("-0-g0", StringComparison.OrdinalIgnoreCase))
            errors.Add($"placeholder or empty kernel_release: '{kernel}'");

        var platform = (entry.Platform ?? string.Empty).Trim();
        var inc = (entry.Incremental ?? string.Empty).Trim();
        var baseband = (entry.Baseband ?? string.Empty).Trim();
        var bootloader = (entry.Bootloader ?? string.Empty).Trim();

        if (!string.IsNullOrEmpty(platform) && !string.IsNullOrEmpty(inc) &&
            baseband.Equals($"{platform}-{inc}", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"synthetic baseband == <platform>-<incremental>: '{baseband}'");
        }

        if (!string.IsNullOrEmpty(inc) && !string.IsNullOrEmpty(bootloader) &&
            !bootloader.Equals("unknown", StringComparison.OrdinalIgnoreCase) &&
            bootloader.Equals(inc, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"synthetic bootloader == incremental: '{bootloader}'");
        }

        var buildId = (entry.BuildId ?? string.Empty).Trim();
        if (SdkAospBuildPrefixes.TryGetValue(entry.Sdk, out var prefixes) && AospBuildIdRegex().IsMatch(buildId))
        {
            if (!prefixes.Any(p => buildId.StartsWith(p, StringComparison.Ordinal)))
                errors.Add($"build_id '{buildId}' conflicts with sdk={entry.Sdk} (expected {string.Join('/', prefixes)})");
        }

        var socMfr = (entry.SocManufacturer ?? string.Empty).ToLowerInvariant();
        var glRen = (entry.GlRenderer ?? string.Empty).ToLowerInvariant();
        var cpuImpl = (entry.CpuImplementer ?? string.Empty).ToLowerInvariant();
        var cpuPartBig = (entry.CpuPartBig ?? string.Empty).ToLowerInvariant();
        if (socMfr.Contains("qualcomm") || glRen.Contains("adreno"))
        {
            if (cpuImpl == "0x53" || cpuPartBig == "0x002")
                errors.Add($"Qualcomm/Adreno device carries Samsung Mongoose CPU ({entry.CpuImplementer}/{entry.CpuPartBig})");
            if (glRen.Contains("mali"))
                errors.Add($"Qualcomm SoC paired with Mali GPU ('{entry.GlRenderer}')");
        }

        var patch = (entry.SecurityPatch ?? string.Empty).Trim();
        if (!IsoDateRegex().IsMatch(patch) || !DateOnly.TryParse(patch, out _))
            errors.Add($"invalid security_patch format: '{patch}'");

        return errors;
    }

    public static CatalogAuditReport AuditCatalog(IEnumerable<DeviceCatalogEntry> entries, bool requireProvenance = true)
    {
        var list = entries.ToList();
        var seenFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failures = new List<AuditGateEntryFailure>();

        for (int i = 0; i < list.Count; i++)
        {
            var e = list[i];
            var errs = AuditEntry(e, requireProvenance).ToList();
            var fp = (e.Fingerprint ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(fp) && !seenFingerprints.Add(fp))
            {
                errs.Add($"duplicate fingerprint: '{fp}'");
            }
            if (errs.Count > 0)
            {
                failures.Add(new AuditGateEntryFailure(i, e.Model, fp, errs));
            }
        }

        var passedCount = list.Count - failures.Count;
        return new CatalogAuditReport(
            Passed: list.Count > 0 && failures.Count == 0,
            TotalCount: list.Count,
            PassedCount: passedCount,
            FailedCount: failures.Count,
            Failures: failures);
    }

    public static IReadOnlyList<string> AuditPifJson(string pifJson, DateOnly? nowUtc = null)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(pifJson))
        {
            errors.Add("pif json is empty");
            return errors;
        }

        try
        {
            using var doc = JsonDocument.Parse(pifJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("pif json root must be an object");
                return errors;
            }

            string? fp = TryGetStringAny(root, "FINGERPRINT", "fingerprint");
            if (string.IsNullOrWhiteSpace(fp) || !fp.Contains(":user/release-keys", StringComparison.Ordinal))
                errors.Add($"invalid PIF fingerprint: '{fp}'");

            string? patch = TryGetStringAny(root, "SECURITY_PATCH", "security_patch", "securityPatch");
            if (string.IsNullOrWhiteSpace(patch) || !DateOnly.TryParse(patch, out var patchDate))
            {
                errors.Add($"invalid PIF security_patch: '{patch}'");
            }
            else
            {
                var today = nowUtc ?? DateOnly.FromDateTime(DateTime.UtcNow);
                var cutoff = today.AddMonths(-11);
                if (patchDate < cutoff)
                    errors.Add($"stale PIF security_patch '{patch}' (> 11 months older than {today:yyyy-MM-dd})");
            }
        }
        catch (JsonException ex)
        {
            errors.Add($"malformed PIF JSON: {ex.Message}");
        }

        return errors;
    }

    public static string ComputeCanonicalSha256(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string? TryGetStringAny(JsonElement obj, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (obj.TryGetProperty(k, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString();
        }
        return null;
    }
}
