using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using DarkLor.Core.Adb;
using DarkLor.Scrcpy.Wire;

namespace DarkLor.Scrcpy;

public sealed class ScrcpyDeviceSession : IAsyncDisposable
{
    private static readonly ConcurrentDictionary<uint, byte> LiveScids = new();

    private readonly ScrcpyServerDeployer _deployer;
    private readonly IAdbTransport _transport;
    private readonly string _adbPath;
    private readonly ScrcpyServerOptions _options;
    private readonly StringBuilder _serverStderr = new();
    private readonly SemaphoreSlim _ctrlWriteLock = new(1, 1);

    private ScrcpyServerHandle? _serverHandle;
    private TcpClient? _tcp;
    private TcpClient? _ctrlTcp;
    private TcpListener? _listener;
    private string _abstractName = string.Empty;
    private VideoStreamReader? _reader;
    private int _localPort;
    private uint _scid;
    private bool _disposed;
    private CancellationTokenSource? _devMsgCts;

    public string Serial { get; }
    public string ServerStderr { get { lock (_serverStderr) return _serverStderr.ToString(); } }
    public string LaunchCommand { get; private set; } = string.Empty;
    public string DeviceName => _reader?.DeviceName ?? "Android";
    public int Width => _reader is { Width: > 0 } ? _reader.Width : 1080;
    public int Height => _reader is { Height: > 0 } ? _reader.Height : 2400;
    public bool ControlAvailable => _ctrlTcp is { Connected: true };
    public bool IsHealthy => !_disposed && _tcp is { Connected: true } && (_serverHandle == null || _serverHandle.IsAlive);
    public Action<string>? DeviceClipboardReceived { get; set; }

    public ScrcpyDeviceSession(IAdbTransport transport, string serial, ScrcpyServerOptions? options = null, string adbPath = "host/Assets/adb.exe", string? jarPath = null)
    {
        _transport = transport;
        Serial = serial;
        _options = options ?? new ScrcpyServerOptions();
        _adbPath = adbPath;
        _deployer = new ScrcpyServerDeployer(transport, jarPath);
    }

    private static uint AllocateUniqueScid()
    {
        while (true)
        {
            uint id = (uint)Random.Shared.Next(1, int.MaxValue);
            if (LiveScids.TryAdd(id, 1))
                return id;
        }
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        await _deployer.EnsureDeployedAsync(Serial, ct);
        _scid = AllocateUniqueScid();
        _abstractName = $"scrcpy_{_scid:x8}";

        if (!_options.TunnelForward)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(2);
                _localPort = ((IPEndPoint)_listener.LocalEndpoint).Port;

                await _transport.RunAsync(Serial, $"reverse localabstract:{_abstractName} tcp:{_localPort}", ct);
                var (revHandle, revCmd) = _deployer.StartServer(_adbPath, Serial, _scid, _options, line =>
                {
                    lock (_serverStderr) _serverStderr.AppendLine(line);
                });
                _serverHandle = revHandle;
                LaunchCommand = revCmd;

                using var acceptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                acceptCts.CancelAfter(6000);
                var videoClient = await _listener.AcceptTcpClientAsync(acceptCts.Token);
                videoClient.NoDelay = true;
                _tcp = videoClient;

                if (_options.Control)
                {
                    var ctrlClient = await _listener.AcceptTcpClientAsync(acceptCts.Token);
                    ctrlClient.NoDelay = true;
                    _ctrlTcp = ctrlClient;
                }

                var reader = new VideoStreamReader(videoClient.GetStream(), true, false);
                await reader.ReadStreamHeaderAsync(acceptCts.Token);
                _reader = reader;
            }
            catch
            {
                await CleanupPartialConnectAsync();
                throw;
            }
        }
        else
        {
            _localPort = await _transport.ForwardAsync(Serial, $"localabstract:{_abstractName}", ct);
            if (_localPort < 1)
                throw new InvalidOperationException("ADB could not allocate the viewer's local port.");

            var (handle, cmd) = _deployer.StartServer(_adbPath, Serial, _scid, _options, line =>
            {
                lock (_serverStderr) _serverStderr.AppendLine(line);
            });
            _serverHandle = handle;
            LaunchCommand = cmd;

            // FORWARD mode: server sends 1 dummy byte on video socket first, then waits for
            // the control socket BEFORE sending the device-name/codec header.
            byte[] dummyBuf = new byte[1];
            Exception? lastErr = null;
            for (int attempt = 0; attempt < 50 && !ct.IsCancellationRequested; attempt++)
            {
                await Task.Delay(100, ct);
                TcpClient? videoClient = null;
                try
                {
                    videoClient = new TcpClient { NoDelay = true };
                    await videoClient.ConnectAsync(IPAddress.Loopback, _localPort, ct);
                    using var dummyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    dummyCts.CancelAfter(800);
                    int n = await videoClient.GetStream().ReadAsync(dummyBuf, 0, 1, dummyCts.Token);
                    if (n == 1)
                    {
                        _tcp = videoClient;
                        break;
                    }
                    videoClient.Dispose();
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    try { videoClient?.Dispose(); } catch { }
                }
            }

            if (_tcp == null)
                throw new InvalidOperationException($"Failed to connect to scrcpy video stream: {lastErr?.Message} | stderr: {ServerStderr}");

            if (_options.Control)
            {
                var ctrlClient = new TcpClient { NoDelay = true };
                await ctrlClient.ConnectAsync(IPAddress.Loopback, _localPort, ct);
                _ctrlTcp = ctrlClient;
            }

            var reader = new VideoStreamReader(_tcp.GetStream(), true, false);
            using var hdrCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hdrCts.CancelAfter(5000);
            await reader.ReadStreamHeaderAsync(hdrCts.Token);
            _reader = reader;
        }

        if (_ctrlTcp is { Connected: true })
        {
            _devMsgCts = new CancellationTokenSource();
            _ = Task.Run(() => ReadDeviceMessagesLoopAsync(_devMsgCts.Token));
        }
    }

    private async Task ReadDeviceMessagesLoopAsync(CancellationToken ct)
    {
        try
        {
            var stream = _ctrlTcp?.GetStream();
            while (!ct.IsCancellationRequested && stream != null)
            {
                bool ok = await DeviceMessageReader.ReadOneAsync(stream, text => DeviceClipboardReceived?.Invoke(text), ct);
                if (!ok) break;
            }
        }
        catch { }
    }

    public async IAsyncEnumerable<FramePacket> StreamFramesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (_reader != null)
        {
            await foreach (var pkt in _reader.ReadFramesAsync(ct))
                yield return pkt;
        }
    }

    public async Task SendControlAsync(byte[] msg, CancellationToken ct)
    {
        if (_disposed || _options.Control != true || _ctrlTcp is not { Connected: true })
            return;
        await _ctrlWriteLock.WaitAsync(ct);
        try
        {
            var stream = _ctrlTcp.GetStream();
            await stream.WriteAsync(msg, ct);
            await stream.FlushAsync(ct);
        }
        catch { }
        finally
        {
            _ctrlWriteLock.Release();
        }
    }

    private async Task CleanupPartialConnectAsync()
    {
        try { _tcp?.Dispose(); _tcp = null; } catch { }
        try { _ctrlTcp?.Dispose(); _ctrlTcp = null; } catch { }
        try { _listener?.Stop(); _listener = null; } catch { }
        if (_serverHandle != null)
        {
            try { await _serverHandle.DisposeAsync(); } catch { }
            _serverHandle = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        LiveScids.TryRemove(_scid, out _);
        try { _devMsgCts?.Cancel(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        try { _ctrlTcp?.Dispose(); } catch { }
        try { _listener?.Stop(); } catch { }
        if (_serverHandle != null)
        {
            try { await _serverHandle.DisposeAsync(); } catch { }
        }
        using var cts = new CancellationTokenSource(3000);
        try
        {
            if (!string.IsNullOrEmpty(_abstractName) && !_options.TunnelForward)
                await _transport.RunAsync(Serial, $"reverse --remove localabstract:{_abstractName}", cts.Token);
            if (_localPort > 0 && _options.TunnelForward)
                await _transport.RemoveForwardAsync(Serial, _localPort, cts.Token);
        }
        catch { }
    }
}
