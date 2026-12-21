using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace DarkLor.Core.Integrity;

public enum KeyboxVerdict
{
    ValidHardware,
    UnlockedBootloader,
    Revoked,
    Expired,
    NotYetValid,
    KeyMismatch,
    InvalidChain,
    SoftwareRoot,
    UnknownRoot,
    Malformed,
}

public enum KeyboxRootAuthority
{
    Google,
    Aosp,
    Knox,
    Unknown,
    None,
}

public sealed record RkpProvisioningReport(
    bool Present,
    long? CertsIssuedLast30Days,
    string? Manufacturer,
    string? ValidatedEntity,
    string? VerifiedBootVerdict,
    string? VerifiedBootHash,
    string? BuildVerdict,
    string? BuildFingerprint,
    string? FormFactor,
    string? Brand,
    string? Product,
    string? Device,
    string? BootStateColor = null);

public sealed record AttestationRootOfTrustReport(
    bool Present,
    bool? DeviceLocked,
    int? VerifiedBootState,
    string? VerifiedBootHash);

public sealed record KeyboxCertReport(
    int Index,
    string Subject,
    string Issuer,
    string SerialHex,
    DateTimeOffset NotBeforeUtc,
    DateTimeOffset NotAfterUtc,
    bool Expired,
    bool NotYetValid,
    string KeyAlgorithm,
    int KeySizeBits,
    bool? SignatureValid,
    bool RevocationChecked,
    bool Revoked,
    string? RevocationStatus,
    string? RevocationReason,
    RkpProvisioningReport? Provisioning,
    AttestationRootOfTrustReport? AttestationRootOfTrust = null);

public sealed record KeyboxKeyReport(
    string Algorithm,
    bool AlgorithmRecognized,
    bool PrivateKeyPresent,
    string? PrivateKeyEncoding,
    bool? PrivateKeyMatchesLeaf,
    string SecurityLevel,
    bool IsRkp,
    KeyboxRootAuthority RootAuthority,
    bool ChainLinkageValid,
    bool ChainSignaturesValid,
    bool AnyExpired,
    bool AnyNotYetValid,
    bool AnyRevoked,
    bool RevocationChecked,
    KeyboxVerdict Verdict,
    IReadOnlyList<KeyboxCertReport> Certs,
    RkpProvisioningReport? Provisioning,
    string? Error,
    bool IsBootloaderUnlocked = false,
    string? RkpStatus = null,
    string? BootState = null,
    bool LeafIsCa = true,
    bool HasAttestationRotUnlocked = false,
    bool RequiresLegacyFirstApiPif = false);

public sealed record KeyboxInspectionReport(
    bool Ok,
    string DeviceId,
    KeyboxVerdict Verdict,
    bool IsRkp,
    string SecurityLevel,
    KeyboxRootAuthority RootAuthority,
    bool RevocationChecked,
    bool AnyRevoked,
    string? VerifiedBootHash,
    string? BuildFingerprint,
    DateTimeOffset? EarliestNotAfterUtc,
    IReadOnlyList<KeyboxKeyReport> Keys,
    string? Error,
    string Summary,
    bool IsBootloaderUnlocked = false,
    string? RkpStatus = null,
    string? BootState = null,
    bool RequiresLegacyFirstApiPif = false)
{
    public bool IsEligibleForPlayIntegrity =>
        Ok &&
        Verdict is not (KeyboxVerdict.UnlockedBootloader
            or KeyboxVerdict.Revoked
            or KeyboxVerdict.Expired
            or KeyboxVerdict.NotYetValid
            or KeyboxVerdict.KeyMismatch
            or KeyboxVerdict.InvalidChain
            or KeyboxVerdict.SoftwareRoot
            or KeyboxVerdict.Malformed);
}

/// <summary>
/// Read-only inspector for Android Key Attestation keybox.xml files.
/// Verifies private-key-to-leaf cryptographic correspondence, full X.509 signature linkage,
/// Google/AOSP/Knox trust-anchor classification, cache-busted live Google CRL status,
/// and RKP OID 1.3.6.1.4.1.11129.2.1.30 CBOR provisioningInfo without ever exposing key material.
/// </summary>
public sealed class KeyboxInspector : IDisposable
{
    public const string KeyAttestationOid = "1.3.6.1.4.1.11129.2.1.17";
    public const string RkpProvisioningOid = "1.3.6.1.4.1.11129.2.1.30";
    public const string GoogleRevocationUrl = "https://android.googleapis.com/attestation/status";
    private const int MaxKeyboxBytes = 256 * 1024;
    private static readonly TimeSpan CrlCacheTtl = TimeSpan.FromMinutes(10);

    // Pinned SubjectPublicKeyInfo trust anchors published at https://android.googleapis.com/attestation/root
    // plus reference AOSP software and Samsung Knox anchors.
    private static readonly byte[][] GoogleRootSpkis =
    [
        // Google RSA-4096 hardware attestation root (serial f92009e853b6b045)
        Convert.FromBase64String(
            "MIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEAr7bHgiuxpwHsK7Qui8xU" +
            "FmOr75gvMsd/dTEDDJdSSxtf6An7xyqpRR90PL2abxM1dEqlXnf2tqw1Ne4Xwl5j" +
            "lRfdnJLmN0pTy/4lj4/7tv0Sk3iiKkypnEUtR6WfMgH0QZfKHM1+di+y9TFRtv6y" +
            "//0rb+T+W8a9nsNL/ggjnar86461qO0rOs2cXjp3kOG1FEJ5MVmFmBGtnrKpa73X" +
            "pXyTqRxB/M0n1n/W9nGqC4FSYa04T6N5RIZGBN2z2MT5IKGbFlbC8UrW0DxW7AYI" +
            "mQQcHtGl/m00QLVWutHQoVJYnFPlXTcHYvASLu+RhhsbDmxMgJJ0mcDpvsC4PjvB" +
            "+TxywElgS70vE0XmLD+OJtvsBslHZvPBKCOdT0MS+tgSOIfga+z1Z1g7+DVagf7q" +
            "uvmag8jfPioyKvxnK/EgsTUVi2ghzq8wm27ud/mIM7AY2qEORR8Go3TVB4HzWQgp" +
            "Zrt3i5MIlCaY504LzSRiigHCzAPlHws+W0rB5N+er5/2pJKnfBSDiCiFAVtCLOZ7" +
            "gLiMm0jhO2B6tUXHI/+MRPjy02i59lINMRRev56GKtcd9qO/0kUJWdZTdA2XoS82" +
            "ixPvZtXQpUpuL12ab+9EaDK8Z4RHJYYfCT3Q5vNAXaiWQ+8PTWm2QgBR/bkwSWc+" +
            "NpUFgNPN9PvQi8WEg5UmAGMCAwEAAQ=="),
        // Google EC P-384 RKP root ("Key Attestation CA1", live since 2026-02-01)
        Convert.FromBase64String(
            "MHYwEAYHKoZIzj0CAQYFK4EEACIDYgAEI9ojcU7fPlsFCjxy6IRqzgeOoK0b+YsV" +
            "9FPQywiyw8EQRTkJ9u3qwfnI4DGoSLlBqClTXJfgfCcZvs60FikNMHnu4fkRzObf" +
            "gDkU2KNXezT9/RQ+XvNslxPHrHCowhGr"),
    ];

    private static readonly byte[][] AospRootSpkis =
    [
        Convert.FromBase64String(
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE7l1ex+HA220Dpn7mthvsTWpdamgu" +
            "D/9/SQ59dx9EIm29sa/6FsvHrcV30lacqrewLVQBXT5DKyqO107sSHVBpA=="),
        Convert.FromBase64String(
            "MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQCia63rbi5EYe/VDoLmt5TRdSMf" +
            "d5tjkWP/96r/C3JHTsAsQ+wzfNes7UA+jCigZtX3hwszl94OuE4TQKuvpSe/lWmg" +
            "MdsGUmX4RFlXYfC78hdLt0GAZMAoDo9Sd47b0ke2RekZyOmLw9vCkT/X11DEHTVm" +
            "+Vfkl5YLCazOkjWFmwIDAQAB"),
    ];

    private static readonly byte[][] KnoxRootSpkis =
    [
        Convert.FromBase64String(
            "MIGbMBAGByqGSM49AgEGBSuBBAAjA4GGAAQBs9Qjr//REhkXW7jUqjY9KNwWac4r" +
            "5+kdUGk+TZjRo1YEa47Axwj6AJsbOjo4QsHiYRiWTELvFeiuBsKqyuF0xyAAKvDo" +
            "fBqrEq1/Ckxo2mz7Q4NQes3g4ahSjtgUSh0k85fYwwHjCeLyZ5kEqgHG9OpOH526" +
            "FFAK3slSUgC8RObbxys="),
        Convert.FromBase64String(
            "MIGbMBAGByqGSM49AgEGBSuBBAAjA4GGAAQBhbGuLrpql5I2WJmrE5kEVZOo+dgA" +
            "46mKrVJf/sgzfzs2u7M9c1Y9ZkCEiiYkhTFE9vPbasmUfXybwgZ2EM30A1ABPd12" +
            "4n3JbEDfsB/wnMH1AcgsJyJFPbETZiy42Fhwi+2BCA5bcHe7SrdkRIYSsdBRaKBo" +
            "ZsapxB0gAOs0jSPRX5M="),
        Convert.FromBase64String(
            "MIGbMBAGByqGSM49AgEGBSuBBAAjA4GGAAQB9XeEN8lg6p5xvMVWG42P2Qi/aRKX" +
            "2rPRNgK92UlO9O/TIFCKHC1AWCLFitPVEow5W+yEgC2wOiYxgepY85TOoH0AuEkL" +
            "oiC6ldbF2uNVU3rYYSytWAJg3GFKd1l9VLDmxox58Hyw2Jmdd5VSObGiTFQ/SgKs" +
            "n2fbQPtpGlNxgEfd6Y8="),
    ];

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly SemaphoreSlim _crlLock = new(1, 1);
    private Dictionary<string, (string Status, string Reason)>? _crlEntries;
    private DateTimeOffset _crlFetchedAt = DateTimeOffset.MinValue;

    public KeyboxInspector(HttpClient? httpClient = null)
    {
        if (httpClient != null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _ownsHttp = true;
        }
    }

    public async Task<KeyboxInspectionReport> InspectFileAsync(
        string filePath,
        bool checkOnlineCrl = true,
        bool forceRefreshCrl = false,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Malformed("KEYBOX_FILE_NOT_FOUND");
        var fi = new FileInfo(filePath);
        if (fi.Length == 0 || fi.Length > MaxKeyboxBytes)
            return Malformed($"KEYBOX_SIZE_INVALID ({fi.Length} bytes)");
        var xml = await File.ReadAllTextAsync(filePath, ct);
        return await InspectXmlAsync(xml, checkOnlineCrl, forceRefreshCrl, nowUtc, ct);
    }

    public async Task<KeyboxInspectionReport> InspectXmlAsync(
        string xml,
        bool checkOnlineCrl = true,
        bool forceRefreshCrl = false,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(xml) || xml.Length > MaxKeyboxBytes)
            return Malformed("KEYBOX_EMPTY_OR_TOO_LARGE");

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
            };
            using var sr = new StringReader(xml);
            using var xr = XmlReader.Create(sr, settings);
            doc = XDocument.Load(xr);
        }
        catch (Exception ex)
        {
            return Malformed($"XML_PARSE_ERROR: {ex.Message}");
        }

        var root = doc.Root;
        if (root == null) return Malformed("XML_NO_ROOT");
        var keyboxEl = root.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("Keybox", StringComparison.OrdinalIgnoreCase)) ?? root;
        var deviceId = keyboxEl.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("DeviceID", StringComparison.OrdinalIgnoreCase))?.Value ?? "";
        var keyNodes = keyboxEl.Descendants().Where(e => e.Name.LocalName.Equals("Key", StringComparison.OrdinalIgnoreCase)).ToList();
        if (keyNodes.Count == 0) return Malformed("NO_KEY_ELEMENTS");

        Dictionary<string, (string Status, string Reason)>? crl = null;
        if (checkOnlineCrl)
            crl = await TryGetCrlAsync(forceRefreshCrl, ct);

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var reports = new List<KeyboxKeyReport>(keyNodes.Count);
        foreach (var kn in keyNodes)
            reports.Add(InspectKeyElement(kn, crl, now));

        var primary = reports.FirstOrDefault(r => r.Verdict == KeyboxVerdict.ValidHardware) ?? reports[0];
        var overallVerdict = ChooseOverallVerdict(reports);
        var isRkp = reports.Any(r => r.IsRkp);
        var secLevel = reports.Select(r => r.SecurityLevel).FirstOrDefault(s => s != "Unknown") ?? "Unknown";
        var rootAuth = primary.RootAuthority;
        var vbh = reports.Select(r => r.Provisioning?.VerifiedBootHash).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        var fp = reports.Select(r => r.Provisioning?.BuildFingerprint).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        var earliestExpiry = reports.SelectMany(r => r.Certs).Select(c => (DateTimeOffset?)c.NotAfterUtc).Min();
        var revChecked = crl != null;
        var anyRevoked = reports.Any(r => r.AnyRevoked);
        var isBootloaderUnlocked = reports.Any(r => r.IsBootloaderUnlocked);
        var rkpStatus = reports.Select(r => r.RkpStatus).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        var bootState = reports.Select(r => r.BootState).FirstOrDefault(s => !string.IsNullOrEmpty(s));
        var requiresLegacyFirstApiPif = reports.Any(r => r.RequiresLegacyFirstApiPif);

        var summary = BuildSummary(overallVerdict, isRkp, secLevel, rootAuth, revChecked, anyRevoked, vbh, earliestExpiry, isBootloaderUnlocked, rkpStatus, bootState, requiresLegacyFirstApiPif);
        return new KeyboxInspectionReport(
            Ok: true,
            DeviceId: deviceId,
            Verdict: overallVerdict,
            IsRkp: isRkp,
            SecurityLevel: secLevel,
            RootAuthority: rootAuth,
            RevocationChecked: revChecked,
            AnyRevoked: anyRevoked,
            VerifiedBootHash: vbh,
            BuildFingerprint: fp,
            EarliestNotAfterUtc: earliestExpiry,
            Keys: reports,
            Error: null,
            Summary: summary,
            IsBootloaderUnlocked: isBootloaderUnlocked,
            RkpStatus: rkpStatus,
            BootState: bootState,
            RequiresLegacyFirstApiPif: requiresLegacyFirstApiPif);
    }

    private KeyboxKeyReport InspectKeyElement(
        XElement keyEl,
        Dictionary<string, (string Status, string Reason)>? crl,
        DateTimeOffset now)
    {
        var algo = keyEl.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals("algorithm", StringComparison.OrdinalIgnoreCase))?.Value?.Trim() ?? "?";
        var algoNorm = algo.ToLowerInvariant();
        var algoRecognized = algoNorm is "rsa" or "ecdsa" or "ec";

        var privEl = keyEl.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("PrivateKey", StringComparison.OrdinalIgnoreCase));
        var privText = privEl?.Value?.Trim();
        var privPresent = !string.IsNullOrWhiteSpace(privText) && privText.Contains("-----BEGIN", StringComparison.Ordinal);
        string? privEncoding = null;
        if (privPresent)
        {
            var label = ExtractPemLabel(privText!, preferPrivateKey: true);
            privEncoding = label switch
            {
                "EC PRIVATE KEY" => "SEC1",
                "RSA PRIVATE KEY" => "PKCS#1",
                "PRIVATE KEY" => "PKCS#8",
                "ENCRYPTED PRIVATE KEY" => "PKCS#8 (encrypted)",
                _ => label ?? "unknown",
            };
        }

        var certEls = keyEl.Descendants().Where(e => e.Name.LocalName.Equals("Certificate", StringComparison.OrdinalIgnoreCase)).ToList();
        var parsedCerts = new List<X509Certificate2>(certEls.Count);
        var certReports = new List<KeyboxCertReport>(certEls.Count);
        string? parseErr = null;

        try
        {
            foreach (var ce in certEls)
            {
                var pem = NormalizePem(ce.Value, preferPrivateKey: false);
                var der = DecodePemBytes(pem);
                parsedCerts.Add(X509CertificateLoader.LoadCertificate(der));
            }
        }
        catch (Exception ex)
        {
            parseErr = $"CERT_PARSE_ERROR: {ex.Message}";
        }

        try
        {
            if (parseErr != null || parsedCerts.Count == 0)
            {
                return new KeyboxKeyReport(
                    algo, algoRecognized, privPresent, privEncoding, null, "Unknown", false,
                    KeyboxRootAuthority.None, false, false, false, false, false, crl != null,
                    KeyboxVerdict.Malformed, [], null, parseErr ?? "EMPTY_CERT_CHAIN");
            }

            var chainLinkageValid = true;
            var chainSigsValid = true;
            var anyExpired = false;
            var anyNotYetValid = false;
            var anyRevoked = false;
            var isBootloaderUnlocked = false;
            var hasAttestationRotUnlocked = false;
            string? bootState = null;
            RkpProvisioningReport? rkpProv = null;

            for (var i = 0; i < parsedCerts.Count; i++)
            {
                var cert = parsedCerts[i];
                var isTop = i == parsedCerts.Count - 1;
                var selfSigned = cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData);
                if (!isTop && !cert.IssuerName.RawData.AsSpan().SequenceEqual(parsedCerts[i + 1].SubjectName.RawData))
                    chainLinkageValid = false;

                bool? sigValid = null;
                if (isTop && selfSigned)
                    sigValid = VerifyCertSignedByCert(cert, cert);
                else if (!isTop)
                    sigValid = VerifyCertSignedByCert(cert, parsedCerts[i + 1]);

                if (sigValid == false) chainSigsValid = false;

                var nb = new DateTimeOffset(cert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
                var na = new DateTimeOffset(cert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
                var expired = na < now;
                var notYetValid = nb > now;
                if (expired) anyExpired = true;
                if (notYetValid) anyNotYetValid = true;

                var serialHex = cert.SerialNumber.ToLowerInvariant();
                var serialTrimmed = serialHex.TrimStart('0');
                if (string.IsNullOrEmpty(serialTrimmed)) serialTrimmed = "0";
                bool revoked = false;
                string? revStatus = null;
                string? revReason = null;
                if (crl != null && (crl.TryGetValue(serialHex, out var rev) || crl.TryGetValue(serialTrimmed, out rev)))
                {
                    revoked = true;
                    revStatus = rev.Status;
                    revReason = rev.Reason;
                    anyRevoked = true;
                }

                var prov = DecodeRkpProvisioning(cert);
                if (rkpProv == null && prov != null) rkpProv = prov;
                if (prov != null)
                {
                    if (!string.IsNullOrWhiteSpace(prov.BootStateColor))
                    {
                        var color = prov.BootStateColor.Trim().ToLowerInvariant();
                        if (IsUnlockedBootColor(color))
                        {
                            isBootloaderUnlocked = true;
                            bootState = color;
                        }
                        else
                        {
                            bootState ??= color;
                        }
                    }
                    if (IsUnlockedBootColor(prov.VerifiedBootVerdict))
                    {
                        isBootloaderUnlocked = true;
                        bootState ??= prov.VerifiedBootVerdict!.Trim().ToLowerInvariant();
                    }
                }

                var rot = DecodeAttestationRootOfTrust(cert);
                if (rot is { DeviceLocked: false } or { VerifiedBootState: > 0 })
                {
                    isBootloaderUnlocked = true;
                    hasAttestationRotUnlocked = true;
                    bootState ??= rot.VerifiedBootState switch
                    {
                        1 => "yellow",
                        2 => "orange",
                        3 => "red",
                        _ => "unlocked",
                    };
                }

                var (keyAlgo, keyBits) = ReadKeyInfo(cert);
                certReports.Add(new KeyboxCertReport(
                    Index: i,
                    Subject: cert.Subject,
                    Issuer: cert.Issuer,
                    SerialHex: serialHex,
                    NotBeforeUtc: nb,
                    NotAfterUtc: na,
                    Expired: expired,
                    NotYetValid: notYetValid,
                    KeyAlgorithm: keyAlgo,
                    KeySizeBits: keyBits,
                    SignatureValid: sigValid,
                    RevocationChecked: crl != null,
                    Revoked: revoked,
                    RevocationStatus: revStatus,
                    RevocationReason: revReason,
                    Provisioning: prov,
                    AttestationRootOfTrust: rot));
            }

            var leaf = parsedCerts[0];
            var leafIsCa = IsLeafSigningCa(leaf);
            bool? matchesLeaf = privPresent ? VerifyPrivateKeyMatchesLeaf(privText!, leaf) : null;
            var rootAuthority = ClassifyRoot(parsedCerts[^1]);
            var isRkp = rkpProv != null || parsedCerts.Any(c => c.Issuer.Contains("Droid CA", StringComparison.OrdinalIgnoreCase));
            var secLevel = DetectSecurityLevel(parsedCerts, rkpProv);
            var rkpStatus = ResolveRkpStatus(rkpProv);
            var requiresLegacyFirstApiPif = isRkp &&
                leafIsCa &&
                !hasAttestationRotUnlocked &&
                (isBootloaderUnlocked || string.Equals(rkpStatus, "NOT_APPROVED", StringComparison.OrdinalIgnoreCase));

            var verdict = ClassifyKeyVerdict(
                privPresent, matchesLeaf, chainLinkageValid, chainSigsValid,
                anyRevoked, anyExpired, anyNotYetValid, hasAttestationRotUnlocked, leafIsCa, rootAuthority);

            return new KeyboxKeyReport(
                Algorithm: algo,
                AlgorithmRecognized: algoRecognized,
                PrivateKeyPresent: privPresent,
                PrivateKeyEncoding: privEncoding,
                PrivateKeyMatchesLeaf: matchesLeaf,
                SecurityLevel: secLevel,
                IsRkp: isRkp,
                RootAuthority: rootAuthority,
                ChainLinkageValid: chainLinkageValid,
                ChainSignaturesValid: chainSigsValid,
                AnyExpired: anyExpired,
                AnyNotYetValid: anyNotYetValid,
                AnyRevoked: anyRevoked,
                RevocationChecked: crl != null,
                Verdict: verdict,
                Certs: certReports,
                Provisioning: rkpProv,
                Error: null,
                IsBootloaderUnlocked: isBootloaderUnlocked,
                RkpStatus: rkpStatus,
                BootState: bootState,
                LeafIsCa: leafIsCa,
                HasAttestationRotUnlocked: hasAttestationRotUnlocked,
                RequiresLegacyFirstApiPif: requiresLegacyFirstApiPif);
        }
        finally
        {
            foreach (var c in parsedCerts) c.Dispose();
        }
    }

    private async Task<Dictionary<string, (string Status, string Reason)>?> TryGetCrlAsync(bool forceRefresh, CancellationToken ct)
    {
        await _crlLock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && _crlEntries != null && DateTimeOffset.UtcNow - _crlFetchedAt < CrlCacheTtl)
                return _crlEntries;

            var url = $"{GoogleRevocationUrl}?ts={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return _crlEntries;
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("entries", out var entriesEl) || entriesEl.ValueKind != JsonValueKind.Object)
                return _crlEntries;

            var parsed = new Dictionary<string, (string Status, string Reason)>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in entriesEl.EnumerateObject())
            {
                var status = prop.Value.TryGetProperty("status", out var s) ? s.GetString() ?? "REVOKED" : "REVOKED";
                var reason = prop.Value.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";
                parsed[prop.Name.ToLowerInvariant()] = (status, reason);
            }
            _crlEntries = parsed;
            _crlFetchedAt = DateTimeOffset.UtcNow;
            return _crlEntries;
        }
        catch
        {
            return _crlEntries;
        }
        finally
        {
            _crlLock.Release();
        }
    }

    private static bool IsLeafSigningCa(X509Certificate2 leaf)
    {
        var bc = leaf.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
        if (bc != null) return bc.CertificateAuthority;
        return leaf.Extensions[KeyAttestationOid] == null;
    }

    private static KeyboxVerdict ClassifyKeyVerdict(
        bool privPresent, bool? matchesLeaf, bool linkage, bool sigs,
        bool revoked, bool expired, bool notYetValid, bool attestationRotUnlocked, bool leafIsCa, KeyboxRootAuthority root)
    {
        if (!privPresent || matchesLeaf == false) return KeyboxVerdict.KeyMismatch;
        if (!linkage || !sigs) return KeyboxVerdict.InvalidChain;
        if (revoked) return KeyboxVerdict.Revoked;
        if (expired) return KeyboxVerdict.Expired;
        if (notYetValid) return KeyboxVerdict.NotYetValid;
        if (attestationRotUnlocked) return KeyboxVerdict.UnlockedBootloader;
        if (!leafIsCa) return KeyboxVerdict.InvalidChain;
        return root switch
        {
            KeyboxRootAuthority.Google => KeyboxVerdict.ValidHardware,
            KeyboxRootAuthority.Aosp => KeyboxVerdict.SoftwareRoot,
            _ => KeyboxVerdict.UnknownRoot,
        };
    }

    private static KeyboxVerdict ChooseOverallVerdict(IReadOnlyList<KeyboxKeyReport> keys)
    {
        if (keys.Any(k => k.Verdict == KeyboxVerdict.ValidHardware)) return KeyboxVerdict.ValidHardware;
        if (keys.Any(k => k.Verdict == KeyboxVerdict.UnlockedBootloader)) return KeyboxVerdict.UnlockedBootloader;
        return keys[0].Verdict;
    }

    private static bool IsUnlockedBootColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.Trim().ToLowerInvariant() is "orange" or "yellow" or "red";
    }

    private static string? ResolveRkpStatus(RkpProvisioningReport? rkp)
    {
        if (rkp == null) return null;
        if (string.Equals(rkp.VerifiedBootVerdict, "NOT_APPROVED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rkp.BuildVerdict, "NOT_APPROVED", StringComparison.OrdinalIgnoreCase))
            return "NOT_APPROVED";
        if (string.Equals(rkp.VerifiedBootVerdict, "APPROVED", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rkp.BuildVerdict, "APPROVED", StringComparison.OrdinalIgnoreCase))
            return "APPROVED";
        return rkp.VerifiedBootVerdict ?? rkp.BuildVerdict;
    }

    private static string DetectSecurityLevel(IReadOnlyList<X509Certificate2> certs, RkpProvisioningReport? rkp)
    {
        if (rkp?.ValidatedEntity?.Contains("STRONG_BOX", StringComparison.OrdinalIgnoreCase) == true ||
            rkp?.ValidatedEntity?.Contains("STRONGBOX", StringComparison.OrdinalIgnoreCase) == true)
            return "StrongBox";
        foreach (var cert in certs)
        {
            var subj = cert.Subject;
            if (subj.Contains("StrongBox", StringComparison.OrdinalIgnoreCase) ||
                ContainsTitleToken(cert.SubjectName.RawData, "StrongBox"))
                return "StrongBox";
        }
        if (string.Equals(rkp?.ValidatedEntity, "TEE", StringComparison.OrdinalIgnoreCase))
            return "TEE";
        foreach (var cert in certs)
        {
            var subj = cert.Subject;
            if (subj.Contains("O=TEE", StringComparison.OrdinalIgnoreCase) ||
                subj.Contains("T=TEE", StringComparison.OrdinalIgnoreCase) ||
                ContainsTitleToken(cert.SubjectName.RawData, "TEE"))
                return "TEE";
        }
        return "Unknown";
    }

    private static bool ContainsTitleToken(byte[] subjectDer, string token)
    {
        // OID 2.5.4.12 = 06 03 55 04 0c followed by UTF8String(0c) or PrintableString(13) + len + token
        byte[] oid = [0x06, 0x03, 0x55, 0x04, 0x0c];
        var tok = Encoding.ASCII.GetBytes(token);
        for (var i = 0; i + oid.Length + 2 + tok.Length <= subjectDer.Length; i++)
        {
            if (!subjectDer.AsSpan(i, oid.Length).SequenceEqual(oid)) continue;
            var tag = subjectDer[i + oid.Length];
            var len = subjectDer[i + oid.Length + 1];
            if ((tag == 0x0c || tag == 0x13) && len == tok.Length &&
                subjectDer.AsSpan(i + oid.Length + 2, tok.Length).SequenceEqual(tok))
                return true;
        }
        return false;
    }

    private static KeyboxRootAuthority ClassifyRoot(X509Certificate2 top)
    {
        var topSpki = top.PublicKey.ExportSubjectPublicKeyInfo();
        if (GoogleRootSpkis.Any(k => k.AsSpan().SequenceEqual(topSpki))) return KeyboxRootAuthority.Google;
        if (AospRootSpkis.Any(k => k.AsSpan().SequenceEqual(topSpki))) return KeyboxRootAuthority.Aosp;
        if (KnoxRootSpkis.Any(k => k.AsSpan().SequenceEqual(topSpki))) return KeyboxRootAuthority.Knox;

        if (GoogleRootSpkis.Any(k => VerifyCertSignedBySpki(top, k))) return KeyboxRootAuthority.Google;
        if (AospRootSpkis.Any(k => VerifyCertSignedBySpki(top, k))) return KeyboxRootAuthority.Aosp;
        if (KnoxRootSpkis.Any(k => VerifyCertSignedBySpki(top, k))) return KeyboxRootAuthority.Knox;
        return KeyboxRootAuthority.Unknown;
    }

    private static bool VerifyPrivateKeyMatchesLeaf(string privPemRaw, X509Certificate2 leaf)
    {
        try
        {
            var normalized = NormalizePem(privPemRaw, preferPrivateKey: true);
            var probe = "darklor-keybox-ownership-probe"u8.ToArray();
            using var leafEc = leaf.GetECDsaPublicKey();
            if (leafEc != null)
            {
                using var privEc = ECDsa.Create();
                privEc.ImportFromPem(normalized);
                var sig = privEc.SignData(probe, HashAlgorithmName.SHA256);
                return leafEc.VerifyData(probe, sig, HashAlgorithmName.SHA256);
            }
            using var leafRsa = leaf.GetRSAPublicKey();
            if (leafRsa != null)
            {
                using var privRsa = RSA.Create();
                privRsa.ImportFromPem(normalized);
                var sig = privRsa.SignData(probe, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                return leafRsa.VerifyData(probe, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyCertSignedByCert(X509Certificate2 cert, X509Certificate2 issuer)
        => VerifyCertSignedBySpki(cert, issuer.PublicKey.ExportSubjectPublicKeyInfo());

    private static bool VerifyCertSignedBySpki(X509Certificate2 cert, byte[] issuerSpki)
    {
        try
        {
            var reader = new AsnReader(cert.RawData, AsnEncodingRules.DER);
            var seq = reader.ReadSequence();
            var tbs = seq.ReadEncodedValue().ToArray();
            var algSeq = seq.ReadSequence();
            var sigOid = algSeq.ReadObjectIdentifier();
            var sigBytes = seq.ReadBitString(out _);

            var (isEc, hash) = sigOid switch
            {
                "1.2.840.10045.4.3.2" => (true, HashAlgorithmName.SHA256),
                "1.2.840.10045.4.3.3" => (true, HashAlgorithmName.SHA384),
                "1.2.840.10045.4.3.4" => (true, HashAlgorithmName.SHA512),
                "1.2.840.113549.1.1.11" => (false, HashAlgorithmName.SHA256),
                "1.2.840.113549.1.1.12" => (false, HashAlgorithmName.SHA384),
                "1.2.840.113549.1.1.13" => (false, HashAlgorithmName.SHA512),
                _ => (false, default(HashAlgorithmName)),
            };
            if (string.IsNullOrEmpty(hash.Name)) return false;

            if (isEc)
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(issuerSpki, out _);
                return ecdsa.VerifyData(tbs, sigBytes, hash, DSASignatureFormat.Rfc3279DerSequence);
            }
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(issuerSpki, out _);
            return rsa.VerifyData(tbs, sigBytes, hash, RSASignaturePadding.Pkcs1);
        }
        catch
        {
            return false;
        }
    }

    private static (string Algo, int Bits) ReadKeyInfo(X509Certificate2 cert)
    {
        using var ec = cert.GetECDsaPublicKey();
        if (ec != null) return ("EC", ec.KeySize);
        using var rsa = cert.GetRSAPublicKey();
        if (rsa != null) return ("RSA", rsa.KeySize);
        return (cert.PublicKey.Oid.FriendlyName ?? cert.PublicKey.Oid.Value ?? "?", 0);
    }

    public static AttestationRootOfTrustReport? DecodeAttestationRootOfTrust(X509Certificate2 cert)
    {
        var ext = cert.Extensions[KeyAttestationOid];
        if (ext == null || ext.RawData.Length == 0) return null;
        return DecodeAttestationRootOfTrustBytes(ext.RawData);
    }

    public static AttestationRootOfTrustReport? DecodeAttestationRootOfTrustBytes(byte[] raw)
    {
        if (raw.Length == 0) return null;
        try
        {
            var reader = new AsnReader(raw, AsnEncodingRules.DER);
            if (reader.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
            {
                var inner = reader.ReadOctetString();
                reader = new AsnReader(inner, AsnEncodingRules.DER);
            }
            var kd = reader.ReadSequence();
            _ = kd.ReadInteger();         // attestationVersion
            _ = kd.ReadEnumeratedBytes(); // attestationSecurityLevel
            _ = kd.ReadInteger();         // keyMintVersion
            _ = kd.ReadEnumeratedBytes(); // keyMintSecurityLevel
            _ = kd.ReadOctetString();     // attestationChallenge
            _ = kd.ReadOctetString();     // uniqueId

            AttestationRootOfTrustReport? swRot = null;
            AttestationRootOfTrustReport? hwRot = null;
            if (kd.HasData)
                swRot = ReadRootOfTrustFromAuthList(kd.ReadSequence());
            if (kd.HasData)
                hwRot = ReadRootOfTrustFromAuthList(kd.ReadSequence());
            return hwRot ?? swRot ?? new AttestationRootOfTrustReport(true, null, null, null);
        }
        catch
        {
            return new AttestationRootOfTrustReport(true, null, null, null);
        }
    }

    private static AttestationRootOfTrustReport? ReadRootOfTrustFromAuthList(AsnReader authList)
    {
        var rotTag = new Asn1Tag(TagClass.ContextSpecific, 704, isConstructed: true);
        while (authList.HasData)
        {
            var tag = authList.PeekTag();
            if (tag == rotTag)
            {
                var explicitWrap = authList.ReadSequence(rotTag);
                var rotSeq = explicitWrap.ReadSequence();
                _ = rotSeq.ReadOctetString(); // verifiedBootKey
                bool? locked = rotSeq.HasData ? rotSeq.ReadBoolean() : null;
                int? vbState = null;
                if (rotSeq.HasData)
                {
                    var enumBytes = rotSeq.ReadEnumeratedBytes();
                    int val = 0;
                    foreach (var b in enumBytes.Span) val = (val << 8) | b;
                    vbState = val;
                }
                string? vbHash = null;
                if (rotSeq.HasData && rotSeq.PeekTag().HasSameClassAndValue(Asn1Tag.PrimitiveOctetString))
                {
                    var hashBytes = rotSeq.ReadOctetString();
                    var hex = Convert.ToHexString(hashBytes).ToLowerInvariant();
                    if (IsNonZeroHex64(hex)) vbHash = hex;
                }
                return new AttestationRootOfTrustReport(true, locked, vbState, vbHash);
            }
            _ = authList.ReadEncodedValue();
        }
        return null;
    }

    public static RkpProvisioningReport? DecodeRkpProvisioning(X509Certificate2 cert)
    {
        var ext = cert.Extensions[RkpProvisioningOid];
        if (ext == null || ext.RawData.Length == 0) return null;
        return DecodeRkpProvisioningBytes(ext.RawData);
    }

    public static RkpProvisioningReport? DecodeRkpProvisioningBytes(byte[] raw)
    {
        if (raw.Length == 0) return null;
        var span = raw.AsSpan();
        // Unwrap optional inner DER OCTET STRING if payload does not start with a CBOR map.
        if ((span[0] >> 5) != 5 && span[0] == 0x04)
        {
            try
            {
                var ar = new AsnReader(raw, AsnEncodingRules.DER);
                var inner = ar.ReadOctetString();
                if (inner.Length > 0) span = inner;
            }
            catch { }
        }

        var cbor = new MinimalCborReader(span);
        if (!cbor.TryReadHead(out var major, out var count) || major != 5 || count > 64)
            return new RkpProvisioningReport(true, null, null, null, null, null, null, null, null, null, null, null);

        long? certs30d = null;
        string? manufacturer = null;
        string? entity = null;
        string? vbVerdict = null;
        string? vbHash = null;
        string? buildVerdict = null;
        string? fingerprint = null;
        string? formFactor = null;
        string? bootStateColor = null;

        for (ulong i = 0; i < count; i++)
        {
            if (!cbor.TryReadMapKey(out var keyInt, out var keyText)) break;
            if (!cbor.TryPeekMajor(out var vm)) break;
            if (keyInt == 1 && vm == 0 && cbor.TryReadHead(out _, out var c30))
                certs30d = (long)c30;
            else if (keyInt == 3 && vm == 3 && cbor.TryReadText(out var mfr))
                manufacturer = mfr.Trim();
            else if (keyInt == 4 && vm == 3 && cbor.TryReadText(out var ent))
                entity = ent.Trim();
            else if ((keyInt == 8 || keyText == "8") && vm == 3 && cbor.TryReadText(out var topColor))
                bootStateColor = topColor.Trim().ToLowerInvariant();
            else if (keyInt == 5 && vm == 5 && cbor.TryReadHead(out _, out var subCount) && subCount <= 64)
            {
                for (ulong j = 0; j < subCount; j++)
                {
                    if (!cbor.TryReadMapKey(out var skInt, out var skText)) break;
                    if (!cbor.TryPeekMajor(out var svm)) break;
                    if (skInt == 1 && svm == 3 && cbor.TryReadText(out var vv)) vbVerdict = vv.Trim();
                    else if (skInt == 2 && svm == 3 && cbor.TryReadText(out var vh))
                    {
                        var trimmed = vh.Trim().ToLowerInvariant();
                        if (IsNonZeroHex64(trimmed)) vbHash = trimmed;
                    }
                    else if (skInt == 2 && svm == 2 && cbor.TryReadBytes(out var vhBytes))
                    {
                        var hex = Convert.ToHexString(vhBytes).ToLowerInvariant();
                        if (IsNonZeroHex64(hex)) vbHash = hex;
                    }
                    else if (skInt == 3 && svm == 3 && cbor.TryReadText(out var bv)) buildVerdict = bv.Trim();
                    else if (skInt == 4 && svm == 3 && cbor.TryReadText(out var bf)) fingerprint = bf.Trim();
                    else if (skInt == 6 && svm == 3 && cbor.TryReadText(out var ff)) formFactor = ff.Trim();
                    else if ((skInt == 8 || skText == "8") && svm == 3 && cbor.TryReadText(out var subColor))
                        bootStateColor = subColor.Trim().ToLowerInvariant();
                    else if (!cbor.SkipItem()) break;
                }
            }
            else if (!cbor.SkipItem()) break;
        }

        string? brand = null, product = null, device = null;
        if (!string.IsNullOrWhiteSpace(fingerprint))
        {
            var head = fingerprint.Split(':', 2)[0].Split('/');
            if (head.Length == 3 && head.All(s => !string.IsNullOrWhiteSpace(s)))
            {
                brand = head[0].Trim();
                product = head[1].Trim();
                device = head[2].Trim();
            }
        }

        return new RkpProvisioningReport(
            Present: true,
            CertsIssuedLast30Days: certs30d,
            Manufacturer: manufacturer,
            ValidatedEntity: entity,
            VerifiedBootVerdict: vbVerdict,
            VerifiedBootHash: vbHash,
            BuildVerdict: buildVerdict,
            BuildFingerprint: fingerprint,
            FormFactor: formFactor,
            Brand: brand,
            Product: product,
            Device: device,
            BootStateColor: bootStateColor);
    }

    private static bool IsNonZeroHex64(string s)
    {
        if (s.Length != 64) return false;
        var anyNonZero = false;
        foreach (var c in s)
        {
            var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex) return false;
            if (c != '0') anyNonZero = true;
        }
        return anyNonZero;
    }

    private static string? ExtractPemLabel(string text, bool preferPrivateKey)
    {
        string? first = null;
        var at = 0;
        while (true)
        {
            var begin = text.IndexOf("-----BEGIN ", at, StringComparison.Ordinal);
            if (begin < 0) break;
            var endLbl = text.IndexOf("-----", begin + 11, StringComparison.Ordinal);
            if (endLbl < 0) break;
            var label = text[(begin + 11)..endLbl].Trim();
            first ??= label;
            if (preferPrivateKey && label.EndsWith("PRIVATE KEY", StringComparison.Ordinal)) return label;
            var endMarker = $"-----END {label}-----";
            var end = text.IndexOf(endMarker, endLbl + 5, StringComparison.Ordinal);
            if (end < 0) break;
            at = end + endMarker.Length;
        }
        return first;
    }

    private static string NormalizePem(string text, bool preferPrivateKey)
    {
        string? chosenLabel = null;
        string? chosenBody = null;
        var at = 0;
        while (true)
        {
            var begin = text.IndexOf("-----BEGIN ", at, StringComparison.Ordinal);
            if (begin < 0) break;
            var endLbl = text.IndexOf("-----", begin + 11, StringComparison.Ordinal);
            if (endLbl < 0) break;
            var label = text[(begin + 11)..endLbl].Trim();
            var endMarker = $"-----END {label}-----";
            var end = text.IndexOf(endMarker, endLbl + 5, StringComparison.Ordinal);
            if (end < 0) break;
            var body = text[(endLbl + 5)..end];
            if (chosenLabel == null)
            {
                chosenLabel = label;
                chosenBody = body;
            }
            if (preferPrivateKey && label.EndsWith("PRIVATE KEY", StringComparison.Ordinal))
            {
                chosenLabel = label;
                chosenBody = body;
                break;
            }
            at = end + endMarker.Length;
        }
        if (chosenLabel == null || chosenBody == null) return text.Trim();
        var compact = new string(chosenBody.Where(c => !char.IsWhiteSpace(c)).ToArray());
        var sb = new StringBuilder(compact.Length + 96);
        sb.Append("-----BEGIN ").Append(chosenLabel).Append("-----\n");
        for (var i = 0; i < compact.Length; i += 64)
            sb.Append(compact, i, Math.Min(64, compact.Length - i)).Append('\n');
        sb.Append("-----END ").Append(chosenLabel).Append("-----\n");
        return sb.ToString();
    }

    private static byte[] DecodePemBytes(string pem)
    {
        var sb = new StringBuilder(pem.Length);
        foreach (var line in pem.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("-----", StringComparison.Ordinal) || t.Length == 0) continue;
            sb.Append(t);
        }
        return Convert.FromBase64String(sb.ToString());
    }

    private static string BuildSummary(
        KeyboxVerdict verdict, bool isRkp, string secLevel, KeyboxRootAuthority root,
        bool revChecked, bool anyRevoked, string? vbh, DateTimeOffset? earliestExpiry,
        bool isBootloaderUnlocked = false, string? rkpStatus = null, string? bootState = null,
        bool requiresLegacyFirstApiPif = false)
    {
        var parts = new List<string>
        {
            verdict.ToString(),
            isRkp ? "RKP" : "Factory",
            secLevel,
            $"Root={root}",
            revChecked ? (anyRevoked ? "CRL=REVOKED" : "CRL=CLEAN") : "CRL=OFFLINE",
        };
        if (isBootloaderUnlocked)
            parts.Add(string.IsNullOrEmpty(bootState) ? "BOOT=UNLOCKED" : $"BOOT=UNLOCKED({bootState})");
        if (!string.IsNullOrEmpty(rkpStatus))
            parts.Add($"RKP={rkpStatus}");
        if (requiresLegacyFirstApiPif)
            parts.Add("PIF=Canary32");
        if (earliestExpiry.HasValue)
            parts.Add($"Exp={earliestExpiry.Value:yyyy-MM-dd}");
        if (!string.IsNullOrEmpty(vbh))
            parts.Add($"VBH={vbh[..12]}..");
        return string.Join(" | ", parts);
    }

    private static KeyboxInspectionReport Malformed(string error) => new(
        Ok: false, DeviceId: "", Verdict: KeyboxVerdict.Malformed, IsRkp: false,
        SecurityLevel: "Unknown", RootAuthority: KeyboxRootAuthority.None,
        RevocationChecked: false, AnyRevoked: false, VerifiedBootHash: null,
        BuildFingerprint: null, EarliestNotAfterUtc: null, Keys: [], Error: error,
        Summary: $"Malformed | {error}");

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
        _crlLock.Dispose();
    }

    private ref struct MinimalCborReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;

        public MinimalCborReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _pos = 0;
        }

        public bool TryPeekMajor(out byte major)
        {
            if (_pos >= _data.Length) { major = 0; return false; }
            major = (byte)(_data[_pos] >> 5);
            return true;
        }

        public bool TryReadHead(out byte major, out ulong arg)
        {
            major = 0; arg = 0;
            if (_pos >= _data.Length) return false;
            var b = _data[_pos++];
            major = (byte)(b >> 5);
            var info = (byte)(b & 0x1f);
            if (info < 24) { arg = info; return true; }
            var n = info switch { 24 => 1, 25 => 2, 26 => 4, 27 => 8, _ => -1 };
            if (n < 0 || n > _data.Length - _pos) return false;
            ulong v = 0;
            for (var i = 0; i < n; i++) v = (v << 8) | _data[_pos++];
            arg = v;
            return true;
        }

        public bool TryReadMapKey(out ulong? intKey, out string? textKey)
        {
            intKey = null;
            textKey = null;
            if (!TryPeekMajor(out var major)) return false;
            if (major == 0)
            {
                if (!TryReadHead(out _, out var v)) return false;
                intKey = v;
                return true;
            }
            if (major == 3)
            {
                if (!TryReadText(out var s)) return false;
                textKey = s;
                return true;
            }
            return SkipItem();
        }

        public bool TryReadBytes(out byte[] bytes)
        {
            bytes = [];
            if (!TryReadHead(out var major, out var len) || major != 2 || len > 2048 || (int)len > _data.Length - _pos)
                return false;
            bytes = _data.Slice(_pos, (int)len).ToArray();
            _pos += (int)len;
            return true;
        }

        public bool TryReadText(out string text)
        {
            text = "";
            if (!TryReadHead(out var major, out var len) || major != 3 || len > 2048 || (int)len > _data.Length - _pos)
                return false;
            text = Encoding.UTF8.GetString(_data.Slice(_pos, (int)len));
            _pos += (int)len;
            return true;
        }

        public bool SkipItem(int depth = 0)
        {
            if (depth > 8 || !TryReadHead(out var major, out var arg)) return false;
            switch (major)
            {
                case 0:
                case 1:
                case 7:
                    return true;
                case 2:
                case 3:
                    if (arg > (ulong)(_data.Length - _pos)) return false;
                    _pos += (int)arg;
                    return true;
                case 4:
                    if (arg > 256) return false;
                    for (ulong i = 0; i < arg; i++) if (!SkipItem(depth + 1)) return false;
                    return true;
                case 5:
                    if (arg > 256) return false;
                    for (ulong i = 0; i < arg; i++) if (!SkipItem(depth + 1) || !SkipItem(depth + 1)) return false;
                    return true;
                case 6:
                    return SkipItem(depth + 1);
                default:
                    return false;
            }
        }
    }
}
