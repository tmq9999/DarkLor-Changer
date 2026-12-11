using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;

namespace DarkLor.Core.Rpc;

public sealed class DarkLorRpcClient : IAsyncDisposable
{
    private readonly IAdbTransport _transport;
    private readonly string _hwSerial;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _forwardPort;
    private bool _authenticated;

    public DarkLorRpcClient(IAdbTransport transport, string hwSerial)
    {
        _transport = transport;
        _hwSerial = hwSerial;
    }

    public async Task ConnectAndAuthenticateAsync(string secretHex, CancellationToken ct)
    {
        await ConnectAsync(ct);
        CurrentSecret = secretHex;
        var challenge = await SendAsync("AUTH_CHALLENGE", new { }, null, ct);
        var nonce = challenge.Header.RootElement.GetProperty("data").GetProperty("nonce").GetString()!;
        var hmac = Convert.ToHexString(new HMACSHA256(Convert.FromHexString(secretHex)).ComputeHash(Encoding.ASCII.GetBytes(nonce))).ToLowerInvariant();
        var verify = await SendAsync("AUTH_VERIFY", new { hmac }, null, ct);
        if (!verify.Header.RootElement.GetProperty("ok").GetBoolean()) throw new InvalidOperationException("AUTH failed");
        _authenticated = true;
    }

    public async Task ApplyAndRebootAsync(ProfileV1 profile, WipeSpec wipe, ProxyAction proxyAction, ProxySpec? proxySpec, TimeSpan bootTimeout, CancellationToken ct)
    {
        EnsureAuth();
        var payload = new { profile, wipe_spec = wipe, proxy_action = proxyAction.ToString().ToLowerInvariant(), proxy_spec = proxySpec };
        try
        {
            await SendAsync("APPLY_AND_REBOOT", payload, null, ct);
        }
        catch
        {
            // device may close during reboot
        }
        await _transport.RemoveForwardAsync(_hwSerial, _forwardPort, ct);
        var state = await _transport.WaitForDeviceAsync(_hwSerial, bootTimeout, ct);
        if (state != "device") throw new TimeoutException("Device did not return online");
        _authenticated = false;
        await ConnectAndAuthenticateAsync(CurrentSecret ?? throw new InvalidOperationException("secret unavailable"), ct);
    }

    public async Task ClearProxyAsync(CancellationToken ct)
    {
        EnsureAuth();
        await SendAsync("CLEAR_PROXY", new { }, null, ct);
    }

    public async Task BackupStreamAsync(BackupRequest request, Stream dest, CancellationToken ct)
    {
        EnsureAuth();
        var response = await SendAsync("BACKUP_STREAM", request, null, ct);
        await dest.WriteAsync(response.Body, ct);
    }

    public string? CurrentSecret { get; private set; }

    private async Task ConnectAsync(CancellationToken ct)
    {
        _forwardPort = await _transport.ForwardAsync(_hwSerial, "localfilesystem:/dev/socket/darklord", ct);
        _client = new TcpClient();
        await _client.ConnectAsync("127.0.0.1", _forwardPort, ct);
        _stream = _client.GetStream();
    }

    private async Task<(JsonDocument Header, byte[] Body)> SendAsync(string cmd, object payload, Stream? body, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        object header = body == null ? new { id, cmd, payload } : new { id, cmd, payload, stream_bytes = body.Length };
        await RpcFraming.WriteAsync(_stream!, header, body, ct);
        return await RpcFraming.ReadAsync(_stream!, ct);
    }

    private void EnsureAuth()
    {
        if (!_authenticated) throw new InvalidOperationException("Not authenticated");
    }

    public async ValueTask DisposeAsync()
    {
        _stream?.Dispose();
        _client?.Dispose();
        if (_forwardPort != 0) await _transport.RemoveForwardAsync(_hwSerial, _forwardPort, CancellationToken.None);
    }
}

public sealed record BackupRequest;
