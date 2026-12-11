using System.IO.Compression;
using DarkLor.Core.Adb;

namespace DarkLor.Core.Automation;

public sealed class AppInstallerService
{
    private readonly IAdbTransport _transport;
    public AppInstallerService(IAdbTransport transport) => _transport = transport;

    public async Task<bool> InstallAsync(string hwSerial, string apkOrXapkPath, CancellationToken ct)
    {
        var ext = Path.GetExtension(apkOrXapkPath).ToLowerInvariant();
        if (ext == ".apk")
        {
            var result = await _transport.RunAsync(hwSerial, $"install -r \"{apkOrXapkPath}\"", ct);
            return result.Contains("Success", StringComparison.OrdinalIgnoreCase) || !result.Contains("Failure", StringComparison.OrdinalIgnoreCase);
        }

        // Split archive (.xapk / .apkm / .apks): extract, base.apk first, install-multiple.
        var extractDir = Path.Combine(Path.GetTempPath(), "darklor_xapk_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(extractDir);
            ZipFile.ExtractToDirectory(apkOrXapkPath, extractDir);
            var apks = Directory.GetFiles(extractDir, "*.apk", SearchOption.AllDirectories)
                .OrderBy(f => Path.GetFileName(f).Equals("base.apk", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ToArray();
            if (apks.Length == 0) throw new InvalidOperationException($"No APK entries in {apkOrXapkPath}");
            var args = string.Join(" ", apks.Select(f => $"\"{f}\""));
            var result2 = await _transport.RunAsync(hwSerial, $"install-multiple -r {args}", ct);
            return result2.Contains("Success", StringComparison.OrdinalIgnoreCase) || !result2.Contains("Failure", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(extractDir, true); } catch { }
        }
    }
}
