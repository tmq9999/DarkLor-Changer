using System.Globalization;
using DarkLor.Core.Catalog;
using DarkLor.Core.Models;

namespace DarkLor.Core.Profiles;

public sealed record ProfileFilter
{
    public string? Brand { get; init; }
    public string? Model { get; init; }
    public string? Os { get; init; }
    public SdkSpoofMode? SdkSpoofMode { get; init; }
    public string CountryIso { get; init; } = "us";
    public string? CarrierFilter { get; init; }
    public string? CustomCarrier { get; init; }
    public double? Lat { get; init; }
    public double? Lon { get; init; }
    public string? Timezone { get; init; }
    public IReadOnlyList<string>? NativeSdkPropPackages { get; init; }
    public IReadOnlyList<string>? JavaSdkAllowlist { get; init; }
    public string? IntegrityIdentityMode { get; init; }
}

public sealed class ProfileCoherenceGenerator
{
    public static readonly IReadOnlyList<string> DefaultUpwardNativeSdkPropPackages =
    [
        "com.google.android.apps.subscriptions.red",
        "com.darklor.audit",
    ];

    // Verified inland urban bounding boxes (MinLat, MaxLat, MinLon, MaxLon, Timezone, Locale, MinAltM, MaxAltM)
    // across 42 countries — strictly over dry urban land (zero harbor / strait / ocean points).
    private readonly record struct InlandGeoBox(
        double MinLat, double MaxLat, double MinLon, double MaxLon,
        string Tz, string Locale, int MinAltM, int MaxAltM);

    private static readonly Dictionary<string, InlandGeoBox> GeoTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["us"] = new(40.7350, 40.7850, -73.9820, -73.9200, "America/New_York", "en-US", 12, 38),
        ["ca"] = new(43.6720, 43.7580, -79.4580, -79.3620, "America/Toronto", "en-CA", 112, 172),
        ["vn"] = new(10.7820, 10.8320, 106.6460, 106.6920, "Asia/Ho_Chi_Minh", "vi-VN", 6, 16),
        ["kr"] = new(37.4960, 37.5620, 126.9650, 127.0620, "Asia/Seoul", "ko-KR", 18, 48),
        ["jp"] = new(35.6480, 35.7120, 139.6420, 139.7220, "Asia/Tokyo", "ja-JP", 22, 46),
        ["gb"] = new(51.5080, 51.5540, -0.1780, -0.0750, "Europe/London", "en-GB", 14, 36),
        ["de"] = new(52.4880, 52.5440, 13.3150, 13.4380, "Europe/Berlin", "de-DE", 34, 52),
        ["fr"] = new(48.8380, 48.8840, 2.2920, 2.3820, "Europe/Paris", "fr-FR", 32, 65),
        ["sg"] = new(1.3380, 1.3780, 103.8280, 103.8720, "Asia/Singapore", "en-SG", 12, 34),
        ["au"] = new(-33.8820, -33.8120, 151.0020, 151.1120, "Australia/Sydney", "en-AU", 16, 48),
        ["br"] = new(-23.5820, -23.5280, -46.6780, -46.6180, "America/Sao_Paulo", "pt-BR", 735, 795),
        ["in"] = new(28.5920, 28.6520, 77.1850, 77.2450, "Asia/Kolkata", "en-IN", 210, 232),
        ["ru"] = new(55.7280, 55.7820, 37.5750, 37.6620, "Europe/Moscow", "ru-RU", 138, 168),
        ["id"] = new(-6.2580, -6.1980, 106.7980, 106.8520, "Asia/Jakarta", "id-ID", 10, 28),
        ["th"] = new(13.7250, 13.7820, 100.5320, 100.5920, "Asia/Bangkok", "th-TH", 4, 12),
        ["my"] = new(3.1280, 3.1750, 101.6850, 101.7320, "Asia/Kuala_Lumpur", "ms-MY", 38, 68),
        ["ph"] = new(14.5520, 14.6350, 121.0180, 121.0680, "Asia/Manila", "en-PH", 14, 42),
        ["tw"] = new(25.0220, 25.0680, 121.5220, 121.5680, "Asia/Taipei", "zh-TW", 8, 26),
        ["hk"] = new(22.3120, 22.3380, 114.1650, 114.1920, "Asia/Hong_Kong", "zh-HK", 12, 45),
        ["cn"] = new(39.8950, 39.9580, 116.3650, 116.4680, "Asia/Shanghai", "zh-CN", 38, 56),
        ["mx"] = new(19.3980, 19.4480, -99.1850, -99.1320, "America/Mexico_City", "es-MX", 2230, 2260),
        ["it"] = new(45.4520, 45.4920, 9.1650, 9.2180, "Europe/Rome", "it-IT", 115, 132),
        ["es"] = new(40.4020, 40.4520, -3.7180, -3.6680, "Europe/Madrid", "es-ES", 640, 685),
        ["nl"] = new(52.0780, 52.1080, 5.0950, 5.1450, "Europe/Amsterdam", "nl-NL", 3, 12),
        ["be"] = new(50.8280, 50.8650, 4.3380, 4.3950, "Europe/Brussels", "fr-BE", 22, 68),
        ["ch"] = new(47.3680, 47.3980, 8.5150, 8.5580, "Europe/Zurich", "de-CH", 408, 445),
        ["at"] = new(48.1880, 48.2280, 16.3380, 16.3920, "Europe/Vienna", "de-AT", 165, 205),
        ["pl"] = new(52.2080, 52.2520, 20.9780, 21.0380, "Europe/Warsaw", "pl-PL", 98, 118),
        ["se"] = new(59.3320, 59.3580, 18.0280, 18.0780, "Europe/Stockholm", "sv-SE", 14, 38),
        ["no"] = new(59.9180, 59.9450, 10.7280, 10.7820, "Europe/Oslo", "nb-NO", 18, 65),
        ["dk"] = new(55.6680, 55.6950, 12.5120, 12.5580, "Europe/Copenhagen", "da-DK", 8, 24),
        ["fi"] = new(60.1880, 60.2180, 24.9180, 24.9620, "Europe/Helsinki", "fi-FI", 12, 34),
        ["pt"] = new(38.7280, 38.7580, -9.1620, -9.1320, "Europe/Lisbon", "pt-PT", 45, 96),
        ["gr"] = new(38.0180, 38.0580, 23.7750, 23.8220, "Europe/Athens", "el-GR", 145, 215),
        ["tr"] = new(41.0480, 41.0820, 28.9780, 29.0150, "Europe/Istanbul", "tr-TR", 75, 130),
        ["ae"] = new(25.1780, 25.2150, 55.2650, 55.3120, "Asia/Dubai", "ar-AE", 8, 22),
        ["sa"] = new(24.6780, 24.7320, 46.6650, 46.7220, "Asia/Riyadh", "ar-SA", 595, 625),
        ["za"] = new(-26.1280, -26.0820, 28.0350, 28.0780, "Africa/Johannesburg", "en-ZA", 1620, 1690),
        ["nz"] = new(-36.8920, -36.8650, 174.7480, 174.7820, "Pacific/Auckland", "en-NZ", 42, 95),
        ["ar"] = new(-34.6080, -34.5780, -58.4480, -58.4080, "America/Argentina/Buenos_Aires", "es-AR", 18, 32),
        ["cl"] = new(-33.4480, -33.4120, -70.6380, -70.5920, "America/Santiago", "es-CL", 545, 595),
        ["co"] = new(4.6280, 4.6780, -74.0720, -74.0420, "America/Bogota", "es-CO", 2580, 2630),
        ["ua"] = new(50.4180, 50.4580, 30.4950, 30.5480, "Europe/Kyiv", "uk-UA", 155, 192),
        ["cz"] = new(50.0680, 50.1020, 14.4150, 14.4680, "Europe/Prague", "cs-CZ", 205, 255),
        ["ro"] = new(44.4180, 44.4580, 26.0750, 26.1280, "Europe/Bucharest", "ro-RO", 72, 92),
        ["hu"] = new(47.4880, 47.5220, 19.0550, 19.0980, "Europe/Budapest", "hu-HU", 102, 125),
        ["ie"] = new(53.3280, 53.3580, -6.2880, -6.2450, "Europe/Dublin", "en-IE", 14, 38),
    };

    private readonly CatalogRepository _catalog;
    public ProfileCoherenceGenerator() : this(new CatalogRepository()) { }
    public ProfileCoherenceGenerator(CatalogRepository catalog) => _catalog = catalog;

    public static bool TryParseSdkSpoofMode(string? raw, out SdkSpoofMode mode)
    {
        mode = SdkSpoofMode.StrictMatch;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "strict_match":
            case "strictmatch":
                mode = SdkSpoofMode.StrictMatch;
                return true;
            case "downward_full":
            case "downwardfull":
                mode = SdkSpoofMode.DownwardFull;
                return true;
            case "upward_safe":
            case "upwardsafe":
                mode = SdkSpoofMode.UpwardSafe;
                return true;
            case "pin_a13":
            case "pina13":
                mode = SdkSpoofMode.PinA13;
                return true;
            default:
                return false;
        }
    }

    public static string FormatSdkSpoofMode(SdkSpoofMode mode) => mode switch
    {
        SdkSpoofMode.StrictMatch => "strict_match",
        SdkSpoofMode.DownwardFull => "downward_full",
        SdkSpoofMode.UpwardSafe => "upward_safe",
        SdkSpoofMode.PinA13 => "pin_a13",
        _ => "strict_match",
    };

    // Shared deterministic MCC/MNC -> AOSP Carrier ID table matching DarkLorProfileCache.simCarrierId().
    public static int ResolveCarrierId(string? operatorNumeric)
        => TelecomNumberingTables.ResolveCarrierId(operatorNumeric);

    public static string MakeHardwareSerial(string? brand, string? model, Random rng, int? productionYear = null)
        => OemSerialAndOuiTables.MakeHardwareSerial(brand, model, rng, productionYear);

    public ProfileV1 Generate(ProfileFilter filter, Random? rng = null)
    {
        rng ??= Random.Shared;

        // PinA13 MUST select a real Android 13 (SDK 33) record from the catalog — never string-mangle
        // a non-A13 fingerprint (e.g. Replace(":15/", ":13/")).
        DeviceCatalogEntry d;
        if (filter.SdkSpoofMode == SdkSpoofMode.PinA13)
        {
            var a13Matches = _catalog.FilterDevices(filter.Brand, filter.Model, "13");
            if (a13Matches.Count == 0)
                a13Matches = _catalog.FilterDevices(filter.Brand, null, "13");
            if (a13Matches.Count == 0)
                a13Matches = _catalog.FilterDevices(null, null, "13");
            if (a13Matches.Count == 0)
                throw new InvalidOperationException("No real Android 13 (SDK 33) record available in catalog for PinA13 mode.");
            d = a13Matches[rng.Next(a13Matches.Count)];
        }
        else
        {
            d = _catalog.PickDevice(filter.Brand, filter.Model, filter.Os, rng, filter.SdkSpoofMode);
        }

        var carrier = ResolveCarrier(filter, rng);
        var mode = filter.SdkSpoofMode ?? (d.Sdk < 33 ? SdkSpoofMode.DownwardFull : d.Sdk == 33 ? SdkSpoofMode.StrictMatch : SdkSpoofMode.UpwardSafe);
        var release = d.Release;
        var sdk = d.Sdk;
        var fingerprint = d.Fingerprint;
        var description = d.Description;

        var tac = TelecomNumberingTables.ResolveTac(d.Brand, d.Model, rng);
        var (imei0, imei1) = TelecomNumberingTables.MakeImeiPair(tac, rng);
        var imeiSv = TelecomNumberingTables.MakeImeiSv(rng);
        var cleanOperatorNumeric = TelecomNumberingTables.SanitizeMccMnc(carrier.OperatorNumeric, carrier.CountryIso);
        var imsi = TelecomNumberingTables.MakeImsi(cleanOperatorNumeric, carrier.CountryIso, rng);
        var iccid = TelecomNumberingTables.MakeIccid(cleanOperatorNumeric, carrier.CountryIso, rng);
        var phoneNumber = TelecomNumberingTables.MakeMobilePhoneNumber(carrier.CountryIso, cleanOperatorNumeric, rng);
        var eid = TelecomNumberingTables.MakeEid(carrier.CountryIso, rng);
        var networkType = d.Sdk >= 33 ? "LTE" : "LTE";
        var (cellTac, cellCi, cellPci, cellEarfcn) = TelecomNumberingTables.MakeCellIdentity(
            carrier.CountryIso, cleanOperatorNumeric, networkType, rng);

        var prodYear = ResolveProductionYear(d);
        var serial = OemSerialAndOuiTables.MakeHardwareSerial(
            d.Brand,
            string.IsNullOrWhiteSpace(d.MarketName) ? d.Model : $"{d.Model} {d.MarketName}",
            rng,
            prodYear,
            d.SocManufacturer,
            d.DateUtc,
            d.Device);

        var (wifiMac, btMac) = OemSerialAndOuiTables.MakeOemWifiAndBtMacPair(d.Brand, rng);
        var (wifiSsid, wifiBssid, wifiNeighbors) = OemSerialAndOuiTables.MakeRouterWifiEnvironment(carrier.CountryIso, rng);

        var geo = GeoForCountry(carrier.CountryIso);
        var lat = filter.Lat ?? (geo.MinLat + rng.NextDouble() * (geo.MaxLat - geo.MinLat));
        var lon = filter.Lon ?? (geo.MinLon + rng.NextDouble() * (geo.MaxLon - geo.MinLon));
        var alt = geo.MinAltM + rng.Next(Math.Max(1, geo.MaxAltM - geo.MinAltM + 1));
        var tz = filter.Timezone ?? geo.Tz;
        var deviceName = !string.IsNullOrWhiteSpace(d.MarketName) ? d.MarketName : d.Model;

        int memTotalMb = d.MemTotalMb > 0 ? d.MemTotalMb : 8192;
        int storageTotalGb = d.StorageTotalGb > 0 ? d.StorageTotalGb : DefaultStorageGbForRam(memTotalMb);
        var (freqLittle, freqBig, freqPrime) = ResolveCpuClusterFrequencies(d);
        var sensorNameMap = d.SensorNameMap.Count > 0 ? d.SensorNameMap : BuildDefaultSensorNameMap(d);
        var (buildType, buildTags) = ParseBuildTypeAndTags(fingerprint);
        var buildUser = !string.IsNullOrWhiteSpace(d.User) ? d.User : DefaultBuildUserForBrand(d.Brand);
        var clientIdBase = !string.IsNullOrWhiteSpace(d.ClientIdBase) ? d.ClientIdBase : DefaultClientIdBaseForBrand(d.Brand);

        IReadOnlyList<string> nativeSdkPropPackages = filter.NativeSdkPropPackages != null
            ? filter.NativeSdkPropPackages
            : (sdk > 33 ? DefaultUpwardNativeSdkPropPackages : []);
        var javaSdkAllowlist = filter.JavaSdkAllowlist ?? [];
        var integrityIdentityMode = !string.IsNullOrWhiteSpace(filter.IntegrityIdentityMode)
            ? filter.IntegrityIdentityMode.Trim().ToLowerInvariant()
            : (sdk == 33 ? "unified" : "pif_split");

        return new ProfileV1
        {
            Meta = new ProfileMeta
            {
                SchemaVersion = 1,
                ProfileId = Guid.NewGuid().ToString(),
                CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
                PresetName = deviceName,
                WidevineSeed = RandomNonZeroHex(rng, 64),
                BootId = Guid.NewGuid().ToString(),
                VerifiedBootHash = RandomNonZeroHex(rng, 64),
                VerifiedBootKey = RandomNonZeroHex(rng, 64),
            },
            Build = new BuildInfo
            {
                Brand = d.Brand,
                Manufacturer = d.Manufacturer,
                Model = d.Model,
                MarketName = d.MarketName,
                Device = d.Device,
                Product = d.Product,
                Board = d.Board,
                Hardware = d.Hardware,
                Platform = d.Platform,
                SocManufacturer = d.SocManufacturer,
                SocModel = d.SocModel,
                Bootloader = d.Bootloader,
                Baseband = d.Baseband,
                Release = release,
                Sdk = sdk,
                SdkSpoofMode = mode,
                NativeSdkPropPackages = nativeSdkPropPackages,
                JavaSdkAllowlist = javaSdkAllowlist,
                FirstApiLevel = d.FirstApiLevel,
                SecurityPatch = d.SecurityPatch,
                BuildId = d.BuildId,
                DisplayId = d.DisplayId,
                Incremental = d.Incremental,
                Description = description,
                Flavor = d.Flavor,
                Host = d.Host,
                User = buildUser,
                Tags = buildTags,
                Type = buildType,
                ClientIdBase = clientIdBase,
                Date = d.Date,
                DateUtc = d.DateUtc,
                Fingerprint = fingerprint,
            },
            Hardware = new HardwareInfo
            {
                SerialNo = serial,
                CpuHardware = d.CpuHardware,
                CpuModelName = d.CpuModelName,
                CpuAbiFeatures = d.CpuAbiFeatures,
                SocId = d.SocId,
                KernelRelease = d.KernelRelease,
                KernelVersion = d.KernelVersion,
                GlVendor = d.GlVendor,
                GlRenderer = d.GlRenderer,
                GlVersion = d.GlVersion,
                VkVendorId = d.VkVendorId,
                VkDeviceId = d.VkDeviceId,
                VkDeviceName = d.VkDeviceName,
                MemTotalMb = memTotalMb,
                StorageTotalGb = storageTotalGb,
                CpuMaxFreqLittleKhz = freqLittle,
                CpuMaxFreqBigKhz = freqBig,
                CpuMaxFreqPrimeKhz = freqPrime,
                CpuImplementer = d.CpuImplementer,
                CpuPartLittle = d.CpuPartLittle,
                CpuPartBig = d.CpuPartBig,
                CpuVariant = d.CpuVariant,
                CpuRevision = d.CpuRevision,
                CpuFeatures = d.CpuFeatures,
                SocFamily = d.SocFamily,
                SocMachine = d.SocMachine,
                SocRevision = d.SocRevision,
                HwEgl = d.HwEgl,
                HwVulkan = d.HwVulkan,
                HwGralloc = d.HwGralloc,
                HwKeystore = d.HwKeystore,
                SensorDefaultVendor = d.SensorDefaultVendor,
                SensorVendorMap = d.SensorVendorMap,
                SensorNameMap = sensorNameMap,
            },
            Telephony = new TelephonyInfo
            {
                Enabled = true,
                SimCount = 2,
                Imei0 = imei0,
                Imei1 = imei1,
                ImeiSv = imeiSv,
                Imsi = imsi,
                Iccid = iccid,
                Eid = eid,
                PhoneNumber = phoneNumber,
                SimCountryIso = carrier.CountryIso,
                SimOperatorNumeric = cleanOperatorNumeric,
                SimOperatorName = carrier.CarrierName,
                NetCountryIso = carrier.CountryIso,
                NetOperatorNumeric = cleanOperatorNumeric,
                NetOperatorName = carrier.CarrierName,
                NetworkType = networkType,
                RilImpl = d.RilImpl,
                CarrierId = TelecomNumberingTables.ResolveCarrierId(cleanOperatorNumeric, carrier.CountryIso),
                CellTac = cellTac,
                CellCi = cellCi,
                CellPci = cellPci,
                CellEarfcn = cellEarfcn,
            },
            Network = new NetworkInfo
            {
                WifiMac = wifiMac,
                WifiSsid = wifiSsid,
                WifiBssid = wifiBssid,
                WifiScanSynthetic = wifiNeighbors,
                BtMac = btMac,
                BtName = deviceName,
            },
            Location = new LocationInfo
            {
                Enabled = true,
                Latitude = lat,
                Longitude = lon,
                Altitude = alt,
                AccuracyM = 5,
                JitterM = 2,
                GnssSatellites = 10,
                Timezone = tz,
                Locale = geo.Locale,
            },
            Identifiers = new IdentifierInfo
            {
                AndroidIdMode = "per_package_hmac",
                AndroidIdSeed = RandomNonZeroHex(rng, 16),
                AndroidIdFixed = RandomNonZeroHex(rng, 16),
                GsfId = MakeGsfIdDecimal(rng),
                DeviceName = deviceName,
                IntegrityIdentityMode = integrityIdentityMode,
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

    private CarrierCatalogEntry ResolveCarrier(ProfileFilter filter, Random rng)
    {
        if (!string.IsNullOrWhiteSpace(filter.CustomCarrier))
        {
            var parts = filter.CustomCarrier.Split('|');
            if (parts.Length == 2)
            {
                var cleanDigits = TelecomNumberingTables.SanitizeMccMnc(parts[1], filter.CountryIso);
                return new CarrierCatalogEntry
                {
                    CarrierName = parts[0].Trim(),
                    OperatorNumeric = cleanDigits,
                    Mcc = cleanDigits[..3],
                    Mnc = cleanDigits[3..],
                    CountryIso = filter.CountryIso,
                    CountryCode = TelecomNumberingTables.CountryCodeFor(filter.CountryIso),
                    CountryName = filter.CountryIso.ToUpperInvariant(),
                };
            }
        }
        if (!string.IsNullOrWhiteSpace(filter.CarrierFilter))
            return _catalog.PickCarrierByName(filter.CarrierFilter, filter.CountryIso);
        return _catalog.PickCarrier(filter.CountryIso, rng);
    }

    private static InlandGeoBox GeoForCountry(string iso)
        => GeoTable.TryGetValue(iso, out var g) ? g : GeoTable["us"];

    private static int DefaultStorageGbForRam(int memMb)
        => memMb >= 16384 ? 512 : memMb >= 8192 ? 256 : 128;

    private static (int LittleKhz, int BigKhz, int PrimeKhz) ResolveCpuClusterFrequencies(DeviceCatalogEntry d)
    {
        if (d.CpuMaxFreqLittleKhz > 0 && d.CpuMaxFreqBigKhz > 0)
            return (d.CpuMaxFreqLittleKhz, d.CpuMaxFreqBigKhz, d.CpuMaxFreqPrimeKhz);

        var soc = (d.SocModel ?? string.Empty).Trim().ToUpperInvariant();
        return soc switch
        {
            "SM8850" => (3532800, 4608000, 4608000),
            "SM8750" => (3532800, 4320000, 4320000),
            "SM8650" => (2265600, 3148800, 3302400),
            "SM8550" => (2016000, 2803200, 3187200),
            "SM8475" or "SM8450" => (1804800, 2496000, 2995200),
            "MT6993" or "MT6991" => (2400000, 3300000, 3620000),
            "MT6899" => (2100000, 3000000, 3250000),
            "MT6989" => (2000000, 2850000, 3250000),
            _ when soc.Contains("TENSOR G5", StringComparison.Ordinal) || soc.Contains("TENSOR G6", StringComparison.Ordinal) || soc.Contains("LAGUNA", StringComparison.Ordinal) || soc.Contains("MALIBU", StringComparison.Ordinal)
                => (1950000, 2850000, 3400000),
            _ when soc.Contains("TENSOR G4", StringComparison.Ordinal) || soc.Contains("ZUMAPRO", StringComparison.Ordinal)
                => (1950000, 2600000, 3100000),
            _ when soc.Contains("TENSOR G3", StringComparison.Ordinal) || soc.Contains("ZUMA", StringComparison.Ordinal)
                => (1704000, 2367000, 2910000),
            _ when soc.Contains("GS201", StringComparison.Ordinal) || soc.Contains("GS101", StringComparison.Ordinal)
                => (1803000, 2348000, 2850000),
            _ => (2050000, 3200000, 0),
        };
    }

    private static Dictionary<string, string> BuildDefaultSensorNameMap(DeviceCatalogEntry d)
    {
        bool isPixel = d.Brand.Equals("google", StringComparison.OrdinalIgnoreCase);
        if (isPixel)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["accelerometer"] = "LSM6DSV Accelerometer",
                ["gyroscope"] = "LSM6DSV Gyroscope",
                ["magnetometer"] = "MMC5633 Magnetometer",
                ["barometer"] = "ICP20100 Barometer",
                ["light"] = "TCS3701 Ambient Light",
                ["proximity"] = "TCS3701 Proximity",
            };
        }
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["accelerometer"] = "BMI323 Accelerometer",
            ["gyroscope"] = "BMI323 Gyroscope",
            ["magnetometer"] = "AK09918 Magnetometer",
            ["barometer"] = "BMP580 Pressure Sensor",
            ["light"] = "STK33562 Ambient Light Sensor",
            ["proximity"] = "STK33562 Proximity Sensor",
        };
    }

    internal static (string Type, string Tags) ParseBuildTypeAndTags(string? fingerprint)
    {
        if (!string.IsNullOrWhiteSpace(fingerprint))
        {
            var lastColon = fingerprint.LastIndexOf(':');
            if (lastColon > 0 && lastColon + 1 < fingerprint.Length)
            {
                var tail = fingerprint[(lastColon + 1)..];
                var slash = tail.IndexOf('/');
                if (slash > 0 && slash + 1 < tail.Length)
                    return (tail[..slash].Trim(), tail[(slash + 1)..].Trim());
            }
        }
        return ("user", "release-keys");
    }

    internal static string DefaultBuildUserForBrand(string? brand) => (brand ?? "").Trim().ToLowerInvariant() switch
    {
        "google" or "motorola" => "android-build",
        "samsung" => "dpi",
        "xiaomi" or "redmi" or "poco" => "builder",
        "oneplus" or "oppo" or "realme" => "root",
        "vivo" => "compiler",
        "huawei" or "honor" => "test",
        _ => "android-build",
    };

    internal static string DefaultClientIdBaseForBrand(string? brand)
    {
        var b = (brand ?? "google").Trim().ToLowerInvariant();
        var clean = new string(b.Where(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-').ToArray());
        if (string.IsNullOrEmpty(clean)) clean = "google";
        return clean switch
        {
            "redmi" or "poco" => "android-xiaomi",
            _ => "android-" + clean,
        };
    }

    private static int? ResolveProductionYear(DeviceCatalogEntry d)
    {
        var label = $"{d.MarketName} {d.Model}";
        var inferred = OemSerialAndOuiTables.InferReleaseYearFromModel(d.Brand, label);
        if (inferred.HasValue) return inferred.Value;

        if (!string.IsNullOrWhiteSpace(d.DateUtc) &&
            long.TryParse(d.DateUtc.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSec) &&
            unixSec > 1_400_000_000L)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime.Year;
        }
        if (!string.IsNullOrWhiteSpace(d.SecurityPatch) &&
            d.SecurityPatch.Length >= 4 &&
            int.TryParse(d.SecurityPatch.AsSpan(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out var patchYr) &&
            patchYr is >= 2018 and <= 2030)
        {
            return patchYr;
        }
        return null;
    }

    private static string MakeGsfIdDecimal(Random rng)
    {
        // Positive signed 64-bit Gservices android_id decimal string (19 digits, 3.0e18..4.5e18 realistic GSF checkin range).
        long hi = 3_000_000_000L + rng.Next(1_500_000_000);
        long lo = rng.Next(1_000_000_000);
        long id = hi * 1_000_000_000L + lo;
        return id.ToString(CultureInfo.InvariantCulture);
    }

    private static string RandomNonZeroHex(Random rng, int count)
    {
        if (count <= 0) return string.Empty;
        char first = "123456789abcdef"[rng.Next(15)];
        return first + string.Concat(Enumerable.Range(0, count - 1).Select(_ => "0123456789abcdef"[rng.Next(16)]));
    }
}
