namespace DarkLor.Core.Adb;

public interface IAdbTransport
{
    Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct);
    Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct);
    Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct);
}
