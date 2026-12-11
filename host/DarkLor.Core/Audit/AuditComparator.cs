using DarkLor.Core.Models;

namespace DarkLor.Core.Audit;

public sealed record AuditSummary(bool Passed, IReadOnlyList<string> Findings, IReadOnlyList<string> Warnings);

public static class AuditComparator
{
    public static AuditSummary Compare(ProfileV1 expected, AuditReportV1 observed)
    {
        var findings = new List<string>();
        var warnings = new List<string>();
        foreach (var layer in new[] { observed.Kernel, observed.Properties, observed.NativeGfxDrm, observed.Framework, observed.StealthIntegrity })
        {
            findings.AddRange(layer.Findings);
        }
        if (observed.Observed.CpuInfo.Contains("exynos9810", StringComparison.OrdinalIgnoreCase)) findings.Add("cpuinfo contains exynos9810");
        if (observed.Observed.TransportVpn) findings.Add("transport_vpn=true");
        if (observed.Observed.AdbEnabledVisible == "1") findings.Add("adb_enabled_visible=1");
        if (!observed.Observed.WidevineUidChanged) findings.Add("widevine_uid unchanged");
        if (!observed.Observed.KeyboxLoaded) warnings.Add("KEYBOX_MISSING");
        if (expected.Build.SdkSpoofMode == SdkSpoofMode.UpwardSafe && observed.Observed.Sdk != 33) findings.Add("sdk_spoof_mode mismatch");
        if (observed.Observed.Release != expected.Build.Release) findings.Add("release mismatch");
        return new AuditSummary(findings.Count == 0, findings, warnings);
    }
}
