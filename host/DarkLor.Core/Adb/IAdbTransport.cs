namespace DarkLor.Core.Adb;

public interface IAdbTransport
{
    Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct);
    Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct);
    Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct);
    Task<string> WaitForRebootAsync(string hwSerial, string? previousBootId, TimeSpan timeout, CancellationToken ct)
        => WaitForDeviceAsync(hwSerial, timeout, ct);
    Task<string> ShellAsync(string hwSerial, string command, CancellationToken ct)
        => throw new NotSupportedException("Shell is not supported by this transport.");
    Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
        => throw new NotSupportedException("Raw adb invocation is not supported by this transport.");
}
