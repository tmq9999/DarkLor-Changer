using System.Text.Json;
using DarkLor.Core.Devices;
using DarkLor.Core.Rpc;

namespace DarkLor.Core.Backup;

public sealed class BackupManager
{
    private readonly string _rootDir;
    private readonly DeviceBackend? _backend;
    public string RootDir => _rootDir;
    public BackupManager(string rootDir, DeviceBackend? backend = null)
    {
        _rootDir = rootDir;
        _backend = backend;
    }

    // Local-stream backup (existing behavior): atomic .part -> .tar.zst move.
    public async Task BackupAsync(string hwSerial, BackupOptions opts, CancellationToken ct)
    {
        var part = Path.Combine(_rootDir, opts.Name + ".tar.zst.part");
        var final = Path.Combine(_rootDir, opts.Name + ".tar.zst");
        try
        {
            await using (var output = File.Create(part))
            {
                await opts.Source.CopyToAsync(output, ct);
            }
            File.Move(part, final, overwrite: true);
            await WriteMetaAsync(hwSerial, opts.Name, final, ct);
        }
        catch
        {
            if (File.Exists(part)) File.Delete(part);
            if (File.Exists(final)) File.Delete(final);
            throw;
        }
    }

    // Pull BACKUP_STREAM bytes from the daemon into an atomic archive + manifest.
    public async Task<string> BackupFromDeviceAsync(string hwSerial, DeviceBackupRequest request, CancellationToken ct)
    {
        if (_backend == null) throw new InvalidOperationException("DEVICE_BACKEND_UNAVAILABLE");
        var name = request.Name ?? $"{hwSerial}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var part = Path.Combine(_rootDir, name + ".tar.zst.part");
        var final = Path.Combine(_rootDir, name + ".tar.zst");
        try
        {
            var result = await _backend.WriteAsync(hwSerial, "backup", async (client, ct2) =>
            {
                await using (var output = File.Create(part))
                {
                    await client.BackupStreamAsync(new BackupRequest { Packages = request.Packages }, output, ct2);
                }
            }, ct);
            if (!result.Accepted) throw new InvalidOperationException(result.ErrorCode ?? "BACKUP_FAILED");
            File.Move(part, final, overwrite: true);
            await WriteMetaAsync(hwSerial, name, final, ct);
            return final;
        }
        catch
        {
            if (File.Exists(part)) File.Delete(part);
            throw;
        }
    }

    // Push an archive to the daemon over RESTORE_STREAM.
    public async Task RestoreToDeviceAsync(string hwSerial, string archivePath, CancellationToken ct)
    {
        if (_backend == null) throw new InvalidOperationException("DEVICE_BACKEND_UNAVAILABLE");
        if (Directory.Exists(archivePath) && File.Exists(Path.Combine(archivePath, "mi_info.json")) && !File.Exists(Path.Combine(archivePath, "MANIFEST.json")))
            throw new InvalidDataException("UNSUPPORTED_BACKUP_FORMAT");
        var result = await _backend.WriteAsync(hwSerial, "restore", async (client, ct2) =>
        {
            await using var input = File.OpenRead(archivePath);
            await client.RestoreStreamAsync(input, ct2);
        }, ct);
        if (!result.Accepted) throw new InvalidOperationException(result.ErrorCode ?? "RESTORE_FAILED");
    }

    private async Task WriteMetaAsync(string hwSerial, string name, string archivePath, CancellationToken ct)
    {
        var meta = new
        {
            format = "darklor-v1",
            device = hwSerial,
            name,
            created_utc = DateTime.UtcNow.ToString("O"),
            bytes = new FileInfo(archivePath).Length,
        };
        await File.WriteAllTextAsync(Path.Combine(_rootDir, name + ".tar.zst.meta.json"), JsonSerializer.Serialize(meta), ct);
    }

    public Task RestoreAsync(string hwSerial, string backupPath, CancellationToken ct)
    {
        if (Directory.Exists(backupPath) && File.Exists(Path.Combine(backupPath, "mi_info.json")) && !File.Exists(Path.Combine(backupPath, "MANIFEST.json")))
        {
            throw new InvalidDataException("UNSUPPORTED_BACKUP_FORMAT");
        }
        return Task.CompletedTask;
    }
}

public sealed record BackupOptions(string Name, Stream Source);

public sealed record DeviceBackupRequest(string? Name, IReadOnlyList<string>? Packages = null);
