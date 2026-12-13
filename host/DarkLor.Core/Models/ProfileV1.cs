using System.Text.Json;
using System.Text.Json.Serialization;

namespace DarkLor.Core.Models;

public enum SdkSpoofMode
{
    StrictMatch,
    DownwardFull,
    UpwardSafe,
    PinA13
}

public sealed record ProfileV1
{
    public required ProfileMeta Meta { get; init; }
    public required BuildInfo Build { get; init; }
    public required HardwareInfo Hardware { get; init; }
    public required TelephonyInfo Telephony { get; init; }
    public required NetworkInfo Network { get; init; }
    public required LocationInfo Location { get; init; }
    public required IdentifierInfo Identifiers { get; init; }
    public required BatteryInfo Battery { get; init; }

    public static ProfileV1 CreateSample() => new()
    {
        Meta = new ProfileMeta { SchemaVersion = 1, ProfileId = Guid.NewGuid().ToString(), CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), PresetName = "sample", WidevineSeed = new string('a', 64), BootId = Guid.NewGuid().ToString(), VerifiedBootHash = new string('b', 64) },
        Build = new BuildInfo { SdkSpoofMode = SdkSpoofMode.StrictMatch, Brand = "Xiaomi", Manufacturer = "Xiaomi", Model = "24129PN74G", MarketName = "Xiaomi 15", Device = "dada", Product = "dada_global", Board = "sun", Hardware = "qcom", Platform = "sun", SocManufacturer = "Qualcomm", SocModel = "sun", Bootloader = "OS2.0.109.0.VOCMIXM.15", Baseband = "sun-OS2.0.109.0.VOCMIXM.15", Release = "15", Sdk = 35, FirstApiLevel = 35, SecurityPatch = "2025-02-01", BuildId = "AP3A.240905.015.A2", DisplayId = "AP3A.240905.015.A2.OS2.0.109.0.VOCMIXM.15 release-keys", Incremental = "OS2.0.109.0.VOCMIXM.15", Description = "dada_global-user 15 AP3A.240905.015.A2 OS2.0.109.0.VOCMIXM.15 release-keys", Flavor = "dada_global-user", Host = "pangu-build-component-system-712041", Date = "Wed Feb 5 16:40:19 UTC 2025", DateUtc = "1738773619", Fingerprint = "Xiaomi/dada_global/dada:15/AP3A.240905.015.A2/OS2.0.109.0.VOCMIXM.15:user/release-keys" },
        Hardware = new HardwareInfo { SerialNo = "SAMPLE123", CpuHardware = "Qualcomm sun", CpuModelName = "Qualcomm sun (sun)", CpuAbiFeatures = "arm64-v8a neon aes pmull sha1 sha2 crc32", SocId = "0x38b086b2", KernelRelease = "6.1.0-android14-0-g0", KernelVersion = "#1 SMP PREEMPT Android API 35 aarch64", GlVendor = "Qualcomm", GlRenderer = "Adreno (TM) 830", GlVersion = "OpenGL ES 3.2 V@1.0", VkVendorId = "0x5143", VkDeviceId = "0x27f66a", VkDeviceName = "Adreno (TM) 830", SensorVendorMap = new Dictionary<string,string>{{"accelerometer","Qualcomm"}} },
        Telephony = new TelephonyInfo { Enabled = true, SimCount = 1, Imei0 = "359401054995128", Imsi = "302652123456789", Iccid = "89930265212345678901", PhoneNumber = "+15551234567", SimCountryIso = "ca", SimOperatorNumeric = "302652", SimOperatorName = "BC Tel Mobility", NetCountryIso = "ca", NetOperatorNumeric = "302652", NetOperatorName = "BC Tel Mobility", NetworkType = "LTE" },
        Network = new NetworkInfo { WifiMac = "02:11:22:33:44:55", WifiSsid = "HomeWifi", WifiBssid = "02:aa:bb:cc:dd:ee", WifiScanSynthetic = [], BtMac = "02:66:77:88:99:aa", BtName = "Xiaomi 15" },
        Location = new LocationInfo { Enabled = true, Latitude = 43.7, Longitude = -79.4, Altitude = 100, AccuracyM = 5, JitterM = 2, GnssSatellites = 10, Timezone = "America/Toronto", Locale = "en-US" },
        Identifiers = new IdentifierInfo { AndroidIdMode = "per_package_hmac", AndroidIdSeed = "0123456789abcdef", DeviceName = "Xiaomi 15", HideAdb = true, HideDevOptions = true, HidePackages = [] },
        Battery = new BatteryInfo { SpoofEnabled = true, HideUsbCharging = true, LevelStart = 65, DrainPctPerHour = 4, TempDecidegc = 300, VoltageMv = 4050 }
    };
}

public sealed record ProfileMeta
{
    public required int SchemaVersion { get; init; }
    public required string ProfileId { get; init; }
    public required string CreatedUtc { get; init; }
    public required string PresetName { get; init; }
    public required string WidevineSeed { get; init; }
    public required string BootId { get; init; }
    public required string VerifiedBootHash { get; init; }
}

public sealed record BuildInfo
{
    public required string Brand { get; init; }
    public required string Manufacturer { get; init; }
    public required string Model { get; init; }
    public required string MarketName { get; init; }
    public required string Device { get; init; }
    public required string Product { get; init; }
    public required string Board { get; init; }
    public required string Hardware { get; init; }
    public required string Platform { get; init; }
    public required string SocManufacturer { get; init; }
    public required string SocModel { get; init; }
    public required string Bootloader { get; init; }
    public required string Baseband { get; init; }
    public required string Release { get; init; }
    public required int Sdk { get; init; }
    public required SdkSpoofMode SdkSpoofMode { get; init; }
    public IReadOnlyList<string> NativeSdkPropPackages { get; init; } = [];
    public required int FirstApiLevel { get; init; }
    public required string SecurityPatch { get; init; }
    public required string BuildId { get; init; }
    public required string DisplayId { get; init; }
    public required string Incremental { get; init; }
    public required string Description { get; init; }
    public required string Flavor { get; init; }
    public required string Host { get; init; }
    public required string Date { get; init; }
    public required string DateUtc { get; init; }
    public required string Fingerprint { get; init; }
}

public sealed record HardwareInfo
{
    public string SerialNo { get; init; } = string.Empty;
    public string CpuHardware { get; init; } = string.Empty;
    public string CpuModelName { get; init; } = string.Empty;
    public string CpuAbiFeatures { get; init; } = string.Empty;
    public string SocId { get; init; } = string.Empty;
    public string KernelRelease { get; init; } = string.Empty;
    public string KernelVersion { get; init; } = string.Empty;
    public string GlVendor { get; init; } = string.Empty;
    public string GlRenderer { get; init; } = string.Empty;
    public string GlVersion { get; init; } = string.Empty;
    public string VkVendorId { get; init; } = string.Empty;
    public string VkDeviceId { get; init; } = string.Empty;
    public string VkDeviceName { get; init; } = string.Empty;
    public Dictionary<string,string> SensorVendorMap { get; init; } = new();
}

public sealed record TelephonyInfo
{
    public bool Enabled { get; init; }
    public int SimCount { get; init; }
    public string Imei0 { get; init; } = string.Empty;
    public string Imsi { get; init; } = string.Empty;
    public string Iccid { get; init; } = string.Empty;
    public string PhoneNumber { get; init; } = string.Empty;
    public string SimCountryIso { get; init; } = string.Empty;
    public string SimOperatorNumeric { get; init; } = string.Empty;
    public string SimOperatorName { get; init; } = string.Empty;
    public string NetCountryIso { get; init; } = string.Empty;
    public string NetOperatorNumeric { get; init; } = string.Empty;
    public string NetOperatorName { get; init; } = string.Empty;
    public string NetworkType { get; init; } = string.Empty;
}

public sealed record NetworkInfo
{
    public string WifiMac { get; init; } = string.Empty;
    public string WifiSsid { get; init; } = string.Empty;
    public string WifiBssid { get; init; } = string.Empty;
    public IReadOnlyList<string> WifiScanSynthetic { get; init; } = [];
    public string BtMac { get; init; } = string.Empty;
    public string BtName { get; init; } = string.Empty;
}

public sealed record LocationInfo
{
    public bool Enabled { get; init; }
    public double Latitude { get; init; }
    public double Longitude { get; init; }
    public double Altitude { get; init; }
    public double AccuracyM { get; init; }
    public double JitterM { get; init; }
    public int GnssSatellites { get; init; }
    public string Timezone { get; init; } = string.Empty;
    public string Locale { get; init; } = string.Empty;
}

public sealed record IdentifierInfo
{
    public string AndroidIdMode { get; init; } = string.Empty;
    public string AndroidIdSeed { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public bool HideAdb { get; init; }
    public bool HideDevOptions { get; init; }
    public IReadOnlyList<string> HidePackages { get; init; } = [];
}

public sealed record BatteryInfo
{
    public bool SpoofEnabled { get; init; }
    public bool HideUsbCharging { get; init; }
    public int LevelStart { get; init; }
    public int DrainPctPerHour { get; init; }
    public int TempDecidegc { get; init; }
    public int VoltageMv { get; init; }
}

public static class ProfileJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    public static string Serialize(ProfileV1 profile) => JsonSerializer.Serialize(profile, Options);
    public static ProfileV1 Deserialize(string json) => JsonSerializer.Deserialize<ProfileV1>(json, Options)!;
}
