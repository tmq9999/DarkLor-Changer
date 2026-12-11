using System.Text;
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
}

public sealed class ProfileCoherenceGenerator
{
    private readonly CatalogRepository _catalog;
    public ProfileCoherenceGenerator() : this(new CatalogRepository()) { }
    public ProfileCoherenceGenerator(CatalogRepository catalog) => _catalog = catalog;

    public ProfileV1 Generate(ProfileFilter filter, Random? rng = null)
    {
        rng ??= new Random();
        var d = _catalog.PickDevice(filter.Brand, filter.Model, filter.Os);
        var carrier = _catalog.PickCarrier(filter.CountryIso);
        var mode = filter.SdkSpoofMode ?? (d.Sdk < 33 ? SdkSpoofMode.DownwardFull : d.Sdk == 33 ? SdkSpoofMode.StrictMatch : SdkSpoofMode.UpwardSafe);
        var release = mode == SdkSpoofMode.PinA13 ? "13" : d.Release;
        var sdk = mode == SdkSpoofMode.PinA13 ? 33 : d.Sdk;
        var tac = BrandTacTable.ForBrand(d.Brand);
        var imei = MakeImei(tac, rng);
        var imsi = carrier.OperatorNumeric + RandomDigits(rng, 15 - carrier.OperatorNumeric.Length);
        var iccid = "899" + carrier.OperatorNumeric + RandomDigits(rng, 20 - 3 - carrier.OperatorNumeric.Length);
        var serial = RandomHex(rng, 10);
        return new ProfileV1
        {
            Meta = new ProfileMeta { SchemaVersion = 1, ProfileId = Guid.NewGuid().ToString(), CreatedUtc = DateTimeOffset.UtcNow.ToString("O"), PresetName = d.MarketName, WidevineSeed = RandomHex(rng, 64), BootId = Guid.NewGuid().ToString(), VerifiedBootHash = RandomHex(rng, 64) },
            Build = new BuildInfo { Brand = d.Brand, Manufacturer = d.Manufacturer, Model = d.Model, MarketName = d.MarketName, Device = d.Device, Product = d.Product, Board = d.Board, Hardware = d.Hardware, Platform = d.Platform, SocManufacturer = d.SocManufacturer, SocModel = d.SocModel, Bootloader = d.Bootloader, Baseband = d.Baseband, Release = release, Sdk = sdk, SdkSpoofMode = mode, FirstApiLevel = d.FirstApiLevel, SecurityPatch = d.SecurityPatch, BuildId = d.BuildId, DisplayId = d.DisplayId, Incremental = d.Incremental, Description = d.Description, Flavor = d.Flavor, Host = d.Host, Date = d.Date, DateUtc = d.DateUtc, Fingerprint = d.Fingerprint },
            Hardware = new HardwareInfo { SerialNo = serial, CpuHardware = d.CpuHardware, CpuModelName = d.CpuModelName, CpuAbiFeatures = d.CpuAbiFeatures, SocId = d.SocId, KernelRelease = d.KernelRelease, KernelVersion = d.KernelVersion, GlVendor = d.GlVendor, GlRenderer = d.GlRenderer, GlVersion = d.GlVersion, VkVendorId = d.VkVendorId, VkDeviceId = d.VkDeviceId, VkDeviceName = d.VkDeviceName, SensorVendorMap = d.SensorVendorMap },
            Telephony = new TelephonyInfo { Enabled = true, SimCount = 1, Imei0 = imei, Imsi = imsi, Iccid = iccid, PhoneNumber = "+" + carrier.CountryCode + RandomDigits(rng, 10), SimCountryIso = carrier.CountryIso, SimOperatorNumeric = carrier.OperatorNumeric, SimOperatorName = carrier.CarrierName, NetCountryIso = carrier.CountryIso, NetOperatorNumeric = carrier.OperatorNumeric, NetOperatorName = carrier.CarrierName, NetworkType = "LTE" },
            Network = new NetworkInfo { WifiMac = RandomMac(rng), WifiSsid = "HomeWifi", WifiBssid = RandomMac(rng), WifiScanSynthetic = [], BtMac = RandomMac(rng), BtName = d.MarketName },
            Location = new LocationInfo { Enabled = true, Latitude = 43.7, Longitude = -79.4, Altitude = 100, AccuracyM = 5, JitterM = 2, GnssSatellites = 10, Timezone = "America/Toronto", Locale = "en-US" },
            Identifiers = new IdentifierInfo { AndroidIdMode = "per_package_hmac", AndroidIdSeed = RandomHex(rng, 16), DeviceName = d.MarketName, HideAdb = true, HideDevOptions = true, HidePackages = [] },
            Battery = new BatteryInfo { SpoofEnabled = true, HideUsbCharging = true, LevelStart = 65, DrainPctPerHour = 4, TempDecidegc = 300, VoltageMv = 4050 }
        };
    }

    private static string RandomDigits(Random rng, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => rng.Next(10).ToString()));
    private static string RandomHex(Random rng, int count) => string.Concat(Enumerable.Range(0, count).Select(_ => "0123456789abcdef"[rng.Next(16)]));
    private static string RandomMac(Random rng) => string.Join(':', Enumerable.Range(0, 6).Select(i => (i == 0 ? (byte)(rng.Next(256) & 0xFE) : (byte)rng.Next(256)).ToString("x2")));
    private static string MakeImei(string tac, Random rng)
    {
        var body = tac + RandomDigits(rng, 14 - tac.Length);
        int sum = 0; bool dbl = true;
        for (int i = body.Length - 1; i >= 0; i--) { int n = body[i] - '0'; if (dbl) { n *= 2; if (n > 9) n -= 9; } sum += n; dbl = !dbl; }
        int check = (10 - (sum % 10)) % 10;
        return body + check;
    }
}
