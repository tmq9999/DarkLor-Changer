using System.Security.Cryptography;
using DarkLor.Core.Adb;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

// BackupManager device integration: /backuponly must pull BACKUP_STREAM bytes
// from the daemon into an atomic on-disk archive, and /restore must push
// RESTORE_STREAM bytes back — proving it against the mock daemon.
public class BackupDeviceTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private static async Task<(DeviceBackend backend, MockDarkLordServer daemon, string dir)> SetupAsync()
    {
        var daemon = new MockDarkLordServer(Secret);
        await daemon.StartAsync();
        var transport = new FakeTransport(daemon.Port);
        var backend = new DeviceBackend(_ => transport, Secret);
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        return (backend, daemon, dir);
    }

    [Fact]
    public async Task BackupFromDevice_WritesExactStreamBytes_Atomically()
    {
        var (backend, daemon, dir) = await SetupAsync();
        var payload = RandomNumberGenerator.GetBytes(200 * 1024);
        daemon.RestoreEchoBytes = payload;

        var manager = new BackupManager(dir, backend);
        var path = await manager.BackupFromDeviceAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);

        Assert.Equal("BACKUP_STREAM", daemon.LastCommand);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".part"));
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(await File.ReadAllBytesAsync(path)));
        // meta file written with device + timestamp info, not "{}".
        var meta = await File.ReadAllTextAsync(path + ".meta.json");
        Assert.Contains("DEV1", meta);
        Assert.Contains("darklor-v1", meta);
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task RestoreToDevice_StreamsArchiveBytes()
    {
        var (backend, daemon, dir) = await SetupAsync();
        var payload = RandomNumberGenerator.GetBytes(64 * 1024);
        var archive = Path.Combine(dir, "test.tar.zst");
        await File.WriteAllBytesAsync(archive, payload);

        var manager = new BackupManager(dir, backend);
        await manager.RestoreToDeviceAsync("DEV1", archive, CancellationToken.None);

        Assert.Equal("RESTORE_STREAM", daemon.LastCommand);
        Assert.Equal(payload, daemon.LastRequestStream);
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task BackupFromDevice_CleansUpPart_OnDaemonError()
    {
        var (backend, daemon, dir) = await SetupAsync();
        daemon.FailNextCommandWith = "ERR_IO";
        var manager = new BackupManager(dir, backend);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            manager.BackupFromDeviceAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        await daemon.DisposeAsync();
    }

    private sealed class FakeTransport : IAdbTransport
    {
        private readonly int _port;
        public FakeTransport(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
    }
}
