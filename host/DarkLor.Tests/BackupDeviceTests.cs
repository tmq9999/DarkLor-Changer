using System.Security.Cryptography;
using DarkLor.Core.Adb;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

// BackupManager device integration & Stabilization T1 fail-closed tests:
// verifies atomic verified backup/restore AND rejection of BACKUP_UNAVAILABLE,
// RESTORE_UNAVAILABLE, 0-byte OK, truncated stream, missing integrity proof,
// flag-only restore, existing archive preservation, and zero leftover temp files.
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
    public async Task BackupFromDevice_WritesExactStreamBytes_Atomically_WhenVerified()
    {
        var (backend, daemon, dir) = await SetupAsync();
        var payload = RandomNumberGenerator.GetBytes(200 * 1024);
        daemon.RestoreEchoBytes = payload;

        var manager = new BackupManager(dir, backend);
        var path = await manager.BackupFromDeviceAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);

        Assert.Equal("BACKUP_STREAM", daemon.LastCommand);
        Assert.True(File.Exists(path));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(SHA256.HashData(payload), SHA256.HashData(await File.ReadAllBytesAsync(path)));
        var meta = await File.ReadAllTextAsync(path + ".meta.json");
        Assert.Contains("DEV1", meta);
        Assert.Contains("darklor-v1", meta);
        Assert.Contains(Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(), meta);
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task RestoreToDevice_StreamsArchiveBytes_WhenVerified()
    {
        var (backend, daemon, dir) = await SetupAsync();
        var payload = RandomNumberGenerator.GetBytes(64 * 1024);
        var archive = Path.Combine(dir, "test.tar.zst");
        await File.WriteAllBytesAsync(archive, payload);

        var manager = new BackupManager(dir, backend);
        var outcome = await manager.RestoreToDeviceOutcomeAsync("DEV1", archive, CancellationToken.None);

        Assert.Equal(OperationOutcome.Verified, outcome.Outcome);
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

    [Fact]
    public async Task BackupFromDevice_RejectsBackupUnavailable_PreservingExistingArchive()
    {
        var (backend, daemon, dir) = await SetupAsync();
        daemon.BackupUnavailable = true;
        var existingPath = Path.Combine(dir, "full.tar.zst");
        var originalBytes = RandomNumberGenerator.GetBytes(4096);
        var originalHash = SHA256.HashData(originalBytes);
        await File.WriteAllBytesAsync(existingPath, originalBytes);

        var manager = new BackupManager(dir, backend);
        var result = await manager.BackupFromDeviceOutcomeAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);

        Assert.Equal(OperationOutcome.Failed, result.Outcome);
        Assert.Equal("BACKUP_UNAVAILABLE", result.ErrorCode);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(existingPath)));
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task BackupFromDevice_RejectsLegacyOkWithZeroBytes_PreservingExistingArchive()
    {
        var (backend, daemon, dir) = await SetupAsync();
        daemon.BackupLegacyZeroBytesOk = true;
        var existingPath = Path.Combine(dir, "full.tar.zst");
        var originalBytes = RandomNumberGenerator.GetBytes(8192);
        var originalHash = SHA256.HashData(originalBytes);
        await File.WriteAllBytesAsync(existingPath, originalBytes);

        var manager = new BackupManager(dir, backend);
        var result = await manager.BackupFromDeviceOutcomeAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);

        Assert.Equal(OperationOutcome.Failed, result.Outcome);
        Assert.Equal("BACKUP_EMPTY_STREAM", result.ErrorCode);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(existingPath)));
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task BackupFromDevice_RejectsTruncatedStream_PreservingExistingArchive_AndNoTempFiles()
    {
        var (backend, daemon, dir) = await SetupAsync();
        daemon.RestoreEchoBytes = RandomNumberGenerator.GetBytes(64 * 1024);
        daemon.BackupTruncateAfterBytes = 10 * 1024;
        var existingPath = Path.Combine(dir, "full.tar.zst");
        var originalBytes = RandomNumberGenerator.GetBytes(4096);
        var originalHash = SHA256.HashData(originalBytes);
        await File.WriteAllBytesAsync(existingPath, originalBytes);

        var manager = new BackupManager(dir, backend);
        var result = await manager.BackupFromDeviceOutcomeAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);

        Assert.Equal(OperationOutcome.Failed, result.Outcome);
        Assert.Equal("BACKUP_TRUNCATED_STREAM", result.ErrorCode);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(existingPath)));
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task BackupFromDevice_RejectsMissingIntegrityProof_AndCorruptSha256_PreservingExistingArchive()
    {
        var (backend, daemon, dir) = await SetupAsync();
        daemon.RestoreEchoBytes = RandomNumberGenerator.GetBytes(16 * 1024);
        var existingPath = Path.Combine(dir, "full.tar.zst");
        var originalBytes = RandomNumberGenerator.GetBytes(2048);
        var originalHash = SHA256.HashData(originalBytes);
        await File.WriteAllBytesAsync(existingPath, originalBytes);

        var manager = new BackupManager(dir, backend);

        daemon.BackupOmitIntegrityProof = true;
        var missingProof = await manager.BackupFromDeviceOutcomeAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);
        Assert.Equal(OperationOutcome.Unverified, missingProof.Outcome);
        Assert.Equal("BACKUP_MISSING_INTEGRITY_PROOF", missingProof.ErrorCode);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(existingPath)));

        daemon.BackupOmitIntegrityProof = false;
        daemon.BackupCorruptSha256 = true;
        var badSha = await manager.BackupFromDeviceOutcomeAsync("DEV1", new DeviceBackupRequest("full"), CancellationToken.None);
        Assert.Equal(OperationOutcome.Failed, badSha.Outcome);
        Assert.Equal("BACKUP_INTEGRITY_MISMATCH", badSha.ErrorCode);
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(existingPath)));

        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task RestoreToDevice_RejectsRestoreUnavailable_AndLegacyFlagOnlyWithoutProof()
    {
        var (backend, daemon, dir) = await SetupAsync();
        var archive = Path.Combine(dir, "good.tar.zst");
        await File.WriteAllBytesAsync(archive, RandomNumberGenerator.GetBytes(4096));
        var manager = new BackupManager(dir, backend);

        daemon.RestoreUnavailable = true;
        var unavailable = await manager.RestoreToDeviceOutcomeAsync("DEV1", archive, CancellationToken.None);
        Assert.Equal(OperationOutcome.Failed, unavailable.Outcome);
        Assert.Equal("RESTORE_UNAVAILABLE", unavailable.ErrorCode);

        daemon.RestoreUnavailable = false;
        daemon.RestoreLegacyFlagOnly = true;
        var flagOnly = await manager.RestoreToDeviceOutcomeAsync("DEV1", archive, CancellationToken.None);
        Assert.Equal(OperationOutcome.Unverified, flagOnly.Outcome);
        Assert.Equal("RESTORE_UNVERIFIED", flagOnly.ErrorCode);

        daemon.RestoreLegacyFlagOnly = false;
        daemon.RestoreCorruptSha256 = true;
        var corruptProof = await manager.RestoreToDeviceOutcomeAsync("DEV1", archive, CancellationToken.None);
        Assert.Equal(OperationOutcome.Unverified, corruptProof.Outcome);
        Assert.Equal("RESTORE_UNVERIFIED", corruptProof.ErrorCode);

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
