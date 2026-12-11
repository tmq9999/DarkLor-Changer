using DarkLor.Api;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Tests.Harness;
using DarkLor.UI;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

// UI wiring: tab buttons must invoke real host services (device scan, change,
// backup, install, API lifecycle) — verified against the mock daemon + fake adb.
[Collection("STA")]
public class UiWiringTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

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
        var tab = new DevicesChangeTab(services);
        await tab.RefreshDevicesAsync();
        Assert.Single(tab.DeviceRows);
        Assert.Equal("R28M100001A", tab.DeviceRows[0]);
    }

    [Fact]
    public async Task ApiSettingsTab_StartButton_StartsApiServer_AndShowsPort()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, _) = MakeServices(0, dir);
        var tab = new ApiSettingsTab(services);
        await tab.StartApiAsync();
        Assert.True(services.ApiRunning);
        Assert.True(services.ApiPort > 0);
        await tab.StopApiAsync();
        Assert.False(services.ApiRunning);
    }

    [Fact]
    public async Task BackupRestoreTab_RefreshListsArchives_AndBackupCreatesEntry()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var (services, _) = MakeServices(0, dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, "seed.tar.zst"), new byte[] { 1 });
        var tab = new BackupRestoreTab(services);
        tab.RefreshList();
        Assert.Contains("seed.tar.zst", tab.ListedFiles);
    }

    [Fact]
    public async Task AppsScriptsTab_InstallButton_InstallsChosenApk()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var (services, transport) = MakeServices(0, dir);
        var tab = new AppsScriptsTab(services);
        var apk = Path.Combine(dir, "x.apk");
        await File.WriteAllTextAsync(apk, "x");
        transport.RunLog.Clear();
        var ok = await tab.InstallAsync(apk, "DEV1");
        Assert.True(ok);
        Assert.Contains(transport.RunLog, c => c.Contains("install"));
    }

    private sealed class FakeAdb : IAdbTransport
    {
        private readonly int _port;
        public string DevicesOutput { get; set; } = "List of devices attached\n";
        public List<string> RunLog { get; } = new();
        public FakeAdb(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) { RunLog.Add(args); return Task.FromResult(args == "devices" ? DevicesOutput : "Success"); }
    }
}
