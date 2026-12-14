using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Catalog;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;

namespace DarkLor.Core.Proxy;

public sealed record ProxyProbeResult(bool Reachable, string? DetectedScheme, string? ExitIp, string? CountryIso, string? City, double? Latitude, double? Longitude, string? Timezone);
public sealed record ProxyApplyResult(bool Accepted, string? ErrorCode, string Message);

public sealed class ProxyGeoService
{
    private readonly HttpClient _geoClient;

    public ProxyGeoService() : this(new HttpClient()) { }
    public ProxyGeoService(HttpClient geoClient) => _geoClient = geoClient;

    // Accepts "scheme://host:port", "host:port" (auto-detect), or URI form.
    public async Task<ProxyProbeResult> ProbeAndResolveAsync(string rawProxySpec, TimeSpan timeout, CancellationToken ct)
    {
        if (!TryParse(rawProxySpec, out var schemeHint, out var host, out var port))
            return new ProxyProbeResult(false, null, null, null, null, null, null, null);

        string? detected = schemeHint;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            var tok = linked.Token;

            using var client = new TcpClient();
            await client.ConnectAsync(host, port, tok);
            await using var stream = client.GetStream();

            if (detected == null || detected == "socks5")
            {
                await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, tok);
                var buf = new byte[2];
                var n = await ReadWithTimeout(stream, buf, tok);
                if (n == 2 && buf[0] == 0x05)
                {
                    detected = "socks5";
                    // Request CONNECT to httpbin-style echo target for exit-IP resolution.
                    if (await Socks5ConnectAsync(stream, "ip-api.com", 80, tok))
                    {
                        var geo = await QueryGeoThroughStreamAsync(stream, tok);
                        return geo with { Reachable = true, DetectedScheme = detected };
                    }
                    return new ProxyProbeResult(true, detected, null, null, null, null, null, null);
                }
            }

            if (detected == null || detected == "http")
            {
                var probe = Encoding.ASCII.GetBytes("CONNECT ip-api.com:80 HTTP/1.1\r\n\r\n");
                await stream.WriteAsync(probe, tok);
                var head = new byte[64];
                var n2 = await ReadWithTimeout(stream, head, tok);
                var text = Encoding.ASCII.GetString(head, 0, n2);
                if (n2 > 0 && text.StartsWith("HTTP/1.", StringComparison.Ordinal))
                {
                    detected = "http";
                    if (text.Contains(" 200") || text.Contains(" 2"))
                    {
                        var geo = await QueryGeoThroughStreamAsync(stream, tok);
                        return geo with { Reachable = true, DetectedScheme = detected };
                    }
                    return new ProxyProbeResult(true, detected, null, null, null, null, null, null);
                }
            }
            return new ProxyProbeResult(false, null, null, null, null, null, null, null);
        }
        catch
        {
            return new ProxyProbeResult(false, detected, null, null, null, null, null, null);
        }
    }

    // Aligns ProfileFilter BEFORE profile generation so Carrier MCC/MNC/IMSI/ICCID/Phone,
    // GPS, and Timezone are generated from the proxy exit country in a single coherent pass.
    // Falls back gracefully when probe is unreachable or returns a country missing from catalog.
    public static ProfileFilter ApplyProbeToFilter(ProfileFilter filter, ProxyProbeResult probe, CatalogRepository? catalog = null)
    {
        if (probe is not { Reachable: true }) return filter;

        var countryIso = filter.CountryIso;
        var carrierFilter = filter.CarrierFilter;

        if (!string.IsNullOrWhiteSpace(probe.CountryIso))
        {
            var candidate = probe.CountryIso.Trim().ToLowerInvariant();
            var countrySupported = catalog == null ||
                catalog.Carriers.Any(c => c.CountryIso.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (countrySupported)
            {
                if (!string.Equals(candidate, countryIso, StringComparison.OrdinalIgnoreCase))
                {
                    carrierFilter = null; // drop old-country carrier filter so generator picks one for exit country
                }
                countryIso = candidate;
            }
        }

        return filter with
        {
            CountryIso = countryIso,
            CarrierFilter = carrierFilter,
            Lat = probe.Latitude ?? filter.Lat,
            Lon = probe.Longitude ?? filter.Lon,
            Timezone = !string.IsNullOrWhiteSpace(probe.Timezone) ? probe.Timezone.Trim() : filter.Timezone,
        };
    }

    // Overrides the profile's observed location/timezone with the proxy's exit
    // geo so the spoofed identity matches where the traffic actually exits —
    // a Seoul proxy + Paris GPS is a cross-layer leak auditors catch.
    public static ProfileV1 EnrichFromProbe(ProfileV1 profile, ProxyProbeResult probe)
    {
        if (probe is not { Reachable: true, Latitude: not null, Longitude: not null }) return profile;
        return profile with
        {
            Location = profile.Location with
            {
                Latitude = probe.Latitude.Value,
                Longitude = probe.Longitude.Value,
                Timezone = probe.Timezone ?? profile.Location.Timezone,
            },
        };
    }

    public async Task<ProxyApplyResult> ApplyProxyWithGuardAsync(ProxySpec spec, bool force, CancellationToken ct)
    {
        var specText = $"{spec.Scheme}://{spec.Host}:{spec.Port}";
        var probe = await ProbeAndResolveAsync(specText, TimeSpan.FromSeconds(4), ct);
        if (spec.FailClosed && !probe.Reachable && !force)
        {
            return new ProxyApplyResult(false, "PROXY_UNREACHABLE", "Proxy is unreachable; refusing to enable fail-closed mode.");
        }
        return new ProxyApplyResult(true, null, "OK");
    }

    private static bool TryParse(string raw, out string? scheme, out string host, out int port)
    {
        scheme = null; host = ""; port = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (raw.Contains("://"))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return false;
            scheme = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ? "http" : "socks5";
            host = uri.Host;
            port = uri.Port;
            return port > 0;
        }
        var parts = raw.Trim().Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[^1], out port)) return false;
        host = parts[0];
        return port > 0;
    }

    private static async Task<int> ReadWithTimeout(NetworkStream stream, byte[] buf, CancellationToken ct)
    {
        try { return await stream.ReadAsync(buf, ct); }
        catch { return 0; }
    }

    private static async Task<bool> Socks5ConnectAsync(NetworkStream stream, string host, int port, CancellationToken ct)
    {
        var hostBytes = Encoding.ASCII.GetBytes(host);
        var req = new byte[7 + hostBytes.Length];
        req[0] = 0x05; req[1] = 0x01; req[2] = 0x00; req[3] = 0x03;
        req[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(req, 5);
        req[^2] = (byte)(port >> 8); req[^1] = (byte)(port & 0xff);
        await stream.WriteAsync(req, ct);
        var resp = new byte[10];
        var n = await stream.ReadAsync(resp, ct);
        return n >= 2 && resp[1] == 0x00;
    }

    // Sends a plain HTTP GET through the established tunnel and parses geo fields.
    private async Task<ProxyProbeResult> QueryGeoThroughStreamAsync(NetworkStream stream, CancellationToken ct)
    {
        try
        {
            var req = Encoding.ASCII.GetBytes("GET /line/?fields=status,countryCode,city,lat,lon,timezone,query HTTP/1.1\r\nHost: ip-api.com\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(req, ct);
            var buf = new byte[8192];
            int n = await stream.ReadAsync(buf, ct);
            var body = Encoding.UTF8.GetString(buf, 0, n);
            var idx = body.IndexOf('{');
            if (idx < 0) return new ProxyProbeResult(true, null, null, null, null, null, null, null);
            using var doc = JsonDocument.Parse(body[idx..]);
            var r = doc.RootElement;
            return new ProxyProbeResult(
                true, null,
                r.TryGetProperty("query", out var q) ? q.GetString() : null,
                r.TryGetProperty("countryCode", out var c) ? c.GetString() : null,
                r.TryGetProperty("city", out var ci) ? ci.GetString() : null,
                r.TryGetProperty("lat", out var la) ? la.GetDouble() : null,
                r.TryGetProperty("lon", out var lo) ? lo.GetDouble() : null,
                r.TryGetProperty("timezone", out var tz) ? tz.GetString() : null);
        }
        catch
        {
            return new ProxyProbeResult(true, null, null, null, null, null, null, null);
        }
    }
}
