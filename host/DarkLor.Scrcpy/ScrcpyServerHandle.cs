using System.Diagnostics;

namespace DarkLor.Scrcpy;

// Runs the scrcpy server on-device as a background adb shell process.
public sealed class ScrcpyServerHandle : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _shellTask;
    private Process? _proc;
    private bool _disposed;

    public bool IsAlive => !_shellTask.IsCompleted;
    public string Command { get; }

    public ScrcpyServerHandle(string adbPath, string serial, string command, Action<string>? onLine)
    {
        Command = command;
        _shellTask = Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = adbPath,
                    Arguments = $"-s {serial} shell {command}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                _proc = Process.Start(psi);
                if (_proc != null)
                {
                    void Line(object? s, DataReceivedEventArgs e)
                    {
                        if (e.Data != null) onLine?.Invoke(e.Data);
                    }
                    _proc.OutputDataReceived += Line;
                    _proc.ErrorDataReceived += Line;
                    _proc.BeginOutputReadLine();
                    _proc.BeginErrorReadLine();
                    _proc.WaitForExit();
                }
            }
            catch { }
        }, _cts.Token);
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
        try { _proc?.Dispose(); } catch { }
        return ValueTask.CompletedTask;
    }
}
