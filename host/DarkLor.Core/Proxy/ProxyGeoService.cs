using System.Net.Sockets;
using System.Text;
using DarkLor.Core.Models;
using DarkLor.Core.Rpc;

namespace DarkLor.Core.Proxy;

public sealed record ProxyProbeResult(bool Reachable, string? DetectedScheme, string? ExitIp, string? CountryIso, string? City, double? Latitude, double? Longitude, string? Timezone);
public sealed record ProxyApplyResult(bool Accepted, string? ErrorCode, string Message);

public sealed class ProxyGeoService
{
    public async Task<ProxyProbeResult> ProbeAndResolveAsync(string rawProxySpec, TimeSpan timeout, CancellationToken ct)
    {
        var uri = new Uri(rawProxySpec);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, ct);
            await using var stream = client.GetStream();
            var scheme = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ? "http" : "socks5";
            if (scheme == "socks5")
            {
                await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, ct);
            }
            else
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\n\r\n"), ct);
            }
            return new ProxyProbeResult(true, scheme, null, null, null, null, null, null);
        }
        catch
        {
            return new ProxyProbeResult(false, null, null, null, null, null, null, null);
        }
    }

    public async Task<ProxyApplyResult> ApplyProxyWithGuardAsync(ProxySpec spec, bool force, CancellationToken ct)
    {
        var specText = $"{spec.Scheme}://{spec.Host}:{spec.Port}";
        var probe = await ProbeAndResolveAsync(specText, TimeSpan.FromSeconds(2), ct);
        if (spec.FailClosed && !probe.Reachable && !force)
        {
            return new ProxyApplyResult(false, "PROXY_UNREACHABLE", "Proxy is unreachable; refusing to enable fail-closed mode.");
        }
        return new ProxyApplyResult(true, null, "OK");
    }
}
