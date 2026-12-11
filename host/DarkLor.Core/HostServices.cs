using DarkLor.Core.Adb;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;

namespace DarkLor.Core;

// Composition root for host services: builds DeviceBackend, BackupManager,
// DeviceManager and tracks the shared adb transport factory. The UI and API
// server both consume this; tests inject a fake transport factory.
public sealed class HostServices : IAsyncDisposable
{
    private readonly Func<string, IAdbTransport> _transportFactory;
    private IAdbTransport? _scanTransport;

    public HostConfig Config { get; }
    public DeviceBackend Backend { get; }
    public BackupManager BackupManager { get; }
    public DeviceManager DeviceManager { get; }

    // The transport used for device scans — tests use this to stub adb outputs.
    public IAdbTransport? LastTransport => _scanTransport;

    public bool ApiRunning { get; set; }
    public int ApiPort { get; set; }

    public HostServices(HostConfig config, Func<string, IAdbTransport>? transportFactory = null)
    {
        Config = config;
        _transportFactory = transportFactory ?? DefaultTransportFactory;
        if (string.IsNullOrWhiteSpace(config.DarklorAuthSecret))
            throw new InvalidOperationException("DARKLOR_AUTH_SECRET is required to compose live device services");
        Backend = new DeviceBackend(TrackedFactory, config.DarklorAuthSecret);
        BackupManager = new BackupManager(config.BackupRoot, Backend);
        _scanTransport = _transportFactory(string.Empty);
        DeviceManager = new DeviceManager(_scanTransport);
    }

    private IAdbTransport TrackedFactory(string serial)
    {
        var t = _transportFactory(serial);
        _scanTransport ??= t;
        return t;
    }

    private static IAdbTransport DefaultTransportFactory(string serial) => new AdbProcessTransport();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
