using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Models;

namespace DarkLor.Core.Profiles;

// Emits profile.kv in the canonical format the ROM parses: sorted KEY=VALUE lines
// plus a trailing SHA256=<hex> checksum, <= 64 KiB. Key names match exactly the
// identifiers the ROM's init/framework/zygote patches read (BUILD_*, HARDWARE_*,
// NETWORK_*, LOCATION_*, TELEPHONY_<UPPER>, BATTERY_*, IDENTIFIERS_*, META_*).
public static class ProfileKvEncoder
{
    public const int MaxProfileKvBytes = 65536;

    private static string Inv(double v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static void AddIfNotEmpty(IDictionary<string, string> kv, string key, string? value)
    {
        if (string.IsNullOrEmpty(value)) return;
        // Validate before whitespace skipping so "\n", "\r", "\t", or "\0" are rejected instead of ignored.
        ValidateEntry(key, value);
        if (string.IsNullOrWhiteSpace(value)) return;
        kv[key] = value;
    }

    private static bool IsValidKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128 || key == "SHA256") return false;
        foreach (var c in key)
        {
            var valid = (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '_' or '.' or '-';
            if (!valid) return false;
        }
        return true;
    }

    private static void ValidateEntry(string key, string value)
    {
        if (!IsValidKey(key))
            throw new ArgumentException($"Invalid profile.kv key '{key}'.");
        if (value == null)
            throw new ArgumentException($"Null value for profile.kv key '{key}'.");
        foreach (var c in value)
        {
            if (c is '\r' or '\n' or '\0')
                throw new ArgumentException($"Newline or NUL character is forbidden in profile.kv key '{key}' (newline injection).");
            if (c < 0x20 || c > 0x7E)
                throw new ArgumentException($"Non-ASCII or control character in profile.kv key '{key}' is not allowed.");
        }
        if (key != "KERNEL_CMDLINE" && value.Contains('='))
            throw new ArgumentException($"Character '=' is forbidden in profile.kv key '{key}'.");
    }

    private static string EncodeNativeSdkPropPackages(IReadOnlyList<string>? packages)
    {
        if (packages is not { Count: > 0 }) return string.Empty;
        var valid = new List<string>(packages.Count);
        foreach (var pkg in packages)
        {
            if (string.IsNullOrWhiteSpace(pkg))
                throw new ArgumentException("NativeSdkPropPackages entries must not be empty.");
            foreach (var c in pkg)
            {
                if (c is '\r' or '\n' or '\0')
                    throw new ArgumentException("Newline or NUL character is forbidden in NativeSdkPropPackages (newline injection).");
                if (c < 0x21 || c > 0x7E || c is ',' or '=')
                    throw new ArgumentException($"Invalid character '{c}' in NativeSdkPropPackages entry '{pkg}'.");
            }
            valid.Add(pkg);
        }
        return string.Join(',', valid);
    }

    private static string NormalizeIntegrityIdentityMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return "unified";
        var normalized = mode.Trim().ToLowerInvariant();
        if (normalized is "unified" or "unified_strict" or "pif_split") return normalized;
        throw new ArgumentException($"Invalid IntegrityIdentityMode '{mode}'. Expected 'unified', 'unified_strict', or 'pif_split'.");
    }

    public static string Encode(ProfileV1 profile)
    {
        var kv = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["BUILD_BRAND"] = profile.Build.Brand,
            ["BUILD_MANUFACTURER"] = profile.Build.Manufacturer,
            ["BUILD_MODEL"] = profile.Build.Model,
            ["BUILD_DEVICE"] = profile.Build.Device,
            ["BUILD_PRODUCT"] = profile.Build.Product,
            ["BUILD_BOARD"] = profile.Build.Board,
            ["BUILD_HARDWARE"] = profile.Build.Hardware,
            ["BUILD_BOOTLOADER"] = profile.Build.Bootloader,
            ["BUILD_BASEBAND"] = profile.Build.Baseband,
            ["BUILD_RELEASE"] = profile.Build.Release,
            ["BUILD_SDK"] = profile.Build.Sdk.ToString(),
            ["BUILD_SDK_SPOOF_MODE"] = ProfileCoherenceGenerator.FormatSdkSpoofMode(profile.Build.SdkSpoofMode),
            ["BUILD_SECURITY_PATCH"] = profile.Build.SecurityPatch,
            ["BUILD_INCREMENTAL"] = profile.Build.Incremental,
            ["BUILD_DESCRIPTION"] = profile.Build.Description,
            ["BUILD_DISPLAY_ID"] = profile.Build.DisplayId,
            ["BUILD_FINGERPRINT"] = profile.Build.Fingerprint,

            ["HARDWARE_CPU_HARDWARE"] = profile.Hardware.CpuHardware,
            ["HARDWARE_SERIAL_NO"] = profile.Hardware.SerialNo,
            ["HARDWARE_GL_VENDOR"] = profile.Hardware.GlVendor,
            ["HARDWARE_GL_RENDERER"] = profile.Hardware.GlRenderer,
            ["HARDWARE_GL_VERSION"] = profile.Hardware.GlVersion,
            ["HARDWARE_VK_VENDOR_ID"] = profile.Hardware.VkVendorId,
            ["HARDWARE_VK_DEVICE_ID"] = profile.Hardware.VkDeviceId,
            ["HARDWARE_VK_DEVICE_NAME"] = profile.Hardware.VkDeviceName,
            ["HARDWARE_SENSOR_VENDOR_MAP"] = string.Join(',', profile.Hardware.SensorVendorMap.Select(p => $"{p.Key}:{p.Value}")),

            ["NETWORK_WIFI_MAC"] = profile.Network.WifiMac,
            ["NETWORK_WIFI_SSID"] = profile.Network.WifiSsid,
            ["NETWORK_WIFI_BSSID"] = profile.Network.WifiBssid,
            ["NETWORK_BLUETOOTH_MAC"] = profile.Network.BtMac,
            ["NETWORK_BLUETOOTH_NAME"] = profile.Network.BtName,

            ["LOCATION_LATITUDE"] = Inv(profile.Location.Latitude),
            ["LOCATION_LONGITUDE"] = Inv(profile.Location.Longitude),
            ["LOCATION_ACCURACY_M"] = Inv(profile.Location.AccuracyM),
            ["LOCATION_GNSS_SV_COUNT"] = profile.Location.GnssSatellites.ToString(),

            ["TELEPHONY_IMEI0"] = profile.Telephony.Imei0,
            ["TELEPHONY_IMSI"] = profile.Telephony.Imsi,
            ["TELEPHONY_ICCID"] = profile.Telephony.Iccid,
            ["TELEPHONY_LINE1NUMBER"] = profile.Telephony.PhoneNumber,
            ["TELEPHONY_OPERATOR_NAME"] = profile.Telephony.SimOperatorName,
            ["TELEPHONY_OPERATOR_NUMERIC"] = profile.Telephony.SimOperatorNumeric,
            ["TELEPHONY_COUNTRY_ISO"] = profile.Telephony.SimCountryIso,
            ["TELEPHONY_NETWORK_TYPE"] = profile.Telephony.NetworkType,

            ["BATTERY_LEVEL_START"] = profile.Battery.LevelStart.ToString(),
            ["BATTERY_DRAIN_DECIPCT_HOUR"] = profile.Battery.DrainPctPerHour.ToString(),
            ["BATTERY_TEMP_DECIDEGC"] = profile.Battery.TempDecidegc.ToString(),
            ["BATTERY_VOLTAGE_MV"] = profile.Battery.VoltageMv.ToString(),
            ["BATTERY_HIDE_USB_CHARGING"] = profile.Battery.HideUsbCharging ? "1" : "0",

            ["IDENTIFIERS_ANDROID_ID_MODE"] = profile.Identifiers.AndroidIdMode,
            ["IDENTIFIERS_ANDROID_ID_SEED"] = profile.Identifiers.AndroidIdSeed,
            ["ID_HIDE_DEV_OPTIONS"] = profile.Identifiers.HideDevOptions ? "1" : "0",
            ["INTEGRITY_IDENTITY_MODE"] = NormalizeIntegrityIdentityMode(profile.Identifiers.IntegrityIdentityMode),

            // Kernel-tier state — consumed by darklord --early-init and pushed into
            // /dev/darklor_ctl. The kernel substitutes these in /proc/cmdline,
            // /proc/cpuinfo, /proc/version, boot_id, wlan0 address, battery sysfs.
            ["KERNEL_CPU_MODEL_NAME"] = profile.Hardware.CpuModelName,
            ["KERNEL_SOC_ID"] = profile.Hardware.SocId,
            ["KERNEL_RELEASE"] = profile.Hardware.KernelRelease,
            ["KERNEL_VERSION"] = profile.Hardware.KernelVersion,
            ["KERNEL_BOOT_ID"] = profile.Meta.BootId,
            ["KERNEL_WLAN_MAC"] = profile.Network.WifiMac,
            ["KERNEL_MEM_TOTAL_MB"] = (profile.Hardware.MemTotalMb > 0 ? profile.Hardware.MemTotalMb : 8192).ToString(),
            ["HARDWARE_MEM_TOTAL_MB"] = (profile.Hardware.MemTotalMb > 0 ? profile.Hardware.MemTotalMb : 8192).ToString(),
            ["KERNEL_CMDLINE"] = BuildCmdline(profile),

            ["META_PROFILE_ID"] = profile.Meta.ProfileId,
            ["META_WIDEVINE_SEED"] = profile.Meta.WidevineSeed,
        };
        AddIfNotEmpty(kv, "META_VERIFIED_BOOT_HASH", profile.Meta.VerifiedBootHash);
        AddIfNotEmpty(kv, "LOCATION_TIMEZONE", profile.Location.Timezone);
        AddIfNotEmpty(kv, "LOCATION_LOCALE", profile.Location.Locale);
        AddIfNotEmpty(kv, "BUILD_ID", profile.Build.BuildId);
        AddIfNotEmpty(kv, "BUILD_FLAVOR", profile.Build.Flavor);
        AddIfNotEmpty(kv, "BUILD_HOST", profile.Build.Host);
        AddIfNotEmpty(kv, "BUILD_DATE", profile.Build.Date);
        AddIfNotEmpty(kv, "BUILD_DATE_UTC", profile.Build.DateUtc);
        AddIfNotEmpty(kv, "BUILD_PLATFORM", profile.Build.Platform);
        AddIfNotEmpty(kv, "BUILD_SOC_MANUFACTURER", profile.Build.SocManufacturer);
        AddIfNotEmpty(kv, "BUILD_SOC_MODEL", profile.Build.SocModel);
        if (profile.Build.FirstApiLevel > 0)
            AddIfNotEmpty(kv, "BUILD_FIRST_API_LEVEL", profile.Build.FirstApiLevel.ToString());
        AddIfNotEmpty(kv, "HARDWARE_CPU_IMPLEMENTER", profile.Hardware.CpuImplementer);
        AddIfNotEmpty(kv, "HARDWARE_CPU_PART_LITTLE", profile.Hardware.CpuPartLittle);
        AddIfNotEmpty(kv, "HARDWARE_CPU_PART_BIG", profile.Hardware.CpuPartBig);
        AddIfNotEmpty(kv, "HARDWARE_CPU_VARIANT", profile.Hardware.CpuVariant);
        AddIfNotEmpty(kv, "HARDWARE_CPU_REVISION", profile.Hardware.CpuRevision);
        AddIfNotEmpty(kv, "HARDWARE_CPU_FEATURES", profile.Hardware.CpuFeatures);
        AddIfNotEmpty(kv, "HARDWARE_SOC_FAMILY", profile.Hardware.SocFamily);
        AddIfNotEmpty(kv, "HARDWARE_SOC_MACHINE", profile.Hardware.SocMachine);
        AddIfNotEmpty(kv, "HARDWARE_SOC_REVISION", profile.Hardware.SocRevision);
        AddIfNotEmpty(kv, "HARDWARE_EGL", profile.Hardware.HwEgl);
        AddIfNotEmpty(kv, "HARDWARE_VULKAN", profile.Hardware.HwVulkan);
        AddIfNotEmpty(kv, "HARDWARE_GRALLOC", profile.Hardware.HwGralloc);
        AddIfNotEmpty(kv, "HARDWARE_KEYSTORE", profile.Hardware.HwKeystore);
        AddIfNotEmpty(kv, "HARDWARE_SENSOR_DEFAULT_VENDOR", profile.Hardware.SensorDefaultVendor);
        AddIfNotEmpty(kv, "TELEPHONY_RIL_IMPL", profile.Telephony.RilImpl);
        if (profile.Telephony.CarrierId > 0)
            AddIfNotEmpty(kv, "TELEPHONY_CARRIER_ID", profile.Telephony.CarrierId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var deviceName = !string.IsNullOrEmpty(profile.Identifiers.DeviceName)
            ? profile.Identifiers.DeviceName
            : (!string.IsNullOrEmpty(profile.Build.MarketName) ? profile.Build.MarketName : profile.Build.Model);
        AddIfNotEmpty(kv, "IDENTIFIERS_DEVICE_NAME", deviceName);
        AddIfNotEmpty(kv, "BUILD_NATIVE_SDK_PROP_PACKAGES", EncodeNativeSdkPropPackages(profile.Build.NativeSdkPropPackages));
        AddIfNotEmpty(kv, "BUILD_JAVA_SDK_ALLOWLIST", EncodeNativeSdkPropPackages(profile.Build.JavaSdkAllowlist));
        var bodyBuilder = new StringBuilder();
        foreach (var (key, value) in kv)
        {
            ValidateEntry(key, value);
            bodyBuilder.Append(key).Append('=').Append(value).Append('\n');
        }
        var body = bodyBuilder.ToString();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        var output = body + "SHA256=" + hash + "\n";
        if (Encoding.UTF8.GetByteCount(output) > MaxProfileKvBytes)
            throw new ArgumentException($"Encoded profile.kv exceeds {MaxProfileKvBytes} bytes.");
        return output;
    }

    // Locked-bootloader command line presented to app UIDs: verifiedbootstate green,
    // flash locked, no Samsung/Knox/Exynos tokens on non-Samsung target devices.
    private static string BuildCmdline(ProfileV1 p)
    {
        var isSamsung = string.Equals(p.Build.Brand, "samsung", StringComparison.OrdinalIgnoreCase);
        var parts = new List<string>
        {
            "androidboot.verifiedbootstate=green",
            "androidboot.flash.locked=1",
            "androidboot.vbmeta.device_state=locked",
            "androidboot.veritymode=enforcing",
            "androidboot.serialno=" + p.Hardware.SerialNo,
            "androidboot.bootloader=" + p.Build.Bootloader,
            "androidboot.hardware=" + p.Build.Hardware,
        };
        if (isSamsung)
        {
            parts.Add("androidboot.warranty_bit=0");
        }
        return string.Join(' ', parts);
    }
}
