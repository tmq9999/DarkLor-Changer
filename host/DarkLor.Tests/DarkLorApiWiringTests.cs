using System.Net.Http.Json;
using System.Security.Cryptography;
using DarkLor.Api;
using DarkLor.Core.Adb;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

// Wiring tests: API endpoints drive the real device backend over the daemon RPC wire,
// verifying Task 6 (sdk_mode + post-reboot readback), T1 (fail-closed backup/restore &
// then_change abort), and T4 (Accepted vs Unverified vs Verified vs Failed, no write retries).
public class DarkLorApiWiringTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private static async Task<(DarkLorApiServer server, MockDarkLordServer daemon, FakeTransport transport, DeviceBackend backend, HttpClient http)> StartAsync(string? backupDir = null)
    {
        var daemon = new MockDarkLordServer(Secret);
        await daemon.StartAsync();
        var transport = new FakeTransport(daemon.Port);
        var backend = new DeviceBackend(_ => transport, Secret);
        var manager = backupDir != null ? new BackupManager(backupDir, backend) : null;
        var server = new DarkLorApiServer(0, backend, backupManager: manager);
        await server.StartAsync();
        var http = new HttpClient { BaseAddress = server.BaseAddress };
        return (server, daemon, transport, backend, http);
    }

    [Fact]
    public async Task Status_ReturnsLiveDaemonFields_NotCanned()
    {
        var (server, daemon, _, _, http) = await StartAsync();
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/status?serial=DEV1");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        var status = await http.GetFromJsonAsync<Dictionary<string, string>>("/status?serial=DEV1&raw=true");
        Assert.Equal("darklord", status!["daemon"]);
        Assert.Equal("true", status["authenticated"]);
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task SetSocks_SendsSetProxyCommand_AndReturnsAcceptedOutcome()
    {
        var (server, daemon, _, _, http) = await StartAsync();
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/setsocks?serial=DEV1&socks=1.2.3.4:1080:user:pass");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        Assert.Equal("accepted", dto.Outcome);
        Assert.Equal("SET_PROXY", daemon.LastCommand);
        var clear = await http.GetFromJsonAsync<ApiResultDto>("/clearsocks?serial=DEV1");
        Assert.True(clear!.Success);
        Assert.Equal("accepted", clear.Outcome);
        Assert.Equal("CLEAR_PROXY", daemon.LastCommand);
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Change_GeneratesCoherentProfile_PassesSdkMode_AndVerifiesPostRebootReadback()
    {
        var (server, daemon, transport, _, http) = await StartAsync();
        transport.RebootOnApply = true;
        daemon.CloseOnApplyAndReboot = true;

        var dto = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1&filter_brand=xiaomi&filter_country=us&sdk_mode=upward_safe");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        Assert.Equal("verified", dto.Outcome);
        Assert.Equal(OperationOutcome.Verified, server.LastOutcome);
        Assert.Equal("UpwardSafe", server.LastSdkMode);
        Assert.Equal(SdkSpoofMode.UpwardSafe, server.LastGeneratedProfile!.Build.SdkSpoofMode);

        // Post-reboot readback sequence must have executed: APPLY_AND_REBOOT -> STATUS -> EARLY_INIT.
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.Contains("STATUS", daemon.CommandHistory);
        Assert.Contains("EARLY_INIT", daemon.CommandHistory);
        Assert.Contains("BUILD_BRAND=", daemon.LastProfileKv ?? "");
        Assert.Contains("BUILD_SDK_SPOOF_MODE=upward_safe\n", daemon.LastProfileKv ?? "");
        Assert.Contains("LOCATION_TIMEZONE=", daemon.LastProfileKv ?? "");
        Assert.Contains("LOCATION_LOCALE=", daemon.LastProfileKv ?? "");
        Assert.Contains("TELEPHONY_IMEI0=", daemon.LastProfileKv ?? "");

        // Verify downward_full and pin_a13 also propagate cleanly into ProfileFilter + profile.kv.
        var down = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1&sdk_mode=downward_full");
        Assert.True(down!.Success);
        Assert.Equal("verified", down.Outcome);
        Assert.Equal(SdkSpoofMode.DownwardFull, server.LastGeneratedProfile!.Build.SdkSpoofMode);
        Assert.Contains("BUILD_SDK_SPOOF_MODE=downward_full\n", daemon.LastProfileKv ?? "");

        var pin = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1&filter_os=15&sdk_mode=pin_a13");
        Assert.True(pin!.Success);
        Assert.Equal("verified", pin.Outcome);
        Assert.Equal(SdkSpoofMode.PinA13, server.LastGeneratedProfile!.Build.SdkSpoofMode);
        Assert.Equal("13", server.LastGeneratedProfile!.Build.Release);
        Assert.Equal(33, server.LastGeneratedProfile!.Build.Sdk);
        Assert.Contains("BUILD_SDK_SPOOF_MODE=pin_a13\n", daemon.LastProfileKv ?? "");

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Change_ReportsUnverified_OnReconnectWithoutProof_EarlyInitFailed_OrIdentityMismatch()
    {
        var (server, daemon, _, _, http) = await StartAsync();
        daemon.CloseOnApplyAndReboot = true;

        // 1) STATUS reports profile_loaded=false
        daemon.StatusProfileLoadedOverride = false;
        var notLoaded = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(notLoaded!.Success);
        Assert.Equal("unverified", notLoaded.Outcome);
        Assert.Contains("PROFILE_NOT_LOADED", notLoaded.Message);
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));

        // 2) STATUS reports profile_loaded=true, but EARLY_INIT reports pushed=false
        daemon.StatusProfileLoadedOverride = null;
        daemon.EarlyInitPushed = false;
        daemon.EarlyInitStage = "open_ctl";
        var notPushed = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(notPushed!.Success);
        Assert.Equal("unverified", notPushed.Outcome);
        Assert.Contains("EARLY_INIT_NOT_PUSHED", notPushed.Message);

        // 3) Reconnected without identity proof (no identity keys in STATUS and transport has no shell prop)
        daemon.EarlyInitPushed = true;
        daemon.StatusIncludeIdentity = false;
        var noIdentity = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(noIdentity!.Success);
        Assert.Equal("unverified", noIdentity.Outcome);
        Assert.Contains("IDENTITY_PROOF_MISSING", noIdentity.Message);

        // 4) Reconnected with mismatched model (e.g. stock SM-G965N)
        daemon.StatusIncludeIdentity = true;
        daemon.StatusOverrideModel = "SM-G965N";
        var mismatch = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(mismatch!.Success);
        Assert.Equal("unverified", mismatch.Outcome);
        Assert.Contains("IDENTITY_MISMATCH", mismatch.Message);

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Change_ReportsUnverified_OnDisconnectOrTimeout_AndNeverRetriesWrite()
    {
        var (server, daemon, transport, _, http) = await StartAsync();
        server.BootTimeout = TimeSpan.FromMilliseconds(200);
        daemon.CloseOnApplyAndReboot = true;
        transport.WaitState = "offline";

        var timedOut = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(timedOut!.Success);
        Assert.Equal("unverified", timedOut.Outcome);
        Assert.Contains("REBOOT_TIMEOUT", timedOut.Message);
        // Write request MUST be sent strictly once (never auto-retried after timeout).
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task WriteOp_ReportsUnverified_OnRpcTimeout_AndNeverRetries()
    {
        var (server, daemon, _, backend, http) = await StartAsync();
        backend.RpcTimeout = TimeSpan.FromMilliseconds(150);
        daemon.DelayCommand = "SET_PROXY";
        daemon.DelayDuration = TimeSpan.FromSeconds(2);

        var dto = await http.GetFromJsonAsync<ApiResultDto>("/setsocks?serial=DEV1&socks=1.2.3.4:1080");
        Assert.False(dto!.Success);
        Assert.Equal("unverified", dto.Outcome);
        Assert.Contains("WRITE_TIMEOUT", dto.Message);
        Assert.Equal(1, daemon.CountCommands("SET_PROXY"));

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Change_ReportsFailed_OnExplicitDaemonError()
    {
        var (server, daemon, _, _, http) = await StartAsync();
        daemon.FailNextCommandWith = "ERR_IO";

        var dto = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=DEV1");
        Assert.False(dto!.Success);
        Assert.Equal("failed", dto.Outcome);
        Assert.Equal("ERR_IO", dto.Message);
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Audit_ClassifiesPendingAsUnverified_RealReportAsVerified_AndErrorAsFailed()
    {
        var (server, daemon, _, _, http) = await StartAsync();

        // Legacy/pending audit MUST be Unverified (Success=false).
        daemon.AuditResponseValue = "pending";
        var pending = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=DEV1");
        Assert.False(pending!.Success);
        Assert.Equal("unverified", pending.Outcome);
        Assert.Contains("AUDIT_PENDING", pending.Message);
        Assert.Equal("RUN_SELF_AUDIT", daemon.LastCommand);

        // Real JSON audit report -> Verified.
        daemon.AuditResponseValue = "{\"schema_version\":1,\"passed\":true}";
        var verified = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=DEV1");
        Assert.True(verified!.Success);
        Assert.Equal("verified", verified.Outcome);

        // Explicit daemon audit error -> Failed.
        daemon.AuditErrorCode = "ERR_AUDIT_TIMEOUT";
        var failed = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=DEV1");
        Assert.False(failed!.Success);
        Assert.Equal("failed", failed.Outcome);
        Assert.Equal("ERR_AUDIT_TIMEOUT", failed.Message);

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task GetCarrier_ReturnsCatalogRows()
    {
        var (server, daemon, _, _, http) = await StartAsync();
        var rows = await http.GetFromJsonAsync<List<CarrierRow>>("/getcarrier?country=vn");
        Assert.NotNull(rows);
        Assert.NotEmpty(rows!);
        Assert.All(rows, r => Assert.Equal("vn", r.CountryIso, ignoreCase: true));
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task BackupOnly_PullsDaemonStream_ToAtomicArchive_WhenVerified()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var (server, daemon, _, _, http) = await StartAsync(dir);
        var payload = RandomNumberGenerator.GetBytes(96 * 1024);
        daemon.RestoreEchoBytes = payload;
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/backuponly?serial=DEV1&filename=t1");
        Assert.True(dto!.Success);
        Assert.Equal("verified", dto.Outcome);
        Assert.Equal("BACKUP_STREAM", daemon.LastCommand);
        var files = Directory.GetFiles(dir, "*.tar.zst");
        Assert.Single(files);
        Assert.Equal(payload, await File.ReadAllBytesAsync(files[0]));
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Backup_ThenChange_AbortsWithZeroChangeCalls_OnUnavailableZeroBytesTruncatedOrMissingProof()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var existingArchive = Path.Combine(dir, "keep.tar.zst");
        var existingBytes = RandomNumberGenerator.GetBytes(4096);
        var existingHash = SHA256.HashData(existingBytes);
        await File.WriteAllBytesAsync(existingArchive, existingBytes);

        var (server, daemon, _, _, http) = await StartAsync(dir);

        // 1) Daemon BACKUP_UNAVAILABLE
        daemon.BackupUnavailable = true;
        var r1 = await http.GetFromJsonAsync<ApiResultDto>("/backup?serial=DEV1&filename=keep&then_change=true");
        Assert.False(r1!.Success);
        Assert.Equal("failed", r1.Outcome);
        Assert.Equal("BACKUP_UNAVAILABLE", r1.Message);
        Assert.Equal(0, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.Equal(0, daemon.CountCommands("SET_PROFILE"));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(existingHash, SHA256.HashData(await File.ReadAllBytesAsync(existingArchive)));

        // 2) Legacy daemon OK with 0 bytes
        daemon.BackupUnavailable = false;
        daemon.BackupLegacyZeroBytesOk = true;
        var r2 = await http.GetFromJsonAsync<ApiResultDto>("/backup?serial=DEV1&filename=keep&then_change=true");
        Assert.False(r2!.Success);
        Assert.Equal(0, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(existingHash, SHA256.HashData(await File.ReadAllBytesAsync(existingArchive)));

        // 3) Truncated stream mid-transfer
        daemon.BackupLegacyZeroBytesOk = false;
        daemon.RestoreEchoBytes = RandomNumberGenerator.GetBytes(32 * 1024);
        daemon.BackupTruncateAfterBytes = 4096;
        var r3 = await http.GetFromJsonAsync<ApiResultDto>("/backup?serial=DEV1&filename=keep&then_change=true");
        Assert.False(r3!.Success);
        Assert.Equal(0, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(existingHash, SHA256.HashData(await File.ReadAllBytesAsync(existingArchive)));

        // 4) Missing integrity proof
        daemon.BackupTruncateAfterBytes = null;
        daemon.BackupOmitIntegrityProof = true;
        var r4 = await http.GetFromJsonAsync<ApiResultDto>("/backup?serial=DEV1&filename=keep&then_change=true");
        Assert.False(r4!.Success);
        Assert.Equal("unverified", r4.Outcome);
        Assert.Equal(0, daemon.CountCommands("APPLY_AND_REBOOT"));
        Assert.Empty(Directory.GetFiles(dir, "*.part"));
        Assert.Equal(existingHash, SHA256.HashData(await File.ReadAllBytesAsync(existingArchive)));

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task Restore_FailsClosed_OnUnavailable_AndFlagOnlyLegacyDaemon()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "snap.tar.zst"), RandomNumberGenerator.GetBytes(4096));

        var (server, daemon, _, _, http) = await StartAsync(dir);

        daemon.RestoreUnavailable = true;
        var r1 = await http.GetFromJsonAsync<ApiResultDto>("/restore?serial=DEV1&filename=snap.tar.zst");
        Assert.False(r1!.Success);
        Assert.Equal("failed", r1.Outcome);
        Assert.Equal("RESTORE_UNAVAILABLE", r1.Message);

        daemon.RestoreUnavailable = false;
        daemon.RestoreLegacyFlagOnly = true;
        var r2 = await http.GetFromJsonAsync<ApiResultDto>("/restore?serial=DEV1&filename=snap.tar.zst");
        Assert.False(r2!.Success);
        Assert.Equal("unverified", r2.Outcome);
        Assert.Contains("RESTORE_UNVERIFIED", r2.Message);

        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task GetList_ReturnsBackupFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "a.tar.zst"), new byte[] { 1, 2, 3 });
        await File.WriteAllBytesAsync(Path.Combine(dir, "b.tar.zst"), new byte[] { 4 });
        var (server, daemon, _, _, http) = await StartAsync(dir);
        var files = await http.GetFromJsonAsync<List<string>>("/getlist");
        Assert.NotNull(files);
        Assert.Contains("a.tar.zst", files!);
        Assert.Contains("b.tar.zst", files!);
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    [Fact]
    public async Task InstallApp_PushesApkToDevice()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var apk = Path.Combine(dir, "app.apk");
        await File.WriteAllTextAsync(apk, "x");
        var (server, daemon, transport, _, http) = await StartAsync(dir);
        var dto = await http.GetFromJsonAsync<ApiResultDto>($"/installapp?serial=DEV1&file={Uri.EscapeDataString(apk)}");
        Assert.True(dto!.Success);
        Assert.Contains(transport.Commands, c => c.Contains("install") && c.Contains("app.apk"));
        await server.DisposeAsync();
        await daemon.DisposeAsync();
    }

    public sealed record CarrierRow(string CountryIso, string CarrierName, string Mcc, string Mnc, string filter_carrier);

    private sealed class FakeTransport : IAdbTransport
    {
        private readonly int _port;
        public bool RebootOnApply { get; set; }
        public string WaitState { get; set; } = "device";
        public FakeTransport(int port) => _port = port;
        public List<string> Commands { get; } = new();
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult(WaitState);
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) { Commands.Add(args); return Task.FromResult("Success"); }
    }
}
