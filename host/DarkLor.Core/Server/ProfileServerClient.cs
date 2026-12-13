using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Catalog;
using DarkLor.Core.Profiles;

namespace DarkLor.Core.Server;

public sealed record CatalogManifestDto(
    int SchemaVersion,
    int Count,
    string Sha256,
    List<DeviceCatalogEntry> Profiles);

public sealed record KeyboxActiveResponseDto(
    bool Present,
    string Sha256,
    string Verdict,
    bool IsRkp,
    bool AnyRevoked,
    bool RevocationChecked,
    string Summary,
    string Xml);

public sealed record ProfileServerSyncResult(
    bool FromServer,
    int ProfileCount,
    string? ManifestSha256,
    string Message);

/// <summary>
/// HTTP client for DarkLor.ProfileServer with Bearer token auth, SHA-256 manifest
/// verification, and automatic local disk cache fallback when offline.
/// </summary>
public sealed class ProfileServerClient : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _baseUrl;
    private readonly string _bearerToken;
    private readonly string _cacheDir;

    public ProfileServerClient(
        string baseUrl,
        string bearerToken,
        string? cacheDir = null,
        HttpClient? httpClient = null)
    {
        _baseUrl = baseUrl.Trim().TrimEnd('/');
        _bearerToken = (bearerToken ?? string.Empty).Trim();
        _cacheDir = cacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DarkLorChanger",
            "server-cache");
        if (httpClient != null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _ownsHttp = true;
        }
    }

    public async Task<(IReadOnlyList<DeviceCatalogEntry> Profiles, ProfileServerSyncResult Result)> FetchCatalogAsync(
        CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_cacheDir, "audited-profiles.json");
        try
        {
            using var req = CreateRequest(HttpMethod.Get, "/v1/catalog/profiles");
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var raw = await resp.Content.ReadAsStringAsync(ct);

            var headerHash = resp.Headers.TryGetValues("X-DarkLor-Manifest-Sha256", out var vals)
                ? vals.FirstOrDefault()?.Trim().ToLowerInvariant()
                : null;

            var manifest = JsonSerializer.Deserialize<CatalogManifestDto>(raw, JsonOpts)
                ?? throw new InvalidDataException("Empty catalog manifest");

            var profilesJson = JsonSerializer.Serialize(manifest.Profiles, JsonOpts);
            var computed = ProfileAuditGate.ComputeCanonicalSha256(profilesJson);
            if (!string.IsNullOrEmpty(headerHash) && !string.Equals(headerHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Manifest header SHA-256 mismatch ({headerHash} != {manifest.Sha256})");

            var audit = ProfileAuditGate.AuditCatalog(manifest.Profiles);
            if (!audit.Passed)
                throw new InvalidDataException($"Server catalog failed ProfileAuditGate ({audit.FailedCount}/{audit.TotalCount} invalid)");

            WriteAtomic(cachePath, profilesJson);
            return (manifest.Profiles, new ProfileServerSyncResult(true, manifest.Profiles.Count, manifest.Sha256 ?? computed, $"Đồng bộ {manifest.Profiles.Count} profile thật từ Profile Server."));
        }
        catch (Exception ex) when (File.Exists(cachePath))
        {
            var cachedRaw = await File.ReadAllTextAsync(cachePath, ct);
            var cached = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(cachedRaw, JsonOpts) ?? [];
            return (cached, new ProfileServerSyncResult(false, cached.Count, ProfileAuditGate.ComputeCanonicalSha256(cachedRaw), $"Dùng cache local ({cached.Count} profile) do server offline: {ex.Message}"));
        }
    }

    public async Task<(string PifJson, bool FromServer)> FetchLatestPifAsync(CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_cacheDir, "pif-latest.json");
        try
        {
            using var req = CreateRequest(HttpMethod.Get, "/v1/pif/latest");
            using var resp = await _http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            var raw = await resp.Content.ReadAsStringAsync(ct);
            var errs = ProfileAuditGate.AuditPifJson(raw);
            if (errs.Count > 0)
                throw new InvalidDataException($"Server PIF failed audit: {string.Join("; ", errs)}");
            WriteAtomic(cachePath, raw);
            return (raw, true);
        }
        catch when (File.Exists(cachePath))
        {
            return (await File.ReadAllTextAsync(cachePath, ct), false);
        }
    }

    public async Task<(KeyboxActiveResponseDto? Keybox, bool FromServer)> FetchActiveKeyboxAsync(CancellationToken ct = default)
    {
        var cachePath = Path.Combine(_cacheDir, "keybox-active.json");
        try
        {
            using var req = CreateRequest(HttpMethod.Get, "/v1/keybox/active");
            using var resp = await _http.SendAsync(req, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
                return (null, true);
            resp.EnsureSuccessStatusCode();
            var raw = await resp.Content.ReadAsStringAsync(ct);
            var dto = JsonSerializer.Deserialize<KeyboxActiveResponseDto>(raw, JsonOpts);
            if (dto != null && dto.Present && !string.IsNullOrWhiteSpace(dto.Xml))
            {
                var actualSha = ProfileAuditGate.ComputeCanonicalSha256(dto.Xml);
                if (!string.IsNullOrWhiteSpace(dto.Sha256) && !actualSha.Equals(dto.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Active keybox SHA-256 mismatch");
                WriteAtomic(cachePath, raw);
            }
            return (dto, true);
        }
        catch when (File.Exists(cachePath))
        {
            var raw = await File.ReadAllTextAsync(cachePath, ct);
            return (JsonSerializer.Deserialize<KeyboxActiveResponseDto>(raw, JsonOpts), false);
        }
    }

    public async Task<(bool Ok, int StatusCode, string Body)> IngestDumpAsync(DeviceCatalogEntry entry, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "/v1/ingest/dump");
        req.Content = new StringContent(JsonSerializer.Serialize(entry, JsonOpts), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        return (resp.IsSuccessStatusCode, (int)resp.StatusCode, body);
    }

    public async Task<(bool Ok, int StatusCode, string Body)> ValidateAsync(DeviceCatalogEntry entry, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Post, "/v1/validate");
        req.Content = new StringContent(JsonSerializer.Serialize(entry, JsonOpts), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        return (resp.IsSuccessStatusCode, (int)resp.StatusCode, body);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath)
    {
        var req = new HttpRequestMessage(method, _baseUrl + relativePath);
        if (!string.IsNullOrWhiteSpace(_bearerToken))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bearerToken);
        return req;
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
        if (_ownsHttp) _http.Dispose();
    }
}
