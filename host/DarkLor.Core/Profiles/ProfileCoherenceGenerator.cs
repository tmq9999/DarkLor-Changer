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
        "com.google.android.gms.unstable",
        "com.google.android.apps.subscriptions.red",
        "com.darklor.audit",
    ];
    // Real TAC prefixes per brand (first 8 digits of IMEI).
    private static readonly Dictionary<string, string[]> TacTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["samsung"] = new[] { "35362710", "35693810", "35444610", "35925409" },
        ["google"] = new[] { "35156210", "35392010", "35914710" },
        ["xiaomi"] = new[] { "35940105", "86770204", "86171105" },
        ["oneplus"] = new[] { "86464305", "86532605" },
        ["oppo"] = new[] { "86516605", "86962405" },
        ["vivo"] = new[] { "86378104", "86698505" },
        ["huawei"] = new[] { "86178305", "86761705" },
    };

    // Country → representative city centroid + IANA timezone + locale.
    private static readonly Dictionary<string, (double Lat, double Lon, string Tz, string Locale)> GeoTable = new(StringComparer.OrdinalIgnoreCase)
    {
        ["us"] = (40.7128, -74.0060, "America/New_York", "en-US"),
        ["ca"] = (43.6532, -79.3832, "America/Toronto", "en-CA"),
        ["vn"] = (10.8231, 106.6297, "Asia/Ho_Chi_Minh", "vi-VN"),
        ["kr"] = (37.5665, 126.9780, "Asia/Seoul", "ko-KR"),
        ["jp"] = (35.6762, 139.6503, "Asia/Tokyo", "ja-JP"),
        ["gb"] = (51.5074, -0.1278, "Europe/London", "en-GB"),
        ["de"] = (52.5200, 13.4050, "Europe/Berlin", "de-DE"),
        ["fr"] = (48.8566, 2.3522, "Europe/Paris", "fr-FR"),
        ["sg"] = (1.3521, 103.8198, "Asia/Singapore", "en-SG"),
        ["au"] = (-33.8688, 151.2093, "Australia/Sydney", "en-AU"),
        ["br"] = (-23.5505, -46.6333, "America/Sao_Paulo", "pt-BR"),
        ["in"] = (28.6139, 77.2090, "Asia/Kolkata", "en-IN"),
        ["ru"] = (55.7558, 37.6173, "Europe/Moscow", "ru-RU"),
        ["id"] = (-6.2088, 106.8456, "Asia/Jakarta", "id-ID"),
        ["th"] = (13.7563, 100.5018, "Asia/Bangkok", "th-TH"),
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
    {
        if (string.IsNullOrWhiteSpace(operatorNumeric)) return 0;
        return operatorNumeric.Trim() switch
        {
            "45204" => 1989, // Viettel (VN)
            "45202" => 1990, // Vinaphone (VN)
            "45201" => 1991, // Mobifone (VN)
            "311480" or "311284" => 1839, // Verizon (US)
            "310260" => 1187, // T-Mobile (US)
            "310410" => 1,    // AT&T (US)
            "23415" => 29,    // Vodafone (GB)
            "26201" => 3,     // Telekom (DE)
            "44010" => 1506,  // NTT Docomo (JP)
            "45005" => 1892,  // SK Telecom (KR)
            _ => 1839,
        };
    }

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
        var tac = TacForBrand(d.Brand, rng);
        var imei = MakeImei(tac, rng);
        var imsi = carrier.OperatorNumeric + RandomDigits(rng, 15 - carrier.OperatorNumeric.Length);
        // ICCID: 89 + country calling code + issuer digits + Luhn check digit (ITU-T E.118).
        var iccid = MakeIccid(carrier.OperatorNumeric, rng);
        var prodYear = ResolveProductionYear(d);
        var serial = MakeHardwareSerial(d.Brand, string.IsNullOrWhiteSpace(d.MarketName) ? d.Model : d.MarketName, rng, prodYear);
        var geo = GeoForCountry(carrier.CountryIso);
        var lat = filter.Lat ?? geo.Lat + (rng.NextDouble() - 0.5) * 0.2;
        var lon = filter.Lon ?? geo.Lon + (rng.NextDouble() - 0.5) * 0.2;
        var tz = filter.Timezone ?? geo.Tz;
        var deviceName = !string.IsNullOrWhiteSpace(d.MarketName) ? d.MarketName : d.Model;
        IReadOnlyList<string> nativeSdkPropPackages = filter.NativeSdkPropPackages != null
            ? filter.NativeSdkPropPackages
            : (sdk > 33 ? DefaultUpwardNativeSdkPropPackages : []);
        var javaSdkAllowlist = filter.JavaSdkAllowlist ?? [];
        // On our Android 13 (SDK 33) base ROM, only SDK 33 profiles default to unified mode;
        // SDK != 33 profiles default to pif_split so gms.unstable/vending never hit SDK_INT=33 vs :16/ mismatches.
        var integrityIdentityMode = !string.IsNullOrWhiteSpace(filter.IntegrityIdentityMode)
            ? filter.IntegrityIdentityMode.Trim().ToLowerInvariant()
            : (sdk == 33 ? "unified" : "pif_split");
        return new ProfileV1
        {
            Meta = new ProfileMeta { SchemaVersion = 1, ProfileId = Guid.NewGuid().ToString(), CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), PresetName = d.MarketName, WidevineSeed = RandomHex(rng, 64), BootId = Guid.NewGuid().ToString(), VerifiedBootHash = RandomHex(rng, 64) },
            Build = new BuildInfo { Brand = d.Brand, Manufacturer = d.Manufacturer, Model = d.Model, MarketName = d.MarketName, Device = d.Device, Product = d.Product, Board = d.Board, Hardware = d.Hardware, Platform = d.Platform, SocManufacturer = d.SocManufacturer, SocModel = d.SocModel, Bootloader = d.Bootloader, Baseband = d.Baseband, Release = release, Sdk = sdk, SdkSpoofMode = mode, NativeSdkPropPackages = nativeSdkPropPackages, JavaSdkAllowlist = javaSdkAllowlist, FirstApiLevel = d.FirstApiLevel, SecurityPatch = d.SecurityPatch, BuildId = d.BuildId, DisplayId = d.DisplayId, Incremental = d.Incremental, Description = description, Flavor = d.Flavor, Host = d.Host, Date = d.Date, DateUtc = d.DateUtc, Fingerprint = fingerprint },
            Hardware = new HardwareInfo
            {
                SerialNo = serial, CpuHardware = d.CpuHardware, CpuModelName = d.CpuModelName,
                CpuAbiFeatures = d.CpuAbiFeatures, SocId = d.SocId, KernelRelease = d.KernelRelease,
                KernelVersion = d.KernelVersion, GlVendor = d.GlVendor, GlRenderer = d.GlRenderer,
                GlVersion = d.GlVersion, VkVendorId = d.VkVendorId, VkDeviceId = d.VkDeviceId,
                VkDeviceName = d.VkDeviceName, MemTotalMb = d.MemTotalMb > 0 ? d.MemTotalMb : 8192,
                CpuImplementer = d.CpuImplementer, CpuPartLittle = d.CpuPartLittle,
                CpuPartBig = d.CpuPartBig, CpuVariant = d.CpuVariant, CpuRevision = d.CpuRevision,
                CpuFeatures = d.CpuFeatures, SocFamily = d.SocFamily, SocMachine = d.SocMachine,
                SocRevision = d.SocRevision, HwEgl = d.HwEgl, HwVulkan = d.HwVulkan,
                HwGralloc = d.HwGralloc, HwKeystore = d.HwKeystore,
                SensorDefaultVendor = d.SensorDefaultVendor, SensorVendorMap = d.SensorVendorMap
            },
            Telephony = new TelephonyInfo { Enabled = true, SimCount = 1, Imei0 = imei, Imsi = imsi, Iccid = iccid, PhoneNumber = "+" + carrier.CountryCode + RandomDigits(rng, 10), SimCountryIso = carrier.CountryIso, SimOperatorNumeric = carrier.OperatorNumeric, SimOperatorName = carrier.CarrierName, NetCountryIso = carrier.CountryIso, NetOperatorNumeric = carrier.OperatorNumeric, NetOperatorName = carrier.CarrierName, NetworkType = "LTE", RilImpl = d.RilImpl, CarrierId = ResolveCarrierId(carrier.OperatorNumeric) },
            Network = new NetworkInfo { WifiMac = RandomMac(rng), WifiSsid = "HomeWifi", WifiBssid = RandomMac(rng), WifiScanSynthetic = [], BtMac = RandomMac(rng), BtName = deviceName },
            Location = new LocationInfo { Enabled = true, Latitude = lat, Longitude = lon, Altitude = 100, AccuracyM = 5, JitterM = 2, GnssSatellites = 10, Timezone = tz, Locale = geo.Locale },
            Identifiers = new IdentifierInfo { AndroidIdMode = "per_package_hmac", AndroidIdSeed = RandomHex(rng, 16), DeviceName = deviceName, IntegrityIdentityMode = integrityIdentityMode, HideAdb = true, HideDevOptions = true, HidePackages = [] },
            Battery = new BatteryInfo { SpoofEnabled = true, HideUsbCharging = true, LevelStart = 65, DrainPctPerHour = 4, TempDecidegc = 300, VoltageMv = 4050 }
        };
    }

    private CarrierCatalogEntry ResolveCarrier(ProfileFilter filter, Random rng)
    {
        if (!string.IsNullOrWhiteSpace(filter.CustomCarrier))
        {
            var parts = filter.CustomCarrier.Split('|');
            if (parts.Length == 2 && parts[1].Length >= 5)
                return new CarrierCatalogEntry
                {
                    CarrierName = parts[0],
                    OperatorNumeric = parts[1],
                    Mcc = parts[1][..3],
                    Mnc = parts[1][3..],
                    CountryIso = filter.CountryIso,
                    CountryCode = CountryCodeFor(filter.CountryIso),
                    CountryName = filter.CountryIso.ToUpperInvariant(),
                };
        }
        if (!string.IsNullOrWhiteSpace(filter.CarrierFilter))
            return _catalog.PickCarrierByName(filter.CarrierFilter, filter.CountryIso);
        return _catalog.PickCarrier(filter.CountryIso, rng);
    }

    private static string CountryCodeFor(string iso) => iso.ToLowerInvariant() switch
    {
        "us" or "ca" => "1", "vn" => "84", "kr" => "82", "jp" => "81", "gb" => "44",
        "de" => "49", "fr" => "33", "sg" => "65", "au" => "61", "br" => "55",
        "in" => "91", "ru" => "7", "id" => "62", "th" => "66", _ => "1",
    };

    private static (double Lat, double Lon, string Tz, string Locale) GeoForCountry(string iso)
        => GeoTable.TryGetValue(iso, out var g) ? g : GeoTable["us"];

    private static string TacForBrand(string brand, Random rng)
        => TacTable.TryGetValue(brand, out var tacs) ? tacs[rng.Next(tacs.Length)] : "35123456";

    private static string MakeIccid(string operatorNumeric, Random rng)
    {
        // 89 + issuer identifier (carrier MCCMNC) + account digits to length 19, then Luhn.
        var body = "89" + operatorNumeric + RandomDigits(rng, 19 - 2 - operatorNumeric.Length - 1);
        return body + LuhnDigit(body);
    }

    private static int LuhnDigit(string body)
    {
        int sum = 0; bool dbl = true;
        for (int i = body.Length - 1; i >= 0; i--) { int n = body[i] - '0'; if (dbl) { n *= 2; if (n > 9) n -= 9; } sum += n; dbl = !dbl; }
        return (10 - (sum % 10)) % 10;
    }

    private const string SerialAlnum = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string SerialLettersNonHex = "GHJKLMNPQRSTUVWXYZ";
    private const string SerialMonthCodes = "123456789ABC";

    private static int? ResolveProductionYear(DeviceCatalogEntry d)
    {
        var label = $"{d.MarketName} {d.Model}";
        var inferred = InferReleaseYearFromModel(d.Brand, label);
        if (inferred.HasValue) return inferred.Value;

        if (!string.IsNullOrWhiteSpace(d.DateUtc) &&
            long.TryParse(d.DateUtc.Trim(), out var unixSec) &&
            unixSec > 1_400_000_000L)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime.Year;
        }
        if (!string.IsNullOrWhiteSpace(d.SecurityPatch) &&
            d.SecurityPatch.Length >= 4 &&
            int.TryParse(d.SecurityPatch.AsSpan(0, 4), out var patchYr) &&
            patchYr is >= 2018 and <= 2030)
        {
            return patchYr;
        }
        return null;
    }

    private static int? InferReleaseYearFromModel(string? brand, string? modelOrMarket)
    {
        if (string.IsNullOrWhiteSpace(modelOrMarket)) return null;
        var m = modelOrMarket.Trim();
        var b = (brand ?? string.Empty).Trim().ToLowerInvariant();
        if (b == "google" || m.Contains("Pixel", StringComparison.OrdinalIgnoreCase))
        {
            if (m.Contains("Pixel 11", StringComparison.OrdinalIgnoreCase)) return 2026;
            if (m.Contains("Pixel 10a", StringComparison.OrdinalIgnoreCase)) return 2026;
            if (m.Contains("Pixel 10", StringComparison.OrdinalIgnoreCase)) return 2025;
            if (m.Contains("Pixel 9a", StringComparison.OrdinalIgnoreCase)) return 2025;
            if (m.Contains("Pixel 9", StringComparison.OrdinalIgnoreCase)) return 2024;
            if (m.Contains("Pixel 8a", StringComparison.OrdinalIgnoreCase)) return 2024;
            if (m.Contains("Pixel 8", StringComparison.OrdinalIgnoreCase)) return 2023;
            if (m.Contains("Pixel 7a", StringComparison.OrdinalIgnoreCase)) return 2023;
            if (m.Contains("Pixel 7", StringComparison.OrdinalIgnoreCase)) return 2022;
            if (m.Contains("Pixel 6a", StringComparison.OrdinalIgnoreCase)) return 2022;
            if (m.Contains("Pixel 6", StringComparison.OrdinalIgnoreCase)) return 2021;
        }
        else if (b == "samsung")
        {
            if (m.Contains("S94", StringComparison.OrdinalIgnoreCase) || m.Contains("S26", StringComparison.OrdinalIgnoreCase) || m.Contains("F97", StringComparison.OrdinalIgnoreCase)) return 2026;
            if (m.Contains("S93", StringComparison.OrdinalIgnoreCase) || m.Contains("S25", StringComparison.OrdinalIgnoreCase) || m.Contains("F96", StringComparison.OrdinalIgnoreCase) || m.Contains("F76", StringComparison.OrdinalIgnoreCase)) return 2025;
            if (m.Contains("S92", StringComparison.OrdinalIgnoreCase) || m.Contains("S24", StringComparison.OrdinalIgnoreCase) || m.Contains("F95", StringComparison.OrdinalIgnoreCase) || m.Contains("A55", StringComparison.OrdinalIgnoreCase)) return 2024;
            if (m.Contains("S91", StringComparison.OrdinalIgnoreCase) || m.Contains("S23", StringComparison.OrdinalIgnoreCase) || m.Contains("F94", StringComparison.OrdinalIgnoreCase) || m.Contains("A54", StringComparison.OrdinalIgnoreCase)) return 2023;
            if (m.Contains("S90", StringComparison.OrdinalIgnoreCase) || m.Contains("S22", StringComparison.OrdinalIgnoreCase)) return 2022;
        }
        return null;
    }

    private static char SamsungYearCode(int year) => year switch
    {
        <= 2019 => 'M',
        2020 => 'N',
        2021 => 'R',
        2022 => 'T',
        2023 => 'W',
        2024 => 'X',
        2025 => 'Y',
        _ => 'Z', // 2026+
    };

    public static string MakeHardwareSerial(string? brand, string? model, Random rng, int? productionYear = null)
    {
        var b = (brand ?? string.Empty).Trim().ToLowerInvariant();
        var inferredYear = productionYear ?? InferReleaseYearFromModel(b, model);
        switch (b)
        {
            case "samsung":
            {
                // Authentic 11-char Samsung factory serial: (R58|RF8|R3C|R5C) + YearCode + MonthCode + 6 uppercase alnum.
                string[] prefixes = ["R58", "RF8", "R3C", "R5C"];
                var pfx = prefixes[rng.Next(prefixes.Length)];
                char yr;
                if (inferredYear.HasValue)
                {
                    yr = SamsungYearCode(inferredYear.Value);
                }
                else
                {
                    const string yearCodes = "TWXYZ"; // 2022..2026
                    yr = yearCodes[rng.Next(yearCodes.Length)];
                }
                var mo = SerialMonthCodes[rng.Next(SerialMonthCodes.Length)];
                return $"{pfx}{yr}{mo}{RandomAlphabet(rng, SerialAlnum, 6)}";
            }
            case "google":
            {
                // Authentic 14-char Google Pixel Foxconn/Compal factory serial:
                // Y (last digit of manufacturing year) + M (1..9,A..C) + DD (01..28) + Factory ("1FD"|"1JE"|"1AP") + 2 line letters + 5 digits.
                int year = Math.Clamp(inferredYear ?? 2025, 2021, 2026);
                char yr = (char)('0' + (year % 10));
                // Flagships launching in August (e.g. Pixel 11 in 2026) are manufactured in months 6..C (Jun..Dec) of launch year.
                string validMonths = (year == 2026 && (model?.Contains("Pixel 11", StringComparison.OrdinalIgnoreCase) ?? false))
                    ? "6789ABC"
                    : SerialMonthCodes;
                var mo = validMonths[rng.Next(validMonths.Length)];
                var day = (1 + rng.Next(28)).ToString("D2");
                string[] factories = ["1FD", "1JE", "1AP"];
                var factory = factories[rng.Next(factories.Length)];
                const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
                var lineCode = $"{letters[rng.Next(letters.Length)]}{letters[rng.Next(letters.Length)]}";
                return $"{yr}{mo}{day}{factory}{lineCode}{RandomDigits(rng, 5)}";
            }
            case "motorola":
            {
                string[] prefixes = ["ZY22", "ZY32"];
                return prefixes[rng.Next(prefixes.Length)] + RandomAlphabet(rng, SerialAlnum, 6);
            }
            case "sony":
            {
                string[] prefixes = ["QV77", "HQ62"];
                return prefixes[rng.Next(prefixes.Length)] + RandomAlphabet(rng, SerialAlnum, 6);
            }
            default:
            {
                // Authentic 12-char uppercase OEM alphanumeric serial (Xiaomi/Redmi/POCO/OPPO/Vivo/OnePlus/Realme/etc.),
                // guaranteed to include mixed digits and non-hex uppercase letters so it never looks like hex digest output.
                var chars = new char[12];
                for (int i = 0; i < chars.Length; i++)
                    chars[i] = SerialAlnum[rng.Next(SerialAlnum.Length)];
                chars[1] = SerialLettersNonHex[rng.Next(SerialLettersNonHex.Length)];
                chars[6] = SerialLettersNonHex[rng.Next(SerialLettersNonHex.Length)];
                chars[3] = (char)('0' + rng.Next(10));
                chars[9] = (char)('0' + rng.Next(10));
                return new string(chars);
            }
        }
    }

    private static string RandomAlphabet(Random rng, string alphabet, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => alphabet[rng.Next(alphabet.Length)]));
    private static string RandomDigits(Random rng, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => rng.Next(10).ToString()));
    private static string RandomHex(Random rng, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => "0123456789abcdef"[rng.Next(16)]));
    private static string RandomMac(Random rng) => string.Join(':', Enumerable.Range(0, 6).Select(i => (i == 0 ? (byte)(rng.Next(256) & 0xFE) : (byte)rng.Next(256)).ToString("x2")));
    private static string MakeImei(string tac, Random rng)
    {
        var body = tac + RandomDigits(rng, 14 - tac.Length);
        return body + LuhnDigit(body);
    }
}
