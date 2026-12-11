using System.Diagnostics;

namespace DarkLor.Core.Adb;

public sealed class AdbProcessTransport : IAdbTransport
{
    private readonly string _adbPath;
    public AdbProcessTransport(string adbPath = "host/Assets/adb.exe") => _adbPath = adbPath;

    public async Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct)
    {
        var output = await RunAdbAsync(hwSerial, $"forward tcp:0 {remoteSpec}", ct);
        return int.Parse(output.Trim());
    }

    public async Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct)
        => await RunAdbAsync(hwSerial, $"forward --remove tcp:{localPort}", ct);

    public async Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < timeout)
        {
            var state = (await RunAdbAsync(hwSerial, "get-state", ct)).Trim();
            if (state == "device") return state;
            await Task.Delay(100, ct);
        }
        return "offline";
    }

    private async Task<string> RunAdbAsync(string hwSerial, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _adbPath,
            Arguments = $"-s {hwSerial} {args}",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = await p.StandardOutput.ReadToEndAsync(ct);
        var stderr = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0) throw new InvalidOperationException($"adb failed: {stderr}");
        return stdout;
    }

    public Task<string> ShellAsync(string hwSerial, string command, CancellationToken ct)
        => RunAdbAsync(hwSerial, $"shell {command}", ct);

    public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
        => RunAdbAsync(hwSerial, args, ct);
}
