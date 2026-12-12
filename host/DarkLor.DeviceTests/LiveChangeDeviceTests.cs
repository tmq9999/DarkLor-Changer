using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using Xunit;
using Xunit.Abstractions;

namespace DarkLor.DeviceTests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class HardwareDeviceFactAttribute : FactAttribute
{
    public HardwareDeviceFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DARKLOR_DEVICE_TEST_SERIAL")))
        {
            Skip = "Hardware device tests are skipped by default. Set DARKLOR_DEVICE_TEST_SERIAL and DARKLOR_AUTH_SECRET to run against an explicit device.";
        }
    }
}

// Opt-in hardware integration tests (excluded from DarkLorChanger.sln).
// Requires explicit environment configuration:
//   DARKLOR_DEVICE_TEST_SERIAL       - target ADB serial (required; test skips if unset)
//   DARKLOR_AUTH_SECRET              - 64-hex HMAC secret (or DARKLOR_AUTH_SECRET_FILE)
//   DARKLOR_DEVICE_TEST_FORWARD_PORT - optional pre-forwarded local TCP port
public class LiveChangeDeviceTests
{
    private sealed class PreForwardedTransport : IAdbTransport
    {
        private readonly int _port;
        public PreForwardedTransport(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
    }

    private readonly ITestOutputHelper _out;
    public LiveChangeDeviceTests(ITestOutputHelper o) => _out = o;

    private static string ResolveSecret()
    {
        var secret = Environment.GetEnvironmentVariable("DARKLOR_AUTH_SECRET");
        if (!string.IsNullOrWhiteSpace(secret)) return secret.Trim();
        var secretFile = Environment.GetEnvironmentVariable("DARKLOR_AUTH_SECRET_FILE");
        if (!string.IsNullOrWhiteSpace(secretFile) && File.Exists(secretFile))
            return File.ReadAllText(secretFile).Trim();
        throw new InvalidOperationException("Set DARKLOR_AUTH_SECRET or DARKLOR_AUTH_SECRET_FILE before running hardware device tests.");
    }

    [HardwareDeviceFact]
    public async Task Change_AppliesCoherentProfile_Reboots_AndVerifiesReadback()
    {
        var serial = Environment.GetEnvironmentVariable("DARKLOR_DEVICE_TEST_SERIAL")!.Trim();
        var secret = ResolveSecret();
        var backupRoot = Path.Combine(Path.GetTempPath(), "darklor-device-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupRoot);

        Func<string, IAdbTransport>? transportFactory = null;
        var portEnv = Environment.GetEnvironmentVariable("DARKLOR_DEVICE_TEST_FORWARD_PORT");
        if (int.TryParse(portEnv, out var preForwardedPort) && preForwardedPort > 0)
        {
            transportFactory = _ => new PreForwardedTransport(preForwardedPort);
        }

        var config = new HostConfig { DarklorAuthSecret = secret, BackupRoot = backupRoot };
        await using var services = new HostServices(config, transportFactory);
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { CountryIso = "us" });
        _out.WriteLine($"target model: {profile.Build.Brand} {profile.Build.Model} / {profile.Telephony.SimOperatorName}");
        _out.WriteLine($"fingerprint: {profile.Build.Fingerprint}");
        Assert.True(ProfileValidator.Validate(profile).IsValid);

        var result = await services.Backend.ChangeAndVerifyAsync(
            serial,
            profile,
            new WipeSpec { Mode = "standard" },
            ProxyAction.Keep,
            null,
            TimeSpan.FromMinutes(3));
        _out.WriteLine($"outcome={result.Outcome} err={result.ErrorCode} msg={result.Message}");
        Assert.Equal(OperationOutcome.Verified, result.Outcome);
    }
}
