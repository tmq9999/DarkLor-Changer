using DarkLor.Core;
using DarkLor.Core.Models;
using DarkLor.Core.Offer;
using Xunit;
using Xunit.Abstractions;

namespace DarkLor.DeviceTests;

// Opt-in live scan against a real phone (no writes; BACKUP_STREAM + STATUS only).
// Env: DARKLOR_DEVICE_TEST_SERIAL + DARKLOR_AUTH_SECRET (or DARKLOR_AUTH_SECRET_FILE).
public class LiveOfferDeviceTests
{
    private readonly ITestOutputHelper _out;
    public LiveOfferDeviceTests(ITestOutputHelper o) => _out = o;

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
    public async Task OfferScan_ReadsEligibilityAndTokens_FromLiveDevice()
    {
        var serial = Environment.GetEnvironmentVariable("DARKLOR_DEVICE_TEST_SERIAL")!.Trim();
        var secret = ResolveSecret();
        var backupRoot = Path.Combine(Path.GetTempPath(), "darklor-device-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupRoot);

        var config = new HostConfig { DarklorAuthSecret = secret, BackupRoot = backupRoot };
        await using var services = new HostServices(config);
        var svc = new OfferLinkService(services.Backend);

        var result = await svc.ScanAsync(serial);

        _out.WriteLine($"serial  = {result.Serial}");
        _out.WriteLine($"model   = {result.Model}  in_offer_list = {result.ModelInOfferList}");
        _out.WriteLine($"backup  = {result.BackupBytes} bytes  sha256 = {result.Sha256}");
        _out.WriteLine($"f1      = {result.Eligibility?.F1}  ({result.Eligibility?.F1Meaning})");
        _out.WriteLine($"f5      = {result.Eligibility?.F5}");
        _out.WriteLine($"f6_len  = {result.Eligibility?.F6Length}");
        _out.WriteLine($"email   = {result.Eligibility?.Email}");
        _out.WriteLine($"tokens  = {result.Tokens.Count}");
        foreach (var t in result.Tokens)
            _out.WriteLine($"  token -> {OfferLinkService.BuildOfferUrl(t)}");
        foreach (var h in result.Hits.Take(60))
            _out.WriteLine($"  hit[{h.Kind}] {h.Member} :: {h.Value}");
        _out.WriteLine($"  planOffers = {result.PlanOffers.Count}");
        foreach (var p in result.PlanOffers.Take(40))
            _out.WriteLine($"    plan: {p}");
    }

    // AI Pro trial flow: OPEN_URL https://one.google.com/ai -> wait -> scan.
    // Compares PlanOffers/eligibility before vs after the /ai trigger.
    [HardwareDeviceFact]
    public async Task OfferFlow_AiTrial_TriggersAndRescans()
    {
        var serial = Environment.GetEnvironmentVariable("DARKLOR_DEVICE_TEST_SERIAL")!.Trim();
        var secret = ResolveSecret();
        var backupRoot = Path.Combine(Path.GetTempPath(), "darklor-device-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backupRoot);

        var config = new HostConfig { DarklorAuthSecret = secret, BackupRoot = backupRoot };
        await using var services = new HostServices(config);
        var svc = new OfferLinkService(services.Backend);

        var before = await svc.ScanAsync(serial);
        _out.WriteLine($"[before] f1={before.Eligibility?.F1} tokens={before.Tokens.Count} planOffers={before.PlanOffers.Count}");

        var flow = await svc.RunFlowAsync(serial, trigger: true, open: false, waitSeconds: 25, flow: "ai");
        _out.WriteLine($"[flow] triggered={flow.Triggered} url={flow.TriggerUrl}");
        _out.WriteLine($"[after] model={flow.Scan.Model} in_offer_list={flow.Scan.ModelInOfferList}");
        _out.WriteLine($"[after] f1={flow.Scan.Eligibility?.F1} ({flow.Scan.Eligibility?.F1Meaning}) f5={flow.Scan.Eligibility?.F5} f6_len={flow.Scan.Eligibility?.F6Length}");
        _out.WriteLine($"[after] tokens={flow.Scan.Tokens.Count}");
        foreach (var tok in flow.Scan.Tokens)
            _out.WriteLine($"  token -> {OfferLinkService.BuildOfferUrl(tok)}");
        _out.WriteLine($"[after] planOffers={flow.Scan.PlanOffers.Count}");
        foreach (var p in flow.Scan.PlanOffers.Take(60))
            _out.WriteLine($"    plan: {p}");
    }
}
