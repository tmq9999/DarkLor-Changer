using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DarkLor.Core.Catalog;
using DarkLor.Core.Integrity;
using DarkLor.Core.Profiles;
using DarkLor.Core.Server;

namespace DarkLor.ProfileServer;

public sealed partial class ProfileStoreService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private static readonly string[] BetaChannelUrls =
    [
        "https://developer.android.com/about/versions/18/download-ota",
        "https://developer.android.com/about/versions/17/qpr1/download-ota",
        "https://developer.android.com/about/versions/17/download-ota",
    ];

    private readonly ProfileServerOptions _options;
    private readonly object _gate = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private List<DeviceCatalogEntry> _auditedProfiles = new();
    private string _cachedManifestSha256 = string.Empty;
    private string? _cachedPifJson;
    private DateTimeOffset _lastPifRefreshUtc = DateTimeOffset.MinValue;

    public ProfileStoreService(ProfileServerOptions options)
    {
        _options = options;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DarkLor-ProfileServer/1.0");
        ReloadCatalogFromDisk();
        LoadPifFromDisk();
    }

    public CatalogManifestDto GetCatalogManifest()
    {
        lock (_gate)
        {
            return new CatalogManifestDto(
                SchemaVersion: 1,
                Count: _auditedProfiles.Count,
                Sha256: _cachedManifestSha256,
                Profiles: _auditedProfiles.ToList());
        }
    }

    public (bool Accepted, int StatusCode, string Message, IReadOnlyList<string> Errors, string? ManifestSha256) IngestDump(DeviceCatalogEntry entry)
    {
        var errors = ProfileAuditGate.AuditEntry(entry, requireProvenance: true).ToList();
        if (errors.Count > 0)
            return (false, 422, "Profile rejected by ProfileAuditGate", errors, null);

        lock (_gate)
        {
            var fp = (entry.Fingerprint ?? string.Empty).Trim();
            if (_auditedProfiles.Any(p => p.Fingerprint.Equals(fp, StringComparison.OrdinalIgnoreCase)))
            {
                return (false, 409, "Duplicate fingerprint already exists in catalog", [$"duplicate fingerprint: '{fp}'"], _cachedManifestSha256);
            }

            var updated = _auditedProfiles.ToList();
            updated.Add(entry);
            var json = JsonSerializer.Serialize(updated, JsonOpts);
            WriteAtomic(_options.CatalogPath, json);
            _auditedProfiles = updated;
            _cachedManifestSha256 = ProfileAuditGate.ComputeCanonicalSha256(json);
            return (true, 201, "Profile ingested and audited", [], _cachedManifestSha256);
        }
    }

    public async Task<(bool Ok, string PifJson, string Sha256, string? Error)> GetLatestPifAsync(bool forceRefresh, CancellationToken ct)
    {
        string? current;
        bool needsRefresh;
        lock (_gate)
        {
            current = _cachedPifJson;
            needsRefresh = forceRefresh
                || string.IsNullOrWhiteSpace(current)
                || ProfileAuditGate.AuditPifJson(current).Count > 0
                || (_options.EnableLivePifRefresh && (DateTimeOffset.UtcNow - _lastPifRefreshUtc) > TimeSpan.FromHours(12));
        }

        if (needsRefresh && _options.EnableLivePifRefresh)
        {
            var refreshed = await TryFetchPixelBetaPifOnlineAsync(ct);
            if (!string.IsNullOrWhiteSpace(refreshed) && ProfileAuditGate.AuditPifJson(refreshed).Count == 0)
            {
                lock (_gate)
                {
                    _cachedPifJson = refreshed;
                    _lastPifRefreshUtc = DateTimeOffset.UtcNow;
                }
                if (!string.IsNullOrWhiteSpace(_options.PifPath))
                    WriteAtomic(_options.PifPath, refreshed);
                current = refreshed;
            }
        }

        if (string.IsNullOrWhiteSpace(current))
            return (false, string.Empty, string.Empty, "No fresh audited PIF available");

        var errs = ProfileAuditGate.AuditPifJson(current);
        if (errs.Count > 0)
            return (false, string.Empty, string.Empty, string.Join("; ", errs));

        return (true, current, ProfileAuditGate.ComputeCanonicalSha256(current), null);
    }

    public async Task<KeyboxActiveResponseDto?> GetActiveKeyboxAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ActiveKeyboxPath) || !File.Exists(_options.ActiveKeyboxPath))
            return null;

        var xml = await File.ReadAllTextAsync(_options.ActiveKeyboxPath, ct);
        if (!xml.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
            return null;

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: _options.CheckKeyboxOnlineCrl, ct: ct);
        return new KeyboxActiveResponseDto(
            Present: true,
            Sha256: ProfileAuditGate.ComputeCanonicalSha256(xml),
            Verdict: report.Verdict.ToString(),
            IsRkp: report.IsRkp,
            AnyRevoked: report.AnyRevoked,
            RevocationChecked: report.RevocationChecked,
            Summary: report.Summary,
            Xml: xml);
    }

    private void ReloadCatalogFromDisk()
    {
        if (string.IsNullOrWhiteSpace(_options.CatalogPath) || !File.Exists(_options.CatalogPath))
        {
            _auditedProfiles = new();
            _cachedManifestSha256 = ProfileAuditGate.ComputeCanonicalSha256("[]");
            return;
        }

        var raw = File.ReadAllText(_options.CatalogPath, Encoding.UTF8);
        var loaded = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(raw, JsonOpts) ?? [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var valid = new List<DeviceCatalogEntry>();
        foreach (var entry in loaded)
        {
            if (ProfileAuditGate.AuditEntry(entry, requireProvenance: true).Count == 0 &&
                seen.Add(entry.Fingerprint.Trim()))
            {
                valid.Add(entry);
            }
        }
        _auditedProfiles = valid;
        var canonical = JsonSerializer.Serialize(_auditedProfiles, JsonOpts);
        _cachedManifestSha256 = ProfileAuditGate.ComputeCanonicalSha256(canonical);
    }

    private void LoadPifFromDisk()
    {
        if (!string.IsNullOrWhiteSpace(_options.PifPath) && File.Exists(_options.PifPath))
        {
            var raw = File.ReadAllText(_options.PifPath, Encoding.UTF8);
            if (ProfileAuditGate.AuditPifJson(raw).Count == 0)
            {
                _cachedPifJson = raw;
                _lastPifRefreshUtc = File.GetLastWriteTimeUtc(_options.PifPath);
            }
        }
    }

    [GeneratedRegex(@"https://dl\.google\.com/developers/android/[a-zA-Z0-9_./-]+?-ota-[a-zA-Z0-9_./-]+?\.zip")]
    private static partial Regex GoogleBetaOtaRegex();

    [GeneratedRegex(@"^([^/]+)/([^/]+)/([^:]+):([^/]+)/([^/]+)/([^:]+):([^/]+)/(.+)$")]
    private static partial Regex FingerprintPartsRegex();

    private async Task<string?> TryFetchPixelBetaPifOnlineAsync(CancellationToken ct)
    {
        foreach (var pageUrl in BetaChannelUrls)
        {
            try
            {
                var html = await _http.GetStringAsync(pageUrl, ct);
                var urls = GoogleBetaOtaRegex().Matches(html).Select(m => m.Value).Distinct().ToList();
                var ordered = urls.Where(u => u.Contains("/panther_beta-", StringComparison.OrdinalIgnoreCase))
                    .Concat(urls.Where(u => !u.Contains("/panther_beta-", StringComparison.OrdinalIgnoreCase)).Take(3));

                foreach (var zipUrl in ordered)
                {
                    var meta = await ReadOtaMetadataRangeAsync(zipUrl, ct);
                    if (meta != null && meta.TryGetValue("post-build", out var fp) && !string.IsNullOrWhiteSpace(fp))
                    {
                        var m = FingerprintPartsRegex().Match(fp.Trim());
                        if (!m.Success) continue;
                        var now = DateTimeOffset.UtcNow;
                        var pifObj = new Dictionary<string, object?>
                        {
                            ["FINGERPRINT"] = fp.Trim(),
                            ["BRAND"] = m.Groups[1].Value,
                            ["MANUFACTURER"] = "Google",
                            ["MODEL"] = m.Groups[3].Value.Equals("panther", StringComparison.OrdinalIgnoreCase) ? "Pixel 7" : $"Pixel ({m.Groups[3].Value})",
                            ["DEVICE"] = m.Groups[3].Value,
                            ["PRODUCT"] = m.Groups[2].Value,
                            ["RELEASE"] = m.Groups[4].Value,
                            ["ID"] = m.Groups[5].Value,
                            ["INCREMENTAL"] = m.Groups[6].Value,
                            ["SECURITY_PATCH"] = meta.GetValueOrDefault("post-security-patch-level", ""),
                            ["DEVICE_INITIAL_SDK_INT"] = "32",
                            ["spoofVendingSdk"] = true,
                            ["spoofVendingFinger"] = true,
                            ["provenance"] = "pixel_beta",
                            ["source_url"] = zipUrl,
                            ["fetched_utc"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                            ["expires_utc"] = now.AddDays(30).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                        };
                        return JsonSerializer.Serialize(pifObj, new JsonSerializerOptions { WriteIndented = true });
                    }
                }
            }
            catch
            {
                // Try next channel gracefully.
            }
        }
        return null;
    }

    private async Task<Dictionary<string, string>?> ReadOtaMetadataRangeAsync(string zipUrl, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, zipUrl);
        req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 8191);
        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode) return null;
        var buf = await resp.Content.ReadAsByteArrayAsync(ct);
        if (buf.Length < 30 || buf[0] != (byte)'P' || buf[1] != (byte)'K' || buf[2] != 3 || buf[3] != 4)
            return null;

        ushort compMethod = BitConverter.ToUInt16(buf, 8);
        int compSize = BitConverter.ToInt32(buf, 18);
        ushort fnLen = BitConverter.ToUInt16(buf, 26);
        ushort exLen = BitConverter.ToUInt16(buf, 28);
        if (30 + fnLen + exLen + compSize > buf.Length) return null;
        var fn = Encoding.UTF8.GetString(buf, 30, fnLen);
        if (fn != "META-INF/com/android/metadata") return null;

        byte[] payload = buf[(30 + fnLen + exLen)..(30 + fnLen + exLen + compSize)];
        if (compMethod == 8)
        {
            using var ms = new MemoryStream(payload);
            using var deflate = new DeflateStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            deflate.CopyTo(outMs);
            payload = outMs.ToArray();
        }

        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Encoding.UTF8.GetString(payload).Split('\n'))
        {
            var idx = line.IndexOf('=');
            if (idx > 0) meta[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        return meta;
    }

    private static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, Encoding.UTF8);
        File.Move(tmp, path, overwrite: true);
    }

    public void Dispose() => _http.Dispose();
}
