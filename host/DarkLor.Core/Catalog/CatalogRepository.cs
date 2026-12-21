using System.Text.Json;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;

namespace DarkLor.Core.Catalog;

public sealed class CatalogRepository
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public IReadOnlyList<DeviceCatalogEntry> Devices { get; private set; }
    public IReadOnlyList<CarrierCatalogEntry> Carriers { get; }

    public CatalogRepository(string? devicePath = null, string? carrierPath = null)
    {
        var repoRoot = FindRepoRoot();
        if (devicePath == null)
        {
            var defaultPath = ResolveDefaultAuditedCatalogPath(repoRoot);
            var rawDevices = TryReadJsonListWithRetry<DeviceCatalogEntry>(defaultPath);
            Devices = BuildAuditedDefaultDeviceList(rawDevices);
        }
        else
        {
            Devices = TryReadJsonListWithRetry<DeviceCatalogEntry>(devicePath);
        }

        var cp = carrierPath ?? ResolveDefaultCarrierCatalogPath(repoRoot);
        Carriers = CleanCarriers(TryReadJsonListWithRetry<CarrierCatalogEntry>(cp));
    }

    public CatalogRepository(IReadOnlyList<DeviceCatalogEntry> devices, IReadOnlyList<CarrierCatalogEntry>? carriers = null)
    {
        Devices = devices.ToList();
        if (carriers != null)
        {
            Carriers = CleanCarriers(carriers);
        }
        else
        {
            var repoRoot = FindRepoRoot();
            var cp = ResolveDefaultCarrierCatalogPath(repoRoot);
            Carriers = File.Exists(cp)
                ? CleanCarriers(TryReadJsonListWithRetry<CarrierCatalogEntry>(cp))
                : [];
        }
    }

    private static List<T> TryReadJsonListWithRetry<T>(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return [];

        Exception? lastError = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length == 0)
                {
                    Thread.Sleep(20);
                    continue;
                }
                return JsonSerializer.Deserialize<List<T>>(fs, Options) ?? [];
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                lastError = ex;
                Thread.Sleep(25 * (attempt + 1));
            }
        }
        _ = lastError;
        return [];
    }

    private static List<CarrierCatalogEntry> CleanCarriers(IEnumerable<CarrierCatalogEntry> raw)
        => raw
            .Where(c => !string.IsNullOrWhiteSpace(c.OperatorNumeric) &&
                        c.OperatorNumeric.Length is >= 5 and <= 6 &&
                        c.OperatorNumeric.All(char.IsAsciiDigit))
            .ToList();

    private static List<DeviceCatalogEntry> BuildAuditedDefaultDeviceList(IEnumerable<DeviceCatalogEntry> raw)
    {
        var list = new List<DeviceCatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in raw)
        {
            if (ProfileAuditGate.AuditEntry(entry, requireProvenance: true).Count == 0 &&
                !string.IsNullOrWhiteSpace(entry.Fingerprint) &&
                seen.Add(entry.Fingerprint.Trim()))
            {
                list.Add(entry);
            }
        }

        // Ensure audited official-OTA baseline coverage for Android 12 (DownwardFull) and Samsung (A13)
        // even if audited-profiles.json is mid-refresh or lacks an A12 record.
        foreach (var seed in EmbeddedOfficialOtaSeeds)
        {
            if (ProfileAuditGate.AuditEntry(seed, requireProvenance: true).Count == 0 &&
                seen.Add(seed.Fingerprint))
            {
                list.Add(seed);
            }
        }

        return list;
    }

    private static readonly DeviceCatalogEntry[] EmbeddedOfficialOtaSeeds =
    [
        new DeviceCatalogEntry
        {
            Brand = "google",
            Manufacturer = "Google",
            Model = "Pixel 6",
            MarketName = "Pixel 6",
            Device = "oriole",
            Product = "oriole",
            Board = "oriole",
            Hardware = "oriole",
            Platform = "gs101",
            SocManufacturer = "Google",
            SocModel = "GS101",
            Bootloader = "slider-1.2-8410687",
            Baseband = "g5123b-100840-220519-B-8614010",
            Release = "12",
            Sdk = 32,
            DefaultSdkSpoofMode = "downward_full",
            FirstApiLevel = 31,
            SecurityPatch = "2022-07-05",
            BuildId = "SQ3A.220705.004",
            DisplayId = "SQ3A.220705.004",
            Incremental = "8836240",
            Description = "oriole-user 12 SQ3A.220705.004 8836240 release-keys",
            Flavor = "oriole-user",
            Host = "abfarm-release-rbe-64-00042",
            User = "android-build",
            Date = "Wed Jul 13 21:08:11 UTC 2022",
            DateUtc = "1657746491",
            Fingerprint = "google/oriole/oriole:12/SQ3A.220705.004/8836240:user/release-keys",
            CpuHardware = "GS101",
            CpuModelName = "Google Tensor",
            CpuAbiFeatures = "arm64-v8a",
            SocId = "gs101",
            KernelRelease = "5.10.81-android12-9-00001-geba40aecb3b7-ab8534902",
            KernelVersion = "#1 SMP PREEMPT Wed Jun 1 18:14:22 UTC 2022",
            GlVendor = "ARM",
            GlRenderer = "Mali-G78",
            GlVersion = "OpenGL ES 3.2 v1.r34p0-01eac0",
            VkVendorId = "0x13b5",
            VkDeviceId = "0x92020010",
            VkDeviceName = "Mali-G78",
            Provenance = "official_ota",
            MemTotalMb = 8192,
            StorageTotalGb = 128,
            CpuMaxFreqLittleKhz = 1803000,
            CpuMaxFreqBigKhz = 2253000,
            CpuMaxFreqPrimeKhz = 2802000,
            CpuImplementer = "0x41",
            CpuPartLittle = "0xd05",
            CpuPartBig = "0xd44",
            CpuVariant = "0x1",
            CpuRevision = "1",
            CpuFeatures = "fp asimd evtstrm aes pmull sha1 sha2 crc32 atomics fphp asimdhp",
            SocFamily = "Tensor",
            SocMachine = "GS101",
            SocRevision = "1.0",
            HwEgl = "mali",
            HwVulkan = "mali",
            HwGralloc = "gs101",
            HwKeystore = "gs101",
            SensorDefaultVendor = "STMicroelectronics",
            RilImpl = "Samsung Shannon RIL",
            SensorVendorMap = new()
            {
                ["accelerometer"] = "STMicroelectronics",
                ["gyroscope"] = "STMicroelectronics",
                ["magnetometer"] = "AKM",
                ["barometer"] = "STMicroelectronics",
                ["light"] = "AMS",
                ["proximity"] = "AMS",
            },
        },
        new DeviceCatalogEntry
        {
            Brand = "samsung",
            Manufacturer = "samsung",
            Model = "SM-S911B",
            MarketName = "Galaxy S23",
            Device = "dm1q",
            Product = "dm1qxxx",
            Board = "kalama",
            Hardware = "qcom",
            Platform = "kalama",
            SocManufacturer = "Qualcomm",
            SocModel = "SM8550",
            Bootloader = "S911BXXU3AWGJ",
            Baseband = "S911BXXU3AWGJ",
            Release = "13",
            Sdk = 33,
            DefaultSdkSpoofMode = "strict_match",
            FirstApiLevel = 33,
            SecurityPatch = "2023-09-01",
            BuildId = "TP1A.220624.014",
            DisplayId = "TP1A.220624.014.S911BXXS3AWIF",
            Incremental = "S911BXXS3AWIF",
            Description = "dm1qxxx-user 13 TP1A.220624.014 S911BXXS3AWIF release-keys",
            Flavor = "dm1qxxx-user",
            Host = "SWDD6118",
            User = "dpi",
            Date = "Thu Aug 31 14:22:18 KST 2023",
            DateUtc = "1693459338",
            Fingerprint = "samsung/dm1qxxx/dm1q:13/TP1A.220624.014/S911BXXS3AWIF:user/release-keys",
            CpuHardware = "Qualcomm Technologies, Inc Kalama",
            CpuModelName = "Qualcomm Kryo",
            CpuAbiFeatures = "arm64-v8a",
            SocId = "519",
            KernelRelease = "5.15.78-android13-8-26259389-abS911BXXS3AWIF",
            KernelVersion = "#1 SMP PREEMPT Thu Aug 31 14:11:04 KST 2023",
            GlVendor = "Qualcomm",
            GlRenderer = "Adreno (TM) 740",
            GlVersion = "OpenGL ES 3.2 V@0676.42",
            VkVendorId = "0x5143",
            VkDeviceId = "0x43050a01",
            VkDeviceName = "Adreno (TM) 740",
            Provenance = "official_ota",
            MemTotalMb = 8192,
            StorageTotalGb = 256,
            CpuMaxFreqLittleKhz = 2016000,
            CpuMaxFreqBigKhz = 2803200,
            CpuMaxFreqPrimeKhz = 3360000,
            CpuImplementer = "0x51",
            CpuPartLittle = "0xd46",
            CpuPartBig = "0xd4d",
            CpuVariant = "0x1",
            CpuRevision = "2",
            CpuFeatures = "fp asimd evtstrm aes pmull sha1 sha2 crc32 atomics fphp asimdhp",
            SocFamily = "Snapdragon",
            SocMachine = "Kalama",
            SocRevision = "2.0",
            HwEgl = "adreno",
            HwVulkan = "adreno",
            HwGralloc = "kalama",
            HwKeystore = "msm",
            SensorDefaultVendor = "STMicroelectronics",
            RilImpl = "Samsung RIL v4.0",
            SensorVendorMap = new()
            {
                ["accelerometer"] = "STMicroelectronics",
                ["gyroscope"] = "STMicroelectronics",
                ["magnetometer"] = "AKM",
                ["barometer"] = "STMicroelectronics",
                ["light"] = "STMicroelectronics",
                ["proximity"] = "Samsung",
            },
        },
    ];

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

        return Devices.Where(d =>
            MatchBrand(d, brandTokens) &&
            MatchModel(d, modelTokens) &&
            MatchOs(d, osTokens)).ToList();
    }

    public DeviceCatalogEntry PickDevice(string? brand, string? model, string? os)
        => PickDevice(brand, model, os, rng: null, sdkMode: null);

    public DeviceCatalogEntry PickDevice(string? brand, string? model, string? os, Random? rng, SdkSpoofMode? sdkMode = null)
    {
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

        if (modelTokens.Length == 0)
        {
            var nativePropSafe = matches.Where(d => d.Fingerprint.Length is > 0 and < 92).ToList();
            if (nativePropSafe.Count > 0) matches = nativePropSafe;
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

    private static string ResolveDefaultAuditedCatalogPath(string repoRoot)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "shared", "catalogs", "audited-profiles.json");
        if (File.Exists(bundled)) return bundled;
        return Path.Combine(repoRoot, "shared", "catalogs", "audited-profiles.json");
    }

    private static string ResolveDefaultCarrierCatalogPath(string repoRoot)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "shared", "catalogs", "carriers.json");
        if (File.Exists(bundled)) return bundled;
        return Path.Combine(repoRoot, "shared", "catalogs", "carriers.json");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "shared", "catalogs", "audited-profiles.json")) ||
                File.Exists(Path.Combine(dir.FullName, "shared", "catalogs", "device-profiles.json")))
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
    public string User { get; init; } = string.Empty;
    public string ClientIdBase { get; init; } = string.Empty;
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
    public string RilImpl { get; init; } = string.Empty;
    public Dictionary<string, string> SensorVendorMap { get; init; } = new();
    public Dictionary<string, string> SensorNameMap { get; init; } = new();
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
