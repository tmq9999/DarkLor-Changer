using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Tests.Harness;
using DarkLor.UI.Localization;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

// UI wiring: tab buttons invoke real host services and surface honest OperationOutcome
// states (Verified vs Unverified "Chưa xác minh" vs Failed), distinct generated profiles,
// per-step progress, and disabled unverified backup/restore buttons.
[Collection("STA")]
public class UiWiringTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    // WindowsFormsSynchronizationContext.AutoInstall is [ThreadStatic]: disable it on the
    // exact calling thread before constructing WinForms Controls on pumpless xUnit threads
    // so subsequent awaits never deadlock waiting for a Win32 message loop.
    private static T CreateHeadless<T>(Func<T> factory)
    {
        var prev = WindowsFormsSynchronizationContext.AutoInstall;
        WindowsFormsSynchronizationContext.AutoInstall = false;
        try
        {
            return factory();
        }
        finally
        {
            WindowsFormsSynchronizationContext.AutoInstall = prev;
        }
    }

    private static (HostServices services, FakeAdb transport) MakeServices(int port, string backupDir)
    {
        var transport = new FakeAdb(port);
        var services = new HostServices(
            config: new HostConfig { DarklorAuthSecret = Secret, BackupRoot = backupDir },
            transportFactory: _ => transport);
        return (services, transport);
    }

    [Fact]
    public void HostServices_ComposesBackendBackupAndDeviceManager_FromConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, _) = MakeServices(0, dir);
        Assert.NotNull(services.Backend);
        Assert.NotNull(services.BackupManager);
        Assert.NotNull(services.DeviceManager);
        Assert.Equal(dir, services.BackupManager.RootDir);
    }

    [Fact]
    public async Task DevicesChangeTab_RefreshButton_PopulatesGrid_WithAuthorizedDevices()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, transport) = MakeServices(0, dir);
        transport.DevicesOutput = "List of devices attached\nR28M100001A\tdevice\nemulator-5554\toffline\n";
        using var tab = CreateHeadless(() => new DevicesChangeTab(services));
        await tab.RefreshDevicesAsync();
        Assert.Single(tab.DeviceRows);
        Assert.Equal("R28M100001A", tab.DeviceRows[0]);
    }

    [Fact]
    public async Task DevicesChangeTab_Change_GeneratesDistinctCoherentProfiles_HonorsCombos_AndVerifiesReadback()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret) { CloseOnApplyAndReboot = true };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_UI_1\tdevice\n";

        var prevCulture = Strings.CurrentCulture;
        Strings.CurrentCulture = "vi-VN";
        try
        {
            using var tab = CreateHeadless(() => new DevicesChangeTab(services));
            await tab.RefreshDevicesAsync();
            tab.SelectedSdkMode = "upward_safe";
            tab.SelectedWipeMode = "deep";

            var first = await tab.ChangeAsync();
            Assert.NotNull(first);
            Assert.Equal(OperationOutcome.Verified, first!.Outcome);
            var p1 = tab.LastGeneratedProfile;
            Assert.NotNull(p1);
            Assert.NotEqual("SAMPLE123", p1!.Hardware.SerialNo);
            Assert.Equal(SdkSpoofMode.UpwardSafe, p1.Build.SdkSpoofMode);
            Assert.Equal("deep", daemon.LastWipeMode);
            Assert.Contains("BUILD_SDK_SPOOF_MODE=upward_safe\n", daemon.LastProfileKv ?? "");
            Assert.Contains(tab.ProgressLog, s => s.StartsWith("generate_profile:", StringComparison.Ordinal));
            Assert.Contains(tab.ProgressLog, s => s.StartsWith("apply_reboot:", StringComparison.Ordinal));
            Assert.Contains(tab.ProgressLog, s => s.StartsWith("verify_status:", StringComparison.Ordinal));
            Assert.Contains(tab.ProgressLog, s => s.StartsWith("verify_early_init:", StringComparison.Ordinal));
            Assert.Contains(tab.ProgressLog, s => s.StartsWith("verify_identity:", StringComparison.Ordinal));
            Assert.Equal(Strings.Get("Outcome_Verified", "vi-VN"), tab.LastStatusText);

            // Second consecutive change with pin_a13 + lite produces a distinct coherent profile.
            tab.SelectedSdkMode = "pin_a13";
            tab.SelectedWipeMode = "lite";
            var second = await tab.ChangeAsync();
            Assert.NotNull(second);
            Assert.Equal(OperationOutcome.Verified, second!.Outcome);
            var p2 = tab.LastGeneratedProfile;
            Assert.NotNull(p2);
            Assert.Equal(SdkSpoofMode.PinA13, p2!.Build.SdkSpoofMode);
            Assert.Equal("lite", daemon.LastWipeMode);
            Assert.NotEqual(p1.Meta.ProfileId, p2.Meta.ProfileId);
            Assert.NotEqual(p1.Telephony.Imei0, p2.Telephony.Imei0);
            Assert.NotEqual(p1.Hardware.SerialNo, p2.Hardware.SerialNo);
        }
        finally
        {
            Strings.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public async Task DevicesChangeTab_ShowsUnverifiedInVietnameseAndEnglish_NeverClaimsVerifiedWithoutProof()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret)
        {
            CloseOnApplyAndReboot = true,
            EarlyInitPushed = false,
            EarlyInitStage = "open_ctl",
        };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_UI_2\tdevice\n";

        var prevCulture = Strings.CurrentCulture;
        try
        {
            Strings.CurrentCulture = "vi-VN";
            using var tab = CreateHeadless(() => new DevicesChangeTab(services) { BootTimeout = TimeSpan.FromMilliseconds(200) });
            await tab.RefreshDevicesAsync();

            var unverified = await tab.ChangeAsync();
            Assert.Equal(OperationOutcome.Unverified, unverified!.Outcome);
            Assert.Contains("Chưa xác minh", tab.LastStatusText);
            Assert.DoesNotContain("Đã xác minh", tab.LastStatusText);

            // Disconnect / reboot timeout -> Unverified in en-US, sent strictly once.
            Strings.CurrentCulture = "en-US";
            transport.WaitState = "offline";
            var countBefore = daemon.CountCommands("APPLY_AND_REBOOT");
            var timedOut = await tab.ChangeAsync();
            Assert.Equal(OperationOutcome.Unverified, timedOut!.Outcome);
            Assert.Contains("Unverified", tab.LastStatusText);
            Assert.DoesNotContain("Verified", tab.LastStatusText);
            Assert.Equal(countBefore + 1, daemon.CountCommands("APPLY_AND_REBOOT"));

            // Explicit daemon error -> Failed.
            transport.WaitState = "device";
            daemon.FailNextCommandWith = "ERR_IO";
            var failed = await tab.ChangeAsync();
            Assert.Equal(OperationOutcome.Failed, failed!.Outcome);
            Assert.Contains("ERR_IO", tab.LastStatusText);
        }
        finally
        {
            Strings.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public async Task IntegrityAuditTab_ShowsUnverified_WhenDaemonReturnsAuditPending()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret) { AuditResponseValue = "pending" };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_AUD\tdevice\n";

        var prevCulture = Strings.CurrentCulture;
        Strings.CurrentCulture = "vi-VN";
        try
        {
            using var tab = CreateHeadless(() => new IntegrityAuditTab(services));
            var res = await tab.AuditAsync();
            Assert.NotNull(res);
            Assert.Equal(OperationOutcome.Unverified, res!.Outcome);
            Assert.Contains("Chưa xác minh", tab.StatusText);
            Assert.DoesNotContain("Đã xác minh", tab.StatusText);
        }
        finally
        {
            Strings.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public async Task ApiSettingsTab_StartButton_StartsApiServer_AndShowsPort()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, _) = MakeServices(0, dir);
        using var tab = CreateHeadless(() => new ApiSettingsTab(services));
        await tab.StartApiAsync();
        Assert.True(services.ApiRunning);
        Assert.True(services.ApiPort > 0);
        await tab.StopApiAsync();
        Assert.False(services.ApiRunning);
    }

    [Fact]
    public async Task BackupRestoreTab_RefreshListsArchives_DisablesUnverifiedButtonsByDefault_AndFailsClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        await using var daemon = new MockDarkLordServer(Secret)
        {
            BackupUnavailable = true,
            RestoreLegacyFlagOnly = true,
        };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_BAK\tdevice\n";
        await File.WriteAllBytesAsync(Path.Combine(dir, "seed.tar.zst"), new byte[] { 1, 2, 3 });

        var prevCulture = Strings.CurrentCulture;
        Strings.CurrentCulture = "vi-VN";
        try
        {
            using var defaultTab = CreateHeadless(() => new BackupRestoreTab(services));
            defaultTab.RefreshList();
            Assert.Contains("seed.tar.zst", defaultTab.ListedFiles);
            Assert.False(defaultTab.IsBackupButtonEnabled);
            Assert.False(defaultTab.IsRestoreButtonEnabled);
            var blocked = await defaultTab.BackupAsync("DEV_BAK");
            Assert.Equal(OperationOutcome.Failed, blocked.Outcome);
            Assert.Equal("BACKUP_UNAVAILABLE", blocked.ErrorCode);

            // When explicitly enabled against an unverified legacy restore daemon, UI displays "Chưa xác minh".
            using var enabledTab = CreateHeadless(() => new BackupRestoreTab(services, enableVerifiedBackupRestore: true));
            var restoreRes = await enabledTab.RestoreAsync("seed.tar.zst", "DEV_BAK");
            Assert.Equal(OperationOutcome.Unverified, restoreRes.Outcome);
            Assert.Contains("Chưa xác minh", enabledTab.StatusText);
            Assert.DoesNotContain("Đã xác minh", enabledTab.StatusText);
        }
        finally
        {
            Strings.CurrentCulture = prevCulture;
        }
    }

    [Fact]
    public async Task AppsScriptsTab_InstallButton_InstallsChosenApk()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var (services, transport) = MakeServices(0, dir);
        using var tab = CreateHeadless(() => new AppsScriptsTab(services));
        var apk = Path.Combine(dir, "x.apk");
        await File.WriteAllTextAsync(apk, "x");
        transport.RunLog.Clear();
        var ok = await tab.InstallAsync(apk, "DEV1");
        Assert.True(ok);
        Assert.Contains(transport.RunLog, c => c.Contains("install"));
    }

    [Fact]
    public async Task DevicesChangeTab_CatalogFilters_AndHotActions_SendRealDaemonRpcs()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret);
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_PRO_1\tdevice\n";

        using var tab = CreateHeadless(() => new DevicesChangeTab(services));
        await tab.RefreshDevicesAsync();

        tab.SelectedBrand = "Xiaomi";
        tab.SelectedOs = "15";
        tab.SelectedCountryIso = "vn";
        tab.SelectedSdkMode = "upward_safe";
        var preview = tab.PreviewRandomProfile();
        Assert.Equal("Xiaomi", preview.Build.Brand, ignoreCase: true);
        Assert.Equal("15", preview.Build.Release);
        Assert.Equal("vn", preview.Telephony.SimCountryIso, ignoreCase: true);

        tab.ProxyInput = "198.51.100.42:1080:user1:pass1";
        var setProxy = await tab.SetProxyAsync();
        Assert.Equal(OperationOutcome.Accepted, setProxy!.Outcome);
        Assert.Equal("SET_PROXY", daemon.LastCommand);

        var clearProxy = await tab.ClearProxyAsync();
        Assert.Equal(OperationOutcome.Accepted, clearProxy!.Outcome);
        Assert.Equal("CLEAR_PROXY", daemon.LastCommand);

        var sim = await tab.ChangeSimOnlyAsync();
        Assert.Equal(OperationOutcome.Accepted, sim!.Outcome);
        Assert.Equal("HOT_UPDATE_SIM", daemon.LastCommand);

        var loc = await tab.ChangeLocationOnlyAsync();
        Assert.Equal(OperationOutcome.Accepted, loc!.Outcome);
        Assert.Equal("HOT_UPDATE_LOCATION", daemon.LastCommand);

        var bat = await tab.ApplyBatteryAsync();
        Assert.Equal(OperationOutcome.Accepted, bat!.Outcome);
        Assert.Equal("SET_BATTERY", daemon.LastCommand);

        var wipe = await tab.WipeOnlyAsync();
        Assert.Equal(OperationOutcome.Accepted, wipe!.Outcome);
        Assert.Equal("WIPE_CLEAN", daemon.LastCommand);
    }

    [Fact]
    public void HostConfig_Load_AcceptsUpperSnakeDarklorAuthSecretKey()
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"darklor-cfg-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tmp, "{\"DARKLOR_AUTH_SECRET\":\"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\",\"Api\":{\"Port\":8899}}");
            var cfg = HostConfig.Load(tmp, requireSecretForLiveDevice: true);
            Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", cfg.DarklorAuthSecret);
            Assert.Equal(8899, cfg.Api.Port);
        }
        finally
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    [Fact]
    public void CatalogFilter_SupportsEditableMultiBrand_PartialModel_AndMultiOs()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, _) = MakeServices(0, dir);
        using var tab = CreateHeadless(() => new DevicesChangeTab(services));

        tab.SelectedBrand = "Samsung, Xiaomi";
        tab.SelectedOs = "14, 15";
        var p1 = tab.PreviewRandomProfile();
        Assert.Contains(p1.Build.Brand, new[] { "Samsung", "Xiaomi" }, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(p1.Build.Release, new[] { "14", "15" });

        tab.SelectedBrand = "xiao";
        tab.SelectedModel = "24129PN74G";
        tab.SelectedOs = "All";
        var p2 = tab.PreviewRandomProfile();
        Assert.Equal("Xiaomi", p2.Build.Brand, ignoreCase: true);
        Assert.Equal("24129PN74G", p2.Build.Model, ignoreCase: true);
    }

    [Fact]
    public async Task PackageManagerForm_LoadsInstalledApps_AndPersistsWipeUninstallLists()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var prefsPath = Path.Combine(dir, "prefs.json");
        var (services, transport) = MakeServices(0, dir);
        transport.ShellResponse = "package:com.zhiliaoapp.musically\npackage:com.facebook.katana\npackage:com.instagram.android\n";

        var prefs = new DarkLor.UI.UiPreferences();
        using var form = CreateHeadless(() => new DarkLor.UI.Forms.PackageManagerForm(services, "DEV_PKG", prefs, prefsPath));
        await form.LoadPackagesAsync();

        Assert.Equal(3, form.InstalledPackages.Count);
        form.AddPackageToWipe("com.zhiliaoapp.musically");
        form.AddPackageToUninstall("com.facebook.katana");

        Assert.Contains("com.zhiliaoapp.musically", form.WipePackages);
        Assert.Contains("com.facebook.katana", form.UninstallPackages);

        var reloaded = DarkLor.UI.UiPreferences.Load(prefsPath);
        Assert.Contains("com.zhiliaoapp.musically", reloaded.WipePackages);
        Assert.Contains("com.facebook.katana", reloaded.UninstallPackages);
    }

    [Fact]
    public async Task DevicesChangeTab_AutoAppliesAdminConfiguredKeybox_OnChange()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            int hostPort;
            using (var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0))
            {
                l.Start();
                hostPort = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            }
            var hostUrl = $"http://127.0.0.1:{hostPort}";
            var hostApp = DarkLor.ProfileServer.ProfileServerApp.Build(new DarkLor.ProfileServer.ProfileServerOptions
            {
                BindUrl = hostUrl,
                DataDir = Path.Combine(dir, "server-data"),
                EnableLivePifRefresh = false,
                CheckKeyboxOnlineCrl = false,
            });
            await hostApp.StartAsync();
            try
            {
                using (var uploader = new DarkLor.Core.Server.ProfileServerClient(hostUrl, string.Empty, Path.Combine(dir, "cache")))
                {
                    var (ok, _, body) = await uploader.UploadKeyboxAsync(BuildValidTestKeyboxXml(), null, checkOnlineCrl: false);
                    Assert.True(ok, body);
                }

                await using var daemon = new MockDarkLordServer(Secret) { CloseOnApplyAndReboot = true };
                await daemon.StartAsync();
                var (services, transport) = MakeServices(daemon.Port, dir);
                transport.DevicesOutput = "List of devices attached\nDEV_AUTO_KB\tdevice\n";

                var prefs = new DarkLor.UI.UiPreferences
                {
                    ProfileServerUrl = hostUrl,
                    AutoApplyKeyboxOnChange = true,
                    AutoApplyPifOnChange = false,
                    WipePackages = ["com.zhiliaoapp.musically"],
                    UninstallPackages = ["com.example.remove"],
                };
                using var tab = CreateHeadless(() => new DevicesChangeTab(services, fleet: null, prefs: prefs));
                await tab.RefreshDevicesAsync();
                var res = await tab.ChangeAsync();

                Assert.NotNull(res);
                Assert.Equal(OperationOutcome.Verified, res!.Outcome);
                Assert.True(daemon.CountCommands("SET_KEYBOX") >= 1);
            }
            finally
            {
                await hostApp.StopAsync();
                await hostApp.DisposeAsync();
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static string BuildValidTestKeyboxXml()
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootReq = new CertificateRequest("CN=Droid CA3, O=Google LLC", rootKey, HashAlgorithmName.SHA256);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var rootCert = rootReq.CreateSelfSigned(now.AddDays(-5), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var leafReq = new CertificateRequest("CN=admin-kb-leaf, O=TEE", leafKey, HashAlgorithmName.SHA256);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        using var leafCert = leafReq.Create(rootCert, now.AddDays(-1), now.AddDays(10), [0x10, 0x20, 0x30, 0x40]);

        return $"""
            <?xml version="1.0"?>
            <AndroidAttestation>
              <NumberOfKeyboxes>1</NumberOfKeyboxes>
              <Keybox DeviceID="admin-test">
                <Key algorithm="ecdsa">
                  <PrivateKey format="pem">{leafKey.ExportECPrivateKeyPem()}</PrivateKey>
                  <CertificateChain>
                    <NumberOfCertificates>2</NumberOfCertificates>
                    <Certificate format="pem">{leafCert.ExportCertificatePem()}</Certificate>
                    <Certificate format="pem">{rootCert.ExportCertificatePem()}</Certificate>
                  </CertificateChain>
                </Key>
              </Keybox>
            </AndroidAttestation>
            """;
    }

    private sealed class FakeAdb : IAdbTransport
    {
        private readonly int _port;
        public string DevicesOutput { get; set; } = "List of devices attached\n";
        public string WaitState { get; set; } = "device";
        public string? ShellResponse { get; set; }
        public List<string> RunLog { get; } = new();
        public FakeAdb(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult(WaitState);
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
        {
            RunLog.Add(args);
            if (args == "devices") return Task.FromResult(DevicesOutput);
            if (ShellResponse != null && args.StartsWith("shell ", StringComparison.Ordinal)) return Task.FromResult(ShellResponse);
            return Task.FromResult("Success");
        }
    }
}
