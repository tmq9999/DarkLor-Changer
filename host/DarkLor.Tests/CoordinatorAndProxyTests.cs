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
            await stream.WriteAsync(new byte[] { 0x05, 0x00 }); // greeting accept: no-auth
            // Read CONNECT request header and refuse it (no upstream needed for detection).
            var conn = new byte[5]; // ver,cmd,rsv,atyp + first addr byte (domain-len when atyp=0x03)
            await stream.ReadExactlyAsync(conn);
            int hostLen = conn[3] == 0x03 ? conn[4] : (conn[3] == 0x04 ? 15 : 3); // bytes already read in conn[4] when ipv4/ipv6
            var rest = new byte[conn[3] == 0x03 ? hostLen + 2 : hostLen + 2]; // host + port(2)
            await stream.ReadExactlyAsync(rest);
            await stream.WriteAsync(new byte[] { 0x05, 0x05, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }); // conn refused
        });
        var http = new ProbeListener(async stream =>
        {
            var buf = new byte[7];
            await stream.ReadExactlyAsync(buf);
            Assert.Equal("CONNECT", Encoding.ASCII.GetString(buf));
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\n\r\n"));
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
    public void ProxyGeoService_EnrichesProfileLocation_FromProxyExitGeo()
    {
        var profile = DarkLor.Core.Models.ProfileV1.CreateSample();
        var probe = new ProxyProbeResult(true, "socks5", "1.2.3.4", "us", "New York", 40.71, -74.0, "America/New_York");
        var enriched = ProxyGeoService.EnrichFromProbe(profile, probe);
        Assert.Equal(40.71, enriched.Location.Latitude, 2);
        Assert.Equal(-74.0, enriched.Location.Longitude, 2);
        Assert.Equal("America/New_York", enriched.Location.Timezone);
        // untouched fields preserved
        Assert.Equal(profile.Build.Model, enriched.Build.Model);
        Assert.Equal(profile.Telephony.Imei0, enriched.Telephony.Imei0);
    }

    [Fact]
    public async Task DeviceManager_ParsesAdbDevices_ReturningOnlyAuthorizedSerials()
    {
        var transport = new RecordingAdb { RunResult = "List of devices attached\nR28M100001A\tdevice\nemulator-5554\toffline\nR28M100002B\tdevice\n\n" };
        var mgr = new DeviceManager(transport);
        var serials = await mgr.ScanDevicesAsync(CancellationToken.None);
        Assert.Equal(new[] { "R28M100001A", "R28M100002B" }, serials);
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

    private sealed class RecordingAdb : IAdbTransport
    {
        public string RunResult { get; set; } = "";
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(0);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) => Task.FromResult(RunResult);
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
