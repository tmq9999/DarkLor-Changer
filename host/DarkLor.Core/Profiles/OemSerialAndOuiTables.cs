using System.Globalization;

namespace DarkLor.Core.Profiles;

/// <summary>
/// Authentic OEM hardware serial numbers (Xiaomi/Redmi/POCO, OnePlus/OPPO/realme, vivo, Huawei/HONOR,
/// Google Pixel Foxconn/Compal codename SKU, Samsung region-plant clamped &lt;= OTA DateUtc),
/// registered IEEE MA-L OEM UAA MAC addresses (WifiMac + paired BtMac NIC+1), and consumer router/ONT
/// IEEE UAA BSSIDs with 55+ regional SSID templates.
/// </summary>
public static class OemSerialAndOuiTables
{
    private const string SerialAlnum = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string SerialMonthCodes = "123456789ABC";

    // Google Pixel codename -> authentic 2-letter Foxconn/Compal SKU codes.
    private static readonly Dictionary<string, string[]> PixelCodenameSkus = new(StringComparer.OrdinalIgnoreCase)
    {
        ["grizzly"] = ["GZ", "KD", "JH"],
        ["mustang"] = ["JG", "MU"],
        ["blazer"] = ["JF", "BZ"],
        ["rango"] = ["JR", "RG"],
        ["komodo"] = ["AD", "KM"],
        ["caiman"] = ["AC", "CM"],
        ["tokay"] = ["AB", "TK"],
        ["comet"] = ["AE", "CT"],
        ["tegu"] = ["AF", "TG"],
        ["husky"] = ["GP", "HK"],
        ["shiba"] = ["GK", "SB"],
        ["akita"] = ["AK", "GJ"],
        ["felix"] = ["FX", "GL"],
        ["tangorpro"] = ["GT", "TP"],
        ["cheetah"] = ["GE", "CH"],
        ["panther"] = ["GQ", "PN"],
        ["lynx"] = ["LX", "GW"],
        ["bluejay"] = ["GX", "BJ"],
        ["raven"] = ["GS", "RV"],
        ["oriole"] = ["GR", "OR"],
    };

    // Registered IEEE MA-L OEM OUI prefixes (strictly UAA unicast: (firstByte & 0x03) == 0x00).
    private static readonly Dictionary<string, byte[][]> OemWifiOuis = new(StringComparer.OrdinalIgnoreCase)
    {
        ["samsung"] =
        [
            [0xD0, 0xC5, 0xF3], [0xE4, 0xFA, 0xED], [0x50, 0x77, 0x05],
            [0x8C, 0xF5, 0xA3], [0xBC, 0x72, 0xB1], [0x28, 0x39, 0x5E],
        ],
        ["google"] =
        [
            [0x3C, 0x28, 0x6D], [0xF8, 0x0F, 0xF9], [0x94, 0xEB, 0x2C],
            [0xD8, 0xEB, 0x46], [0xA4, 0x77, 0x33],
        ],
        ["xiaomi"] =
        [
            [0x28, 0x6C, 0x07], [0x64, 0xCC, 0x2E], [0x7C, 0x1D, 0xD9],
            [0xEC, 0x41, 0x18], [0x50, 0x64, 0x2B], [0xFC, 0x64, 0xBA],
        ],
        ["redmi"] =
        [
            [0x28, 0x6C, 0x07], [0x64, 0xCC, 0x2E], [0xEC, 0x41, 0x18], [0xFC, 0x64, 0xBA],
        ],
        ["poco"] =
        [
            [0x7C, 0x1D, 0xD9], [0x50, 0x64, 0x2B], [0x64, 0xCC, 0x2E],
        ],
        ["oneplus"] =
        [
            [0x94, 0x65, 0x2D], [0xC0, 0xEE, 0xFB], [0x64, 0xA2, 0xF9],
        ],
        ["oppo"] =
        [
            [0xA8, 0x1B, 0x5A], [0xE8, 0xBB, 0xA8], [0x2C, 0x5B, 0xB8], [0x8C, 0x0E, 0xE3],
        ],
        ["realme"] =
        [
            [0x2C, 0x5B, 0xB8], [0x8C, 0x0E, 0xE3], [0xA8, 0x1B, 0x5A],
        ],
        ["vivo"] =
        [
            [0x88, 0x40, 0x3B], [0xD4, 0x63, 0xC6], [0x2C, 0xFF, 0x35],
        ],
        ["huawei"] =
        [
            [0x00, 0xE0, 0xFC], [0x48, 0xDB, 0x50], [0x88, 0x28, 0xB3], [0xE0, 0x24, 0x7F],
        ],
        ["honor"] =
        [
            [0x48, 0xDB, 0x50], [0xE0, 0x24, 0x7F], [0x88, 0x28, 0xB3],
        ],
        ["motorola"] =
        [
            [0xF8, 0xCF, 0xC5], [0x40, 0x78, 0x6A], [0xDC, 0xBF, 0xE9],
        ],
        ["sony"] =
        [
            [0x00, 0xEB, 0x2D], [0x30, 0x39, 0x26], [0x58, 0x17, 0x0C],
        ],
        ["asus"] =
        [
            [0x04, 0xD4, 0xC4], [0x2C, 0xFD, 0xA1], [0xF0, 0x2F, 0x74],
        ],
        ["nothing"] =
        [
            [0x2C, 0xBE, 0xEB], [0x98, 0x0D, 0x6F],
        ],
    };

    private static readonly byte[][] FallbackChipsetUaaOuis =
    [
        [0x00, 0x03, 0x7F], // Qualcomm Atheros
        [0x00, 0x10, 0x18], // Broadcom
        [0x00, 0x0C, 0xE7], // MediaTek
        [0x64, 0xBC, 0x0C], // LG Innotek / Murata
    ];

    // Registered IEEE MA-L Consumer Router & ISP ONT OUIs (strictly UAA unicast: (b0 & 0x03) == 0x00).
    private static readonly byte[][] RouterUaaOuis =
    [
        [0x50, 0xC7, 0xBF], [0xC0, 0x25, 0xE9], [0x98, 0xDA, 0xC4], [0xB0, 0xBE, 0x76], // TP-Link
        [0x04, 0xD4, 0xC4], [0x2C, 0xFD, 0xA1], [0x38, 0xD5, 0x47],                     // ASUS
        [0xA0, 0x40, 0xA0], [0x9C, 0x3D, 0xCF], [0x28, 0x80, 0x88],                     // Netgear
        [0xC0, 0x56, 0x27], [0x14, 0x91, 0x82],                                         // Belkin / Linksys
        [0x00, 0x1D, 0xCE], [0xD4, 0x04, 0xCD], [0xF8, 0xA0, 0x97],                     // ARRIS / CommScope
        [0x7C, 0xB7, 0x33], [0xE4, 0x9E, 0x12],                                         // Sagemcom / Technicolor
        [0x48, 0x57, 0x02], [0x70, 0x9F, 0x2D], [0xD4, 0x6E, 0x0E],                     // FiberHome / Huawei / ZTE ONT
        [0x00, 0x24, 0xA5], [0x10, 0x6F, 0x3F],                                         // Buffalo JP
        [0x00, 0x26, 0x66], [0x70, 0x5D, 0xCC],                                         // EFM ipTIME / KT KR
    ];

    // 56 regional residential / fiber / ISP SSID templates (`{H4}` -> 4 hex uppercase, `{H2}` -> 2 hex, `{D4}` -> 4 digits, `{D2}` -> 2 digits).
    private static readonly Dictionary<string, string[]> RegionalSsidTemplates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["us"] =
        [
            "XFINITY_5G_{H4}", "ATT-WIFI-{D4}", "SpectrumSetup-{H2}", "Verizon_{H4}",
            "NETGEAR{D2}-5G", "TP-Link_{H4}_5G", "ASUS_{H2}_5G", "MySpectrumWiFi{H2}-5G",
        ],
        ["ca"] =
        [
            "Bell_{D4}", "Rogers5G-{H4}", "TELUS{D4}", "Shaw-{H4}-5G", "TP-Link_{H4}_5G", "Videotron_{H4}",
        ],
        ["vn"] =
        [
            "Viettel_5G_{H4}", "VNPT_{H4}_5G", "FPT_Telecom_{H4}", "TP-Link_{H4}_5G",
            "Nha_{D2}_5G", "Tenda_{H4}_5G", "ASUS_{H4}_5G", "Cafe_{D2}_5G",
        ],
        ["kr"] =
        [
            "KT_GiGA_5G_{H4}", "SK_WiFiGIGA{H4}", "U+Net{H4}", "iptime5G_{H2}", "KT_WiFi_{H4}",
        ],
        ["jp"] =
        [
            "Buffalo-A-{H4}", "aterm-{h6}-a", "SoftBank-5G-{H4}", "docomo-hikari-{H4}", "elecom5g-{h6}",
        ],
        ["gb"] =
        [
            "SKY{H4}", "BT-{H4}", "VM{D4}5G", "TalkTalk{H4}", "Vodafone-{H4}", "EE-Hub-{H4}",
        ],
        ["de"] =
        [
            "FRITZ!Box 7590 {H2}", "MagentaWLAN-{H4}", "Vodafone-{H4}", "o2-WLAN{D2}", "WLAN-{H4}",
        ],
        ["fr"] =
        [
            "Livebox-{H4}", "Freebox-{H4}", "Bbox-{H4}", "SFR_{H4}_5GHZ", "Orange-{H4}",
        ],
        ["sg"] =
        [
            "Singtel-5G-{H4}", "StarHub-{H4}_5G", "M1-Fibre-{H4}", "ASUS_{H4}_5G",
        ],
        ["au"] =
        [
            "Telstra{H4}", "Optus_{H4}_5G", "TPG-{H4}-5G", "AussieBB_{H4}",
        ],
        ["th"] =
        [
            "AIS_FIBRE_5G_{H4}", "TrueOnline_5G_{H4}", "3BB_5G_{H4}", "TP-Link_{H4}_5G",
        ],
        ["br"] =
        [
            "CLARO_5G_{H4}", "VIVO-FIBRA-{H4}", "OI_WIFI_{H4}", "TP-Link_{H4}_5G",
        ],
        ["in"] =
        [
            "JioFiber-{H4}_5G", "Airtel_Xstream_{D4}", "ACT_Fibre_{H4}", "TP-Link_{H4}_5G",
        ],
    };

    private static readonly string[] GlobalSsidTemplates =
    [
        "TP-Link_{H4}_5G", "ASUS_AX{D2}_5G", "NETGEAR{D2}-5G", "Linksys{D4}-5G",
        "Mesh_WiFi_{H4}", "FiberHome_{H4}_5G", "HomeNet_{H4}_5G", "WiFi_5G_{H4}",
    ];

    public static int? InferReleaseYearFromModel(string? brand, string? modelOrMarket)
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
            if (m.Contains("S93", StringComparison.OrdinalIgnoreCase) || m.Contains("S25", StringComparison.OrdinalIgnoreCase) || m.Contains("F96", StringComparison.OrdinalIgnoreCase) || m.Contains("F76", StringComparison.OrdinalIgnoreCase) || m.Contains("A56", StringComparison.OrdinalIgnoreCase)) return 2025;
            if (m.Contains("S92", StringComparison.OrdinalIgnoreCase) || m.Contains("S24", StringComparison.OrdinalIgnoreCase) || m.Contains("F95", StringComparison.OrdinalIgnoreCase) || m.Contains("F74", StringComparison.OrdinalIgnoreCase) || m.Contains("A55", StringComparison.OrdinalIgnoreCase) || m.Contains("A35", StringComparison.OrdinalIgnoreCase)) return 2024;
            if (m.Contains("S91", StringComparison.OrdinalIgnoreCase) || m.Contains("S23", StringComparison.OrdinalIgnoreCase) || m.Contains("F94", StringComparison.OrdinalIgnoreCase) || m.Contains("F73", StringComparison.OrdinalIgnoreCase) || m.Contains("A54", StringComparison.OrdinalIgnoreCase) || m.Contains("A34", StringComparison.OrdinalIgnoreCase)) return 2023;
            if (m.Contains("S90", StringComparison.OrdinalIgnoreCase) || m.Contains("S22", StringComparison.OrdinalIgnoreCase) || m.Contains("F93", StringComparison.OrdinalIgnoreCase) || m.Contains("A53", StringComparison.OrdinalIgnoreCase) || m.Contains("A33", StringComparison.OrdinalIgnoreCase)) return 2022;
            if (m.Contains("G99", StringComparison.OrdinalIgnoreCase) || m.Contains("S21", StringComparison.OrdinalIgnoreCase) || m.Contains("F92", StringComparison.OrdinalIgnoreCase) || m.Contains("A52", StringComparison.OrdinalIgnoreCase) || m.Contains("A72", StringComparison.OrdinalIgnoreCase)) return 2021;
            if (m.Contains("G98", StringComparison.OrdinalIgnoreCase) || m.Contains("S20", StringComparison.OrdinalIgnoreCase) || m.Contains("N98", StringComparison.OrdinalIgnoreCase) || m.Contains("A51", StringComparison.OrdinalIgnoreCase)) return 2020;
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

    private static DateTime? ParseOtaDateUtc(string? otaDateUtc)
    {
        if (!string.IsNullOrWhiteSpace(otaDateUtc) &&
            long.TryParse(otaDateUtc.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var unixSec) &&
            unixSec > 1_400_000_000L)
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
        }
        return null;
    }

    public static string MakeHardwareSerial(
        string? brand,
        string? model,
        Random rng,
        int? productionYear = null,
        string? socManufacturer = null,
        string? otaDateUtc = null,
        string? deviceCodename = null)
    {
        var b = (brand ?? string.Empty).Trim().ToLowerInvariant();
        var maxDate = ParseOtaDateUtc(otaDateUtc);
        var inferredYear = productionYear ?? InferReleaseYearFromModel(b, model);
        if (inferredYear.HasValue && maxDate.HasValue && inferredYear.Value > maxDate.Value.Year)
            inferredYear = maxDate.Value.Year;

        bool isQualcomm = !string.IsNullOrWhiteSpace(socManufacturer) &&
                          (socManufacturer.Contains("qualcomm", StringComparison.OrdinalIgnoreCase) ||
                           socManufacturer.Contains("qcom", StringComparison.OrdinalIgnoreCase));

        switch (b)
        {
            case "samsung":
            {
                // Region-matched Samsung factory plant prefix:
                // US/Canada (U/U1/W) -> R58 / RF8 / R38; Korea (N) -> R3C / R58 / RF8; Global (B/E/F) -> R58 / RF8 / R5C / R3C.
                var trimmedModel = (model ?? string.Empty).Trim().ToUpperInvariant();
                string[] prefixes = (trimmedModel.EndsWith("U", StringComparison.Ordinal) ||
                                     trimmedModel.EndsWith("U1", StringComparison.Ordinal) ||
                                     trimmedModel.EndsWith("W", StringComparison.Ordinal))
                    ? ["R58", "RF8", "R38"]
                    : trimmedModel.EndsWith("N", StringComparison.Ordinal)
                        ? ["R3C", "R58", "RF8"]
                        : ["R58", "RF8", "R3C", "R5C"];

                var pfx = prefixes[rng.Next(prefixes.Length)];
                int yrNum = inferredYear ?? (maxDate?.Year ?? (2022 + rng.Next(5)));
                if (maxDate.HasValue && yrNum > maxDate.Value.Year) yrNum = maxDate.Value.Year;
                char yr = SamsungYearCode(yrNum);

                int maxMonth = (maxDate.HasValue && yrNum == maxDate.Value.Year)
                    ? Math.Clamp(maxDate.Value.Month, 1, 12)
                    : 12;
                char mo = SerialMonthCodes[rng.Next(maxMonth)];
                return $"{pfx}{yr}{mo}{RandomAlphabet(rng, SerialAlnum, 6)}";
            }

            case "google":
            {
                // Authentic 14-char Google Pixel Foxconn/Compal factory serial clamped <= OTA DateUtc:
                // Y (1) + M (1) + DD (2) + Factory ("1FD"|"1JE"|"1AP") (3) + CodenameSKU (2) + "00" + 3 digits (5) = 14 chars.
                int year = Math.Clamp(inferredYear ?? (maxDate?.Year ?? 2025), 2020, 2026);
                if (maxDate.HasValue && year > maxDate.Value.Year) year = maxDate.Value.Year;
                char yr = (char)('0' + (year % 10));

                int minMonth = (year == 2026 && (model?.Contains("Pixel 11", StringComparison.OrdinalIgnoreCase) ?? false)) ? 6 : 1;
                int maxMonth = (maxDate.HasValue && year == maxDate.Value.Year)
                    ? Math.Clamp(maxDate.Value.Month, 1, 12)
                    : 12;
                if (minMonth > maxMonth) minMonth = 1;

                int chosenMonth = minMonth + rng.Next(maxMonth - minMonth + 1);
                char mo = SerialMonthCodes[chosenMonth - 1];

                int maxDay = (maxDate.HasValue && year == maxDate.Value.Year && chosenMonth == maxDate.Value.Month)
                    ? Math.Clamp(maxDate.Value.Day, 1, 28)
                    : 28;
                var day = (1 + rng.Next(maxDay)).ToString("D2", CultureInfo.InvariantCulture);

                string[] factories = ["1FD", "1JE", "1AP"];
                var factory = factories[rng.Next(factories.Length)];
                var sku = ResolvePixelSku(deviceCodename, model, rng);
                return $"{yr}{mo}{day}{factory}{sku}00{RandomDigits(rng, 3)}";
            }

            case "huawei" or "honor":
            {
                // Authentic 16-char Huawei / HONOR factory serial: <Plant3><Year1><Month1><Day2><9 digits/alnum>.
                string[] plants = ["FFY", "WGR", "DPL", "GSL", "XPM", "BKL"];
                var plant = plants[rng.Next(plants.Length)];
                int year = Math.Clamp(inferredYear ?? (maxDate?.Year ?? 2024), 2020, 2026);
                char yr = SamsungYearCode(year);
                int maxMonth = (maxDate.HasValue && year == maxDate.Value.Year) ? Math.Clamp(maxDate.Value.Month, 1, 12) : 12;
                char mo = SerialMonthCodes[rng.Next(maxMonth)];
                var day = (1 + rng.Next(28)).ToString("D2", CultureInfo.InvariantCulture);
                return $"{plant}{yr}{mo}{day}{RandomDigits(rng, 9)}";
            }

            case "xiaomi" or "redmi" or "poco" or "oneplus" or "oppo" or "realme" or "vivo":
            {
                // On Qualcomm Snapdragon platforms, ro.serialno is the 8-char lowercase hex SoC fuse ID.
                if (isQualcomm)
                {
                    char first = "123456789abcdef"[rng.Next(15)];
                    return first + RandomLowerHex(rng, 7);
                }

                // On MediaTek (or unspecified SoC), emit a realistic EMS/ODM factory serial (12 chars, or 16 on vivo MTK)
                // using real plant prefixes with variable alphanumeric layout — zero static [1],[6],[3],[9] signature.
                string[] emsPlants = b == "vivo"
                    ? ["VM8", "VW6", "VG4", "VK9", "VP5"]
                    : ["F6G", "W8K", "L9M", "P5N", "G2R", "M4T", "K7V", "H3W", "J8X", "N6Y"];
                var plant = emsPlants[rng.Next(emsPlants.Length)];
                int year = Math.Clamp(inferredYear ?? (maxDate?.Year ?? 2025), 2020, 2026);
                char yr = (char)('0' + (year % 10));
                int maxMonth = (maxDate.HasValue && year == maxDate.Value.Year) ? Math.Clamp(maxDate.Value.Month, 1, 12) : 12;
                char mo = SerialMonthCodes[rng.Next(maxMonth)];
                int tailLen = (b == "vivo" && !string.IsNullOrWhiteSpace(socManufacturer)) ? 11 : 7;
                return $"{plant}{yr}{mo}{RandomAlphabet(rng, SerialAlnum, tailLen)}";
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
                string[] genericPlants = ["R7M", "K4N", "T8P", "G5W", "M9H", "P3L"];
                var plant = genericPlants[rng.Next(genericPlants.Length)];
                return plant + RandomAlphabet(rng, SerialAlnum, 9);
            }
        }
    }

    private static string ResolvePixelSku(string? codename, string? model, Random rng)
    {
        if (!string.IsNullOrWhiteSpace(codename) && PixelCodenameSkus.TryGetValue(codename.Trim(), out var skus))
            return skus[rng.Next(skus.Length)];

        var m = model ?? string.Empty;
        if (m.Contains("Pixel 11", StringComparison.OrdinalIgnoreCase)) return Pick(["GZ", "KD"], rng);
        if (m.Contains("Pixel 10", StringComparison.OrdinalIgnoreCase)) return Pick(["JG", "JF"], rng);
        if (m.Contains("Pixel 9", StringComparison.OrdinalIgnoreCase)) return Pick(["AD", "AC", "AB"], rng);
        if (m.Contains("Pixel 8", StringComparison.OrdinalIgnoreCase)) return Pick(["GP", "GK", "AK"], rng);
        if (m.Contains("Pixel 7", StringComparison.OrdinalIgnoreCase)) return Pick(["GE", "GQ", "LX"], rng);
        if (m.Contains("Pixel 6a", StringComparison.OrdinalIgnoreCase)) return "GX";
        if (m.Contains("Pixel 6", StringComparison.OrdinalIgnoreCase)) return Pick(["GR", "GS"], rng);
        return Pick(["KD", "GP", "AC", "GQ"], rng);
    }

    /// <summary>
    /// Generates an IEEE-registered UAA OEM Wi-Fi MAC and paired Bluetooth MAC (same 3-byte OUI, NIC + 1).
    /// </summary>
    public static (string WifiMac, string BtMac) MakeOemWifiAndBtMacPair(string? brand, Random rng)
    {
        var b = (brand ?? string.Empty).Trim();
        byte[][] pool = (b.Length > 0 && OemWifiOuis.TryGetValue(b, out var oemPool))
            ? oemPool
            : FallbackChipsetUaaOuis;

        var oui = pool[rng.Next(pool.Length)];
        byte b0 = (byte)(oui[0] & 0xFC); // Strictly UAA (bit 1 = 0) and Unicast (bit 0 = 0)
        int nicWifi = 0x0100 + rng.Next(0xFFFE00);
        int nicBt = (nicWifi + 1) & 0xFFFFFF;

        return (FormatMac(b0, oui[1], oui[2], nicWifi), FormatMac(b0, oui[1], oui[2], nicBt));
    }

    /// <summary>
    /// Generates a realistic residential/ISP router Wi-Fi environment: UAA router BSSID, regional SSID,
    /// and 2 realistic neighbor AP entries with UAA router OUIs.
    /// </summary>
    public static (string WifiSsid, string WifiBssid, IReadOnlyList<string> WifiScanSynthetic) MakeRouterWifiEnvironment(
        string? countryIso,
        Random rng)
    {
        var iso = (countryIso ?? "us").Trim().ToLowerInvariant();
        string[] templates = RegionalSsidTemplates.TryGetValue(iso, out var reg) ? reg : GlobalSsidTemplates;

        int primaryRouterIdx = rng.Next(RouterUaaOuis.Length);
        var primaryBssid = MakeRouterMac(RouterUaaOuis[primaryRouterIdx], rng);
        var primarySsid = ExpandSsidTemplate(templates[rng.Next(templates.Length)], rng);

        int[] channels = [2412, 2437, 2462, 5180, 5220, 5745, 5805];
        var neighbors = new List<string>(2);
        var usedSsids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { primarySsid };

        for (int i = 0; i < 2; i++)
        {
            var oui = RouterUaaOuis[(primaryRouterIdx + 3 + i * 5) % RouterUaaOuis.Length];
            var nBssid = MakeRouterMac(oui, rng);
            string nSsid;
            int guard = 0;
            do
            {
                var pool = (i == 1 && rng.Next(2) == 0) ? GlobalSsidTemplates : templates;
                nSsid = ExpandSsidTemplate(pool[rng.Next(pool.Length)], rng);
            }
            while (!usedSsids.Add(nSsid) && ++guard < 8);

            int rssi = -54 - rng.Next(30); // -54..-83 dBm
            int freq = channels[rng.Next(channels.Length)];
            neighbors.Add($"{nSsid}|{nBssid}|{rssi}|{freq}");
        }

        return (primarySsid, primaryBssid, neighbors);
    }

    private static string MakeRouterMac(byte[] oui, Random rng)
    {
        byte b0 = (byte)(oui[0] & 0xFC); // Strictly UAA unicast
        int nic = 0x0100 + rng.Next(0xFFFE00);
        return FormatMac(b0, oui[1], oui[2], nic);
    }

    private static string ExpandSsidTemplate(string template, Random rng)
    {
        return template
            .Replace("{H4}", RandomUpperHex(rng, 4), StringComparison.Ordinal)
            .Replace("{H2}", RandomUpperHex(rng, 2), StringComparison.Ordinal)
            .Replace("{h6}", RandomLowerHex(rng, 6), StringComparison.Ordinal)
            .Replace("{D4}", RandomDigits(rng, 4), StringComparison.Ordinal)
            .Replace("{D2}", RandomDigits(rng, 2), StringComparison.Ordinal);
    }

    private static string FormatMac(byte b0, byte b1, byte b2, int nic24)
        => $"{b0:x2}:{b1:x2}:{b2:x2}:{(nic24 >> 16) & 0xFF:x2}:{(nic24 >> 8) & 0xFF:x2}:{nic24 & 0xFF:x2}";

    private static T Pick<T>(T[] items, Random rng) => items[rng.Next(items.Length)];

    private static string RandomAlphabet(Random rng, string alphabet, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => alphabet[rng.Next(alphabet.Length)]));

    private static string RandomDigits(Random rng, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + rng.Next(10))));

    private static string RandomLowerHex(Random rng, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => "0123456789abcdef"[rng.Next(16)]));

    private static string RandomUpperHex(Random rng, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => "0123456789ABCDEF"[rng.Next(16)]));
}
