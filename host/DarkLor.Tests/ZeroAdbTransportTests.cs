using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Rpc;
using DarkLor.Core.Transport;
using Xunit;

namespace DarkLor.Tests;

public sealed class ZeroAdbTransportTests
{
    private const string TestSecret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void TryComputeUsbPeerIp_DerivesPhoneDotOneFromHostDotTwo()
    {
        var peer = DirectDeviceDiscovery.TryComputeUsbPeerIp(
            IPAddress.Parse("10.99.42.6"),
            IPAddress.Parse("255.255.255.252"));
        Assert.Equal(IPAddress.Parse("10.99.42.5"), peer);

        // Non-USB subnet returns null
        Assert.Null(DirectDeviceDiscovery.TryComputeUsbPeerIp(
            IPAddress.Parse("192.168.1.50"),
            IPAddress.Parse("255.255.255.0")));
    }

    [Fact]
    public void TryParseDiscoveryReply_VerifiesMutualHmacAndRejectsTampered()
    {
        var (nonce, probe) = DirectDeviceDiscovery.BuildProbeMessage(TestSecret, "abcdef0123456789abcdef0123456789");
        Assert.StartsWith("DARKLOR_PROBE|abcdef0123456789abcdef0123456789|", probe);

        var replyHmac = DirectDeviceDiscovery.ComputeHmacHex(TestSecret, $"reply:{nonce}:SER001");
        var validJson = JsonSerializer.Serialize(new
        {
            v = 1,
            serial = "SER001",
            tcp_port = 41935,
            usb_ip = "10.99.10.1",
            lan_ip = "192.168.1.88",
            model = "24129PN74G",
            brand = "Xiaomi",
            adbd_running = false,
            profile_loaded = true,
            keybox_present = true,
            pif_present = true,
            nonce,
            hmac = replyHmac,
        });

        var usbEp = DirectDeviceDiscovery.TryParseDiscoveryReply(validJson, TestSecret, nonce, IPAddress.Parse("10.99.10.1"));
        Assert.NotNull(usbEp);
        Assert.Equal(DeviceTransportKind.UsbDirect, usbEp!.Transport);
        Assert.Equal("USB-Direct", usbEp.TransportLabel);
        Assert.False(usbEp.AdbdRunning);

        var lanEp = DirectDeviceDiscovery.TryParseDiscoveryReply(validJson, TestSecret, nonce, IPAddress.Parse("192.168.1.88"));
        Assert.NotNull(lanEp);
        Assert.Equal(DeviceTransportKind.Lan, lanEp!.Transport);
        Assert.Equal("LAN", lanEp.TransportLabel);

        // Tampered HMAC must be rejected
        var badJson = validJson.Replace(replyHmac, new string('0', 64));
        Assert.Null(DirectDeviceDiscovery.TryParseDiscoveryReply(badJson, TestSecret, nonce, IPAddress.Parse("10.99.10.1")));
    }

    [Fact]
    public async Task ScanEndpointsAsync_MergesPriorityUsbOverLanOverAdb()
    {
        var fakeScanner = new StubDirectScanner(new[]
        {
            new DeviceEndpoint { Serial = "DEV1", Transport = DeviceTransportKind.Lan, Host = "192.168.1.10", LanIp = "192.168.1.10", Port = 41935 },
            new DeviceEndpoint { Serial = "DEV1", Transport = DeviceTransportKind.UsbDirect, Host = "10.99.5.1", UsbIp = "10.99.5.1", Port = 41935 },
            new DeviceEndpoint { Serial = "DEV2", Transport = DeviceTransportKind.Lan, Host = "192.168.1.11", LanIp = "192.168.1.11", Port = 41935 },
        });
        var fakeAdb = new StubAdbTransport("List of devices attached\nDEV1\tdevice\nDEV3\tdevice\n");
        var mgr = new DeviceManager(fakeAdb, fakeScanner, TestSecret);

        var eps = await mgr.ScanEndpointsAsync();
        Assert.Equal(3, eps.Count);

        var dev1 = eps.Single(e => e.Serial == "DEV1");
        Assert.Equal(DeviceTransportKind.UsbDirect, dev1.Transport);
        Assert.Equal("10.99.5.1", dev1.UsbIp);
        Assert.Equal("192.168.1.10", dev1.LanIp);

        var dev2 = eps.Single(e => e.Serial == "DEV2");
        Assert.Equal(DeviceTransportKind.Lan, dev2.Transport);

        var dev3 = eps.Single(e => e.Serial == "DEV3");
        Assert.Equal(DeviceTransportKind.Adb, dev3.Transport);
    }

    [Fact]
    public async Task DirectTcpFailover_FallsBackFromDeadUsbToLiveLan()
    {
        // Start a fake authenticated darklord TCP server on loopback acting as the LAN endpoint.
        using var lanServer = new TcpListener(IPAddress.Loopback, 0);
        lanServer.Start();
        var lanPort = ((IPEndPoint)lanServer.LocalEndpoint).Port;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var serverTask = Task.Run(async () =>
        {
            using var client = await lanServer.AcceptTcpClientAsync(cts.Token);
            using var stream = client.GetStream();
            string? issuedNonce = null;
            while (!cts.IsCancellationRequested)
            {
                var (hdr, body) = await ReadServerFrameAsync(stream, cts.Token);
                if (hdr == null) break;
                using var doc = JsonDocument.Parse(hdr);
                var id = doc.RootElement.GetProperty("id").GetString()!;
                var cmd = doc.RootElement.GetProperty("cmd").GetString()!;
                object resp;
                if (cmd == "AUTH_CHALLENGE")
                {
                    issuedNonce = "deadbeefdeadbeefdeadbeefdeadbeef";
                    resp = new { id, ok = true, error_code = "", data = new Dictionary<string, string> { ["nonce"] = issuedNonce }, stream_bytes = 0 };
                }
                else if (cmd == "AUTH_VERIFY")
                {
                    var got = doc.RootElement.GetProperty("payload").GetProperty("hmac").GetString()!;
                    var exp = DirectDeviceDiscovery.ComputeHmacHex(TestSecret, issuedNonce!);
                    resp = new { id, ok = got == exp, error_code = got == exp ? "" : "ERR_AUTH_FAILED", data = new Dictionary<string, string> { ["authenticated"] = "true" }, stream_bytes = 0 };
                }
                else if (cmd == "STATUS")
                {
                    resp = new { id, ok = true, error_code = "", data = new Dictionary<string, string> { ["daemon"] = "darklord", ["adbd_running"] = "false", ["model"] = "Xiaomi 15" }, stream_bytes = 0 };
                }
                else
                {
                    resp = new { id, ok = false, error_code = "ERR_BAD_COMMAND", data = new Dictionary<string, string>(), stream_bytes = 0 };
                }
                await RpcFraming.WriteAsync(stream, resp, null, cts.Token);
            }
        }, cts.Token);

        // Pick an unused closed port to simulate an unplugged USB-Direct interface.
        int deadPort;
        using (var tmp = new TcpListener(IPAddress.Loopback, 0))
        {
            tmp.Start();
            deadPort = ((IPEndPoint)tmp.LocalEndpoint).Port;
        }

        // Rediscovery returns the live LAN endpoint when dead USB fails.
        var failoverScanner = new StubDirectScanner(new[]
        {
            new DeviceEndpoint
            {
                Serial = "G965N_FAILOVER",
                Transport = DeviceTransportKind.Lan,
                Host = "127.0.0.1",
                LanIp = "127.0.0.1",
                Port = lanPort,
            },
        });

        var registry = new DeviceEndpointRegistry();
        registry.Upsert(new DeviceEndpoint
        {
            Serial = "G965N_FAILOVER",
            Transport = DeviceTransportKind.UsbDirect,
            Host = "127.0.0.1",
            UsbIp = "127.0.0.1",
            Port = deadPort,
        });

        var backend = new DeviceBackend(
            _ => new StubAdbTransport(""),
            TestSecret,
            registry,
            failoverScanner);

        var st = await backend.StatusAsync("G965N_FAILOVER", cts.Token);
        Assert.Equal("darklord", st["daemon"]);
        Assert.Equal("false", st["adbd_running"]);
        Assert.Equal(DeviceTransportKind.Lan, backend.GetEndpoint("G965N_FAILOVER")?.Transport);
        cts.Cancel();
        try { await serverTask; } catch { }
    }

    [Fact]
    public void ProfileKvEncoder_EmitsHideDevOptionsFlag()
    {
        var baseProfile = ProfileV1.CreateSample();
        var kvOn = ProfileKvEncoder.Encode(baseProfile with { Identifiers = baseProfile.Identifiers with { HideDevOptions = true } });
        var kvOff = ProfileKvEncoder.Encode(baseProfile with { Identifiers = baseProfile.Identifiers with { HideDevOptions = false } });

        Assert.Contains("ID_HIDE_DEV_OPTIONS=1\n", kvOn);
        Assert.Contains("ID_HIDE_DEV_OPTIONS=0\n", kvOff);
    }

    private static async Task<(string? Header, byte[] Body)> ReadServerFrameAsync(Stream stream, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        int read = 0;
        while (read < 4)
        {
            int n = await stream.ReadAsync(lenBuf.AsMemory(read, 4 - read), ct);
            if (n == 0) return (null, Array.Empty<byte>());
            read += n;
        }
        int len = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
        var hdrBuf = new byte[len];
        read = 0;
        while (read < len)
        {
            int n = await stream.ReadAsync(hdrBuf.AsMemory(read, len - read), ct);
            if (n == 0) return (null, Array.Empty<byte>());
            read += n;
        }
        return (Encoding.UTF8.GetString(hdrBuf), Array.Empty<byte>());
    }

    private sealed class StubDirectScanner(IReadOnlyList<DeviceEndpoint> endpoints) : IDirectDeviceScanner
    {
        public Task<IReadOnlyList<DeviceEndpoint>> DiscoverAsync(string secretHex, TimeSpan? timeout = null, CancellationToken ct = default)
            => Task.FromResult(endpoints);
    }

    private sealed class StubAdbTransport(string devicesOutput) : IAdbTransport
    {
        public Task<string> RunAsync(string serial, string args, CancellationToken ct) => Task.FromResult(devicesOutput);
        public Task<string> ShellAsync(string serial, string cmd, CancellationToken ct) => Task.FromResult("");
        public Task<int> ForwardAsync(string serial, string remote, CancellationToken ct) => Task.FromResult(0);
        public Task RemoveForwardAsync(string serial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string serial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> WaitForRebootAsync(string serial, string? preRebootBootId, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
    }
}
