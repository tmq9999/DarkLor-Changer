using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Models;

namespace DarkLor.Core.Profiles;

public static class ProfileKvEncoder
{
    public static string Encode(ProfileV1 profile)
    {
        var kv = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["BUILD_BRAND"] = profile.Build.Brand,
            ["BUILD_DEVICE"] = profile.Build.Device,
            ["BUILD_FINGERPRINT"] = profile.Build.Fingerprint,
            ["BUILD_MODEL"] = profile.Build.Model,
            ["BUILD_RELEASE"] = profile.Build.Release,
            ["BUILD_SDK"] = profile.Build.Sdk.ToString(),
            ["BUILD_SDK_SPOOF_MODE"] = profile.Build.SdkSpoofMode.ToString().ToLowerInvariant(),
            ["HW_CPU_HARDWARE"] = profile.Hardware.CpuHardware,
            ["HW_GL_RENDERER"] = profile.Hardware.GlRenderer,
            ["HW_GL_VENDOR"] = profile.Hardware.GlVendor,
            ["HW_SERIAL_NO"] = profile.Hardware.SerialNo,
            ["LOC_LATITUDE"] = profile.Location.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["LOC_LONGITUDE"] = profile.Location.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["META_PROFILE_ID"] = profile.Meta.ProfileId,
            ["NET_BT_MAC"] = profile.Network.BtMac,
            ["NET_WIFI_MAC"] = profile.Network.WifiMac,
            ["TEL_IMEI0"] = profile.Telephony.Imei0,
            ["TEL_IMSI"] = profile.Telephony.Imsi,
            ["TEL_OPERATOR_NUMERIC"] = profile.Telephony.SimOperatorNumeric,
        };
        var bodyBuilder = new StringBuilder();
        foreach (var (key, value) in kv) bodyBuilder.Append(key).Append('=').Append(value).Append('\n');
        var body = bodyBuilder.ToString();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        return body + "SHA256=" + hash + "\n";
    }
}
