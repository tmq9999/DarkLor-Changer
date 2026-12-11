using System.Security.Cryptography;
using DarkLor.Core.Adb;

namespace DarkLor.Scrcpy;

public sealed class ScrcpyServerDeployer
{
    public const string ServerVersion = "3.1";
    public const string RemotePath = "/data/local/tmp/scrcpy-server.jar";

    private readonly IAdbTransport _transport;
    private readonly string _localJarPath;
    private string? _localSha1Cache;

    public string LocalSha1
    {
        get
        {
            if (_localSha1Cache == null && File.Exists(_localJarPath))
            {
                using var fs = File.OpenRead(_localJarPath);
                _localSha1Cache = Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
            }
            return _localSha1Cache ?? string.Empty;
        }
    }

    public static string ResolveDefaultJarPath()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (var c in new[]
        {
            Path.Combine(baseDir, "Assets", "scrcpy-server.jar"),
            Path.Combine(baseDir, "scrcpy-server.jar"),
        })
        {
            if (File.Exists(c)) return c;
        }
        return Path.Combine(baseDir, "Assets", "scrcpy-server.jar");
    }

    public ScrcpyServerDeployer(IAdbTransport transport, string? localJarPath = null)
    {
        _transport = transport;
        _localJarPath = !string.IsNullOrWhiteSpace(localJarPath) && File.Exists(localJarPath)
            ? localJarPath
            : ResolveDefaultJarPath();
    }

    public async Task EnsureDeployedAsync(string serial, CancellationToken ct)
    {
        if (!File.Exists(_localJarPath))
            throw new FileNotFoundException($"scrcpy-server.jar not found at {_localJarPath}.");

        var state = (await _transport.WaitForDeviceAsync(serial, TimeSpan.FromSeconds(5), ct)).Trim();
        if (state != "device")
            throw new IOException("The selected Android device is offline or has not authorized ADB.");

        string remoteSha = await GetRemoteSha1Async(serial, ct);
        if (!string.Equals(remoteSha, LocalSha1, StringComparison.OrdinalIgnoreCase))
        {
            await _transport.RunAsync(serial, $"push \"{_localJarPath}\" \"{RemotePath}\"", ct);
            string after = await GetRemoteSha1Async(serial, ct);
            if (!string.Equals(after, LocalSha1, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The screen viewer server on the device did not match the bundled file.");
        }
    }

    private async Task<string> GetRemoteSha1Async(string serial, CancellationToken ct)
    {
        string output = (await _transport.ShellAsync(serial, $"if [ -f {RemotePath} ]; then sha1sum {RemotePath}; fi", ct)).Trim();
        if (output.Length == 0) return string.Empty;
        string hash = output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];
        if (hash.Length != 40 || !hash.All(Uri.IsHexDigit))
            throw new IOException("Unexpected checksum from the device.");
        return hash;
    }

    public (ScrcpyServerHandle handle, string cmd) StartServer(string adbPath, string serial, uint scid, ScrcpyServerOptions? opts, Action<string>? onLine)
    {
        opts ??= new ScrcpyServerOptions();
        var args = new List<string>
        {
            $"CLASSPATH={RemotePath}",
            "app_process",
            "/",
            "com.genymobile.scrcpy.Server",
            ServerVersion,
            $"scid={scid:x8}",
            $"log_level={opts.LogLevel}",
            $"tunnel_forward={(opts.TunnelForward ? "true" : "false")}",
        };
        if (!opts.Audio) args.Add("audio=false");
        if (!opts.Control) args.Add("control=false");
        if (opts.MaxSize > 0) args.Add($"max_size={opts.MaxSize}");
        if (opts.MaxFps > 0) args.Add($"max_fps={opts.MaxFps}");
        if (opts.VideoBitRate > 0) args.Add($"video_bit_rate={opts.VideoBitRate}");
        if (!opts.PowerOn) args.Add("power_on=false");
        if (opts.StayAwake) args.Add("stay_awake=true");
        if (!opts.ClipboardAutosync) args.Add("clipboard_autosync=false");

        string cmd = string.Join(" ", args);
        var handle = new ScrcpyServerHandle(adbPath, serial, cmd, onLine);
        return (handle, cmd);
    }
}
