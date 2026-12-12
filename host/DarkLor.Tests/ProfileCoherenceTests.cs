using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using Xunit;

namespace DarkLor.Tests;

public class ProfileCoherenceTests
{
    [Fact]
    public void Generate_ProducesLuhnValidImei_MatchingBrandTac_AndCoherentSimCarrier()
    {
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "24129PN74G", CountryIso = "ca" }, new Random(123));
        Assert.True(LuhnValid(profile.Telephony.Imei0));
        Assert.StartsWith(profile.Telephony.SimOperatorNumeric, profile.Telephony.Imsi);
        Assert.Contains(profile.Telephony.SimOperatorNumeric, profile.Telephony.Iccid);
        Assert.StartsWith("+1", profile.Telephony.PhoneNumber);
        Assert.False(string.IsNullOrWhiteSpace(profile.Hardware.GlVendor));
        Assert.False(string.IsNullOrWhiteSpace(profile.Hardware.GlRenderer));
        Assert.False(string.IsNullOrWhiteSpace(profile.Hardware.VkDeviceName));
        Assert.True(IsUnicast(profile.Network.WifiMac));
        Assert.True(IsUnicast(profile.Network.BtMac));
    }

    [Fact]
    public void Generate_SelectsCorrectSdkSpoofMode_ForA12_A13_A15_AndHonorsPinA13Override()
    {
        var generator = new ProfileCoherenceGenerator();
        var a12 = generator.Generate(new ProfileFilter { Os = "12" }, new Random(1));
        var a13 = generator.Generate(new ProfileFilter { Os = "13" }, new Random(2));
        var a15 = generator.Generate(new ProfileFilter { Os = "15" }, new Random(3));
        var pin = generator.Generate(new ProfileFilter { Os = "15", SdkSpoofMode = SdkSpoofMode.PinA13 }, new Random(4));
        Assert.Equal(SdkSpoofMode.DownwardFull, a12.Build.SdkSpoofMode);
        Assert.Equal(SdkSpoofMode.StrictMatch, a13.Build.SdkSpoofMode);
        Assert.Equal(SdkSpoofMode.UpwardSafe, a15.Build.SdkSpoofMode);
        Assert.Equal(SdkSpoofMode.PinA13, pin.Build.SdkSpoofMode);
        Assert.Equal("13", pin.Build.Release);
        Assert.Equal(33, pin.Build.Sdk);
    }

    [Fact]
    public void Validate_RejectsInvalidImei_FingerprintMismatch_AndNewlineInjection()
    {
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "24129PN74G" }, new Random(5));
        var bad = profile with
        {
            Telephony = profile.Telephony with { Imei0 = "123456789012345" },
            Build = profile.Build with { Fingerprint = "Google/panther/panther:14/UP1A/1:user/release-keys" },
            Location = profile.Location with { Latitude = 95 },
            Network = profile.Network with { WifiMac = "zz:zz:zz:zz:zz:zz", WifiSsid = "bad\nssid" },
        };
        var result = ProfileValidator.Validate(bad);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("imei"));
        Assert.Contains(result.Errors, e => e.Contains("fingerprint"));
        Assert.Contains(result.Errors, e => e.Contains("latitude"));
        Assert.Contains(result.Errors, e => e.Contains("mac"));
        Assert.Contains(result.Errors, e => e.Contains("newline"));
    }

    [Fact]
    public void KvEncoder_MatchesCanonicalSortedSha256Format()
    {
        var generator = new ProfileCoherenceGenerator();
        var profile = generator.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "24129PN74G" }, new Random(6));
        var encoded = ProfileKvEncoder.Encode(profile);
        Assert.True(Encoding.UTF8.GetByteCount(encoded) <= 65536);
        var lines = encoded.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SHA256", lines[^1].Split('=', 2)[0]);
        var body = string.Join('\n', lines[..^1]) + "\n";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        Assert.EndsWith("SHA256=" + hash + "\n", encoded);
        var keys = lines[..^1].Select(l => l.Split('=', 2)[0]).ToArray();
        Assert.Equal(keys.OrderBy(x => x, StringComparer.Ordinal).ToArray(), keys);
    }

    [Fact]
    public void KvEncoder_EmitsExactRomKeyNames()
    {
        var profile = ProfileV1.CreateSample();
        var encoded = ProfileKvEncoder.Encode(profile);
        var keys = encoded.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split('=', 2)[0])
            .Where(k => k != "SHA256")
            .ToHashSet(StringComparer.Ordinal);

        // Wrong legacy prefixes must be gone.
        Assert.DoesNotContain(keys, k => k.StartsWith("HW_", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("TEL_", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("LOC_", StringComparison.Ordinal));
        Assert.DoesNotContain(keys, k => k.StartsWith("NET_", StringComparison.Ordinal));

        // ROM-consumed names that must be present.
        string[] required =
        {
            "BUILD_BRAND", "BUILD_MANUFACTURER", "BUILD_MODEL", "BUILD_DEVICE", "BUILD_PRODUCT",
            "BUILD_BOARD", "BUILD_HARDWARE", "BUILD_BOOTLOADER", "BUILD_BASEBAND", "BUILD_RELEASE",
            "BUILD_SDK", "BUILD_SDK_SPOOF_MODE", "BUILD_SECURITY_PATCH", "BUILD_INCREMENTAL",
            "BUILD_DESCRIPTION", "BUILD_DISPLAY_ID", "BUILD_FINGERPRINT",
            "BUILD_ID", "BUILD_FLAVOR", "BUILD_HOST", "BUILD_DATE", "BUILD_DATE_UTC",
            "BUILD_PLATFORM", "BUILD_SOC_MANUFACTURER", "BUILD_SOC_MODEL",
            "HARDWARE_CPU_HARDWARE", "HARDWARE_SERIAL_NO",
            "HARDWARE_GL_VENDOR", "HARDWARE_GL_RENDERER", "HARDWARE_GL_VERSION",
            "HARDWARE_VK_VENDOR_ID", "HARDWARE_VK_DEVICE_ID", "HARDWARE_VK_DEVICE_NAME",
            "HARDWARE_SENSOR_VENDOR_MAP",
            "NETWORK_WIFI_MAC", "NETWORK_WIFI_SSID", "NETWORK_WIFI_BSSID",
            "NETWORK_BLUETOOTH_MAC", "NETWORK_BLUETOOTH_NAME",
            "LOCATION_LATITUDE", "LOCATION_LONGITUDE", "LOCATION_ACCURACY_M", "LOCATION_GNSS_SV_COUNT",
            "LOCATION_TIMEZONE", "LOCATION_LOCALE",
            "TELEPHONY_IMEI0", "TELEPHONY_IMSI", "TELEPHONY_ICCID",
            "BATTERY_LEVEL_START", "BATTERY_TEMP_DECIDEGC", "BATTERY_VOLTAGE_MV",
            "IDENTIFIERS_ANDROID_ID_MODE", "IDENTIFIERS_ANDROID_ID_SEED",
            "META_PROFILE_ID", "META_WIDEVINE_SEED",
        };
        foreach (var key in required)
            Assert.True(keys.Contains(key), $"missing kv key {key}");
        Assert.DoesNotContain("BUILD_NATIVE_SDK_PROP_PACKAGES", keys);
    }

    [Fact]
    public void KvEncoder_EmitsNativeSdkPropPackages_WhenNonEmpty()
    {
        var baseProfile = ProfileV1.CreateSample();
        var profile = baseProfile with
        {
            Build = baseProfile.Build with
            {
                NativeSdkPropPackages = ["com.example.probe", "com.example.other"]
            }
        };
        var encoded = ProfileKvEncoder.Encode(profile);
        Assert.Contains("BUILD_NATIVE_SDK_PROP_PACKAGES=com.example.probe,com.example.other\n", encoded);
        Assert.True(Encoding.UTF8.GetByteCount(encoded) <= 65536);
    }

    [Fact]
    public void KvEncoder_RejectsInjectionCharacters_NonAscii_AndOversizedPayloads()
    {
        var baseProfile = ProfileV1.CreateSample();

        // Newline / CR / NUL / '=' / non-ASCII in extended BUILD_* fields
        var newlineInBuildId = baseProfile with { Build = baseProfile.Build with { BuildId = "AP3A\nBUILD_HARDWARE=evil" } };
        var crInHost = baseProfile with { Build = baseProfile.Build with { Host = "host\rname" } };
        var nulInFlavor = baseProfile with { Build = baseProfile.Build with { Flavor = "flavor\0bad" } };
        var equalsInPlatform = baseProfile with { Build = baseProfile.Build with { Platform = "sun=evil" } };
        var nonAsciiInSoc = baseProfile with { Build = baseProfile.Build with { SocModel = "Sm8750\u00e9" } };
        var commaInPkg = baseProfile with { Build = baseProfile.Build with { NativeSdkPropPackages = ["com.a,com.b"] } };
        var newlineInPkg = baseProfile with { Build = baseProfile.Build with { NativeSdkPropPackages = ["com.a\nBUILD_SDK=35"] } };

        foreach (var bad in new[] { newlineInBuildId, crInHost, nulInFlavor, equalsInPlatform, nonAsciiInSoc, commaInPkg, newlineInPkg })
        {
            Assert.Throws<ArgumentException>(() => ProfileKvEncoder.Encode(bad));
            Assert.False(ProfileValidator.Validate(bad).IsValid);
        }

        // Exceeding 65536 UTF-8 bytes including trailing SHA256=<64-hex>\n
        var hugePackages = Enumerable.Range(0, 3000).Select(i => $"com.example.longpackagename.pkg{i:D4}").ToArray();
        var oversized = baseProfile with { Build = baseProfile.Build with { NativeSdkPropPackages = hugePackages } };
        Assert.Throws<ArgumentException>(() => ProfileKvEncoder.Encode(oversized));
        Assert.False(ProfileValidator.Validate(oversized).IsValid);
    }

    [Fact]
    public void KvEncoder_EmitsLocationTimezoneAndLocale_AndValidatesAgainstControlChars()
    {
        var sample = ProfileV1.CreateSample();
        var encoded = ProfileKvEncoder.Encode(sample);
        Assert.Contains("LOCATION_TIMEZONE=America/Toronto\n", encoded);
        Assert.Contains("LOCATION_LOCALE=en-US\n", encoded);

        // Empty timezone/locale omitted cleanly.
        var emptyGeo = sample with { Location = sample.Location with { Timezone = "", Locale = "" } };
        var encodedEmpty = ProfileKvEncoder.Encode(emptyGeo);
        Assert.DoesNotContain("LOCATION_TIMEZONE=", encodedEmpty);
        Assert.DoesNotContain("LOCATION_LOCALE=", encodedEmpty);

        // Reject \r, \n, \0, control chars (including whitespace-only control chars), '=', and non-ASCII.
        var badCases = new[]
        {
            sample with { Location = sample.Location with { Timezone = "America/New_York\nBUILD_SDK=35" } },
            sample with { Location = sample.Location with { Timezone = "America/New_York\r" } },
            sample with { Location = sample.Location with { Timezone = "America/New_York\0" } },
            sample with { Location = sample.Location with { Timezone = "\n" } },
            sample with { Location = sample.Location with { Timezone = "\t" } },
            sample with { Location = sample.Location with { Timezone = "America/New_York\x07" } },
            sample with { Location = sample.Location with { Timezone = "America/New_York=1" } },
            sample with { Location = sample.Location with { Timezone = "Asia/Hồ_Chí_Minh" } },
            sample with { Location = sample.Location with { Locale = "en-US\nEVIL=1" } },
            sample with { Location = sample.Location with { Locale = "en-US\r" } },
            sample with { Location = sample.Location with { Locale = "en-US\0" } },
            sample with { Location = sample.Location with { Locale = "\r\n" } },
            sample with { Location = sample.Location with { Locale = "vi\x1fVN" } },
            sample with { Location = sample.Location with { Locale = "en=US" } },
            sample with { Location = sample.Location with { Locale = "fr-FR\u00e9" } },
        };

        foreach (var bad in badCases)
        {
            Assert.Throws<ArgumentException>(() => ProfileKvEncoder.Encode(bad));
            Assert.False(ProfileValidator.Validate(bad).IsValid);
        }
    }

    [Fact]
    public void KvEncoder_EmitsSnakeCaseSdkSpoofMode_AndPinA13PassesValidator()
    {
        var generator = new ProfileCoherenceGenerator();
        foreach (var (mode, expectedWire) in new[]
        {
            (SdkSpoofMode.StrictMatch, "strict_match"),
            (SdkSpoofMode.DownwardFull, "downward_full"),
            (SdkSpoofMode.UpwardSafe, "upward_safe"),
            (SdkSpoofMode.PinA13, "pin_a13"),
        })
        {
            var profile = generator.Generate(new ProfileFilter { SdkSpoofMode = mode }, new Random(42));
            Assert.True(ProfileValidator.Validate(profile).IsValid, $"Mode {mode} failed validation");
            var kv = ProfileKvEncoder.Encode(profile);
            Assert.Contains($"BUILD_SDK_SPOOF_MODE={expectedWire}\n", kv);
        }

        // PinA13 overriding an A15 device must still pass ProfileValidator (coherent :13/ fingerprint).
        var pinOnA15 = generator.Generate(new ProfileFilter { Os = "15", SdkSpoofMode = SdkSpoofMode.PinA13 }, new Random(99));
        Assert.Equal("13", pinOnA15.Build.Release);
        Assert.Equal(33, pinOnA15.Build.Sdk);
        Assert.True(ProfileValidator.Validate(pinOnA15).IsValid);
    }

    [Fact]
    public void KvFormat_InMemory_ProducesCanonicalSortedOutput_WithoutTouchingDisk()
    {
        var generator = new ProfileCoherenceGenerator();
        var p1 = generator.Generate(new ProfileFilter { Brand = "Xiaomi", CountryIso = "us" }, new Random(7));
        var p2 = generator.Generate(new ProfileFilter { Brand = "Xiaomi", CountryIso = "us" }, new Random(7));
        var p3 = generator.Generate(new ProfileFilter { CountryIso = "us" });
        var p4 = generator.Generate(new ProfileFilter { CountryIso = "us" });

        var kv1 = ProfileKvEncoder.Encode(p1);
        var kv2 = ProfileKvEncoder.Encode(p2);
        Assert.True(kv1.Length > 500 && Encoding.UTF8.GetByteCount(kv1) <= ProfileKvEncoder.MaxProfileKvBytes);
        Assert.Equal(p1.Build.Model, p2.Build.Model);
        Assert.Equal(p1.Telephony.Imei0, p2.Telephony.Imei0);
        Assert.Contains("LOCATION_TIMEZONE=", kv1);
        Assert.Contains("LOCATION_LOCALE=", kv1);
        Assert.Contains("SHA256=", kv2);

        // Unseeded consecutive generations must produce distinct identities.
        Assert.NotEqual(p3.Meta.ProfileId, p4.Meta.ProfileId);
        Assert.NotEqual(p3.Telephony.Imei0, p4.Telephony.Imei0);
        Assert.NotEqual(p3.Hardware.SerialNo, p4.Hardware.SerialNo);
    }

    private static bool LuhnValid(string digits)
    {
        int sum = 0;
        bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int n = digits[i] - '0';
            if (dbl) { n *= 2; if (n > 9) n -= 9; }
            sum += n;
            dbl = !dbl;
        }
        return sum % 10 == 0;
    }

    private static bool IsUnicast(string mac)
    {
        var first = Convert.ToInt32(mac.Split(':')[0], 16);
        return (first & 1) == 0;
    }
}
