using DarkLor.Core.Adb;

namespace DarkLor.Core.Devices;

public sealed class DeviceManager
{
    private readonly IAdbTransport _transport;
    public DeviceManager(IAdbTransport transport) => _transport = transport;

    public async Task<IReadOnlyList<string>> ScanDevicesAsync(CancellationToken ct = default)
    {
        var output = await _transport.RunAsync("", "devices", ct);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Skip(1) // "List of devices attached"
            .Select(l => l.Trim())
            .Where(l => l.EndsWith("device", StringComparison.Ordinal))
            .Select(l => l.Split('\t', ' ', StringSplitOptions.RemoveEmptyEntries)[0])
            .ToArray();
    }
}
