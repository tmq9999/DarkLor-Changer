using System.Net;
using System.Net.Sockets;
using System.Text;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Proxy;
using DarkLor.Core.Rpc;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

public class CoordinatorAndProxyTests
{
    [Fact]
    public async Task JobCoordinator_RejectsConcurrentWriteOnSameSerial_WithDeviceBusy_AllowsDistinctSerials()
    {
        var coordinator = new DeviceJobCoordinator();
        var started = new TaskCompletionSource();
        var first = coordinator.TryRunWriteAsync("R28M100001A", "apply", async ct => { started.SetResult(); await Task.Delay(300, ct); }, CancellationToken.None);
        await started.Task;
        var second = await coordinator.TryRunWriteAsync("R28M100001A", "apply", ct => Task.CompletedTask, CancellationToken.None);
        Assert.False(second.Accepted);
        Assert.Equal("DEVICE_BUSY", second.ErrorCode);
        var third = await coordinator.TryRunWriteAsync("R28M100002B", "apply", ct => Task.CompletedTask, CancellationToken.None);
        Assert.True(third.Accepted);
        await first;
    }

    [Fact]
    public async Task ProxyGeoService_AutoDetectsSocks5AndHttp_AndBlocksDeadProxyBeforeFailClosed()
    {
        var socks = new ProbeListener(async stream =>
        {
            var buf = new byte[3];
            await stream.ReadExactlyAsync(buf);
            Assert.Equal(new byte[] { 0x05, 0x01, 0x00 }, buf);
        });
        var http = new ProbeListener(async stream =>
        {
            var buf = new byte[7];
            await stream.ReadExactlyAsync(buf);
            Assert.Equal("CONNECT", Encoding.ASCII.GetString(buf));
        });
        var svc = new ProxyGeoService();
        var socksResult = await svc.ProbeAndResolveAsync($"socks5://127.0.0.1:{socks.Port}", TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.True(socksResult.Reachable);
        Assert.Equal("socks5", socksResult.DetectedScheme);
        var httpResult = await svc.ProbeAndResolveAsync($"http://127.0.0.1:{http.Port}", TimeSpan.FromSeconds(2), CancellationToken.None);
        Assert.True(httpResult.Reachable);
        Assert.Equal("http", httpResult.DetectedScheme);
        var dead = await svc.ProbeAndResolveAsync("socks5://127.0.0.1:9", TimeSpan.FromMilliseconds(200), CancellationToken.None);
        Assert.False(dead.Reachable);
        var blocked = await svc.ApplyProxyWithGuardAsync(new ProxySpec { Scheme = "socks5", Host = "127.0.0.1", Port = 9, FailClosed = true }, force: false, CancellationToken.None);
        Assert.False(blocked.Accepted);
        Assert.Equal("PROXY_UNREACHABLE", blocked.ErrorCode);
    }

    [Fact]
    public async Task ClearProxy_SucceedsOverUsbRpc_EvenWhenFailClosedActive()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret);
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);
        await client.ClearProxyAsync(CancellationToken.None);
    }

    private sealed class ProbeListener : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Task _loop;
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public ProbeListener(Func<NetworkStream, Task> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            _loop = Task.Run(async () =>
            {
                var client = await _listener.AcceptTcpClientAsync();
                await handler(client.GetStream());
                client.Dispose();
            });
        }
        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try { await _loop; } catch { }
        }
    }

    private sealed class FakeAdbTransport : IAdbTransport
    {
        private readonly int _port;
        public FakeAdbTransport(int port, bool online) { _port = port; IsOnline = online; }
        public bool IsOnline { get; private set; }
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult(IsOnline ? "device" : "offline");
    }
}
