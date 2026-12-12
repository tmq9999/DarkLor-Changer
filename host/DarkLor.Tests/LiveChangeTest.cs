using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using Xunit;
using Xunit.Abstractions;

namespace DarkLor.Tests;

// Live end-to-end: generate a coherent profile and APPLY_AND_REBOOT on the real device.
public class LiveChangeTest
{
    private sealed class PreForwardedTransport : IAdbTransport
    {
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(8899);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
    }

    private readonly ITestOutputHelper _out;
    public LiveChangeTest(ITestOutputHelper o) => _out = o;

    [Fact]
    public async Task Change_AppliesCoherentProfile_AndReboots()
    {
        var secret = System.IO.File.ReadAllText(@"C:\Users\tranm\.darklor_secret_backup.txt").Trim();
        var config = new HostConfig { DarklorAuthSecret = secret, BackupRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dlbak") };
        System.IO.Directory.CreateDirectory(config.BackupRoot);
        var services = new HostServices(config, _ => new PreForwardedTransport());
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", CountryIso = "us" }, new Random(7));
        _out.WriteLine($"target model: {profile.Build.Brand} {profile.Build.Model} / {profile.Telephony.SimOperatorName}");
        _out.WriteLine($"fingerprint: {profile.Build.Fingerprint}");
        Assert.True(ProfileValidator.Validate(profile).IsValid);

        var result = await services.Backend.WriteAsync("2173758730027ece", "change", async (client, ct) =>
            await client.ApplyAndRebootAsync(profile, new WipeSpec { Mode = "standard" }, ProxyAction.Keep, null, TimeSpan.FromMinutes(3), ct), CancellationToken.None);
        _out.WriteLine($"apply accepted={result.Accepted} err={result.ErrorCode}");
        Assert.True(result.Accepted, result.Message);
    }
}
