using System.Diagnostics;

namespace DarkLor.Core.Adb;

public sealed record AdbCommandResult(int ExitCode, string StdOut, string StdErr);

public sealed class AdbProcessTransport : IAdbTransport
{
    private const string BootIdCommand = "shell cat /proc/sys/kernel/random/boot_id";
    private const string BootCompletedCommand = "shell getprop sys.boot_completed";
    private const string DarklordServiceCommand = "shell getprop init.svc.darklord";

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan DefaultDisconnectGrace = TimeSpan.FromSeconds(5);

    private readonly string _adbPath;
    private readonly Func<string, string, CancellationToken, Task<AdbCommandResult>> _commandRunner;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _probeTimeout;
    private readonly TimeSpan _disconnectGrace;

    public AdbProcessTransport(string? adbPath = null)
        : this(adbPath, commandRunner: null, pollInterval: null, probeTimeout: null, disconnectGrace: null)
    {
    }

    public AdbProcessTransport(
        string? adbPath,
        Func<string, string, CancellationToken, Task<AdbCommandResult>>? commandRunner,
        TimeSpan? pollInterval = null,
        TimeSpan? probeTimeout = null,
        TimeSpan? disconnectGrace = null)
    {
        _adbPath = adbPath ?? ResolveAdbPath();
        _commandRunner = commandRunner ?? ExecuteAdbProcessAsync;
        _pollInterval = pollInterval ?? DefaultPollInterval;
        _probeTimeout = probeTimeout ?? DefaultProbeTimeout;
        _disconnectGrace = disconnectGrace ?? DefaultDisconnectGrace;
    }

    public static string BuildArguments(string hwSerial, string args)
        => string.IsNullOrWhiteSpace(hwSerial) ? args : $"-s {hwSerial} {args}";

    // Published layout puts Assets\ next to the exe; dev runs from the repo use host\Assets.
    private static string ResolveAdbPath()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "Assets", "adb.exe");
        if (File.Exists(candidate)) return candidate;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var repoLayout = Path.Combine(dir.FullName, "host", "Assets", "adb.exe");
            if (File.Exists(repoLayout)) return repoLayout;
            dir = dir.Parent;
        }
        return "adb.exe"; // rely on PATH
    }

    public async Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct)
    {
        var output = await RunAdbAsync(hwSerial, $"forward tcp:0 {remoteSpec}", ct);
        return int.Parse(output.Trim());
    }

    public async Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct)
        => await RunAdbAsync(hwSerial, $"forward --remove tcp:{localPort}", ct);

    // Waits until the device is in ADB "device" state with sys.boot_completed == "1"
    // and init.svc.darklord == "running", tolerating transient non-zero adb exits
    // (device not found, offline, unauthorized, transport drop) until timeout.
    public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct)
        => WaitForReadyCoreAsync(hwSerial, requireRebootTransition: false, previousBootId: null, timeout, ct);

    // Post-reboot wait: prevents premature return from the shutting-down OS by requiring
    // a proven boot_id change (when previousBootId is known) or observing disconnect/boot_id
    // change within the disconnect grace window (when previousBootId is unavailable), then
    // waits for get-state == "device", sys.boot_completed == "1", and init.svc.darklord == "running".
    public Task<string> WaitForRebootAsync(string hwSerial, string? previousBootId, TimeSpan timeout, CancellationToken ct)
        => WaitForReadyCoreAsync(
            hwSerial,
            requireRebootTransition: true,
            previousBootId: string.IsNullOrWhiteSpace(previousBootId) ? null : previousBootId.Trim(),
            timeout,
            ct);

    private async Task<string> WaitForReadyCoreAsync(
        string hwSerial,
        bool requireRebootTransition,
        string? previousBootId,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var sawTransition = !requireRebootTransition;
        string? baselineBootId = previousBootId;
        var effectiveGrace = timeout > TimeSpan.Zero
            ? TimeSpan.FromTicks(Math.Min(_disconnectGrace.Ticks, Math.Max(1L, timeout.Ticks / 2)))
            : TimeSpan.Zero;

        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();

            var state = await TryProbeAsync(hwSerial, "get-state", Remaining(sw, timeout), ct);
            if (!string.Equals(state, "device", StringComparison.Ordinal))
            {
                if (previousBootId == null) sawTransition = true;
                if (!await DelayPollAsync(sw, timeout, ct)) break;
                continue;
            }

            if (requireRebootTransition && !sawTransition)
            {
                var currentBootId = await TryProbeAsync(hwSerial, BootIdCommand, Remaining(sw, timeout), ct);
                if (string.IsNullOrWhiteSpace(currentBootId))
                {
                    if (previousBootId == null) sawTransition = true;
                    if (!await DelayPollAsync(sw, timeout, ct)) break;
                    continue;
                }

                if (previousBootId != null)
                {
                    if (string.Equals(currentBootId, previousBootId, StringComparison.Ordinal))
                    {
                        // Still talking to the shutting-down pre-reboot OS; keep waiting for a new kernel boot_id.
                        if (!await DelayPollAsync(sw, timeout, ct)) break;
                        continue;
                    }
                    sawTransition = true;
                }
                else
                {
                    baselineBootId ??= currentBootId;
                    if (!string.Equals(currentBootId, baselineBootId, StringComparison.Ordinal))
                    {
                        sawTransition = true;
                    }
                    else
                    {
                        var bootCompletedCheck = await TryProbeAsync(hwSerial, BootCompletedCommand, Remaining(sw, timeout), ct);
                        if (!string.Equals(bootCompletedCheck, "1", StringComparison.Ordinal))
                        {
                            sawTransition = true;
                            if (!await DelayPollAsync(sw, timeout, ct)) break;
                            continue;
                        }
                        if (sw.Elapsed < effectiveGrace)
                        {
                            // Within grace window without pre-reboot boot_id: keep watching for USB drop.
                            if (!await DelayPollAsync(sw, timeout, ct)) break;
                            continue;
                        }
                        // Grace window elapsed cleanly with device booted and online (caller attached post-reboot).
                        sawTransition = true;
                    }
                }
            }

            var bootCompleted = await TryProbeAsync(hwSerial, BootCompletedCommand, Remaining(sw, timeout), ct);
            if (!string.Equals(bootCompleted, "1", StringComparison.Ordinal))
            {
                if (bootCompleted == null && previousBootId == null) sawTransition = true;
                if (!await DelayPollAsync(sw, timeout, ct)) break;
                continue;
            }

            var darklordState = await TryProbeAsync(hwSerial, DarklordServiceCommand, Remaining(sw, timeout), ct);
            if (!string.Equals(darklordState, "running", StringComparison.Ordinal))
            {
                if (darklordState == null && previousBootId == null) sawTransition = true;
                if (!await DelayPollAsync(sw, timeout, ct)) break;
                continue;
            }

            return "device";
        }

        return "offline";
    }

    private static TimeSpan Remaining(Stopwatch sw, TimeSpan timeout)
    {
        var rem = timeout - sw.Elapsed;
        return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
    }

    private async Task<bool> DelayPollAsync(Stopwatch sw, TimeSpan timeout, CancellationToken ct)
    {
        var rem = Remaining(sw, timeout);
        if (rem <= TimeSpan.Zero) return false;
        var delay = rem < _pollInterval ? rem : _pollInterval;
        await Task.Delay(delay, ct);
        return sw.Elapsed < timeout;
    }

    private async Task<string?> TryProbeAsync(string hwSerial, string args, TimeSpan remaining, CancellationToken ct)
    {
        if (remaining <= TimeSpan.Zero) return null;
        var cap = remaining < _probeTimeout ? remaining : _probeTimeout;
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probeCts.CancelAfter(cap);
        try
        {
            var res = await _commandRunner(hwSerial, args, probeCts.Token);
            return res.ExitCode == 0 ? res.StdOut.Trim() : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Single adb probe timed out (e.g. stalled USB endpoint mid-reboot) — treat as transient.
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private async Task<string> RunAdbAsync(string hwSerial, string args, CancellationToken ct)
    {
        var res = await _commandRunner(hwSerial, args, ct);
        if (res.ExitCode != 0) throw new InvalidOperationException($"adb failed: {res.StdErr}");
        return res.StdOut;
    }

    private async Task<AdbCommandResult> ExecuteAdbProcessAsync(string hwSerial, string args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _adbPath,
            Arguments = BuildArguments(hwSerial, args),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start adb process '{_adbPath}'");
        try
        {
            var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = p.StandardError.ReadToEndAsync(ct);
            await Task.WhenAll(stdoutTask, stderrTask);
            await p.WaitForExitAsync(ct);
            return new AdbCommandResult(p.ExitCode, stdoutTask.Result, stderrTask.Result);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!p.HasExited) p.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup of stalled child adb process.
            }
            throw;
        }
    }

    public Task<string> ShellAsync(string hwSerial, string command, CancellationToken ct)
        => RunAdbAsync(hwSerial, $"shell {command}", ct);

    public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
        => RunAdbAsync(hwSerial, args, ct);
}
