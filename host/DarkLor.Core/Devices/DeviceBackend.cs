using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Rpc;

namespace DarkLor.Core.Devices;

// Resolves a device serial to an authenticated DarkLorRpcClient and runs
// daemon RPC operations through it. One backend per host process; callers
// supply the adb transport factory and the HMAC secret from HostConfig.
public sealed class DeviceBackend
{
    private readonly Func<string, IAdbTransport> _transportFactory;
    private readonly string _secretHex;
    private readonly DeviceJobCoordinator _coordinator = new();

    public DeviceBackend(Func<string, IAdbTransport> transportFactory, string secretHex)
    {
        _transportFactory = transportFactory;
        _secretHex = secretHex;
    }

    public async Task<DarkLorRpcClient> ConnectAsync(string serial, CancellationToken ct)
    {
        var client = new DarkLorRpcClient(_transportFactory(serial), serial);
        await client.ConnectAndAuthenticateAsync(_secretHex, ct);
        return client;
    }

    public Task<JobResult> WriteAsync(string serial, string opName, Func<DarkLorRpcClient, CancellationToken, Task> work, CancellationToken ct)
        => _coordinator.TryRunWriteAsync(serial, opName, async ct2 =>
        {
            await using var client = await ConnectAsync(serial, ct2);
            await work(client, ct2);
        }, ct);

    public async Task<IReadOnlyDictionary<string, string>> StatusAsync(string serial, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.GetStatusAsync(ct);
    }

    // Direct adb transport for operations that don't go through the daemon RPC
    // (pm install, input injection, file push/pull).
    public IAdbTransport TransportFor(string serial) => _transportFactory(serial);
}
