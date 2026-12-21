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

    private const string FlashStationApiKey = "AIzaSyD-bwHpMvFCN3PfRN4Txsw_ECg_iptNfMQ";

    private static readonly string[] BetaChannelUrls =
    [
        "https://developer.android.com/about/versions/17/qpr3/download-ota",
        "https://developer.android.com/about/versions/17/qpr2/download-ota",
        "https://developer.android.com/about/versions/17/qpr1/download-ota",
        "https://developer.android.com/about/versions/17/download-ota",
        "https://developer.android.com/about/versions/18/download-ota",
    ];

    private static readonly Dictionary<string, (string Model, string InitialSdk)> KnownPixelBetaModels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["oriole"] = ("Pixel 6", "31"),
        ["raven"] = ("Pixel 6 Pro", "31"),
        ["bluejay"] = ("Pixel 6a", "32"),
        ["panther"] = ("Pixel 7", "33"),
        ["cheetah"] = ("Pixel 7 Pro", "33"),
        ["lynx"] = ("Pixel 7a", "33"),
        ["tangorpro"] = ("Pixel Tablet", "33"),
        ["felix"] = ("Pixel Fold", "33"),
        ["shiba"] = ("Pixel 8", "34"),
        ["husky"] = ("Pixel 8 Pro", "34"),
        ["akita"] = ("Pixel 8a", "34"),
        ["tokay"] = ("Pixel 9", "34"),
        ["caiman"] = ("Pixel 9 Pro", "34"),
        ["komodo"] = ("Pixel 9 Pro XL", "34"),
        ["comet"] = ("Pixel 9 Pro Fold", "34"),
        ["tegu"] = ("Pixel 9a", "35"),
        ["frankel"] = ("Pixel 10", "36"),
        ["blazer"] = ("Pixel 10 Pro", "36"),
        ["mustang"] = ("Pixel 10 Pro XL", "36"),
        ["rango"] = ("Pixel 10 Pro Fold", "36"),
        ["stallion"] = ("Pixel 10a", "36"),
        ["cubs"] = ("Pixel 11", "37"),
        ["grizzly"] = ("Pixel 11 Pro", "37"),
        ["kodiak"] = ("Pixel 11 Pro XL", "37"),
        ["yogi"] = ("Pixel 11 Pro Fold", "37"),
    };

    private readonly ProfileServerOptions _options;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _keyboxLock = new(1, 1);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private List<DeviceCatalogEntry> _auditedProfiles = new();
    private string _cachedManifestSha256 = string.Empty;
    private string? _cachedPifJson;
    private string? _cachedPifPoolJson;
    private Dictionary<string, string> _pifPoolByDevice = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastPifRefreshUtc = DateTimeOffset.MinValue;

    public ProfileStoreService(ProfileServerOptions options)
    {
        _options = options;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DarkLor-ProfileServer/1.0");
        ReloadCatalogFromDisk();
        LoadPifFromDisk();
        LoadPifPoolFromDisk();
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

    public Task<(bool Ok, string PifJson, string Sha256, string? Error)> GetLatestPifAsync(bool forceRefresh, CancellationToken ct)
        => GetLatestPifAsync(forceRefresh, device: null, ct: ct);

    public async Task<(bool Ok, string PifJson, string Sha256, string? Error)> GetLatestPifAsync(
        bool forceRefresh,
        string? device,
        CancellationToken ct)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var devKey = string.IsNullOrWhiteSpace(device) ? null : device.Trim();
        if (devKey != null)
        {
            string? pooled = null;
            lock (_gate)
            {
                _pifPoolByDevice.TryGetValue(devKey, out pooled);
            }
            var pooledAuditValid = !string.IsNullOrWhiteSpace(pooled) && ProfileAuditGate.AuditPifJson(pooled).Count == 0;
            var pooledNeedsLiveRefresh = _options.EnableLivePifRefresh
                && (forceRefresh || !pooledAuditValid || IsPifRefreshNeeded(pooled, nowUtc));
            if (pooledNeedsLiveRefresh)
            {
                var refreshedDevice = await TryFetchPixelBetaPifOnlineAsync(devKey, ct);
                if (!string.IsNullOrWhiteSpace(refreshedDevice) && ProfileAuditGate.AuditPifJson(refreshedDevice).Count == 0)
                {
                    lock (_gate)
                    {
                        _pifPoolByDevice[devKey] = refreshedDevice;
                    }
                    return (true, refreshedDevice, ProfileAuditGate.ComputeCanonicalSha256(refreshedDevice), null);
                }
            }
            if (pooledAuditValid && pooled != null)
            {
                return (true, pooled, ProfileAuditGate.ComputeCanonicalSha256(pooled), null);
            }
        }

        string? current;
        bool needsRefresh;
        lock (_gate)
        {
            current = _cachedPifJson;
            needsRefresh = forceRefresh
                || string.IsNullOrWhiteSpace(current)
                || ProfileAuditGate.AuditPifJson(current).Count > 0
                || (_options.EnableLivePifRefresh
                    && (IsPifRefreshNeeded(current, nowUtc) || (nowUtc - _lastPifRefreshUtc) > TimeSpan.FromHours(12)));
        }

        if (needsRefresh && _options.EnableLivePifRefresh)
        {
            var preferredForDefault = devKey ?? TryExtractStringProp(current, "DEVICE") ?? "kodiak";
            var refreshed = await TryFetchPixelBetaPifOnlineAsync(preferredForDefault, ct);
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

    public static bool IsPifRefreshNeeded(string? pifJson, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(pifJson))
            return true;
        try
        {
            using var doc = JsonDocument.Parse(pifJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("expires_utc", out var expEl)
                && expEl.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(expEl.GetString(), out var expUtc)
                && expUtc <= nowUtc)
            {
                return true;
            }

            var fp = root.TryGetProperty("FINGERPRINT", out var fpEl) && fpEl.ValueKind == JsonValueKind.String
                ? fpEl.GetString()
                : null;
            if (!string.IsNullOrWhiteSpace(fp) && fp.Contains(":CANARY/", StringComparison.OrdinalIgnoreCase))
            {
                // Google CANARY prints rotate monthly; never pin a CANARY print across refresh checks once >14 days old.
                if (!root.TryGetProperty("fetched_utc", out var fetchEl)
                    || fetchEl.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(fetchEl.GetString(), out var fetchUtc)
                    || (nowUtc - fetchUtc) > TimeSpan.FromDays(14))
                {
                    return true;
                }
            }
        }
        catch (JsonException)
        {
            return true;
        }
        return false;
    }

    private static string? TryExtractStringProp(string? json, string propName)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String
                ? el.GetString()
                : null;
        }
        catch { return null; }
    }

    public (bool Ok, string PoolJson, string Sha256, string? Error) GetPifPool()
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(_cachedPifPoolJson))
                return (false, string.Empty, string.Empty, "No audited PIF pool configured");
            return (true, _cachedPifPoolJson, ProfileAuditGate.ComputeCanonicalSha256(_cachedPifPoolJson), null);
        }
    }

    public string? ResolvedKeyboxPath =>
        !string.IsNullOrWhiteSpace(_options.ActiveKeyboxPath)
            ? _options.ActiveKeyboxPath
            : (!string.IsNullOrWhiteSpace(_options.DataDir)
                ? Path.Combine(_options.DataDir, "keybox.xml")
                : null);

    public async Task<KeyboxActiveResponseDto?> GetActiveKeyboxAsync(CancellationToken ct)
    {
        var path = ResolvedKeyboxPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        await _keyboxLock.WaitAsync(ct);
        string xml;
        try
        {
            if (!File.Exists(path)) return null;
            xml = await File.ReadAllTextAsync(path, ct);
        }
        finally
        {
            _keyboxLock.Release();
        }

        if (!xml.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
            return null;

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: _options.CheckKeyboxOnlineCrl, ct: ct);
        if (!report.IsEligibleForPlayIntegrity)
            return null;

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

    public async Task<KeyboxStatusDto> GetActiveKeyboxStatusAsync(bool? checkOnlineCrlOverride, CancellationToken ct)
    {
        var path = ResolvedKeyboxPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new KeyboxStatusDto(
                Present: false,
                Sha256: null,
                Verdict: null,
                IsRkp: false,
                RkpStatus: null,
                BootState: null,
                LeafIsCa: false,
                AnyRevoked: false,
                RevocationChecked: false,
                Eligible: false,
                EarliestNotAfterUtc: null,
                UpdatedUtc: null,
                Summary: "Chưa có Keybox nào được nạp trên Host.");
        }

        await _keyboxLock.WaitAsync(ct);
        string xml;
        DateTimeOffset updatedUtc;
        try
        {
            if (!File.Exists(path))
            {
                return new KeyboxStatusDto(false, null, null, false, null, null, false, false, false, false, null, null,
                    "Chưa có Keybox nào được nạp trên Host.");
            }
            xml = await File.ReadAllTextAsync(path, ct);
            updatedUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        }
        finally
        {
            _keyboxLock.Release();
        }

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: checkOnlineCrlOverride ?? _options.CheckKeyboxOnlineCrl, ct: ct);
        return BuildKeyboxStatusDto(xml, report, updatedUtc);
    }

    public async Task<(bool Accepted, int StatusCode, KeyboxStatusDto Status, string? Error)> SetActiveKeyboxAsync(
        string xml,
        bool? checkOnlineCrlOverride,
        CancellationToken ct)
    {
        var path = ResolvedKeyboxPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var errStatus = new KeyboxStatusDto(false, null, "Malformed", false, null, null, false, false, false, false, null, null,
                "Server chưa cấu hình DataDir hoặc ActiveKeyboxPath.");
            return (false, 500, errStatus, errStatus.Summary);
        }

        var trimmed = (xml ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || !trimmed.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
        {
            var badStatus = new KeyboxStatusDto(false, null, "Malformed", false, null, null, false, false, false, false, null, null,
                "File không hợp lệ: thiếu thẻ <AndroidAttestation>.");
            return (false, 400, badStatus, badStatus.Summary);
        }

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(
            trimmed,
            checkOnlineCrl: checkOnlineCrlOverride ?? _options.CheckKeyboxOnlineCrl,
            ct: ct);
        var nowUtc = DateTimeOffset.UtcNow;
        var dto = BuildKeyboxStatusDto(trimmed, report, nowUtc);
        if (!report.IsEligibleForPlayIntegrity)
        {
            return (false, 422, dto, $"Keybox bị từ chối ({report.Verdict}): {report.Summary}");
        }

        await _keyboxLock.WaitAsync(ct);
        try
        {
            WriteAtomic(path, trimmed);
        }
        finally
        {
            _keyboxLock.Release();
        }
        return (true, 200, dto, null);
    }

    public async Task<(bool Deleted, string Message)> DeleteActiveKeyboxAsync(CancellationToken ct)
    {
        var path = ResolvedKeyboxPath;
        if (string.IsNullOrWhiteSpace(path))
            return (false, "Server chưa cấu hình đường dẫn lưu Keybox.");

        await _keyboxLock.WaitAsync(ct);
        try
        {
            if (!File.Exists(path))
                return (false, "Không có Keybox nào đang lưu trên Host.");
            File.Delete(path);
            return (true, "Đã xóa Keybox trên Host.");
        }
        finally
        {
            _keyboxLock.Release();
        }
    }

    private static KeyboxStatusDto BuildKeyboxStatusDto(string xml, KeyboxInspectionReport report, DateTimeOffset updatedUtc)
    {
        bool leafIsCa = report.Keys.Count > 0 && report.Keys.All(k => k.LeafIsCa);
        return new KeyboxStatusDto(
            Present: true,
            Sha256: ProfileAuditGate.ComputeCanonicalSha256(xml),
            Verdict: report.Verdict.ToString(),
            IsRkp: report.IsRkp,
            RkpStatus: report.RkpStatus,
            BootState: report.BootState,
            LeafIsCa: leafIsCa,
            AnyRevoked: report.AnyRevoked,
            RevocationChecked: report.RevocationChecked,
            Eligible: report.IsEligibleForPlayIntegrity,
            EarliestNotAfterUtc: report.EarliestNotAfterUtc,
            UpdatedUtc: updatedUtc,
            Summary: report.Summary);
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

    private void LoadPifPoolFromDisk()
    {
        var poolPath = _options.PifPoolPath;
        if (string.IsNullOrWhiteSpace(poolPath) && !string.IsNullOrWhiteSpace(_options.PifPath))
        {
            var sibling = Path.Combine(Path.GetDirectoryName(_options.PifPath) ?? string.Empty, "pixel_beta_pool.json");
            if (File.Exists(sibling)) poolPath = sibling;
        }
        if (string.IsNullOrWhiteSpace(poolPath) || !File.Exists(poolPath))
            return;

        try
        {
            var raw = File.ReadAllText(poolPath, Encoding.UTF8);
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("devices", out var devicesEl) || devicesEl.ValueKind != JsonValueKind.Array)
                return;

            var byDevice = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in devicesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var itemJson = item.GetRawText();
                if (ProfileAuditGate.AuditPifJson(itemJson).Count > 0) continue;
                if (item.TryGetProperty("DEVICE", out var devEl) && devEl.ValueKind == JsonValueKind.String)
                {
                    var dev = devEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(dev))
                        byDevice[dev] = itemJson;
                }
            }
            if (byDevice.Count > 0)
            {
                _pifPoolByDevice = byDevice;
                _cachedPifPoolJson = raw;
            }
        }
        catch
        {
            // Ignore malformed optional pool file and keep single-entry PIF active.
        }
    }

    [GeneratedRegex(@"https://dl\.google\.com/developers/android/[a-zA-Z0-9_./-]+?-ota-[a-zA-Z0-9_./-]+?\.zip")]
    private static partial Regex GoogleBetaOtaRegex();

    [GeneratedRegex(@"^([^/]+)/([^/]+)/([^:]+):([^/]+)/([^/]+)/([^:]+):([^/]+)/(.+)$")]
    private static partial Regex FingerprintPartsRegex();

    private Task<string?> TryFetchPixelBetaPifOnlineAsync(CancellationToken ct)
        => TryFetchPixelBetaPifOnlineAsync(preferredDevice: null, ct);

    private async Task<string?> TryFetchPixelBetaPifOnlineAsync(string? preferredDevice, CancellationToken ct)
    {
        var pref = string.IsNullOrWhiteSpace(preferredDevice) ? "kodiak" : preferredDevice.Trim().ToLowerInvariant();
        foreach (var pageUrl in BetaChannelUrls)
        {
            try
            {
                var html = await _http.GetStringAsync(pageUrl, ct);
                var urls = GoogleBetaOtaRegex().Matches(html).Select(m => m.Value).Distinct().ToList();
                var ordered = urls.Where(u => u.Contains($"/{pref}_beta-", StringComparison.OrdinalIgnoreCase))
                    .Concat(urls.Where(u => u.Contains("/kodiak_beta-", StringComparison.OrdinalIgnoreCase)))
                    .Concat(urls.Where(u => u.Contains("/bluejay_beta-", StringComparison.OrdinalIgnoreCase)))
                    .Concat(urls.Take(3))
                    .Distinct();

                foreach (var zipUrl in ordered)
                {
                    var meta = await ReadOtaMetadataRangeAsync(zipUrl, ct);
                    if (meta != null && meta.TryGetValue("post-build", out var fp) && !string.IsNullOrWhiteSpace(fp))
                    {
                        var m = FingerprintPartsRegex().Match(fp.Trim());
                        if (!m.Success) continue;
                        var dev = m.Groups[3].Value;
                        var (model, initSdk) = KnownPixelBetaModels.TryGetValue(dev, out var info)
                            ? info
                            : ($"Pixel ({dev})", "32");
                        var now = DateTimeOffset.UtcNow;
                        var pifObj = new Dictionary<string, object?>
                        {
                            ["FINGERPRINT"] = fp.Trim(),
                            ["BRAND"] = m.Groups[1].Value,
                            ["MANUFACTURER"] = "Google",
                            ["MODEL"] = model,
                            ["DEVICE"] = dev,
                            ["PRODUCT"] = m.Groups[2].Value,
                            ["RELEASE"] = m.Groups[4].Value,
                            ["ID"] = m.Groups[5].Value,
                            ["INCREMENTAL"] = m.Groups[6].Value,
                            ["SECURITY_PATCH"] = meta.GetValueOrDefault("post-security-patch-level", ""),
                            ["DEVICE_INITIAL_SDK_INT"] = initSdk,
                            ["spoofVendingSdk"] = initSdk == "32",
                            ["spoofVendingFinger"] = true,
                            ["provenance"] = "pixel_beta",
                            ["source_url"] = zipUrl,
                            ["fetched_utc"] = now.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                            ["expires_utc"] = now.AddDays(37).ToString("yyyy-MM-ddTHH:mm:ssZ"),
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

        // Fallback: query official Google FlashStation API when developer.android.com OTA listing has no matching package.
        try
        {
            var prod = pref.EndsWith("_beta", StringComparison.OrdinalIgnoreCase) ? pref : $"{pref}_beta";
            var fsUrl = $"https://content-flashstation-pa.googleapis.com/v1/builds?product={Uri.EscapeDataString(prod)}&key={FlashStationApiKey}";
            using var req = new HttpRequestMessage(HttpMethod.Get, fsUrl);
            req.Headers.Referrer = new Uri("https://flash.android.com/");
            using var resp = await _http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                var parsed = TryParseFlashStationBuildsJson(body, prod, DateTimeOffset.UtcNow);
                if (!string.IsNullOrWhiteSpace(parsed))
                    return parsed;
            }
        }
        catch
        {
            // Offline or upstream unavailable.
        }
        return null;
    }

    public static string? TryParseFlashStationBuildsJson(string json, string product, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("flashstationBuild", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;

            JsonElement? bestStableBeta = null;
            JsonElement? bestBeta = null;
            JsonElement? bestAny = null;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var bid = item.TryGetProperty("buildId", out var bEl) && bEl.ValueKind == JsonValueKind.String ? bEl.GetString() : null;
                var rcn = item.TryGetProperty("releaseCandidateName", out var rEl) && rEl.ValueKind == JsonValueKind.String ? rEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(bid) || string.IsNullOrWhiteSpace(rcn)) continue;

                var dl = item.TryGetProperty("factoryImageDownloadUrl", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                    ? urlEl.GetString() ?? string.Empty
                    : string.Empty;
                var isCanary = (item.TryGetProperty("previewMetadata", out var pm)
                                && pm.ValueKind == JsonValueKind.Object
                                && pm.TryGetProperty("canary", out var canEl)
                                && canEl.ValueKind == JsonValueKind.True)
                               || dl.Contains("/CANARY/", StringComparison.OrdinalIgnoreCase);

                bestAny = item;
                if (!isCanary)
                {
                    bestBeta = item;
                    if (!dl.Contains("/daifuku/", StringComparison.OrdinalIgnoreCase))
                        bestStableBeta = item;
                }
            }

            var chosen = bestStableBeta ?? bestBeta ?? bestAny;
            if (chosen is not JsonElement b) return null;

            var chosenBuildId = b.GetProperty("buildId").GetString()!.Trim();
            var chosenId = b.GetProperty("releaseCandidateName").GetString()!.Trim();
            var prodName = b.TryGetProperty("product", out var pEl) && pEl.ValueKind == JsonValueKind.String
                ? pEl.GetString()!.Trim()
                : product.Trim();
            var dev = prodName.EndsWith("_beta", StringComparison.OrdinalIgnoreCase)
                ? prodName[..^5]
                : prodName;

            var dlUrl = b.TryGetProperty("factoryImageDownloadUrl", out var uEl) && uEl.ValueKind == JsonValueKind.String
                ? uEl.GetString() ?? "https://flash.android.com"
                : "https://flash.android.com";

            string release = "17";
            var trackName = b.TryGetProperty("previewMetadata", out var pmEl) && pmEl.ValueKind == JsonValueKind.Object
                && pmEl.TryGetProperty("releaseTrackName", out var rtEl) && rtEl.ValueKind == JsonValueKind.String
                ? rtEl.GetString() ?? string.Empty
                : string.Empty;
            if (dlUrl.Contains("/CANARY/", StringComparison.OrdinalIgnoreCase))
                release = "CANARY";
            else if (dlUrl.Contains("/daifuku/", StringComparison.OrdinalIgnoreCase))
                release = "DEV";
            else
            {
                var trackDigits = Regex.Match(trackName, @"\b(\d{2})\b");
                if (trackDigits.Success)
                    release = trackDigits.Groups[1].Value;
            }

            // Derive valid security_patch from YYMM token inside Google build ID (e.g. DP11.261109.014 -> 2026-11-05).
            var patch = $"{nowUtc:yyyy-MM}-05";
            var idDate = Regex.Match(chosenId, @"\.(\d{2})(\d{2})\d{2}\b");
            if (idDate.Success && int.TryParse(idDate.Groups[2].Value, out int mm) && mm is >= 1 and <= 12)
                patch = $"20{idDate.Groups[1].Value}-{idDate.Groups[2].Value}-05";

            var (model, initSdk) = KnownPixelBetaModels.TryGetValue(dev, out var info)
                ? info
                : ($"Pixel ({dev})", "32");
            var fp = $"google/{prodName}/{dev}:{release}/{chosenId}/{chosenBuildId}:user/release-keys";
            var pifObj = new Dictionary<string, object?>
            {
                ["FINGERPRINT"] = fp,
                ["BRAND"] = "google",
                ["MANUFACTURER"] = "Google",
                ["MODEL"] = model,
                ["DEVICE"] = dev,
                ["PRODUCT"] = prodName,
                ["RELEASE"] = release,
                ["ID"] = chosenId,
                ["INCREMENTAL"] = chosenBuildId,
                ["SECURITY_PATCH"] = patch,
                ["DEVICE_INITIAL_SDK_INT"] = initSdk,
                ["spoofVendingSdk"] = initSdk == "32",
                ["spoofVendingFinger"] = true,
                ["provenance"] = "pixel_beta",
                ["source_url"] = dlUrl,
                ["fetched_utc"] = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["expires_utc"] = nowUtc.AddDays(37).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            };
            return JsonSerializer.Serialize(pifObj, new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            return null;
        }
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

    public void Dispose()
    {
        _http.Dispose();
        _keyboxLock.Dispose();
    }
}
