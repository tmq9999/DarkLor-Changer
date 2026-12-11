using System.Net.Http.Json;
using DarkLor.Api;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Rpc;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

// Wiring tests: API endpoints must drive the real device backend over the
// daemon RPC wire (mock daemon + fake adb transport), not return canned results.
public class DarkLorApiWiringTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private static async Task<(DarkLorApiServer server, MockDarkLordServer daemon, FakeTransport transport, HttpClient http)> StartAsync()
    {
        var daemon = new MockDarkLordServer(Secret);
        await daemon.StartAsync();
        var transport = new FakeTransport(daemon.Port);
        var backend = new DeviceBackend(_ => transport, Secret);
        var server = new DarkLorApiServer(0, backend);
        await server.StartAsync();
        var http = new HttpClient { BaseAddress = server.BaseAddress };
        return (server, daemon, transport, http);
    }

    [Fact]
    public async Task Status_ReturnsLiveDaemonFields_NotCanned()
    {
        var (server, _, _, http) = await StartAsync();
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/status?serial=DEV1");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        var status = await http.GetFromJsonAsync<Dictionary<string, string>>("/status?serial=DEV1&raw=true");
        Assert.Equal("darklord", status!["daemon"]);
        Assert.Equal("true", status["authenticated"]);
        await server.DisposeAsync();
    }

    [Fact]
    public async Task SetSocks_SendsSetProxyCommand_FlatWire()
    {
        var (server, daemon, _, http) = await StartAsync();
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/setsocks?serial=DEV1&socks=1.2.3.4:1080:user:pass");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        Assert.Equal("SET_PROXY", daemon.LastCommand);
        var clear = await http.GetFromJsonAsync<ApiResultDto>("/clearsocks?serial=DEV1");
        Assert.True(clear!.Success);
        Assert.Equal("CLEAR_PROXY", daemon.LastCommand);
        await server.DisposeAsync();
    }

    [Fact]
    public async Task Change_GeneratesCoherentProfile_AndAppliesAndReboot()
    {
        var (server, daemon, transport, http) = await StartAsync();
        transport.RebootOnApply = true;
        daemon.CloseOnApplyAndReboot = true;
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1&filter_brand=xiaomi&filter_country=us");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        Assert.Equal("APPLY_AND_REBOOT", daemon.LastCommand);
        // profile_kv must have been sent and parse as flat kv with ROM key names.
        Assert.Contains("BUILD_BRAND=", daemon.LastProfileKv ?? "");
        Assert.Contains("TELEPHONY_IMEI0=", daemon.LastProfileKv ?? "");
        await server.DisposeAsync();
    }

    [Fact]
    public async Task Audit_RunsSelfAuditCommand()
    {
        var (server, daemon, _, http) = await StartAsync();
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=DEV1");
        Assert.True(dto!.Success);
        Assert.Equal("RUN_SELF_AUDIT", daemon.LastCommand);
        await server.DisposeAsync();
    }

    [Fact]
    public async Task GetCarrier_ReturnsCatalogRows()
    {
        var (server, _, _, http) = await StartAsync();
        var rows = await http.GetFromJsonAsync<List<CarrierRow>>("/getcarrier?country=vn");
        Assert.NotNull(rows);
        Assert.NotEmpty(rows!);
        Assert.All(rows, r => Assert.Equal("vn", r.CountryIso, ignoreCase: true));
        await server.DisposeAsync();
    }

    public sealed record CarrierRow(string CountryIso, string CarrierName, string Mcc, string Mnc, string filter_carrier);

    private sealed class FakeTransport : IAdbTransport
    {
        private readonly int _port;
        public bool RebootOnApply { get; set; }
        public FakeTransport(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) => Task.FromResult("");
    }
}
