using System.Security.Cryptography;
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

    // Local-stream backup: atomic .part -> .tar.zst move.
    // Never overwrites or deletes a pre-existing archive on failure.
    public async Task BackupAsync(string hwSerial, BackupOptions opts, CancellationToken ct)
    {
        Directory.CreateDirectory(_rootDir);
        var part = Path.Combine(_rootDir, $"{opts.Name}.{Guid.NewGuid():N}.tar.zst.part");
        var final = Path.Combine(_rootDir, opts.Name + ".tar.zst");
        var moved = false;
        try
        {
            string sha256Hex;
            long written = 0;
            using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            await using (var output = File.Create(part))
            {
                var buf = new byte[64 * 1024];
                int n;
                while ((n = await opts.Source.ReadAsync(buf, ct)) > 0)
                {
                    hasher.AppendData(buf, 0, n);
                    await output.WriteAsync(buf.AsMemory(0, n), ct);
                    written += n;
                }
                sha256Hex = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
            }
            if (written <= 0)
                throw new InvalidDataException("BACKUP_EMPTY_STREAM");

            File.Move(part, final, overwrite: true);
            moved = true;
            await WriteMetaAsync(hwSerial, opts.Name, final, sha256Hex, ct);
        }
        finally
        {
            if (!moved && File.Exists(part))
            {
                try { File.Delete(part); } catch { }
            }
        }
    }

    // Fail-closed device backup returning explicit OperationOutcome:
    // rejects BACKUP_UNAVAILABLE, 0-byte streams, truncated streams, and missing/mismatched
    // integrity proof. Never overwrites existing archives or leaves .part files on failure.
    public async Task<OperationResult> BackupFromDeviceOutcomeAsync(string hwSerial, DeviceBackupRequest request, CancellationToken ct)
    {
        if (_backend == null)
            return OperationResult.Failed("DEVICE_BACKEND_UNAVAILABLE", "DEVICE_BACKEND_UNAVAILABLE");

        Directory.CreateDirectory(_rootDir);
        var name = request.Name ?? $"{hwSerial}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        if (string.IsNullOrWhiteSpace(name) || name.Contains("..", StringComparison.Ordinal) ||
            name.Contains('/') || name.Contains('\\') || Path.GetFileName(name) != name)
        {
            return OperationResult.Failed("INVALID_BACKUP_NAME", "Backup name must be a plain file stem without path separators");
        }
        var part = Path.Combine(_rootDir, $"{name}.{Guid.NewGuid():N}.tar.zst.part");
        var final = Path.Combine(_rootDir, name + ".tar.zst");
        var moved = false;

        try
        {
            return await _backend.ExecuteOutcomeAsync(hwSerial, "backup", async (client, ct2) =>
            {
                BackupStreamProof proof;
                try
                {
                    await using var output = File.Create(part);
                    proof = await client.BackupStreamAsync(new BackupRequest { Packages = request.Packages }, output, ct2);
                }
                catch (InvalidDataException ex) when (ex.Message == "BACKUP_MISSING_INTEGRITY_PROOF")
                {
                    return OperationResult.Unverified("BACKUP_MISSING_INTEGRITY_PROOF", "Daemon returned backup stream without integrity proof");
                }
                catch (EndOfStreamException)
                {
                    return OperationResult.Failed("BACKUP_TRUNCATED_STREAM", "Backup stream truncated before declared length");
                }

                var fi = new FileInfo(part);
                if (!fi.Exists || fi.Length <= 0 || fi.Length != proof.BytesWritten)
                {
                    return OperationResult.Failed("BACKUP_TRUNCATED_STREAM", "Backup temp file size did not match verified stream bytes");
                }

                File.Move(part, final, overwrite: true);
                moved = true;
                await WriteMetaAsync(hwSerial, name, final, proof.Sha256Hex, ct2);

                return OperationResult.Verified(final, new Dictionary<string, string>
                {
                    ["path"] = final,
                    ["file"] = Path.GetFileName(final),
                    ["bytes"] = proof.BytesWritten.ToString(),
                    ["sha256"] = proof.Sha256Hex,
                    ["format"] = proof.Format,
                });
            }, ct);
        }
        finally
        {
            if (!moved && File.Exists(part))
            {
                try { File.Delete(part); } catch { }
            }
        }
    }

    // Pull BACKUP_STREAM bytes from the daemon into an atomic archive + manifest.
    // Throws on any failure or unverified backup (never silently saves unverified files).
    public async Task<string> BackupFromDeviceAsync(string hwSerial, DeviceBackupRequest request, CancellationToken ct)
    {
        var result = await BackupFromDeviceOutcomeAsync(hwSerial, request, ct);
        if (!result.IsVerified)
            throw new InvalidOperationException(result.ErrorCode ?? "BACKUP_FAILED");
        return result.Evidence != null && result.Evidence.TryGetValue("path", out var path)
            ? path
            : result.Message;
    }

    // Fail-closed device restore returning explicit OperationOutcome:
    // rejects RESTORE_UNAVAILABLE, empty/unsupported archives, and legacy flag-only
    // responses lacking integrity proof.
    public async Task<OperationResult> RestoreToDeviceOutcomeAsync(string hwSerial, string archivePath, CancellationToken ct)
    {
        if (_backend == null)
            return OperationResult.Failed("DEVICE_BACKEND_UNAVAILABLE", "DEVICE_BACKEND_UNAVAILABLE");
        if (IsLegacyMiChangerFolder(archivePath))
            return OperationResult.Failed("UNSUPPORTED_BACKUP_FORMAT", "UNSUPPORTED_BACKUP_FORMAT");
        if (!File.Exists(archivePath))
            return OperationResult.Failed("FILE_NOT_FOUND", "FILE_NOT_FOUND");
        if (new FileInfo(archivePath).Length <= 0)
            return OperationResult.Failed("RESTORE_EMPTY_ARCHIVE", "RESTORE_EMPTY_ARCHIVE");

        return await _backend.ExecuteOutcomeAsync(hwSerial, "restore", async (client, ct2) =>
        {
            try
            {
                await using var input = File.OpenRead(archivePath);
                var proof = await client.RestoreStreamAsync(input, ct2);
                return OperationResult.Verified("VERIFIED", new Dictionary<string, string>
                {
                    ["bytes"] = proof.BytesSent.ToString(),
                    ["sha256"] = proof.Sha256Hex,
                });
            }
            catch (InvalidDataException ex) when (ex.Message == "RESTORE_UNVERIFIED")
            {
                return OperationResult.Unverified("RESTORE_UNVERIFIED", "Daemon acknowledged restore without integrity proof");
            }
        }, ct);
    }

    // Push an archive to the daemon over RESTORE_STREAM.
    public async Task RestoreToDeviceAsync(string hwSerial, string archivePath, CancellationToken ct)
    {
        if (IsLegacyMiChangerFolder(archivePath))
            throw new InvalidDataException("UNSUPPORTED_BACKUP_FORMAT");
        var result = await RestoreToDeviceOutcomeAsync(hwSerial, archivePath, ct);
        if (!result.IsVerified)
            throw new InvalidOperationException(result.ErrorCode ?? "RESTORE_FAILED");
    }

    private static bool IsLegacyMiChangerFolder(string path)
        => Directory.Exists(path) &&
           File.Exists(Path.Combine(path, "mi_info.json")) &&
           !File.Exists(Path.Combine(path, "MANIFEST.json"));

    private async Task WriteMetaAsync(string hwSerial, string name, string archivePath, string sha256Hex, CancellationToken ct)
    {
        var meta = new
        {
            format = "darklor-v1",
            device = hwSerial,
            name,
            created_utc = DateTime.UtcNow.ToString("O"),
            bytes = new FileInfo(archivePath).Length,
            sha256 = sha256Hex,
        };
        var metaFinal = Path.Combine(_rootDir, name + ".tar.zst.meta.json");
        var metaPart = Path.Combine(_rootDir, $"{name}.{Guid.NewGuid():N}.meta.json.part");
        try
        {
            await File.WriteAllTextAsync(metaPart, JsonSerializer.Serialize(meta), ct);
            File.Move(metaPart, metaFinal, overwrite: true);
        }
        finally
        {
            if (File.Exists(metaPart))
            {
                try { File.Delete(metaPart); } catch { }
            }
        }
    }

    public Task RestoreAsync(string hwSerial, string backupPath, CancellationToken ct)
    {
        if (IsLegacyMiChangerFolder(backupPath))
        {
            throw new InvalidDataException("UNSUPPORTED_BACKUP_FORMAT");
        }
        return Task.CompletedTask;
    }
}

public sealed record BackupOptions(string Name, Stream Source);

public sealed record DeviceBackupRequest(string? Name, IReadOnlyList<string>? Packages = null);
