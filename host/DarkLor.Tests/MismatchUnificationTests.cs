using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Proxy;
using DarkLor.Core.Server;
using DarkLor.ProfileServer;
using DarkLor.Tests.Harness;
using DarkLor.UI;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

[Collection("STA")]
public class MismatchUnificationTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";

    private static T CreateHeadless<T>(Func<T> factory)
    {
        var prev = WindowsFormsSynchronizationContext.AutoInstall;
        WindowsFormsSynchronizationContext.AutoInstall = false;
        try { return factory(); }
        finally { WindowsFormsSynchronizationContext.AutoInstall = prev; }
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
    public void ProfileKvEncoder_EmitsDeviceName_IntegrityIdentityMode_AndSdkAllowlists_AndKeepsLegacyJsonCompat()
    {
        var sample = ProfileV1.CreateSample();
        var kvDefault = ProfileKvEncoder.Encode(sample);
        Assert.Contains("IDENTIFIERS_DEVICE_NAME=Xiaomi 15\n", kvDefault);
        Assert.Contains("INTEGRITY_IDENTITY_MODE=unified\n", kvDefault);
        Assert.Contains($"META_VERIFIED_BOOT_HASH={sample.Meta.VerifiedBootHash}\n", kvDefault);
        Assert.DoesNotContain("BUILD_JAVA_SDK_ALLOWLIST=", kvDefault);

        // DeviceName fallback: Identifiers.DeviceName -> Build.MarketName -> Build.Model.
        var fallbackMarket = sample with { Identifiers = sample.Identifiers with { DeviceName = "" } };
        Assert.Contains("IDENTIFIERS_DEVICE_NAME=Xiaomi 15\n", ProfileKvEncoder.Encode(fallbackMarket));

        var fallbackModel = sample with
        {
            Identifiers = sample.Identifiers with { DeviceName = "" },
            Build = sample.Build with { MarketName = "" },
        };
        Assert.Contains($"IDENTIFIERS_DEVICE_NAME={sample.Build.Model}\n", ProfileKvEncoder.Encode(fallbackModel));

        // Explicit pif_split + unified_strict + native & java allowlists.
        var configured = sample with
        {
            Identifiers = sample.Identifiers with { IntegrityIdentityMode = "PIF_SPLIT" },
            Build = sample.Build with
            {
                NativeSdkPropPackages = ["com.example.sdk", "com.darklor.audit"],
                JavaSdkAllowlist = ["com.google.android.apps.subscriptions.red"],
            },
        };
        var kvConfigured = ProfileKvEncoder.Encode(configured);
        Assert.Contains("INTEGRITY_IDENTITY_MODE=pif_split\n", kvConfigured);
        Assert.Contains("BUILD_NATIVE_SDK_PROP_PACKAGES=com.example.sdk,com.darklor.audit\n", kvConfigured);
        Assert.Contains("BUILD_JAVA_SDK_ALLOWLIST=com.google.android.apps.subscriptions.red\n", kvConfigured);

        var strictConfigured = sample with { Identifiers = sample.Identifiers with { IntegrityIdentityMode = "UNIFIED_STRICT" } };
        Assert.Contains("INTEGRITY_IDENTITY_MODE=unified_strict\n", ProfileKvEncoder.Encode(strictConfigured));

        // Validation rejects invalid mode or injection chars in DeviceName / JavaSdkAllowlist.
        var badMode = sample with { Identifiers = sample.Identifiers with { IntegrityIdentityMode = "invalid_mode" } };
        var badDeviceName = sample with { Identifiers = sample.Identifiers with { DeviceName = "Bad\nEVIL=1" } };
        var badJavaAllowlist = sample with { Build = sample.Build with { JavaSdkAllowlist = ["com.a,com.b"] } };
        foreach (var bad in new[] { badMode, badDeviceName, badJavaAllowlist })
        {
            Assert.Throws<ArgumentException>(() => ProfileKvEncoder.Encode(bad));
            Assert.False(ProfileValidator.Validate(bad).IsValid);
        }

        // Legacy ProfileV1 JSON lacking integrity_identity_mode and java_sdk_allowlist still deserializes cleanly.
        var json = ProfileJson.Serialize(sample);
        using var doc = JsonDocument.Parse(json);
        var legacyJson = json
            .Replace(",\"integrity_identity_mode\":\"unified\"", "")
            .Replace("\"integrity_identity_mode\":\"unified\",", "")
            .Replace(",\"java_sdk_allowlist\":[]", "")
            .Replace("\"java_sdk_allowlist\":[],", "");
        var deserialized = ProfileJson.Deserialize(legacyJson);
        Assert.Equal("unified", deserialized.Identifiers.IntegrityIdentityMode);
        Assert.Empty(deserialized.Build.JavaSdkAllowlist);
    }

    [Fact]
    public void ProfileCoherenceGenerator_SetsNativeSdkPropPackages_ForSdkAbove33_AndOmitsForSdk33OrLower()
    {
        var generator = new ProfileCoherenceGenerator();

        // Xiaomi 17T (2602DPT53G) is Android 16 (SDK 36 > 33) -> UpwardSafe + auto pif_split on A13 ROM.
        var x17t = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "2602DPT53G", CountryIso = "us" }, new Random(17));
        Assert.True(x17t.Build.Sdk > 33);
        Assert.Equal(SdkSpoofMode.UpwardSafe, x17t.Build.SdkSpoofMode);
        Assert.Equal("Xiaomi 17T", x17t.Identifiers.DeviceName);
        Assert.Equal("pif_split", x17t.Identifiers.IntegrityIdentityMode);
        Assert.Equal(
            new[] { "com.google.android.apps.subscriptions.red", "com.darklor.audit" },
            x17t.Build.NativeSdkPropPackages);
        Assert.Empty(x17t.Build.JavaSdkAllowlist);

        var kv17t = ProfileKvEncoder.Encode(x17t);
        Assert.Contains("IDENTIFIERS_DEVICE_NAME=Xiaomi 17T\n", kv17t);
        Assert.Contains("INTEGRITY_IDENTITY_MODE=pif_split\n", kv17t);
        Assert.Contains("BUILD_NATIVE_SDK_PROP_PACKAGES=com.google.android.apps.subscriptions.red,com.darklor.audit\n", kv17t);
        Assert.DoesNotContain("BUILD_JAVA_SDK_ALLOWLIST=", kv17t);

        // Explicit filter override (including unified_strict) must be respected.
        var overridden = generator.Generate(new ProfileFilter
        {
            Brand = "Xiaomi",
            Model = "2602DPT53G",
            CountryIso = "us",
            NativeSdkPropPackages = ["com.custom.only"],
            JavaSdkAllowlist = ["com.google.android.apps.subscriptions.red"],
            IntegrityIdentityMode = "unified_strict",
        }, new Random(18));
        Assert.Equal(new[] { "com.custom.only" }, overridden.Build.NativeSdkPropPackages);
        Assert.Equal(new[] { "com.google.android.apps.subscriptions.red" }, overridden.Build.JavaSdkAllowlist);
        Assert.Equal("unified_strict", overridden.Identifiers.IntegrityIdentityMode);

        // Sdk == 33 (A13 StrictMatch) defaults to unified; Sdk < 33 (A12 DownwardFull) defaults to pif_split.
        var a13 = generator.Generate(new ProfileFilter { Os = "13", CountryIso = "us" }, new Random(13));
        Assert.Equal(33, a13.Build.Sdk);
        Assert.Equal("unified", a13.Identifiers.IntegrityIdentityMode);
        Assert.Empty(a13.Build.NativeSdkPropPackages);
        Assert.DoesNotContain("BUILD_NATIVE_SDK_PROP_PACKAGES=", ProfileKvEncoder.Encode(a13));

        var a12 = generator.Generate(new ProfileFilter { Os = "12", CountryIso = "us" }, new Random(12));
        Assert.True(a12.Build.Sdk < 33);
        Assert.Equal("pif_split", a12.Identifiers.IntegrityIdentityMode);
        Assert.Empty(a12.Build.NativeSdkPropPackages);
        Assert.DoesNotContain("BUILD_NATIVE_SDK_PROP_PACKAGES=", ProfileKvEncoder.Encode(a12));
    }

    [Fact]
    public async Task IntegrityProvisioner_EnforcesSdk33UnifiedVsSdk36SanitizedPifSplit_AndBlocksOrangeKeybox()
    {
        var generator = new ProfileCoherenceGenerator();
        var x17t = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "2602DPT53G", CountryIso = "us" }, new Random(77));
        var a13 = generator.Generate(new ProfileFilter { Os = "13", CountryIso = "us" }, new Random(13));
        Assert.Equal(36, x17t.Build.Sdk);
        Assert.Equal(33, a13.Build.Sdk);

        // 1. Direct unified PIF JSON builder assertions (for SDK 33 unified mode).
        var unifiedJson = IntegrityProvisioner.BuildUnifiedProfilePifJson(a13);
        using (var doc = JsonDocument.Parse(unifiedJson))
        {
            var root = doc.RootElement;
            Assert.Equal(a13.Build.Fingerprint, root.GetProperty("FINGERPRINT").GetString());
            Assert.Equal(a13.Build.Model, root.GetProperty("MODEL").GetString());
            Assert.False(root.GetProperty("spoofVendingFinger").GetBoolean());
            Assert.False(root.GetProperty("spoofVendingSdk").GetBoolean());
            Assert.False(root.GetProperty("forcePifWithKeybox").GetBoolean());
        }

        // 2. SanitizePifJsonForDevice tests (keybox-active vs keyboxless, RELEASE="DEV" and RELEASE="17").
        const string devRawPif = """
            {
              "FINGERPRINT": "google/bluejay_beta/bluejay:17/DP11.261109.008.A1/17161117:user/release-keys",
              "BRAND": "google",
              "MANUFACTURER": "Google",
              "MODEL": "Pixel 6a",
              "DEVICE": "bluejay",
              "PRODUCT": "bluejay_beta",
              "RELEASE": "17",
              "ID": "DP11.261109.008.A1",
              "INCREMENTAL": "17161117",
              "SECURITY_PATCH": "2026-11-05",
              "DEVICE_INITIAL_SDK_INT": "32",
              "spoofVendingSdk": true,
              "spoofVendingFinger": true
            }
            """;
        var sanitizedWithKb = IntegrityProvisioner.SanitizePifJsonForDevice(devRawPif, hasActiveKeybox: true);
        using (var doc = JsonDocument.Parse(sanitizedWithKb))
        {
            var r = doc.RootElement;
            Assert.False(r.GetProperty("spoofVendingSdk").GetBoolean());
            Assert.True(r.GetProperty("spoofVendingFinger").GetBoolean());
            Assert.True(r.GetProperty("forcePifWithKeybox").GetBoolean());
            Assert.Equal(130000, r.GetProperty("osVersion").GetInt32());
            Assert.Equal("17", r.GetProperty("RELEASE").GetString());
            Assert.Equal("32", r.GetProperty("ro.board.first_api_level").GetString());
            Assert.Equal(202611, r.GetProperty("osPatchLevel").GetInt32());
            Assert.Equal(20261105, r.GetProperty("vendorPatchLevel").GetInt32());
            Assert.Equal(20261105, r.GetProperty("bootPatchLevel").GetInt32());
        }

        var sanitizedDevRelease = IntegrityProvisioner.SanitizePifJsonForDevice(
            devRawPif
                .Replace(":17/DP11.261109.008.A1/17161117:", ":DEV/DP11.261109.008.A1/17161117:")
                .Replace("\"RELEASE\": \"17\"", "\"RELEASE\": \"DEV\""),
            hasActiveKeybox: true);
        using (var doc = JsonDocument.Parse(sanitizedDevRelease))
            Assert.Equal("13", doc.RootElement.GetProperty("RELEASE").GetString());

        var sanitizedCanary = IntegrityProvisioner.SanitizePifJsonForDevice(
            devRawPif
                .Replace(":17/DP11.261109.008.A1/17161117:", ":CANARY/ZP11.261016.008/16754936:")
                .Replace("\"RELEASE\": \"17\"", "\"RELEASE\": \"CANARY\""),
            hasActiveKeybox: true);
        using (var doc = JsonDocument.Parse(sanitizedCanary))
            Assert.Equal("CANARY", doc.RootElement.GetProperty("RELEASE").GetString());

        var sanitizedKeyboxless = IntegrityProvisioner.SanitizePifJsonForDevice(devRawPif, hasActiveKeybox: false);
        using (var doc = JsonDocument.Parse(sanitizedKeyboxless))
        {
            var r = doc.RootElement;
            Assert.True(r.GetProperty("spoofVendingSdk").GetBoolean());
            Assert.True(r.GetProperty("spoofVendingFinger").GetBoolean());
            Assert.False(r.GetProperty("forcePifWithKeybox").GetBoolean());
        }

        var dir = Path.Combine(Path.GetTempPath(), $"darklor-unify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(IntegrityProvisioner.HasBundledKeybox());

            var greenXml = BuildTestKeyboxXml(bootStateColor: "green");
            var orangeXml = BuildTestKeyboxXml(bootStateColor: "orange");
            var caFalseXml = BuildTestKeyboxXml(bootStateColor: "green", leafIsCa: false);
            var localKbFile = Path.Combine(dir, "forbidden_local_keybox.xml");
            await File.WriteAllTextAsync(localKbFile, greenXml);

            // Start real DarkLor.ProfileServer hosting active keybox (no keybox files on client side).
            var serverDataDir = Path.Combine(dir, "host-data");
            const string clientTok = "client-token-test";
            const string adminTok = "admin-token-test";
            int kbPort;
            using (var l = new TcpListener(IPAddress.Loopback, 0))
            {
                l.Start();
                kbPort = ((IPEndPoint)l.LocalEndpoint).Port;
            }
            var hostUrl = $"http://127.0.0.1:{kbPort}";
            var kbServer = ProfileServerApp.Build(new ProfileServerOptions
            {
                BindUrl = hostUrl,
                BearerToken = clientTok,
                AdminToken = adminTok,
                DataDir = serverDataDir,
                EnableLivePifRefresh = false,
                CheckKeyboxOnlineCrl = false,
            });
            await kbServer.StartAsync();

            try
            {
                using var serverAdmin = new ProfileServerClient(hostUrl, clientTok, Path.Combine(dir, "client-cache"));
                var (upOk, upCode, upBody) = await serverAdmin.UploadKeyboxAsync(greenXml, adminTok, checkOnlineCrl: false);
                Assert.True(upOk, $"Upload green keybox failed ({upCode}): {upBody}");

                await using var daemon = new MockDarkLordServer(Secret);
                await daemon.StartAsync();
                var (services, _) = MakeServices(daemon.Port, dir);

                // 2b. Local file KeyboxSource on client tool MUST be rejected (zero client-side keybox files).
                var localPrefs = new UiPreferences
                {
                    KeyboxSource = localKbFile,
                    AutoApplyKeyboxOnChange = true,
                    AutoApplyPifOnChange = false,
                };
                var localRes = await IntegrityProvisioner.ApplyConfiguredIntegrityDetailedAsync(services, localPrefs, "DEV_U1", a13);
                Assert.False(localRes.Applied);
                Assert.Equal("KEYBOX_LOCAL_FILE_FORBIDDEN", localRes.RejectedKeyboxReason);
                Assert.Equal(0, daemon.CountCommands("SET_KEYBOX"));

                // 3. SDK == 33 + locked Keybox from Host + unified mode -> pushes Keybox + profile-aligned unified PIF.
                var unifiedPrefs = new UiPreferences
                {
                    ProfileServerUrl = hostUrl,
                    ProfileServerToken = clientTok,
                    AutoApplyKeyboxOnChange = true,
                    AutoApplyPifOnChange = true,
                    UseUnifiedIdentityWithKeybox = true,
                };
                var (okA13, msgA13) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, unifiedPrefs, "DEV_U1", a13);
                Assert.True(okA13, msgA13);
                Assert.NotNull(daemon.LastPifJson);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal(a13.Build.Model, doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.False(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                // 4. SDK == 36 (Xiaomi 17T) + locked Keybox -> NEVER uses unified PIF; pushes live-proven kodiak_beta DP11.261109.014 PIF (spoofVendingFinger=true, spoofVendingSdk=false, osVersion=130000).
                var (okX17t, msgX17t) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, unifiedPrefs, "DEV_U1", x17t);
                Assert.True(okX17t, msgX17t);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("google", doc.RootElement.GetProperty("BRAND").GetString(), ignoreCase: true);
                    Assert.Equal("Pixel 11 Pro XL", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("kodiak", doc.RootElement.GetProperty("DEVICE").GetString());
                    Assert.Equal("kodiak_beta", doc.RootElement.GetProperty("PRODUCT").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("ro.board.first_api_level").GetString());
                    Assert.Equal("17", doc.RootElement.GetProperty("RELEASE").GetString());
                    Assert.Equal(130000, doc.RootElement.GetProperty("osVersion").GetInt32());
                    Assert.Equal(202612, doc.RootElement.GetProperty("osPatchLevel").GetInt32());
                    Assert.Equal(20261205, doc.RootElement.GetProperty("vendorPatchLevel").GetInt32());
                    Assert.Equal(20261205, doc.RootElement.GetProperty("bootPatchLevel").GetInt32());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                    Assert.False(doc.RootElement.TryGetProperty("SOC_MODEL", out _));
                    Assert.False(doc.RootElement.TryGetProperty("HARDWARE", out _));
                    Assert.False(doc.RootElement.TryGetProperty("BOARD", out _));
                }

                // 5. Keybox present on device (STATUS keybox_present=true) with SDK == 33 -> unified PIF.
                daemon.StatusKeyboxPresent = true;
                var onDeviceKbPrefs = new UiPreferences
                {
                    KeyboxSource = string.Empty,
                    AutoApplyKeyboxOnChange = false,
                    AutoApplyPifOnChange = true,
                    UseUnifiedIdentityWithKeybox = true,
                };
                var (ok2, msg2) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, onDeviceKbPrefs, "DEV_U1", a13);
                Assert.True(ok2, msg2);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal(a13.Build.Model, doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.False(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                // 6a. RKP CA:TRUE orange Keybox uploaded to Host -> accepted & pushes SET_KEYBOX, and routes to kodiak_beta pif_split even on SDK == 33!
                var (upOrangeOk, _, _) = await serverAdmin.UploadKeyboxAsync(orangeXml, adminTok, checkOnlineCrl: false);
                Assert.True(upOrangeOk);
                var prevSetKbCount = daemon.CountCommands("SET_KEYBOX");
                var orangeDetailed = await IntegrityProvisioner.ApplyConfiguredIntegrityDetailedAsync(services, unifiedPrefs, "DEV_U1", a13);
                Assert.True(orangeDetailed.Applied, orangeDetailed.Message);
                Assert.True(orangeDetailed.KeyboxActive);
                Assert.False(orangeDetailed.UsedUnifiedPif);
                Assert.Equal("2026-12-05", orangeDetailed.AppliedPifSecurityPatch);
                Assert.Equal(prevSetKbCount + 1, daemon.CountCommands("SET_KEYBOX"));
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("Pixel 11 Pro XL", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("ro.board.first_api_level").GetString());
                    Assert.Equal("17", doc.RootElement.GetProperty("RELEASE").GetString());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                // 6b. Invalid CA:FALSE leaf Keybox (evokerrkey74-style) rejected at Host upload (422), keeping working keybox intact!
                var (upBadOk, upBadCode, upBadBody) = await serverAdmin.UploadKeyboxAsync(caFalseXml, adminTok, checkOnlineCrl: false);
                Assert.False(upBadOk);
                Assert.Equal(422, upBadCode);
                Assert.Contains("InvalidChain", upBadBody, StringComparison.OrdinalIgnoreCase);

                // Restore green keybox on host for steps 8 & 9
                var (upGreen2, _, _) = await serverAdmin.UploadKeyboxAsync(greenXml, adminTok, checkOnlineCrl: false);
                Assert.True(upGreen2);

                // 7. Keybox NOT configured & not on device -> keyboxless <A13 Pixel 6a Beta PIF (DEVICE_INITIAL_SDK_INT=32, spoofVendingSdk=true, forcePifWithKeybox=false).
                daemon.StatusKeyboxPresent = false;
                var keyboxlessPrefs = new UiPreferences
                {
                    KeyboxSource = string.Empty,
                    AutoApplyKeyboxOnChange = false,
                    AutoApplyPifOnChange = true,
                    UseUnifiedIdentityWithKeybox = true,
                };
                var (ok3, msg3) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, keyboxlessPrefs, "DEV_U1", a13);
                Assert.True(ok3, msg3);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("google", doc.RootElement.GetProperty("BRAND").GetString(), ignoreCase: true);
                    Assert.Equal("Pixel 6a", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("32", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.False(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                // 8. UseUnifiedIdentityWithKeybox == false + locked Keybox from Host -> keybox-active sanitized Pixel Beta PIF (spoofVendingSdk=false, spoofVendingFinger=true).
                var splitPrefs = new UiPreferences
                {
                    ProfileServerUrl = hostUrl,
                    ProfileServerToken = clientTok,
                    AutoApplyKeyboxOnChange = true,
                    AutoApplyPifOnChange = true,
                    UseUnifiedIdentityWithKeybox = false,
                };
                var (ok4, msg4) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, splitPrefs, "DEV_U1", a13);
                Assert.True(ok4, msg4);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("google", doc.RootElement.GetProperty("BRAND").GetString(), ignoreCase: true);
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                    Assert.Equal(130000, doc.RootElement.GetProperty("osVersion").GetInt32());
                }

                // 9. Pixel 11 Pro XL (kodiak) + locked Keybox -> preserves exact kodiak_beta DP11.261109.014 match with ro.board.first_api_level=37;
                //    Pixel 6 Pro (raven) + locked Keybox -> preserves exact raven_beta match!
                var kodiak = generator.Generate(new ProfileFilter { Brand = "google", Model = "Pixel 11 Pro XL", CountryIso = "us" }, new Random(111));
                Assert.Equal("kodiak", kodiak.Build.Device);
                var (okKodiak, msgKodiak) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, unifiedPrefs, "DEV_U1", kodiak);
                Assert.True(okKodiak, msgKodiak);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("kodiak", doc.RootElement.GetProperty("DEVICE").GetString());
                    Assert.Equal("kodiak_beta", doc.RootElement.GetProperty("PRODUCT").GetString());
                    Assert.Equal("Pixel 11 Pro XL", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("ro.board.first_api_level").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.Equal("17", doc.RootElement.GetProperty("RELEASE").GetString());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                var raven = generator.Generate(new ProfileFilter { Brand = "google", Model = "Pixel 6 Pro", CountryIso = "us" }, new Random(66));
                Assert.Equal("raven", raven.Build.Device);
                var (okRaven, msgRaven) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(services, splitPrefs, "DEV_U1", raven);
                Assert.True(okRaven, msgRaven);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("raven", doc.RootElement.GetProperty("DEVICE").GetString());
                    Assert.Equal("raven_beta", doc.RootElement.GetProperty("PRODUCT").GetString());
                    Assert.Equal("Pixel 6 Pro", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("32", doc.RootElement.GetProperty("ro.board.first_api_level").GetString());
                    Assert.Equal("32", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.Equal("CANARY", doc.RootElement.GetProperty("RELEASE").GetString());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                using (var unifiedDoc = JsonDocument.Parse(IntegrityProvisioner.BuildUnifiedProfilePifJson(a13)))
                {
                    Assert.Equal(130000, unifiedDoc.RootElement.GetProperty("osVersion").GetInt32());
                    Assert.False(unifiedDoc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }
            }
            finally
            {
                await kbServer.StopAsync();
                await kbServer.DisposeAsync();
            }
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ProxyGeoService_ApplyProbeToFilter_AlignsCountryCarrierTimezoneAndCoords_WithGracefulFallback()
    {
        var catalog = new CatalogRepository();
        var generator = new ProfileCoherenceGenerator(catalog);

        var baseFilter = new ProfileFilter
        {
            Brand = "Xiaomi",
            Model = "2602DPT53G",
            CountryIso = "us",
            CarrierFilter = "Verizon",
        };

        // Reachable proxy exiting in Japan -> CountryIso=jp, Verizon cleared, JP carrier + Asia/Tokyo TZ + Tokyo coords.
        var jpProbe = new ProxyProbeResult(true, "socks5", "203.0.113.5", "JP", "Tokyo", 35.6895, 139.6917, "Asia/Tokyo");
        var alignedFilter = ProxyGeoService.ApplyProbeToFilter(baseFilter, jpProbe, catalog);
        Assert.Equal("jp", alignedFilter.CountryIso);
        Assert.Null(alignedFilter.CarrierFilter);
        Assert.Equal("Asia/Tokyo", alignedFilter.Timezone);
        Assert.Equal(35.6895, alignedFilter.Lat);
        Assert.Equal(139.6917, alignedFilter.Lon);

        var jpProfile = generator.Generate(alignedFilter, new Random(2026));
        Assert.Equal("jp", jpProfile.Telephony.SimCountryIso, ignoreCase: true);
        Assert.StartsWith("440", jpProfile.Telephony.SimOperatorNumeric);
        Assert.True(jpProfile.Telephony.CarrierId > 0);
        Assert.Equal(ProfileCoherenceGenerator.ResolveCarrierId(jpProfile.Telephony.SimOperatorNumeric), jpProfile.Telephony.CarrierId);
        Assert.Contains($"TELEPHONY_CARRIER_ID={jpProfile.Telephony.CarrierId}\n", ProfileKvEncoder.Encode(jpProfile));
        Assert.StartsWith("440", jpProfile.Telephony.Imsi);
        Assert.StartsWith("+81", jpProfile.Telephony.PhoneNumber);
        Assert.Equal("Asia/Tokyo", jpProfile.Location.Timezone);
        Assert.Equal(35.6895, jpProfile.Location.Latitude, 4);
        Assert.Equal(139.6917, jpProfile.Location.Longitude, 4);

        // Probe with unknown/unsupported country falls back cleanly without breaking carrier generation.
        var unknownProbe = new ProxyProbeResult(true, "socks5", "203.0.113.9", "AQ", null, -77.84, 166.68, "Antarctica/McMurdo");
        var fallbackFilter = ProxyGeoService.ApplyProbeToFilter(baseFilter, unknownProbe, catalog);
        Assert.Equal("us", fallbackFilter.CountryIso);
        Assert.Equal("Antarctica/McMurdo", fallbackFilter.Timezone);

        // Unreachable probe leaves filter untouched.
        var deadProbe = new ProxyProbeResult(false, "socks5", null, null, null, null, null, null);
        Assert.Equal(baseFilter, ProxyGeoService.ApplyProbeToFilter(baseFilter, deadProbe, catalog));
    }

    [Fact]
    public async Task DevicesChangeTab_Change_ProbesProxyBeforeGenerate_AndSendsUnifiedIntegrityModeAndPif()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"darklor-tab-unify-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var hostData = Path.Combine(dir, "host-data");
            int hostPort;
            using (var l = new TcpListener(IPAddress.Loopback, 0))
            {
                l.Start();
                hostPort = ((IPEndPoint)l.LocalEndpoint).Port;
            }
            var hostUrl = $"http://127.0.0.1:{hostPort}";
            var hostApp = ProfileServerApp.Build(new ProfileServerOptions
            {
                BindUrl = hostUrl,
                DataDir = hostData,
                EnableLivePifRefresh = false,
                CheckKeyboxOnlineCrl = false,
            });
            await hostApp.StartAsync();
            try
            {
                using (var uploader = new ProfileServerClient(hostUrl, string.Empty, Path.Combine(dir, "cache")))
                {
                    var (uOk, _, uBody) = await uploader.UploadKeyboxAsync(BuildTestKeyboxXml(bootStateColor: "green"), null, checkOnlineCrl: false);
                    Assert.True(uOk, uBody);
                }

                await using var daemon = new MockDarkLordServer(Secret) { CloseOnApplyAndReboot = true };
                await daemon.StartAsync();
                var (services, transport) = MakeServices(daemon.Port, dir);
                transport.DevicesOutput = "List of devices attached\nDEV_PROXY_UNI\tdevice\n";

                var prefs = new UiPreferences
                {
                    ProfileServerUrl = hostUrl,
                    AutoApplyKeyboxOnChange = true,
                    AutoApplyPifOnChange = true,
                    UseUnifiedIdentityWithKeybox = true,
                };

                using var tab = CreateHeadless(() => new DevicesChangeTab(services, fleet: null, prefs: prefs));
                await tab.RefreshDevicesAsync();
                tab.SelectedBrand = "Xiaomi";
                tab.SelectedModel = "2602DPT53G";
                tab.SelectedCountryIso = "us";
                tab.SelectedSdkMode = "upward_safe";
                tab.ProxyInput = "socks5://198.51.100.77:1080:u:p";
                tab.ApplyProxyOnChange = true;
                tab.ProxyProbeOverride = (_, _, _) => Task.FromResult(
                    new ProxyProbeResult(true, "socks5", "198.51.100.77", "DE", "Berlin", 52.52, 13.405, "Europe/Berlin"));

                var res = await tab.ChangeAsync();
                Assert.NotNull(res);
                Assert.Equal(OperationOutcome.Verified, res!.Outcome);

                // SDK=36 Xiaomi 17T must match proxy exit country (DE) + auto pif_split + sanitized certified Pixel Beta PIF.
                var generated = tab.LastGeneratedProfile;
                Assert.NotNull(generated);
                Assert.Equal("2602DPT53G", generated!.Build.Model);
                Assert.Equal("de", generated.Telephony.SimCountryIso, ignoreCase: true);
                Assert.StartsWith("262", generated.Telephony.SimOperatorNumeric);
                Assert.Equal("Europe/Berlin", generated.Location.Timezone);
                Assert.Equal("pif_split", generated.Identifiers.IntegrityIdentityMode);

                Assert.Contains("IDENTIFIERS_DEVICE_NAME=Xiaomi 17T\n", daemon.LastProfileKv ?? "");
                Assert.Contains("INTEGRITY_IDENTITY_MODE=pif_split\n", daemon.LastProfileKv ?? "");
                Assert.Contains("BUILD_SECURITY_PATCH=2026-12-05\n", daemon.LastProfileKv ?? "");
                Assert.Contains("BUILD_NATIVE_SDK_PROP_PACKAGES=com.google.android.apps.subscriptions.red,com.darklor.audit\n", daemon.LastProfileKv ?? "");
                Assert.Contains("LOCATION_TIMEZONE=Europe/Berlin\n", daemon.LastProfileKv ?? "");
                Assert.Contains("TELEPHONY_COUNTRY_ISO=de\n", daemon.LastProfileKv ?? "");
                Assert.True(generated.Telephony.CarrierId > 0);
                Assert.Equal(ProfileCoherenceGenerator.ResolveCarrierId(generated.Telephony.SimOperatorNumeric), generated.Telephony.CarrierId);
                Assert.Contains($"TELEPHONY_CARRIER_ID={generated.Telephony.CarrierId}\n", daemon.LastProfileKv ?? "");

                // SET_KEYBOX (pulled from Host) + kodiak_beta DP11.261109.014 SET_PIF sent before reboot.
                Assert.True(daemon.CountCommands("SET_KEYBOX") >= 1);
                Assert.True(daemon.CountCommands("SET_PIF") >= 1);
                Assert.NotNull(daemon.LastPifJson);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal("google", doc.RootElement.GetProperty("BRAND").GetString(), ignoreCase: true);
                    Assert.Equal("Pixel 11 Pro XL", doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("DEVICE_INITIAL_SDK_INT").GetString());
                    Assert.Equal("37", doc.RootElement.GetProperty("ro.board.first_api_level").GetString());
                    Assert.Equal("17", doc.RootElement.GetProperty("RELEASE").GetString());
                    Assert.Equal(130000, doc.RootElement.GetProperty("osVersion").GetInt32());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.True(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }

                // Android 13 (SDK=33) + locked Keybox from Host + UseUnifiedIdentityWithKeybox=true -> unified mode + unified profile PIF.
                tab.SelectedBrand = "";
                tab.SelectedModel = "";
                tab.SelectedCountryIso = "us";
                tab.SelectedSdkMode = "pin_a13";
                tab.ProxyProbeOverride = (_, _, _) => Task.FromResult(
                    new ProxyProbeResult(false, "socks5", null, null, null, null, null, null));

                var res2 = await tab.ChangeAsync();
                Assert.NotNull(res2);
                Assert.Equal(OperationOutcome.Verified, res2!.Outcome);
                var genA13 = tab.LastGeneratedProfile!;
                Assert.Equal(33, genA13.Build.Sdk);
                Assert.Equal("unified", genA13.Identifiers.IntegrityIdentityMode);
                Assert.Contains("INTEGRITY_IDENTITY_MODE=unified\n", daemon.LastProfileKv ?? "");
                Assert.Equal("us", genA13.Telephony.SimCountryIso, ignoreCase: true);
                using (var doc = JsonDocument.Parse(daemon.LastPifJson!))
                {
                    Assert.Equal(genA13.Build.Model, doc.RootElement.GetProperty("MODEL").GetString());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingFinger").GetBoolean());
                    Assert.False(doc.RootElement.GetProperty("spoofVendingSdk").GetBoolean());
                    Assert.False(doc.RootElement.GetProperty("forcePifWithKeybox").GetBoolean());
                }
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

    [Fact]
    public void ProfileCoherenceGenerator_EmitsConsistentTelephonyCarrierId_ForOperatorNumeric()
    {
        var generator = new ProfileCoherenceGenerator();

        // Random VN Xiaomi 17T profile must always carry a positive, operator-matching CarrierId in profile.kv.
        var vnAny = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "2602DPT53G", CountryIso = "vn" }, new Random(42));
        Assert.True(vnAny.Telephony.CarrierId > 0);
        Assert.Equal(ProfileCoherenceGenerator.ResolveCarrierId(vnAny.Telephony.SimOperatorNumeric), vnAny.Telephony.CarrierId);
        Assert.Contains($"TELEPHONY_CARRIER_ID={vnAny.Telephony.CarrierId}\n", ProfileKvEncoder.Encode(vnAny));

        // Exact MCC/MNC -> AOSP Carrier ID parity across VN / US / GB / DE / JP / KR + fallback.
        var cases = new (string CountryIso, string? CarrierFilter, string? CustomCarrier, string ExpectedNumeric, int ExpectedCarrierId)[]
        {
            ("vn", "Viettel", null, "45204", 1989),
            ("vn", "Vinaphone", null, "45202", 1990),
            ("vn", "Mobifone", null, "45201", 1991),
            ("us", null, "Verizon Wireless|311480", "311480", 1839),
            ("us", null, "Verizon Wireless|311284", "311284", 1839),
            ("us", null, "T-Mobile|310260", "310260", 1187),
            ("us", null, "AT&T Wireless Inc.|310410", "310410", 1),
            ("gb", null, "Vodafone|23415", "23415", 29),
            ("de", null, "T-mobile/Telekom|26201", "26201", 3),
            ("jp", "NTT Docomo", null, "44010", 1506),
            ("kr", null, "SK Telecom Co. Ltd|45005", "45005", 1892),
            ("ca", null, "OtherTel|302652", "302652", 1839),
        };

        foreach (var (countryIso, carrierFilter, customCarrier, expectedNumeric, expectedCarrierId) in cases)
        {
            var profile = generator.Generate(new ProfileFilter
            {
                Brand = "Xiaomi",
                Model = "2602DPT53G",
                CountryIso = countryIso,
                CarrierFilter = carrierFilter,
                CustomCarrier = customCarrier,
            }, new Random(42));

            Assert.Equal(expectedNumeric, profile.Telephony.SimOperatorNumeric);
            Assert.Equal(expectedCarrierId, profile.Telephony.CarrierId);
            Assert.Contains($"TELEPHONY_CARRIER_ID={expectedCarrierId}\n", ProfileKvEncoder.Encode(profile));
        }

        // Non-positive CarrierId (0 or -1) must be omitted from profile.kv (never emit -1 or 0).
        var sample = ProfileV1.CreateSample();
        var zeroId = sample with { Telephony = sample.Telephony with { CarrierId = 0 } };
        var negId = sample with { Telephony = sample.Telephony with { CarrierId = -1 } };
        Assert.DoesNotContain("TELEPHONY_CARRIER_ID=", ProfileKvEncoder.Encode(zeroId));
        Assert.DoesNotContain("TELEPHONY_CARRIER_ID=", ProfileKvEncoder.Encode(negId));

        // Non-numeric / empty operator returns 0; legacy JSON lacking carrier_id deserializes cleanly.
        Assert.Equal(0, ProfileCoherenceGenerator.ResolveCarrierId(""));
        Assert.Equal(0, ProfileCoherenceGenerator.ResolveCarrierId("   "));
        var json = ProfileJson.Serialize(sample);
        var legacyJson = json
            .Replace($",\"carrier_id\":{sample.Telephony.CarrierId}", "")
            .Replace($"\"carrier_id\":{sample.Telephony.CarrierId},", "");
        var parsed = ProfileJson.Deserialize(legacyJson);
        Assert.Equal(0, parsed.Telephony.CarrierId);
    }

    private static string BuildTestKeyboxXml(string bootStateColor, bool leafIsCa = true)
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootReq = new CertificateRequest("CN=Droid CA3, O=Google LLC", rootKey, HashAlgorithmName.SHA256);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var rootCert = rootReq.CreateSelfSigned(now.AddDays(-5), now.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var leafReq = new CertificateRequest("CN=test-leaf, O=TEE", leafKey, HashAlgorithmName.SHA256);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(leafIsCa, leafIsCa, 0, true));

        using var ms = new MemoryStream();
        ms.WriteByte(0xa3); // 3-entry map: 1->1, 4->"TEE", 8->bootStateColor
        ms.WriteByte(0x01); ms.WriteByte(0x01);
        ms.WriteByte(0x04); ms.WriteByte(0x63); ms.Write("TEE"u8);
        ms.WriteByte(0x08);
        var colorBytes = Encoding.UTF8.GetBytes(bootStateColor);
        ms.WriteByte((byte)(0x60 | colorBytes.Length));
        ms.Write(colorBytes);
        leafReq.CertificateExtensions.Add(new X509Extension(new Oid(KeyboxInspector.RkpProvisioningOid), ms.ToArray(), false));

        using var leafCert = leafReq.Create(rootCert, now.AddDays(-1), now.AddDays(10), [0x11, 0x22, 0x33, 0x44]);
        return $"""
            <?xml version="1.0"?>
            <AndroidAttestation>
              <NumberOfKeyboxes>1</NumberOfKeyboxes>
              <Keybox DeviceID="test-kb">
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
        public FakeAdb(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct)
            => Task.FromResult(args == "devices" ? DevicesOutput : "Success");
    }
}
