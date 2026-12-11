namespace DarkLor.Core.Backup;

public sealed class BackupManager
{
    private readonly string _rootDir;
    public BackupManager(string rootDir) => _rootDir = rootDir;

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
            await File.WriteAllTextAsync(Path.Combine(_rootDir, opts.Name + ".meta.json"), "{}", ct);
        }
        catch
        {
            if (File.Exists(part)) File.Delete(part);
            if (File.Exists(final)) File.Delete(final);
            throw;
        }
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
