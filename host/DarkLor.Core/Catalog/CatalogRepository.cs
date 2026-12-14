using System.Text.Json;
using DarkLor.Core.Models;

namespace DarkLor.Core.Catalog;

public sealed class CatalogRepository
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    public IReadOnlyList<DeviceCatalogEntry> Devices { get; private set; }
    public IReadOnlyList<CarrierCatalogEntry> Carriers { get; }

    public CatalogRepository(string? devicePath = null, string? carrierPath = null)
    {
        var repoRoot = FindRepoRoot();
        var dp = devicePath ?? Path.Combine(repoRoot, "shared", "catalogs", "device-profiles.json");
        var cp = carrierPath ?? Path.Combine(repoRoot, "shared", "catalogs", "carriers.json");
        Devices = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(File.ReadAllText(dp), Options) ?? [];
        Carriers = JsonSerializer.Deserialize<List<CarrierCatalogEntry>>(File.ReadAllText(cp), Options) ?? [];
    }

    public CatalogRepository(IReadOnlyList<DeviceCatalogEntry> devices, IReadOnlyList<CarrierCatalogEntry>? carriers = null)
    {
        Devices = devices.ToList();
        if (carriers != null)
        {
            Carriers = carriers.ToList();
        }
        else
        {
            var repoRoot = FindRepoRoot();
            var cp = Path.Combine(repoRoot, "shared", "catalogs", "carriers.json");
            Carriers = File.Exists(cp)
                ? JsonSerializer.Deserialize<List<CarrierCatalogEntry>>(File.ReadAllText(cp), Options) ?? []
                : [];
        }
    }

    public void ReplaceDevices(IReadOnlyList<DeviceCatalogEntry> auditedDevices)
    {
        if (auditedDevices.Count == 0)
            throw new ArgumentException("Refusing to replace device catalog with an empty list.", nameof(auditedDevices));
        Devices = auditedDevices.ToList();
    }

    private static readonly char[] FilterSeparators = [',', ';', '|'];

    public IReadOnlyList<DeviceCatalogEntry> FilterDevices(string? brand, string? model, string? os)
    {
        var brandTokens = SplitTokens(brand);
        var modelTokens = SplitTokens(model);
        var osTokens = SplitTokens(os);

        var matches = Devices.Where(d =>
            MatchBrand(d, brandTokens) &&
            MatchModel(d, modelTokens) &&
            MatchOs(d, osTokens)).ToList();

        return matches;
    }

    public DeviceCatalogEntry PickDevice(string? brand, string? model, string? os)
        => PickDevice(brand, model, os, rng: null, sdkMode: null);

    public DeviceCatalogEntry PickDevice(string? brand, string? model, string? os, Random? rng, SdkSpoofMode? sdkMode = null)
    {
        var brandTokens = SplitTokens(brand);
        var modelTokens = SplitTokens(model);
        var osTokens = SplitTokens(os);

        var matches = FilterDevices(brand, model, os).ToList();

        if (matches.Count == 0)
            throw new InvalidOperationException($"No catalog device matched filter (brand={brand ?? "*"}, model={model ?? "*"}, os={os ?? "*"}).");

        if (modelTokens.Length > 0)
        {
            var exactModelMatches = matches.Where(d => MatchModelExact(d, modelTokens)).ToList();
            if (exactModelMatches.Count > 0)
                matches = exactModelMatches;
        }

        if (osTokens.Length == 0 && sdkMode.HasValue)
        {
            var scoped = sdkMode.Value switch
            {
                SdkSpoofMode.StrictMatch or SdkSpoofMode.PinA13 => matches.Where(d => d.Sdk == 33).ToList(),
                SdkSpoofMode.DownwardFull => matches.Where(d => d.Sdk < 33).ToList(),
                SdkSpoofMode.UpwardSafe => matches.Where(d => d.Sdk > 33).ToList(),
                _ => matches,
            };
            if (scoped.Count > 0) matches = scoped;
        }

        return rng != null ? matches[rng.Next(matches.Count)] : matches[0];
    }

    private static string[] SplitTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var trimmed = raw.Trim();
        if (trimmed.Equals("All", StringComparison.OrdinalIgnoreCase) || trimmed == "*") return [];
        return trimmed
            .Split(FilterSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !t.Equals("All", StringComparison.OrdinalIgnoreCase) && t != "*")
            .ToArray();
    }

    private static bool MatchBrand(DeviceCatalogEntry d, string[] tokens)
    {
        if (tokens.Length == 0) return true;
        foreach (var tok in tokens)
        {
            if (VietnameseTextMatcher.MatchesEquals(d.Brand, tok) ||
                VietnameseTextMatcher.MatchesContains(d.Brand, tok))
                return true;
        }
        return false;
    }

    private static bool MatchModelExact(DeviceCatalogEntry d, string[] tokens)
    {
        foreach (var tok in tokens)
        {
            var dashIdx = tok.IndexOf(" — ", StringComparison.Ordinal);
            var clean = dashIdx > 0 ? tok[..dashIdx].Trim() : tok;
            if (VietnameseTextMatcher.MatchesEquals(d.Model, clean) ||
                VietnameseTextMatcher.MatchesEquals(d.MarketName, clean) ||
                VietnameseTextMatcher.MatchesEquals(d.Device, clean))
                return true;
        }
        return false;
    }

    private static bool MatchModel(DeviceCatalogEntry d, string[] tokens)
    {
        if (tokens.Length == 0) return true;
        foreach (var tok in tokens)
        {
            // Support display format "24129PN74G — Xiaomi 15" by matching the model prefix before " — " too.
            var dashIdx = tok.IndexOf(" — ", StringComparison.Ordinal);
            var clean = dashIdx > 0 ? tok[..dashIdx].Trim() : tok;
            if (VietnameseTextMatcher.MatchesEquals(d.Model, clean) ||
                VietnameseTextMatcher.MatchesEquals(d.MarketName, clean) ||
                VietnameseTextMatcher.MatchesEquals(d.Device, clean) ||
                VietnameseTextMatcher.MatchesContains(d.Model, clean) ||
                VietnameseTextMatcher.MatchesContains(d.MarketName, clean) ||
                VietnameseTextMatcher.MatchesContains(d.Device, clean))
                return true;
        }
        return false;
    }

    private static bool MatchOs(DeviceCatalogEntry d, string[] tokens)
    {
        if (tokens.Length == 0) return true;
        foreach (var tok in tokens)
        {
            var folded = VietnameseTextMatcher.FoldAscii(tok).Trim();
            var clean = folded.StartsWith("android ", StringComparison.OrdinalIgnoreCase) ? folded[8..].Trim() : folded;
            if (d.Release.Equals(clean, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public CarrierCatalogEntry PickCarrier(string countryIso)
        => PickCarrier(countryIso, rng: null);

    public CarrierCatalogEntry PickCarrier(string countryIso, Random? rng)
    {
        var matches = Carriers.Where(c => c.CountryIso.Equals(countryIso, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0)
            throw new InvalidOperationException($"No catalog carrier matched country '{countryIso}'.");
        return rng != null ? matches[rng.Next(matches.Count)] : matches[0];
    }

    public CarrierCatalogEntry PickCarrierByName(string name, string countryIso)
    {
        return Carriers.FirstOrDefault(c =>
            VietnameseTextMatcher.MatchesEquals(c.CarrierName, name) &&
            c.CountryIso.Equals(countryIso, StringComparison.OrdinalIgnoreCase))
            ?? Carriers.FirstOrDefault(c =>
                VietnameseTextMatcher.MatchesContains(c.CarrierName, name) &&
                c.CountryIso.Equals(countryIso, StringComparison.OrdinalIgnoreCase))
            ?? Carriers.FirstOrDefault(c => VietnameseTextMatcher.MatchesEquals(c.CarrierName, name))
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
    public string Provenance { get; init; } = string.Empty;
    public int MemTotalMb { get; init; }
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
    public string RilImpl { get; init; } = string.Empty;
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
