using DarkLor.Core.Models;

namespace DarkLor.Core.Profiles;

public sealed record ValidationResult(bool IsValid, IReadOnlyList<string> Errors);

public static class ProfileValidator
{
    public static ValidationResult Validate(ProfileV1 profile, bool strictProvenance = false)
    {
        var errors = new List<string>();
        if (!LuhnValid(profile.Telephony.Imei0)) errors.Add("imei invalid");
        if (!profile.Build.Fingerprint.Contains(profile.Build.Brand + "/", StringComparison.OrdinalIgnoreCase) || !profile.Build.Fingerprint.Contains(":" + profile.Build.Release + "/")) errors.Add("fingerprint mismatch");
        if (profile.Location.Latitude is < -90 or > 90) errors.Add("latitude out of range");
        if (!IsMac(profile.Network.WifiMac)) errors.Add("mac invalid");
        if (profile.Network.WifiSsid.Contains('\n') || profile.Network.WifiSsid.Contains('\r')) errors.Add("newline injection");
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

    private static bool IsMac(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 6 && parts.All(p => p.Length == 2 && p.All(c => "0123456789abcdefABCDEF".Contains(c)));
    }

    private static bool LuhnValid(string digits)
    {
        if (digits.Any(c => !char.IsDigit(c))) return false;
        int sum = 0; bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--) { int n = digits[i] - '0'; if (dbl) { n *= 2; if (n > 9) n -= 9; } sum += n; dbl = !dbl; }
        return sum % 10 == 0;
    }
}
