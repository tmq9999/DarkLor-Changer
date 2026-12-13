using DarkLor.Core.Adb;
using DarkLor.Core.Transport;

namespace DarkLor.Core.Devices;

public sealed class DeviceManager
{
    private readonly IAdbTransport _transport;
    private readonly IDirectDeviceScanner? _directScanner;
    private readonly string? _secretHex;
    private readonly DeviceEndpointRegistry _registry;

    public DeviceManager(
        IAdbTransport transport,
        IDirectDeviceScanner? directScanner = null,
        string? secretHex = null,
        DeviceEndpointRegistry? registry = null)
    {
        _transport = transport;
        _directScanner = directScanner;
        _secretHex = secretHex;
        _registry = registry ?? new DeviceEndpointRegistry();
    }

    public DeviceEndpointRegistry Registry => _registry;

    public async Task<IReadOnlyList<DeviceEndpoint>> ScanEndpointsAsync(CancellationToken ct = default)
    {
        var merged = new Dictionary<string, DeviceEndpoint>(StringComparer.OrdinalIgnoreCase);

        // 1. Primary Zero-ADB discovery: USB-Direct (10.99.x.1/30) + LAN fallback (UDP :41936).
        if (_directScanner != null && !string.IsNullOrWhiteSpace(_secretHex))
        {
            try
            {
                var direct = await _directScanner.DiscoverAsync(_secretHex, null, ct);
                foreach (var ep in direct)
                {
                    merged[ep.Serial] = merged.TryGetValue(ep.Serial, out var prev)
                        ? DeviceEndpointRegistry.MergePreferred(prev, ep)
                        : ep;
                }
            }
            catch
            {
                // Continue to ADB fallback if direct UDP discovery fails.
            }
        }

        // 2. Legacy ADB fallback (optional: never fails scan when adbd/adb.exe is absent).
        try
        {
            var output = await _transport.RunAsync("", "devices", ct);
            var adbSerials = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Skip(1) // "List of devices attached"
                .Select(l => l.Trim())
                .Where(l => l.EndsWith("device", StringComparison.Ordinal))
                .Select(l => l.Split('\t', ' ', StringSplitOptions.RemoveEmptyEntries)[0]);

            foreach (var serial in adbSerials)
            {
                var adbEp = new DeviceEndpoint
                {
                    Serial = serial,
                    Transport = DeviceTransportKind.Adb,
                    AdbdRunning = true,
                };
                merged[serial] = merged.TryGetValue(serial, out var prev)
                    ? DeviceEndpointRegistry.MergePreferred(prev, adbEp)
                    : adbEp;
            }
        }
        catch
        {
            // Ignore ADB unavailability when operating in Zero-ADB mode.
        }

        var list = merged.Values
            .OrderBy(e => e.Transport)
            .ThenBy(e => e.Serial, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        _registry.ReplaceAll(list);
        return list;
    }

    public async Task<IReadOnlyList<string>> ScanDevicesAsync(CancellationToken ct = default)
    {
        var endpoints = await ScanEndpointsAsync(ct);
        return endpoints.Select(e => e.Serial).ToArray();
    }
}
