using System.Collections.Concurrent;

namespace DarkLor.Core.Devices;

public sealed class DeviceJobCoordinator
{
    private readonly ConcurrentDictionary<string, byte> _activeWrites = new(StringComparer.Ordinal);

    public async Task<JobResult> TryRunWriteAsync(string hwSerial, string opName, Func<CancellationToken, Task> work, CancellationToken ct)
    {
        if (!_activeWrites.TryAdd(hwSerial, 1))
        {
            return new JobResult(false, "DEVICE_BUSY", $"Device {hwSerial} is busy with another write operation", OperationOutcome.Failed);
        }
        try
        {
            await work(ct);
            return new JobResult(true, null, "OK", OperationOutcome.Accepted);
        }
        finally
        {
            _activeWrites.TryRemove(hwSerial, out _);
        }
    }

    public async Task<OperationResult> TryRunWriteAsync(string hwSerial, string opName, Func<CancellationToken, Task<OperationResult>> work, CancellationToken ct)
    {
        if (!_activeWrites.TryAdd(hwSerial, 1))
        {
            return OperationResult.Failed("DEVICE_BUSY", $"Device {hwSerial} is busy with another write operation");
        }
        try
        {
            return await work(ct);
        }
        finally
        {
            _activeWrites.TryRemove(hwSerial, out _);
        }
    }
}

public sealed record JobResult(bool Accepted, string? ErrorCode, string Message, OperationOutcome Outcome = OperationOutcome.Accepted)
{
    public JobResult(bool accepted, string? errorCode, string message)
        : this(accepted, errorCode, message, accepted ? OperationOutcome.Accepted : OperationOutcome.Failed) { }
}
