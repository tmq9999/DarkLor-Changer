using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Catalog;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Server;
using DarkLor.ProfileServer;
using Xunit;

namespace DarkLor.Tests;

public class ProfileServerAndAuditGateTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "shared", "catalogs", "audited-profiles.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root containing shared/catalogs/audited-profiles.json");
    }

    private static DeviceCatalogEntry MakeValidXiaomi15() => new()
    {
        Brand = "Xiaomi",
        Manufacturer = "Xiaomi",
        Model = "24129PN74G",
        MarketName = "Xiaomi 15",
        Device = "dada",
        Product = "dada_global",
        Board = "sun",
        Hardware = "qcom",
        Platform = "sun",
        SocManufacturer = "Qualcomm",
        SocModel = "SM8750",
        SocFamily = "Snapdragon",
        SocMachine = "SM8750",
        SocRevision = "2.0",
        SocId = "618",
        Bootloader = "unknown",
        Baseband = "MPSS.DE.7.0-01189.2-LANAI_GEN_PACK-1.69396.16",
        Release = "16",
        Sdk = 36,
        FirstApiLevel = 35,
        SecurityPatch = "2026-08-01",
        BuildId = "BP2A.250605.031.A3",
        DisplayId = "BP2A.250605.031.A3",
        Incremental = "16OS3.1.260818.163014618.QCPEGL.S",
        Description = "dada_global-user 16 BP2A.250605.031.A3 16OS3.1.260818.163014618.QCPEGL.S release-keys",
        Flavor = "dada_global-user",
        Host = "pangu-build-component-system-712041",
        Date = "Tue Aug 18 11:50:03 UTC 2026",
        DateUtc = "1787053803",
        Fingerprint = "Xiaomi/dada_global/dada:16/BP2A.250605.031.A3/16OS3.1.260818.163014618.QCPEGL.S:user/release-keys",
        KernelRelease = "6.6.118-android15-8-ge56cf6b09cca-ab15511674-4k",
        KernelVersion = "#1 SMP PREEMPT Tue Aug 18 11:42:10 UTC 2026",
        CpuHardware = "Qualcomm Technologies, Inc SM8750",
        CpuModelName = "Qualcomm Oryon",
        CpuImplementer = "0x51",
        CpuPartLittle = "0x001",
        CpuPartBig = "0x001",
        CpuVariant = "0x2",
        CpuRevision = "1",
        MemTotalMb = 12288,
        GlVendor = "Qualcomm",
        GlRenderer = "Adreno (TM) 830",
        GlVersion = "OpenGL ES 3.2 V@0800.11",
        VkVendorId = "0x5143",
        VkDeviceId = "0x43050a01",
        VkDeviceName = "Adreno (TM) 830",
        HwEgl = "adreno",
        HwVulkan = "adreno",
        HwGralloc = "sun",
        HwKeystore = "default",
        RilImpl = "Qualcomm RIL 1.0",
        SensorDefaultVendor = "Qualcomm",
        Provenance = "official_ota",
    };

    [Fact]
    public void AuditGate_AcceptsLiveSeededOfficialOtaCatalog_AndFreshPixelBetaPif()
    {
        var root = FindRepoRoot();
        var catPath = Path.Combine(root, "shared", "catalogs", "audited-profiles.json");
        var pifPath = Path.Combine(root, "shared", "pif", "pixel_beta_latest.json");

        var repo = new CatalogRepository(catPath);
        var report = ProfileAuditGate.AuditCatalog(repo.Devices);
        Assert.True(report.Passed, $"Audit failed: {string.Join("; ", report.Failures.SelectMany(f => f.Errors))}");
        Assert.True(report.TotalCount >= 5);

        var pifErrors = ProfileAuditGate.AuditPifJson(File.ReadAllText(pifPath));
        Assert.Empty(pifErrors);
    }

    [Fact]
    public void Xiaomi17Series_Including17T_PassStrictAuditAndGenerateValidProfiles()
    {
        var root = FindRepoRoot();
        var auditedRepo = new CatalogRepository(Path.Combine(root, "shared", "catalogs", "audited-profiles.json"));
        var fullRepo = new CatalogRepository(Path.Combine(root, "shared", "catalogs", "device-profiles.json"));

        (string Model, string MarketName, string Device, string SocModel)[] expected =
        [
            ("25113PN0EG", "Xiaomi 17", "pudding", "SM8850"),
            ("25098PN5AC", "Xiaomi 17 Pro", "pandora", "SM8850"),
            ("2509FPN0BC", "Xiaomi 17 Pro Max", "popsicle", "SM8850"),
            ("2605EPN8EC", "Xiaomi 17 Max", "byron", "SM8850"),
            ("2512BPNDAG", "Xiaomi 17 Ultra", "nezha", "SM8850"),
            ("2602DPT53G", "Xiaomi 17T", "chagall", "MT6899"),
            ("2602EPTC0G", "Xiaomi 17T Pro", "warhol", "MT6993"),
        ];

        var gen = new ProfileCoherenceGenerator(fullRepo);
        var rng = new Random(1717);
        foreach (var (model, market, device, soc) in expected)
        {
            var auditedMatches = auditedRepo.Devices.Where(d => d.Model == model).ToList();
            Assert.NotEmpty(auditedMatches);
            foreach (var entry in auditedMatches)
            {
                Assert.Equal(market, entry.MarketName);
                Assert.Equal(device, entry.Device);
                Assert.Equal(soc, entry.SocModel);
                Assert.Empty(ProfileAuditGate.AuditEntry(entry, requireProvenance: true));
            }

            var profile = gen.Generate(new ProfileFilter { Brand = "Xiaomi", Model = model, CountryIso = "us" }, rng);
            Assert.Equal(model, profile.Build.Model);
            Assert.Equal(device, profile.Build.Device);
            Assert.Equal(soc, profile.Build.SocModel);
            var validation = ProfileValidator.Validate(profile, strictProvenance: true);
            Assert.True(validation.IsValid, $"{model} failed validation: {string.Join("; ", validation.Errors)}");
        }
    }

    [Fact]
    public void AuditGate_RejectsSynthetic_Placeholders_Duplicates_SdkMismatch_CpuMismatch_AndStalePif()
    {
        var valid = MakeValidXiaomi15();
        Assert.Empty(ProfileAuditGate.AuditEntry(valid));

        // 1. synthetic provenance
        var synth = valid with { Provenance = "synthetic" };
        Assert.Contains(ProfileAuditGate.AuditEntry(synth), e => e.Contains("provenance"));

        // 2. placeholder -0-g0 kernel
        var badKernel = valid with { KernelRelease = "6.1.0-android14-0-g0" };
        Assert.Contains(ProfileAuditGate.AuditEntry(badKernel), e => e.Contains("kernel_release"));

        // 3. synthetic baseband == platform-incremental
        var badBaseband = valid with { Baseband = $"{valid.Platform}-{valid.Incremental}" };
        Assert.Contains(ProfileAuditGate.AuditEntry(badBaseband), e => e.Contains("baseband"));

        // 4. synthetic bootloader == incremental
        var badBootloader = valid with { Bootloader = valid.Incremental };
        Assert.Contains(ProfileAuditGate.AuditEntry(badBootloader), e => e.Contains("bootloader"));

        // 5. build_id prefix conflicts with SDK (AP3A is A15, not A16/36)
        var badSdkId = valid with
        {
            BuildId = "AP3A.240905.015.A2",
            Fingerprint = $"Xiaomi/dada_global/dada:16/AP3A.240905.015.A2/{valid.Incremental}:user/release-keys",
        };
        Assert.Contains(ProfileAuditGate.AuditEntry(badSdkId), e => e.Contains("conflicts with sdk=36"));

        // 6. Qualcomm device carrying Samsung Mongoose 0x53 / 0x002
        var badCpu = valid with { CpuImplementer = "0x53", CpuPartBig = "0x002" };
        Assert.Contains(ProfileAuditGate.AuditEntry(badCpu), e => e.Contains("Samsung Mongoose"));

        // 7. duplicate fingerprint in catalog
        var dupReport = ProfileAuditGate.AuditCatalog([valid, valid]);
        Assert.False(dupReport.Passed);
        Assert.Contains(dupReport.Failures.SelectMany(f => f.Errors), e => e.Contains("duplicate fingerprint"));

        // 8. stale PIF (> 11 months)
        var stalePif = """{"FINGERPRINT":"google/panther/panther:15/AP3A.241005.015/123:user/release-keys","SECURITY_PATCH":"2024-01-05"}""";
        var pifErrs = ProfileAuditGate.AuditPifJson(stalePif, new DateOnly(2026, 12, 13));
        Assert.Contains(pifErrs, e => e.Contains("stale PIF"));
    }

    [Fact]
    public void PinA13_SelectsRealAndroid13Record_WithoutManglingNonA13Fingerprint()
    {
        var root = FindRepoRoot();
        var auditedRepo = new CatalogRepository(Path.Combine(root, "shared", "catalogs", "audited-profiles.json"));
        var gen = new ProfileCoherenceGenerator(auditedRepo);

        var profile = gen.Generate(new ProfileFilter
        {
            Brand = "Xiaomi",
            Model = "24129PN74G", // Xiaomi 15 has no A13 -> must pick real A13 (Xiaomi 13) instead of mangling dada:15/ to dada:13/!
            Os = "15",
            SdkSpoofMode = SdkSpoofMode.PinA13,
        }, new Random(42));

        Assert.Equal(SdkSpoofMode.PinA13, profile.Build.SdkSpoofMode);
        Assert.Equal("13", profile.Build.Release);
        Assert.Equal(33, profile.Build.Sdk);
        Assert.Contains(":13/", profile.Build.Fingerprint);
        Assert.DoesNotContain("dada", profile.Build.Fingerprint); // never mangled Xiaomi 15!
        Assert.Contains(auditedRepo.Devices, d => d.Sdk == 33 && d.Fingerprint == profile.Build.Fingerprint);
    }

    [Fact]
    public async Task ProfileServer_EnforcesBearerAuth_ServesAuditedCatalogPifAndKeybox_IngestsRealDumps_AndCachesOffline()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "darklor-pserver-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var root = FindRepoRoot();
            var catalogPath = Path.Combine(tmpDir, "audited-profiles.json");
            var pifPath = Path.Combine(tmpDir, "pif.json");
            var cacheDir = Path.Combine(tmpDir, "client-cache");
            File.Copy(Path.Combine(root, "shared", "catalogs", "audited-profiles.json"), catalogPath);
            File.Copy(Path.Combine(root, "shared", "pif", "pixel_beta_latest.json"), pifPath);

            const string token = "test-darklor-secret-token-2026";
            // Use ephemeral free TCP port on loopback
            int port;
            using (var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                l.Start();
                port = ((IPEndPoint)l.LocalEndpoint).Port;
            }

            var baseUrl = $"http://127.0.0.1:{port}";
            var app = ProfileServerApp.Build(new ProfileServerOptions
            {
                BindUrl = baseUrl,
                BearerToken = token,
                CatalogPath = catalogPath,
                PifPath = pifPath,
                ActiveKeyboxPath = null,
                EnableLivePifRefresh = false,
                CheckKeyboxOnlineCrl = false,
            });
            await app.StartAsync();

            try
            {
                // 1. Unauthorized call rejected with 401
                using (var rawHttp = new HttpClient())
                {
                    var unauth = await rawHttp.GetAsync($"{baseUrl}/v1/catalog/profiles");
                    Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

                    var health = await rawHttp.GetAsync($"{baseUrl}/v1/health");
                    Assert.Equal(HttpStatusCode.OK, health.StatusCode);
                }

                // 2. Authorized client pulls audited catalog + PIF + verifies SHA-256 manifest
                using var client = new ProfileServerClient(baseUrl, token, cacheDir);
                var (profiles, syncRes) = await client.FetchCatalogAsync();
                Assert.True(syncRes.FromServer);
                Assert.True(profiles.Count >= 5);
                Assert.False(string.IsNullOrWhiteSpace(syncRes.ManifestSha256));

                var (pifJson, pifFromServer) = await client.FetchLatestPifAsync();
                Assert.True(pifFromServer);
                Assert.Empty(ProfileAuditGate.AuditPifJson(pifJson));

                // 3. No active keybox configured -> cleanly returns null
                var (kb, kbFromServer) = await client.FetchActiveKeyboxAsync();
                Assert.True(kbFromServer);
                Assert.Null(kb);

                // 4. POST /v1/ingest/dump rejects synthetic record with 422
                var syntheticDump = MakeValidXiaomi15() with
                {
                    Provenance = "synthetic",
                    Incremental = "FAKE.001",
                    Fingerprint = "Xiaomi/dada_global/dada:16/BP2A.250605.031.A3/FAKE.001:user/release-keys",
                };
                var (okSynth, statusSynth, _) = await client.IngestDumpAsync(syntheticDump);
                Assert.False(okSynth);
                Assert.Equal(422, statusSynth);

                // 5. POST /v1/ingest/dump accepts genuine real_device_dump record (201) and rejects duplicate (409)
                var realDump = MakeValidXiaomi15() with
                {
                    Provenance = "real_device_dump",
                    Model = "24129PN74C",
                    Product = "dada",
                    Incremental = "OS3.0.305.0.WOCCNXM",
                    Fingerprint = "Xiaomi/dada/dada:16/BP2A.250605.031.A3/OS3.0.305.0.WOCCNXM:user/release-keys",
                    Description = "dada-user 16 BP2A.250605.031.A3 OS3.0.305.0.WOCCNXM release-keys",
                };
                var (okReal, statusReal, _) = await client.IngestDumpAsync(realDump);
                Assert.True(okReal);
                Assert.Equal(201, statusReal);

                var (okDup, statusDup, _) = await client.IngestDumpAsync(realDump);
                Assert.False(okDup);
                Assert.Equal(409, statusDup);

                // Verify count increased by 1
                var (profilesAfter, _) = await client.FetchCatalogAsync();
                Assert.Equal(profiles.Count + 1, profilesAfter.Count);
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }

            // 6. Server is now OFFLINE -> client seamlessly falls back to verified local disk cache!
            using var offlineClient = new ProfileServerClient(baseUrl, token, cacheDir);
            var (cachedProfiles, cachedRes) = await offlineClient.FetchCatalogAsync();
            Assert.False(cachedRes.FromServer);
            Assert.True(cachedProfiles.Count >= 6);
            var (cachedPif, cachedPifServer) = await offlineClient.FetchLatestPifAsync();
            Assert.False(cachedPifServer);
            Assert.Empty(ProfileAuditGate.AuditPifJson(cachedPif));
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }
}
