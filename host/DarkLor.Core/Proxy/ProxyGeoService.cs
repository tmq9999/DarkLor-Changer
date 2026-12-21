using System.Net.Security;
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

    // Accepts "scheme://host:port", "host:port" (auto-detect), "host:port:user:pass",
    // or "scheme://user:pass@host:port".
    public static bool TryParseProxy(string? raw, string defaultScheme, out ProxySpec? spec)
    {
        spec = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        var scheme = string.IsNullOrWhiteSpace(defaultScheme) ? "socks5" : defaultScheme.Trim().ToLowerInvariant();
        if (scheme == "socks") scheme = "socks5";

        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { scheme = "http"; s = s[7..]; }
        else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { scheme = "http"; s = s[8..]; }
        else if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)) { scheme = "socks5"; s = s[9..]; }
        else if (s.StartsWith("socks://", StringComparison.OrdinalIgnoreCase)) { scheme = "socks5"; s = s[8..]; }

        s = s.TrimEnd('/');
        string? user = null;
        string? pass = null;
        var at = s.LastIndexOf('@');
        if (at >= 0)
        {
            var creds = s[..at].Split(':', 2);
            user = creds[0];
            pass = creds.Length > 1 ? creds[1] : string.Empty;
            s = s[(at + 1)..];
        }

        var parts = s.Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[1], out var port) || port <= 0 || port > 65535)
            return false;

        var host = parts[0].Trim();
        if (string.IsNullOrEmpty(host)) return false;
        if (parts.Length >= 4 && user == null)
        {
            user = parts[2];
            pass = string.Join(':', parts.Skip(3));
        }

        spec = new ProxySpec
        {
            Scheme = scheme,
            Host = host,
            Port = port,
            User = user,
            Pass = pass,
            FailClosed = true,
        };
        return true;
    }

    public static bool IsDynamicProxyFeedUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return false;
        return uri.AbsolutePath.Length > 1 || !string.IsNullOrEmpty(uri.Query);
    }

    public async Task<string?> ResolveProxyInputAsync(string rawInput, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return null;
        var trimmed = rawInput.Trim();
        if (!IsDynamicProxyFeedUrl(trimmed)) return trimmed;

        using var req = new HttpRequestMessage(HttpMethod.Get, trimmed);
        req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
        using var resp = await _geoClient.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        var candidates = new List<(string Line, ProxySpec Spec)>();
        foreach (var line in body.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TryParseProxy(line, "socks5", out var parsed) && parsed != null)
            {
                candidates.Add((line, parsed));
                if (candidates.Count >= 8) break;
            }
        }
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1) return candidates[0].Line;

        foreach (var candidate in candidates.Take(6))
        {
            if (ct.IsCancellationRequested) break;
            using var peerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            peerCts.CancelAfter(TimeSpan.FromMilliseconds(3500));
            if (await ProbeHttps204Async(candidate.Spec, peerCts.Token))
                return candidate.Line;
        }
        return candidates[0].Line;
    }

    private static async Task<bool> ProbeHttps204Async(ProxySpec spec, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(spec.Host, spec.Port, ct);
            await using var stream = client.GetStream();

            if (string.Equals(spec.Scheme, "http", StringComparison.OrdinalIgnoreCase))
            {
                var authHdr = !string.IsNullOrEmpty(spec.User)
                    ? $"Proxy-Authorization: Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{spec.User}:{spec.Pass ?? ""}"))}\r\n"
                    : "";
                var connectReq = Encoding.ASCII.GetBytes(
                    $"CONNECT www.google.com:443 HTTP/1.1\r\nHost: www.google.com:443\r\n{authHdr}\r\n");
                await stream.WriteAsync(connectReq, ct);
                var hdrBuf = new byte[512];
                var n = await ReadWithTimeout(stream, hdrBuf, ct);
                var head = Encoding.ASCII.GetString(hdrBuf, 0, n);
                if (n <= 0 || (!head.Contains(" 200", StringComparison.Ordinal)))
                    return false;
            }
            else
            {
                bool hasAuth = !string.IsNullOrEmpty(spec.User);
                byte[] greeting = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
                await stream.WriteAsync(greeting, ct);
                var buf = new byte[2];
                var n = await ReadWithTimeout(stream, buf, ct);
                if (n != 2 || buf[0] != 0x05 || buf[1] == 0xFF)
                    return false;
                if (buf[1] == 0x02 && (!hasAuth || !await Socks5UserPassAuthAsync(stream, spec.User!, spec.Pass ?? "", ct)))
                    return false;
                if (!await Socks5ConnectAsync(stream, "www.google.com", 443, ct))
                    return false;
            }

            await using var ssl = new SslStream(stream, leaveInnerStreamOpen: true);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "www.google.com" }, ct);
            var httpReq = Encoding.ASCII.GetBytes(
                "GET /generate_204 HTTP/1.1\r\nHost: www.google.com\r\nConnection: close\r\n\r\n");
            await ssl.WriteAsync(httpReq, ct);
            var respBuf = new byte[64];
            int total = 0;
            while (total < respBuf.Length)
            {
                var read = await ssl.ReadAsync(respBuf.AsMemory(total, respBuf.Length - total), ct);
                if (read <= 0) break;
                total += read;
                if (Encoding.ASCII.GetString(respBuf, 0, total).Contains('\n')) break;
            }
            var statusLine = Encoding.ASCII.GetString(respBuf, 0, total);
            return statusLine.StartsWith("HTTP/1.", StringComparison.Ordinal) &&
                   (statusLine.Contains(" 204", StringComparison.Ordinal) || statusLine.Contains(" 200", StringComparison.Ordinal));
        }
        catch
        {
            return false;
        }
    }

    public async Task<ProxyProbeResult> ProbeAndResolveAsync(string rawProxySpec, TimeSpan timeout, CancellationToken ct)
    {
        var resolvedSpec = rawProxySpec;
        if (IsDynamicProxyFeedUrl(rawProxySpec))
        {
            using var feedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            feedCts.CancelAfter(timeout);
            resolvedSpec = await ResolveProxyInputAsync(rawProxySpec, feedCts.Token) ?? "";
        }
        if (!TryParseProxy(resolvedSpec, "socks5", out var spec) || spec == null)
            return new ProxyProbeResult(false, null, null, null, null, null, null, null);

        string? schemeHint = resolvedSpec.Contains("://", StringComparison.Ordinal) ? spec.Scheme : null;
        string? detected = schemeHint;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            linked.CancelAfter(timeout);
            var tok = linked.Token;

            using var client = new TcpClient();
            await client.ConnectAsync(spec.Host, spec.Port, tok);
            await using var stream = client.GetStream();

            if (detected == null || detected == "socks5")
            {
                bool hasAuth = !string.IsNullOrEmpty(spec.User);
                byte[] greeting = hasAuth ? new byte[] { 0x05, 0x02, 0x00, 0x02 } : new byte[] { 0x05, 0x01, 0x00 };
                await stream.WriteAsync(greeting, tok);
                var buf = new byte[2];
                var n = await ReadWithTimeout(stream, buf, tok);
                if (n == 2 && buf[0] == 0x05 && buf[1] != 0xFF)
                {
                    if (buf[1] == 0x02)
                    {
                        if (!hasAuth || !await Socks5UserPassAuthAsync(stream, spec.User!, spec.Pass ?? "", tok))
                            return new ProxyProbeResult(false, "socks5", null, null, null, null, null, null);
                    }
                    detected = "socks5";
                    // Request CONNECT to ip-api target for exit-IP resolution.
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
                var authHdr = !string.IsNullOrEmpty(spec.User)
                    ? $"Proxy-Authorization: Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes($"{spec.User}:{spec.Pass ?? ""}"))} \r\n".Replace(" \r\n", "\r\n")
                    : "";
                var probe = Encoding.ASCII.GetBytes($"CONNECT ip-api.com:80 HTTP/1.1\r\nHost: ip-api.com:80\r\n{authHdr}\r\n");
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

    private static async Task<int> ReadWithTimeout(NetworkStream stream, byte[] buf, CancellationToken ct)
    {
        try { return await stream.ReadAsync(buf, ct); }
        catch { return 0; }
    }

    private static async Task<bool> Socks5UserPassAuthAsync(NetworkStream stream, string user, string pass, CancellationToken ct)
    {
        var uBytes = Encoding.UTF8.GetBytes(user);
        var pBytes = Encoding.UTF8.GetBytes(pass);
        if (uBytes.Length > 255 || pBytes.Length > 255) return false;
        var req = new byte[3 + uBytes.Length + pBytes.Length];
        req[0] = 0x01;
        req[1] = (byte)uBytes.Length;
        uBytes.CopyTo(req, 2);
        req[2 + uBytes.Length] = (byte)pBytes.Length;
        pBytes.CopyTo(req, 3 + uBytes.Length);
        await stream.WriteAsync(req, ct);
        var resp = new byte[2];
        var n = await ReadWithTimeout(stream, resp, ct);
        return n == 2 && resp[0] == 0x01 && resp[1] == 0x00;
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
