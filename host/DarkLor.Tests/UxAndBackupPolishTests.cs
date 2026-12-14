using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Scrcpy;
using DarkLor.Tests.Harness;
using DarkLor.UI;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

[Collection("STA")]
public class UxAndBackupPolishTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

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

    [Theory]
    [InlineData("samsung", "sámung")]
    [InlineData("samsung", "sám")]
    [InlineData("google", "gôgle")]
    [InlineData("Pixel 11 Pro", "pĩel")]
    [InlineData("oppo", "ôpp")]
    [InlineData("oneplus", "oneplú")]
    [InlineData("motorola", "mổtola")]
    [InlineData("acer", "acẻ")]
    [InlineData("realme", "rêalm")]
    [InlineData("huawei", "huăei")]
    [InlineData("Xiaomi", "xiàomi")]
    [InlineData("VN — Viet Nam", "việt nam")]
    public void VietnameseTextMatcher_ToleratesTelexAndDiacritics(string candidate, string query)
    {
        Assert.True(VietnameseTextMatcher.MatchesContains(candidate, query),
            $"Expected '{candidate}' to match Vietnamese IME query '{query}'");
    }

    [Fact]
    public void DevicesChangeTab_VietnameseImeFilters_MatchCatalogAndCountryWithoutThrowing()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        var (services, _) = MakeServices(0, dir);
        using var tab = CreateHeadless(() => new DevicesChangeTab(services));

        tab.SelectedBrand = "sámung";
        tab.SelectedCountryIso = "việt nam";
        var pSamsung = tab.PreviewRandomProfile();
        Assert.Equal("samsung", pSamsung.Build.Brand, ignoreCase: true);
        Assert.Equal("vn", pSamsung.Telephony.SimCountryIso, ignoreCase: true);

        tab.SelectedBrand = "gôgle";
        tab.SelectedModel = "pĩel";
        var pGoogle = tab.PreviewRandomProfile();
        Assert.Equal("google", pGoogle.Build.Brand, ignoreCase: true);
        Assert.Contains("Pixel", pGoogle.Build.MarketName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ProfileCoherenceGenerator_ProducesAuthenticUppercaseOemHardwareSerials()
    {
        var rng = new Random(20261214);
        var samsung = ProfileCoherenceGenerator.MakeHardwareSerial("samsung", "SM-S928B", rng);
        Assert.Equal(11, samsung.Length);
        Assert.Matches("^(R58|RF8|R3C|R5C)X[1-9ABC][A-Z0-9]{6}$", samsung);

        var pixel11 = ProfileCoherenceGenerator.MakeHardwareSerial("google", "Pixel 11 Pro", rng);
        Assert.Equal(14, pixel11.Length);
        Assert.Matches("^6[6789ABC][0-2][0-9](1FD|1JE|1AP)[A-Z]{2}[0-9]{5}$", pixel11);

        var pixel10 = ProfileCoherenceGenerator.MakeHardwareSerial("google", "Pixel 10 Pro", rng);
        Assert.Equal(14, pixel10.Length);
        Assert.StartsWith("5", pixel10, StringComparison.Ordinal);

        var xiaomi = ProfileCoherenceGenerator.MakeHardwareSerial("Xiaomi", "2602DPT53G", rng);
        Assert.Equal(12, xiaomi.Length);
        Assert.Matches("^[0-9A-Z]{12}$", xiaomi);
        Assert.Contains(xiaomi, c => c >= 'G' && c <= 'Z');
    }

    [Fact]
    public async Task DevicesChangeTab_PreviewThenChange_PreservesExactStagedProfile_AndDefaultsToModeNone()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret) { CloseOnApplyAndReboot = true };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_STAGED_1\tdevice\n";

        using var tab = CreateHeadless(() => new DevicesChangeTab(services));
        await tab.RefreshDevicesAsync();

        var preview = tab.PreviewRandomProfile();
        var firstRes = await tab.ChangeAsync();
        Assert.NotNull(firstRes);
        Assert.Equal(OperationOutcome.Verified, firstRes!.Outcome);
        Assert.Equal("none", daemon.LastWipeMode);

        var applied = tab.LastGeneratedProfile!;
        Assert.Equal(preview.Meta.ProfileId, applied.Meta.ProfileId);
        Assert.Equal(preview.Build.Model, applied.Build.Model);
        Assert.Equal(preview.Telephony.Imei0, applied.Telephony.Imei0);
        Assert.Equal(preview.Hardware.SerialNo, applied.Hardware.SerialNo);

        // Next ChangeAsync() without clicking PreviewRandomProfile() generates a fresh distinct profile.
        var secondRes = await tab.ChangeAsync();
        Assert.NotNull(secondRes);
        Assert.Equal(OperationOutcome.Verified, secondRes!.Outcome);
        Assert.NotEqual(preview.Meta.ProfileId, tab.LastGeneratedProfile!.Meta.ProfileId);

        // Explicit Change + Wipe sends mode="deep".
        var deepRes = await tab.ChangeWithOverrideAsync(randomFresh: false, deepWipe: true);
        Assert.NotNull(deepRes);
        Assert.Equal("deep", daemon.LastWipeMode);
    }

    [Fact]
    public async Task DevicesChangeTab_BusyLock_IgnoresOverlappingRapidChangeRequests()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        await using var daemon = new MockDarkLordServer(Secret)
        {
            CloseOnApplyAndReboot = true,
            DelayCommand = "APPLY_AND_REBOOT",
            DelayDuration = TimeSpan.FromMilliseconds(250),
        };
        await daemon.StartAsync();
        var (services, transport) = MakeServices(daemon.Port, dir);
        transport.DevicesOutput = "List of devices attached\nDEV_LOCK_1\tdevice\n";

        using var tab = CreateHeadless(() => new DevicesChangeTab(services));
        await tab.RefreshDevicesAsync();

        var inFlight = tab.ChangeAsync();
        var deadline = DateTimeOffset.UtcNow.AddSeconds(2);
        while (!tab.IsBusy && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(tab.IsBusy);
        Assert.False(tab.IsActionButtonEnabled);

        var dup1 = await tab.ChangeAsync();
        var dup2 = await tab.ChangeWithOverrideAsync(randomFresh: true, deepWipe: false);
        Assert.Equal("OPERATION_BUSY", dup1?.ErrorCode);
        Assert.Equal("OPERATION_BUSY", dup2?.ErrorCode);

        var final = await inFlight;
        Assert.Equal(OperationOutcome.Verified, final!.Outcome);
        Assert.False(tab.IsBusy);
        Assert.True(tab.IsActionButtonEnabled);
        Assert.Equal(1, daemon.CountCommands("APPLY_AND_REBOOT"));
    }

    [Fact]
    public void MainForm_UsesLightTheme_FullDockBackupTab_AndZeroDuplicateButtons()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Assert.False(DarkLorTheme.IsDarkFill(DarkLorTheme.BgWindow));
                Assert.False(DarkLorTheme.IsDarkFill(DarkLorTheme.BgSurface));

                using var form = new MainForm();
                form.CreateControl();

                var allControls = EnumerateControls(form).ToList();
                var buttons = allControls.OfType<Button>().ToList();
                Assert.NotEmpty(buttons);

                string[] removedDuplicates =
                [
                    "Change ALL", "Random + Change ALL", "Change + Deep Wipe ALL",
                    "Remote Device", "Tác vụ hàng loạt ▾", "Chỉ Wipe ngay",
                ];
                foreach (var banned in removedDuplicates)
                    Assert.DoesNotContain(buttons, b => b.Text.Equals(banned, StringComparison.OrdinalIgnoreCase));

                Assert.Single(buttons, b => b.Text.StartsWith("Package Manager", StringComparison.OrdinalIgnoreCase));

                foreach (var btn in buttons)
                {
                    if (DarkLorTheme.IsDarkFill(btn.BackColor))
                        Assert.Equal(Color.White, btn.ForeColor);
                    else
                        Assert.Equal(DarkLorTheme.TextPrimary, btn.ForeColor);
                }

                var backupTab = allControls.OfType<BackupRestoreTab>().Single();
                Assert.Equal(DockStyle.Fill, backupTab.Dock);
                Assert.True(backupTab.IsBackupButtonEnabled);
                Assert.True(backupTab.IsRestoreButtonEnabled);
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA thread hung");
        Assert.Null(error);
    }

    [Fact]
    public void H264Decoder_InitializesLibavcodec_ForScrcpyViewer()
    {
        Assert.NotNull(DarkLorTheme.ResolveAssetPath("scrcpy-server.jar"));
        using var decoder = new H264Decoder();
        decoder.Open();
        Assert.Equal("sw:libavcodec", decoder.Backend);
    }

    private static IEnumerable<Control> EnumerateControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in EnumerateControls(c))
                yield return child;
        }
    }

    private sealed class FakeAdb : IAdbTransport
    {
        private readonly int _port;
        public string DevicesOutput { get; set; } = "List of devices attached\n";
        public FakeAdb(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
            => Task.FromResult(args == "devices" ? DevicesOutput : "Success");
    }
}
