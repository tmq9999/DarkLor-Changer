using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Rpc;

namespace DarkLor.Tests.Harness;

public sealed class MockDarkLordServer : IAsyncDisposable
{
    private readonly string _secretHex;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    public int Port { get; private set; }
    public bool CloseOnApplyAndReboot { get; set; }
    public byte[]? RestoreEchoBytes { get; set; }
    public int AuthVerifyCount { get; private set; }
    public Exception? LastError { get; private set; }
    public string? LastCommand { get; private set; }
    public string? LastProfileKv { get; private set; }
    public string? FailNextCommandWith { get; set; }
    public byte[]? LastRequestStream { get; private set; }

    public MockDarkLordServer(string secretHex) => _secretHex = secretHex;

    public Task StartAsync()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            await using var stream = client.GetStream();
        string? nonce = null;
        var authenticated = false;
        while (true)
        {
            var (header, body) = await RpcFraming.ReadRequestAsync(stream, ct);
            var cmd = header.RootElement.GetProperty("cmd").GetString();
            var id = header.RootElement.GetProperty("id").GetString();
            if (cmd != "AUTH_CHALLENGE" && cmd != "AUTH_VERIFY") LastCommand = cmd;
            if (body.Length > 0) LastRequestStream = body;
            if (cmd is "SET_PROFILE" or "APPLY_AND_REBOOT" && header.RootElement.TryGetProperty("payload", out var p)
                && p.TryGetProperty("profile_kv", out var kv))
                LastProfileKv = kv.GetString();
            if (FailNextCommandWith != null && cmd is not ("AUTH_CHALLENGE" or "AUTH_VERIFY"))
            {
                var failCode = FailNextCommandWith;
                FailNextCommandWith = null;
                await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = failCode }, null, ct);
                continue;
            }
            if (cmd == "AUTH_CHALLENGE")
            {
                nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { nonce } }, null, ct);
            }
            else if (cmd == "AUTH_VERIFY")
            {
                var hmac = header.RootElement.GetProperty("payload").GetProperty("hmac").GetString();
                var expected = Convert.ToHexString(new HMACSHA256(Convert.FromHexString(_secretHex)).ComputeHash(Encoding.ASCII.GetBytes(nonce!))).ToLowerInvariant();
                AuthVerifyCount++;
                if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hmac!), Encoding.ASCII.GetBytes(expected)))
                {
                    authenticated = true;
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { authenticated = true } }, null, ct);
                }
                else
                {
                    await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "ERR_AUTH_FAILED" }, null, ct);
                }
            }
            else if (!authenticated)
            {
                await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "ERR_UNAUTHORIZED" }, null, ct);
            }
            else if (cmd == "APPLY_AND_REBOOT")
            {
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { rebooting = true } }, null, ct);
                if (CloseOnApplyAndReboot) return;
            }
            else if (cmd == "STATUS")
            {
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { daemon = "darklord", version = "1", authenticated = "true", profile_loaded = "false" } }, null, ct);
            }
            else if (cmd == "RUN_SELF_AUDIT")
            {
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { audit = "pending" } }, null, ct);
            }
            else if (cmd == "BACKUP_STREAM")
            {
                var payload = RestoreEchoBytes ?? [];
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { }, stream_bytes = payload.Length }, new MemoryStream(payload), ct);
            }
            else
            {
                await RpcFraming.WriteAsync(stream, new { id, ok = true, data = new { } }, null, ct);
            }
        }
        }
        catch (Exception ex)
        {
            LastError = ex;
        }
        finally
        {
            client.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        if (_loop != null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
    }
}
