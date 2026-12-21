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
        Meta = new ProfileMeta
        {
            SchemaVersion = 1,
            ProfileId = Guid.NewGuid().ToString(),
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            PresetName = "sample",
            WidevineSeed = new string('a', 64),
            BootId = Guid.NewGuid().ToString(),
            VerifiedBootHash = new string('b', 64),
            VerifiedBootKey = new string('c', 64),
        },
        Build = new BuildInfo
        {
            SdkSpoofMode = SdkSpoofMode.StrictMatch,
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
            Bootloader = "unknown",
            Baseband = "MPSS.DE.7.0-01189.2-LANAI_GEN_PACK-1.69396.16",
            Release = "15",
            Sdk = 35,
            FirstApiLevel = 35,
            SecurityPatch = "2026-11-01",
            BuildId = "AQ3A.240812.002",
            DisplayId = "AQ3A.240812.002 release-keys",
            Incremental = "OS2.0.205.0.VOCMIXM",
            Description = "dada_global-user 15 AQ3A.240812.002 OS2.0.205.0.VOCMIXM release-keys",
            Flavor = "dada_global-user",
            Host = "pangu-build-component-system-712041",
            User = "builder",
            Tags = "release-keys",
            Type = "user",
            ClientIdBase = "android-xiaomi",
            Date = "Sun Nov 1 08:15:00 UTC 2026",
            DateUtc = "1793520900",
            Fingerprint = "Xiaomi/dada_global/dada:15/AQ3A.240812.002/OS2.0.205.0.VOCMIXM:user/release-keys",
        },
        Hardware = new HardwareInfo
        {
            SerialNo = "a4b7c9e2",
            CpuHardware = "Qualcomm Technologies, Inc SM8750",
            CpuModelName = "Qualcomm Oryon",
            CpuAbiFeatures = "arm64-v8a neon aes pmull sha1 sha2 crc32",
            CpuImplementer = "0x51",
            CpuPartLittle = "0x001",
            CpuPartBig = "0x001",
            CpuVariant = "0x2",
            CpuRevision = "1",
            MemTotalMb = 12288,
            StorageTotalGb = 256,
            CpuMaxFreqLittleKhz = 3532800,
            CpuMaxFreqBigKhz = 4320000,
            SocFamily = "Snapdragon",
            SocMachine = "SM8750",
            SocRevision = "2.0",
            SocId = "618",
            KernelRelease = "6.6.118-android15-8-ge56cf6b09cca-ab15511674-4k",
            KernelVersion = "#1 SMP PREEMPT Sun Nov 1 08:15:00 UTC 2026",
            GlVendor = "Qualcomm",
            GlRenderer = "Adreno (TM) 830",
            GlVersion = "OpenGL ES 3.2 V@0800.0",
            VkVendorId = "0x5143",
            VkDeviceId = "0x27f66a",
            VkDeviceName = "Adreno (TM) 830",
            HwEgl = "adreno",
            HwVulkan = "adreno",
            HwGralloc = "sun",
            HwKeystore = "default",
            SensorDefaultVendor = "Qualcomm",
            SensorVendorMap = new Dictionary<string, string> { { "accelerometer", "Qualcomm" } },
            SensorNameMap = new Dictionary<string, string>
            {
                { "accelerometer", "BMI323 Accelerometer" },
                { "gyroscope", "BMI323 Gyroscope" },
                { "magnetometer", "AK09918 Magnetometer" },
                { "light", "TCS3701 Ambient Light Sensor" },
                { "proximity", "TCS3701 Proximity Sensor" },
            },
        },
        Telephony = new TelephonyInfo
        {
            Enabled = true,
            SimCount = 2,
            Imei0 = "359401054995128",
            Imei1 = "359401054995136",
            ImeiSv = "02",
            Imsi = "302652123456789",
            Iccid = "8930265201234567893",
            Eid = "89001003042100000000001234567818",
            PhoneNumber = "+16042345678",
            SimCountryIso = "ca",
            SimOperatorNumeric = "302652",
            SimOperatorName = "BC Tel Mobility",
            NetCountryIso = "ca",
            NetOperatorNumeric = "302652",
            NetOperatorName = "BC Tel Mobility",
            NetworkType = "LTE",
            RilImpl = "Qualcomm RIL 1.0",
            CarrierId = 1839,
            CellTac = 12400,
            CellCi = 28419073,
            CellPci = 142,
            CellEarfcn = 2050,
        },
        Network = new NetworkInfo
        {
            WifiMac = "28:6c:07:11:22:33",
            WifiSsid = "Bell_4910",
            WifiBssid = "50:c7:bf:aa:bb:cc",
            WifiScanSynthetic = ["Rogers5G-8A2F|c0:25:e9:21:43:65|-62|5180", "TELUS3819|04:d4:c4:32:54:76|-74|2437"],
            BtMac = "28:6c:07:11:22:34",
            BtName = "Xiaomi 15",
        },
        Location = new LocationInfo
        {
            Enabled = true,
            Latitude = 43.7,
            Longitude = -79.4,
            Altitude = 124,
            AccuracyM = 5,
            JitterM = 2,
            GnssSatellites = 10,
            Timezone = "America/Toronto",
            Locale = "en-US",
        },
        Identifiers = new IdentifierInfo
        {
            AndroidIdMode = "per_package_hmac",
            AndroidIdSeed = "0123456789abcdef",
            AndroidIdFixed = "fedcba9876543210",
            GsfId = "3892471982374918273",
            DeviceName = "Xiaomi 15",
            HideAdb = true,
            HideDevOptions = true,
            HidePackages = [],
        },
        Battery = new BatteryInfo
        {
            SpoofEnabled = true,
            HideUsbCharging = true,
            LevelStart = 65,
            DrainPctPerHour = 4,
            TempDecidegc = 300,
            VoltageMv = 4050,
        }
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
    public string VerifiedBootKey { get; init; } = string.Empty;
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
    public IReadOnlyList<string> JavaSdkAllowlist { get; init; } = [];
    public required int FirstApiLevel { get; init; }
    public required string SecurityPatch { get; init; }
    public required string BuildId { get; init; }
    public required string DisplayId { get; init; }
    public required string Incremental { get; init; }
    public required string Description { get; init; }
    public required string Flavor { get; init; }
    public required string Host { get; init; }
    public string User { get; init; } = string.Empty;
    public string Tags { get; init; } = "release-keys";
    public string Type { get; init; } = "user";
    public string ClientIdBase { get; init; } = string.Empty;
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
    public int MemTotalMb { get; init; }
    public int StorageTotalGb { get; init; }
    public int CpuMaxFreqLittleKhz { get; init; }
    public int CpuMaxFreqBigKhz { get; init; }
    public int CpuMaxFreqPrimeKhz { get; init; }
    public string CpuImplementer { get; init; } = string.Empty;
    public string CpuPartLittle { get; init; } = string.Empty;
    public string CpuPartBig { get; init; } = string.Empty;
    public string CpuVariant { get; init; } = string.Empty;
    public string CpuRevision { get; init; } = string.Empty;
    public string CpuFeatures { get; init; } = string.Empty;
    public string SocFamily { get; init; } = string.Empty;
    public string SocMachine { get; init; } = string.Empty;
    public string SocRevision { get; init; } = string.Empty;
    public string HwEgl { get; init; } = string.Empty;
    public string HwVulkan { get; init; } = string.Empty;
    public string HwGralloc { get; init; } = string.Empty;
    public string HwKeystore { get; init; } = string.Empty;
    public string SensorDefaultVendor { get; init; } = string.Empty;
    public Dictionary<string, string> SensorVendorMap { get; init; } = new();
    public Dictionary<string, string> SensorNameMap { get; init; } = new();
}

public sealed record TelephonyInfo
{
    public bool Enabled { get; init; }
    public int SimCount { get; init; }
    public string Imei0 { get; init; } = string.Empty;
    public string Imei1 { get; init; } = string.Empty;
    public string ImeiSv { get; init; } = string.Empty;
    public string Meid { get; init; } = string.Empty;
    public string Imsi { get; init; } = string.Empty;
    public string Iccid { get; init; } = string.Empty;
    public string Eid { get; init; } = string.Empty;
    public string Gid1 { get; init; } = string.Empty;
    public string PhoneNumber { get; init; } = string.Empty;
    public string SimCountryIso { get; init; } = string.Empty;
    public string SimOperatorNumeric { get; init; } = string.Empty;
    public string SimOperatorName { get; init; } = string.Empty;
    public string NetCountryIso { get; init; } = string.Empty;
    public string NetOperatorNumeric { get; init; } = string.Empty;
    public string NetOperatorName { get; init; } = string.Empty;
    public string NetworkType { get; init; } = string.Empty;
    public string RilImpl { get; init; } = string.Empty;
    public int CarrierId { get; init; }
    public int CellCi { get; init; }
    public int CellPci { get; init; }
    public int CellTac { get; init; }
    public int CellEarfcn { get; init; }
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
    public string AndroidIdFixed { get; init; } = string.Empty;
    public string GsfId { get; init; } = string.Empty;
    public string DeviceName { get; init; } = string.Empty;
    public string IntegrityIdentityMode { get; init; } = "unified";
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
