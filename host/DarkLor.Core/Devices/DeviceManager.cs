using DarkLor.Core.Adb;

namespace DarkLor.Core.Devices;

public sealed class DeviceManager
{
    private readonly IAdbTransport _transport;
    public DeviceManager(IAdbTransport transport) => _transport = transport;
    public Task<IReadOnlyList<string>> ScanDevicesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
}
