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
    private static string Inv(double v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static void AddIfNotEmpty(IDictionary<string, string> kv, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value)) kv[key] = value;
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
            ["BUILD_SDK_SPOOF_MODE"] = profile.Build.SdkSpoofMode.ToString().ToLowerInvariant(),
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

            // Kernel-tier state — consumed by darklord --early-init and pushed into
            // /dev/darklor_ctl. The kernel substitutes these in /proc/cmdline,
            // /proc/cpuinfo, /proc/version, boot_id, wlan0 address, battery sysfs.
            ["KERNEL_CPU_MODEL_NAME"] = profile.Hardware.CpuModelName,
            ["KERNEL_SOC_ID"] = profile.Hardware.SocId,
            ["KERNEL_RELEASE"] = profile.Hardware.KernelRelease,
            ["KERNEL_VERSION"] = profile.Hardware.KernelVersion,
            ["KERNEL_BOOT_ID"] = profile.Meta.BootId,
            ["KERNEL_WLAN_MAC"] = profile.Network.WifiMac,
            ["KERNEL_MEM_TOTAL_MB"] = "3793",
            ["KERNEL_CMDLINE"] = BuildCmdline(profile),

            ["META_PROFILE_ID"] = profile.Meta.ProfileId,
            ["META_WIDEVINE_SEED"] = profile.Meta.WidevineSeed,
        };
        AddIfNotEmpty(kv, "BUILD_ID", profile.Build.BuildId);
        AddIfNotEmpty(kv, "BUILD_FLAVOR", profile.Build.Flavor);
        AddIfNotEmpty(kv, "BUILD_HOST", profile.Build.Host);
        AddIfNotEmpty(kv, "BUILD_DATE", profile.Build.Date);
        AddIfNotEmpty(kv, "BUILD_DATE_UTC", profile.Build.DateUtc);
        AddIfNotEmpty(kv, "BUILD_PLATFORM", profile.Build.Platform);
        AddIfNotEmpty(kv, "BUILD_SOC_MANUFACTURER", profile.Build.SocManufacturer);
        AddIfNotEmpty(kv, "BUILD_SOC_MODEL", profile.Build.SocModel);
        if (profile.Build.NativeSdkPropPackages is { Count: > 0 } nativePkgs)
        {
            var joined = string.Join(',', nativePkgs.Where(p => !string.IsNullOrWhiteSpace(p)));
            AddIfNotEmpty(kv, "BUILD_NATIVE_SDK_PROP_PACKAGES", joined);
        }
        var bodyBuilder = new StringBuilder();
        foreach (var (key, value) in kv) bodyBuilder.Append(key).Append('=').Append(value).Append('\n');
        var body = bodyBuilder.ToString();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        return body + "SHA256=" + hash + "\n";
    }

    // Locked-bootloader command line presented to app UIDs: verifiedbootstate green,
    // flash locked, no Knox/debug flags, serial/bootloader/hardware of the spoofed device.
    private static string BuildCmdline(ProfileV1 p) =>
        "androidboot.verifiedbootstate=green androidboot.flash.locked=1 " +
        "androidboot.vbmeta.device_state=locked androidboot.warranty_bit=0 " +
        "androidboot.veritymode=enforcing androidboot.serialno=" + p.Hardware.SerialNo +
        " androidboot.bootloader=" + p.Build.Bootloader +
        " androidboot.hardware=" + p.Build.Hardware +
        " androidboot.hardware.sku=0 androidboot.ddr_size=6G androidboot.emmc_checksum=0";
}
