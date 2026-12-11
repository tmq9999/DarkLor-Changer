using System.Text.Json;

namespace DarkLor.Core.Catalog;

public sealed class CatalogRepository
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public IReadOnlyList<DeviceCatalogEntry> Devices { get; }
    public IReadOnlyList<CarrierCatalogEntry> Carriers { get; }

    public CatalogRepository(string? devicePath = null, string? carrierPath = null)
    {
        var repoRoot = FindRepoRoot();
        var dp = devicePath ?? Path.Combine(repoRoot, "shared", "catalogs", "device-profiles.json");
        var cp = carrierPath ?? Path.Combine(repoRoot, "shared", "catalogs", "carriers.json");
        Devices = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(File.ReadAllText(dp), Options) ?? [];
        Carriers = JsonSerializer.Deserialize<List<CarrierCatalogEntry>>(File.ReadAllText(cp), Options) ?? [];
    }

    public DeviceCatalogEntry PickDevice(string? brand, string? model, string? os)
    {
        return Devices.First(d =>
            (brand == null || d.Brand.Equals(brand, StringComparison.OrdinalIgnoreCase)) &&
            (model == null || d.Model.Equals(model, StringComparison.OrdinalIgnoreCase)) &&
            (os == null || d.Release == os));
    }

    public CarrierCatalogEntry PickCarrier(string countryIso)
    {
        return Carriers.First(c => c.CountryIso.Equals(countryIso, StringComparison.OrdinalIgnoreCase));
    }

    public CarrierCatalogEntry PickCarrierByName(string name, string countryIso)
    {
        return Carriers.FirstOrDefault(c =>
            c.CarrierName.Equals(name, StringComparison.OrdinalIgnoreCase) &&
            c.CountryIso.Equals(countryIso, StringComparison.OrdinalIgnoreCase))
            ?? Carriers.FirstOrDefault(c => c.CarrierName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? PickCarrier(countryIso);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "shared", "catalogs", "device-profiles.json")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }
}

public sealed record DeviceCatalogEntry
{
    public string Brand { get; init; } = string.Empty;
    public string Manufacturer { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string MarketName { get; init; } = string.Empty;
    public string Device { get; init; } = string.Empty;
    public string Product { get; init; } = string.Empty;
    public string Board { get; init; } = string.Empty;
    public string Hardware { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string SocManufacturer { get; init; } = string.Empty;
    public string SocModel { get; init; } = string.Empty;
    public string Bootloader { get; init; } = string.Empty;
    public string Baseband { get; init; } = string.Empty;
    public string Release { get; init; } = string.Empty;
    public int Sdk { get; init; }
    public string DefaultSdkSpoofMode { get; init; } = string.Empty;
    public int FirstApiLevel { get; init; }
    public string SecurityPatch { get; init; } = string.Empty;
    public string BuildId { get; init; } = string.Empty;
    public string DisplayId { get; init; } = string.Empty;
    public string Incremental { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Flavor { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public string Date { get; init; } = string.Empty;
    public string DateUtc { get; init; } = string.Empty;
    public string Fingerprint { get; init; } = string.Empty;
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

public sealed record CarrierCatalogEntry
{
    public string CarrierName { get; init; } = string.Empty;
    public string CountryCode { get; init; } = string.Empty;
    public string CountryIso { get; init; } = string.Empty;
    public string CountryName { get; init; } = string.Empty;
    public string Mcc { get; init; } = string.Empty;
    public string Mnc { get; init; } = string.Empty;
    public string OperatorNumeric { get; init; } = string.Empty;
}
