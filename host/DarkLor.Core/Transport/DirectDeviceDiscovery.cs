using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DarkLor.Core.Transport;

public enum DeviceTransportKind
{
    UsbDirect = 0,
    Lan = 1,
    Adb = 2,
}

public sealed record DeviceEndpoint
{
    public required string Serial { get; init; }
    public required DeviceTransportKind Transport { get; init; }
    public string? Host { get; init; }
    public int Port { get; init; } = DirectDeviceDiscovery.DefaultControlTcpPort;
    public string? UsbIp { get; init; }
    public string? LanIp { get; init; }
    public string? Model { get; init; }
    public string? Brand { get; init; }
    public string? UsbMode { get; init; }
    public string? UsbConfig { get; init; }
    public bool AdbdRunning { get; init; }
    public bool ProfileLoaded { get; init; }
    public bool KeyboxPresent { get; init; }
    public bool PifPresent { get; init; }
    public bool ProxyActive { get; init; }

    public bool IsDirectTcp => Transport is DeviceTransportKind.UsbDirect or DeviceTransportKind.Lan && !string.IsNullOrWhiteSpace(Host);

    public string TransportLabel => Transport switch
    {
        DeviceTransportKind.UsbDirect => "USB-Direct",
        DeviceTransportKind.Lan => "LAN",
        _ => "ADB",
    };
}

public interface IDirectDeviceScanner
{
    Task<IReadOnlyList<DeviceEndpoint>> DiscoverAsync(string secretHex, TimeSpan? timeout = null, CancellationToken ct = default);
}

public sealed class DeviceEndpointRegistry
{
    private readonly ConcurrentDictionary<string, DeviceEndpoint> _endpoints = new(StringComparer.OrdinalIgnoreCase);

    public void Upsert(DeviceEndpoint endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Serial)) return;
        _endpoints.AddOrUpdate(
            endpoint.Serial,
            endpoint,
            (_, existing) => MergePreferred(existing, endpoint));
    }

    public void ForceSet(DeviceEndpoint endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint.Serial)) return;
        _endpoints[endpoint.Serial] = endpoint;
    }

    public void ReplaceAll(IEnumerable<DeviceEndpoint> endpoints)
    {
        var merged = new Dictionary<string, DeviceEndpoint>(StringComparer.OrdinalIgnoreCase);
        foreach (var ep in endpoints)
        {
            if (string.IsNullOrWhiteSpace(ep.Serial)) continue;
            merged[ep.Serial] = merged.TryGetValue(ep.Serial, out var existing)
                ? MergePreferred(existing, ep)
                : ep;
        }
        _endpoints.Clear();
        foreach (var (k, v) in merged)
            _endpoints[k] = v;
    }

    public bool TryGet(string serial, out DeviceEndpoint? endpoint)
    {
        if (_endpoints.TryGetValue(serial, out var ep))
        {
            endpoint = ep;
            return true;
        }
        endpoint = null;
        return false;
    }

    public IReadOnlyList<DeviceEndpoint> Snapshot() =>
        _endpoints.Values
            .OrderBy(e => e.Transport)
            .ThenBy(e => e.Serial, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static DeviceEndpoint MergePreferred(DeviceEndpoint a, DeviceEndpoint b)
    {
        // Strict transport priority: UsbDirect (0) > Lan (1) > Adb (2).
        var primary = a.Transport <= b.Transport ? a : b;
        var secondary = ReferenceEquals(primary, a) ? b : a;
        return primary with
        {
            UsbIp = !string.IsNullOrWhiteSpace(primary.UsbIp) ? primary.UsbIp : secondary.UsbIp,
            LanIp = !string.IsNullOrWhiteSpace(primary.LanIp) ? primary.LanIp : secondary.LanIp,
            Model = !string.IsNullOrWhiteSpace(primary.Model) ? primary.Model : secondary.Model,
            Brand = !string.IsNullOrWhiteSpace(primary.Brand) ? primary.Brand : secondary.Brand,
            UsbMode = !string.IsNullOrWhiteSpace(primary.UsbMode) ? primary.UsbMode : secondary.UsbMode,
            UsbConfig = !string.IsNullOrWhiteSpace(primary.UsbConfig) ? primary.UsbConfig : secondary.UsbConfig,
        };
    }
}

public sealed class DirectDeviceDiscovery : IDirectDeviceScanner
{
    public const int DefaultControlTcpPort = 41935;
    public const int DefaultDiscoveryUdpPort = 41936;

    private readonly int _udpPort;
    private readonly IReadOnlyList<IPEndPoint>? _explicitTargets;

    public DirectDeviceDiscovery(int udpPort = DefaultDiscoveryUdpPort, IReadOnlyList<IPEndPoint>? explicitTargets = null)
    {
        _udpPort = udpPort;
        _explicitTargets = explicitTargets;
    }

    public static string ComputeHmacHex(string secretHex, string message)
    {
        var key = Convert.FromHexString(secretHex);
        var hash = HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(message));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static (string Nonce, string ProbePayload) BuildProbeMessage(string secretHex, string? nonceHex = null)
    {
        var nonce = string.IsNullOrWhiteSpace(nonceHex)
            ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant()
            : nonceHex.ToLowerInvariant();
        var hmac = ComputeHmacHex(secretHex, "probe:" + nonce);
        return (nonce, $"DARKLOR_PROBE|{nonce}|{hmac}");
    }

    public static bool IsUsbNetIp(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b.Length == 4 && b[0] == 10 && b[1] == 99;
    }

    public static IPAddress? TryComputeUsbPeerIp(IPAddress localIp, IPAddress subnetMask)
    {
        if (localIp.AddressFamily != AddressFamily.InterNetwork || subnetMask.AddressFamily != AddressFamily.InterNetwork)
            return null;
        var ip = localIp.GetAddressBytes();
        var mask = subnetMask.GetAddressBytes();
        if (ip.Length != 4 || mask.Length != 4) return null;
        if (ip[0] != 10 || ip[1] != 99) return null;
        if (mask[0] != 255 || mask[1] != 255 || mask[2] != 255 || mask[3] != 252) return null;
        var baseLast = (byte)(ip[3] & 0xFC);
        var peerLast = (byte)(baseLast + 1); // phone is always .1 in the /30 block
        if (peerLast == ip[3]) return null;
        return new IPAddress(new[] { ip[0], ip[1], ip[2], peerLast });
    }

    public static DeviceEndpoint? TryParseDiscoveryReply(
        string json,
        string secretHex,
        string expectedNonce,
        IPAddress sourceIp)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(secretHex)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var serial = GetString(root, "serial");
            var nonce = GetString(root, "nonce");
            var hmac = GetString(root, "hmac");
            if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(hmac))
                return null;
            if (!string.Equals(nonce, expectedNonce, StringComparison.OrdinalIgnoreCase))
                return null;

            var expectedHmac = ComputeHmacHex(secretHex, $"reply:{nonce}:{serial}");
            if (!FixedTimeHexEquals(expectedHmac, hmac))
                return null;

            var tcpPort = root.TryGetProperty("tcp_port", out var pEl) && pEl.TryGetInt32(out var p) && p is > 0 and <= 65535
                ? p
                : DefaultControlTcpPort;
            var transport = IsUsbNetIp(sourceIp) ? DeviceTransportKind.UsbDirect : DeviceTransportKind.Lan;
            var sourceStr = sourceIp.ToString();
            var usbIp = GetString(root, "usb_ip");
            var lanIp = GetString(root, "lan_ip");
            if (transport == DeviceTransportKind.UsbDirect && string.IsNullOrWhiteSpace(usbIp)) usbIp = sourceStr;
            if (transport == DeviceTransportKind.Lan && string.IsNullOrWhiteSpace(lanIp)) lanIp = sourceStr;

            return new DeviceEndpoint
            {
                Serial = serial,
                Transport = transport,
                Host = sourceStr,
                Port = tcpPort,
                UsbIp = usbIp,
                LanIp = lanIp,
                Model = GetString(root, "model"),
                Brand = GetString(root, "brand"),
                UsbMode = GetString(root, "usb_mode"),
                UsbConfig = GetString(root, "usb_config"),
                AdbdRunning = GetBool(root, "adbd_running"),
                ProfileLoaded = GetBool(root, "profile_loaded"),
                KeyboxPresent = GetBool(root, "keybox_present"),
                PifPresent = GetBool(root, "pif_present"),
                ProxyActive = GetBool(root, "proxy_active"),
            };
        }
        catch
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<DeviceEndpoint>> DiscoverAsync(
        string secretHex,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(secretHex)) return Array.Empty<DeviceEndpoint>();
        var effectiveTimeout = timeout ?? TimeSpan.FromMilliseconds(450);
        var (nonce, probe) = BuildProbeMessage(secretHex);
        var probeBytes = Encoding.ASCII.GetBytes(probe);

        var targets = _explicitTargets != null
            ? _explicitTargets.ToList()
            : CollectProbeTargets(_udpPort);
        if (targets.Count == 0) return Array.Empty<DeviceEndpoint>();

        var found = new Dictionary<string, DeviceEndpoint>(StringComparer.OrdinalIgnoreCase);
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.EnableBroadcast = true;
        udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));

        foreach (var target in targets)
        {
            try
            {
                await udp.SendAsync(probeBytes, probeBytes.Length, target);
            }
            catch
            {
                // Ignore unreachable interface broadcast targets.
            }
        }

        using var windowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        windowCts.CancelAfter(effectiveTimeout);

        while (!windowCts.IsCancellationRequested)
        {
            try
            {
                var result = await udp.ReceiveAsync(windowCts.Token);
                var text = Encoding.UTF8.GetString(result.Buffer);
                var ep = TryParseDiscoveryReply(text, secretHex, nonce, result.RemoteEndPoint.Address);
                if (ep != null)
                {
                    found[ep.Serial] = found.TryGetValue(ep.Serial, out var existing)
                        ? DeviceEndpointRegistry.MergePreferred(existing, ep)
                        : ep;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }

        return found.Values
            .OrderBy(e => e.Transport)
            .ThenBy(e => e.Serial, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static List<IPEndPoint> CollectProbeTargets(int udpPort)
    {
        var targets = new List<IPEndPoint>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddTarget(IPAddress ip)
        {
            var s = ip.ToString();
            if (seen.Add(s))
                targets.Add(new IPEndPoint(ip, udpPort));
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); } catch { continue; }

                foreach (var uni in props.UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var ip = uni.Address;
                    var mask = uni.IPv4Mask;
                    if (mask == null) continue;

                    // 1. Primary USB-Direct point-to-point /30 (10.99.x.2 -> probe 10.99.x.1 directly).
                    var usbPeer = TryComputeUsbPeerIp(ip, mask);
                    if (usbPeer != null)
                    {
                        AddTarget(usbPeer);
                        continue;
                    }

                    // 2. Fallback LAN/Wi-Fi directed subnet broadcast (skip loopback/APIPA).
                    var ipBytes = ip.GetAddressBytes();
                    var maskBytes = mask.GetAddressBytes();
                    if (ipBytes[0] == 127 || (ipBytes[0] == 169 && ipBytes[1] == 254)) continue;

                    var brd = new byte[4];
                    for (int i = 0; i < 4; i++)
                        brd[i] = (byte)((ipBytes[i] & maskBytes[i]) | (~maskBytes[i] & 0xFF));
                    AddTarget(new IPAddress(brd));
                }
            }
        }
        catch
        {
            // Fall through to global broadcast.
        }

        AddTarget(IPAddress.Broadcast);
        return targets;
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool GetBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    private static bool FixedTimeHexEquals(string a, string b)
    {
        if (a.Length != b.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(a.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(b.ToLowerInvariant()));
    }
}
