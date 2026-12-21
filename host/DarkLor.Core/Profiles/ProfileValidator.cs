using DarkLor.Core.Models;

namespace DarkLor.Core.Profiles;

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors);

public static class ProfileValidator
{
    public static ValidationResult Validate(ProfileV1 profile, bool strictProvenance = false)
    {
        var errors = new List<string>();

        if (!IsValidImei(profile.Telephony.Imei0))
            errors.Add("imei invalid");
        if (!string.IsNullOrEmpty(profile.Telephony.Imei1) &&
            (!IsValidImei(profile.Telephony.Imei1) || string.Equals(profile.Telephony.Imei1, profile.Telephony.Imei0, StringComparison.Ordinal)))
            errors.Add("imei1 invalid");
        if (!IsValidIccid(profile.Telephony.Iccid))
            errors.Add("iccid invalid");
        if (!IsValidImsi(profile.Telephony.Imsi))
            errors.Add("imsi invalid");

        if (!profile.Build.Fingerprint.Contains(profile.Build.Brand + "/", StringComparison.OrdinalIgnoreCase) ||
            !profile.Build.Fingerprint.Contains(":" + profile.Build.Release + "/", StringComparison.Ordinal))
            errors.Add("fingerprint mismatch");

        if (profile.Location.Latitude is < -90 or > 90)
            errors.Add("latitude out of range");
        if (profile.Location.Longitude is < -180 or > 180)
            errors.Add("longitude out of range");

        if (!IsMac(profile.Network.WifiMac))
            errors.Add("mac invalid");
        if (!string.IsNullOrEmpty(profile.Network.BtMac) && !IsMac(profile.Network.BtMac))
            errors.Add("bt_mac invalid");
        if (!string.IsNullOrEmpty(profile.Network.WifiBssid) && !IsMac(profile.Network.WifiBssid))
            errors.Add("bssid invalid");

        if (profile.Network.WifiSsid.Contains('\n') || profile.Network.WifiSsid.Contains('\r'))
            errors.Add("newline injection");

        if (strictProvenance)
        {
            if (string.IsNullOrWhiteSpace(profile.Hardware.KernelRelease) ||
                profile.Hardware.KernelRelease.Contains("-0-g0", StringComparison.OrdinalIgnoreCase))
                errors.Add("placeholder kernel_release (-0-g0)");
            if (!string.IsNullOrEmpty(profile.Build.Platform) && !string.IsNullOrEmpty(profile.Build.Incremental) &&
                profile.Build.Baseband.Equals($"{profile.Build.Platform}-{profile.Build.Incremental}", StringComparison.OrdinalIgnoreCase))
                errors.Add("synthetic baseband == platform-incremental");
            if (!string.IsNullOrEmpty(profile.Build.Incremental) &&
                !profile.Build.Bootloader.Equals("unknown", StringComparison.OrdinalIgnoreCase) &&
                profile.Build.Bootloader.Equals(profile.Build.Incremental, StringComparison.OrdinalIgnoreCase))
                errors.Add("synthetic bootloader == incremental");
        }

        try
        {
            _ = ProfileKvEncoder.Encode(profile);
        }
        catch (ArgumentException ex)
        {
            errors.Add(ex.Message);
        }
        return new(errors.Count == 0, errors);
    }

    private static bool IsValidImei(string? imei)
        => imei is { Length: 15 } && LuhnValid(imei);

    private static bool IsValidIccid(string? iccid)
        => iccid is { Length: 19 or 20 } &&
           iccid.StartsWith("89", StringComparison.Ordinal) &&
           LuhnValid(iccid);

    private static bool IsValidImsi(string? imsi)
        => imsi is { Length: 15 } && imsi.All(char.IsAsciiDigit);

    private static bool IsMac(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 6 && parts.All(p => p.Length == 2 && p.All(c => "0123456789abcdefABCDEF".Contains(c)));
    }

    public static bool LuhnValid(string? digits)
        => TelecomNumberingTables.IsLuhnValid(digits);
}
