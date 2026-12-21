using System.Globalization;
using System.Text.RegularExpressions;
using DarkLor.Core.Catalog;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using Xunit;

namespace DarkLor.Tests;

public class AlgorithmAndContractHardeningTests
{
    private static bool LuhnValid(string digits)
    {
        if (string.IsNullOrEmpty(digits) || digits.Any(c => c is < '0' or > '9')) return false;
        int sum = 0;
        bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            int n = digits[i] - '0';
            if (dbl)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            dbl = !dbl;
        }
        return sum % 10 == 0;
    }

    [Fact]
    public void CatalogRepository_DefaultsToAuditedProfiles_WithZeroSyntheticEntries_AndCleanCarriers()
    {
        var repo = new CatalogRepository();
        Assert.NotEmpty(repo.Devices);
        foreach (var d in repo.Devices)
        {
            Assert.DoesNotContain("-0-g0", d.KernelRelease, StringComparison.OrdinalIgnoreCase);
            var errors = ProfileAuditGate.AuditEntry(d, requireProvenance: true);
            Assert.True(errors.Count == 0, $"Default catalog included unaudited entry {d.Brand} {d.Model}: {string.Join("; ", errors)}");
        }

        Assert.NotEmpty(repo.Carriers);
        Assert.DoesNotContain(repo.Carriers, c => string.IsNullOrWhiteSpace(c.OperatorNumeric) || !c.OperatorNumeric.All(char.IsAsciiDigit));
    }

    [Fact]
    public void TelecomNumbering_ItuTE118Iccid_UsesCountryCallingCodeAndRealIin_NeverRawMcc_AndPassesLuhn()
    {
        var rng = new Random(20261215);

        (string Numeric, string Iso, string ExpectedPrefix, int ExpectedLen)[] expected =
        [
            ("310410", "us", "8901410", 19), // AT&T US
            ("310260", "us", "8901260", 19), // T-Mobile US
            ("311480", "us", "891480", 20),  // Verizon US (20-digit)
            ("45204", "vn", "898404", 19),   // Viettel VN
            ("45202", "vn", "898402", 19),   // Vinaphone VN
            ("45201", "vn", "898401", 19),   // Mobifone VN
            ("45209", "vn", "898409", 19),   // Wintel VN
            ("45005", "kr", "898205", 19),   // SK Telecom KR
            ("44010", "jp", "898110", 19),   // NTT Docomo JP
            ("23415", "gb", "894415", 19),   // Vodafone UK
            ("26201", "de", "894901", 19),   // Telekom DE
            ("20801", "fr", "893301", 19),   // Orange FR
            ("52501", "sg", "896501", 19),   // Singtel SG
            ("50501", "au", "896101", 19),   // Telstra AU
            ("302652", "ca", "89302652", 19), // Canada ITU-T E.118 89302
        ];

        foreach (var (numeric, iso, prefix, len) in expected)
        {
            var iccid = TelecomNumberingTables.MakeIccid(numeric, iso, rng);
            Assert.Equal(len, iccid.Length);
            Assert.StartsWith(prefix, iccid, StringComparison.Ordinal);
            Assert.True(LuhnValid(iccid), $"ICCID {iccid} for {iso}/{numeric} failed Luhn");
            if (iso == "us") Assert.False(iccid.StartsWith("89310", StringComparison.Ordinal) || iccid.StartsWith("89311", StringComparison.Ordinal));
            if (iso == "vn") Assert.False(iccid.StartsWith("89452", StringComparison.Ordinal));
        }

        // Guard malformed / non-digit OperatorNumeric (e.g. legacy "262n/a") without throwing or breaking Luhn.
        var guarded = TelecomNumberingTables.MakeIccid("262n/a", "de", rng);
        Assert.Equal(19, guarded.Length);
        Assert.StartsWith("8949", guarded, StringComparison.Ordinal);
        Assert.True(LuhnValid(guarded));
    }

    [Fact]
    public void TelecomNumbering_E164MobilePhoneNumber_EnforcesAuthenticNanp_Vn9DigitNdcs_And217CallingCodes()
    {
        var rng = new Random(15122026);

        // 1. US NANP: +1 + valid US geographic NPA (no 642, no 0xx/1xx, no N11, no N9x, no Canadian 416/604/514) + valid NXX + 4d.
        HashSet<string> canadianSampleNpas = ["416", "604", "514", "403", "613", "905", "204", "306"];
        for (int i = 0; i < 200; i++)
        {
            var usNum = TelecomNumberingTables.MakeMobilePhoneNumber("us", "310410", rng);
            Assert.Equal(12, usNum.Length);
            Assert.StartsWith("+1", usNum, StringComparison.Ordinal);
            var npa = usNum[2..5];
            var nxx = usNum[5..8];
            Assert.NotEqual("642", npa);
            Assert.True(npa[0] is >= '2' and <= '9');
            Assert.NotEqual('9', npa[1]);
            Assert.False(npa[1] == '1' && npa[2] == '1');
            Assert.DoesNotContain(npa, canadianSampleNpas);
            Assert.True(nxx[0] is >= '2' and <= '9');
            Assert.False(nxx[1] == '1' && nxx[2] == '1');
            Assert.NotEqual("555", nxx);
        }

        // 2. CA NANP: +1 + authentic Canadian NPA.
        for (int i = 0; i < 60; i++)
        {
            var caNum = TelecomNumberingTables.MakeMobilePhoneNumber("ca", "302720", rng);
            Assert.Equal(12, caNum.Length);
            Assert.StartsWith("+1", caNum, StringComparison.Ordinal);
            Assert.True(TelecomNumberingTables.IsCanadianNpa(caNum[2..5]), $"Expected Canadian NPA, got {caNum}");
        }

        // 3. VN Mobile: strictly +84 + 9 digits (12 chars total), exact carrier NDCs, 0 landline 2xx!
        (string MccMnc, string[] AllowedNdcs)[] vnCarriers =
        [
            ("45204", ["32", "33", "34", "35", "36", "37", "38", "39", "86", "96", "97", "98"]),
            ("45202", ["81", "82", "83", "84", "85", "88", "91", "94"]),
            ("45201", ["70", "76", "77", "78", "79", "89", "90", "93"]),
            ("45205", ["52", "56", "58", "92"]),
            ("45209", ["55"]),
        ];
        foreach (var (mccmnc, allowed) in vnCarriers)
        {
            for (int i = 0; i < 40; i++)
            {
                var vnNum = TelecomNumberingTables.MakeMobilePhoneNumber("vn", mccmnc, rng);
                Assert.Equal(12, vnNum.Length); // '+' + '84' + 9 digits = 12 chars (11 digits after '+')
                Assert.StartsWith("+84", vnNum, StringComparison.Ordinal);
                var ndc = vnNum[3..5];
                Assert.Contains(ndc, allowed);
                Assert.NotEqual('2', vnNum[3]);
            }
        }

        // 4. Major global countries format check.
        Assert.Matches(@"^\+8210[2-9][0-9]{7}$", TelecomNumberingTables.MakeMobilePhoneNumber("kr", "45005", rng));
        Assert.Matches(@"^\+81[789]0[1-9][0-9]{7}$", TelecomNumberingTables.MakeMobilePhoneNumber("jp", "44010", rng));
        Assert.Matches(@"^\+447[45789][0-9]{8}$", TelecomNumberingTables.MakeMobilePhoneNumber("gb", "23415", rng));
        Assert.Matches(@"^\+491[567][0-9]{8,9}$", TelecomNumberingTables.MakeMobilePhoneNumber("de", "26201", rng));
        Assert.Matches(@"^\+33[67][0-9]{8}$", TelecomNumberingTables.MakeMobilePhoneNumber("fr", "20801", rng));
        Assert.Matches(@"^\+65[89][0-9]{7}$", TelecomNumberingTables.MakeMobilePhoneNumber("sg", "52501", rng));
        Assert.Matches(@"^\+614[0-9]{8}$", TelecomNumberingTables.MakeMobilePhoneNumber("au", "50501", rng));
        Assert.Matches(@"^\+66[689][0-9]{8}$", TelecomNumberingTables.MakeMobilePhoneNumber("th", "52001", rng));
        Assert.Matches(@"^\+55[1-9]{2}9[6-9][0-9]{7}$", TelecomNumberingTables.MakeMobilePhoneNumber("br", "72410", rng));
        Assert.Matches(@"^\+91[6-9][0-9]{9}$", TelecomNumberingTables.MakeMobilePhoneNumber("in", "405854", rng));

        // 5. Complete 217-country calling code coverage.
        Assert.True(TelecomNumberingTables.CallingCodeCount >= 217);
        foreach (var iso in new[] { "us", "ca", "vn", "kr", "jp", "gb", "de", "fr", "sg", "au", "br", "in", "zw", "ad", "uy" })
        {
            var cc = TelecomNumberingTables.CountryCodeFor(iso);
            Assert.False(string.IsNullOrWhiteSpace(cc));
            Assert.All(cc, c => Assert.True(char.IsAsciiDigit(c)));
        }
    }

    [Fact]
    public void TelecomNumbering_Imsi_RealGsmaTacForAllBrands_DualSimImei1_AndImeiSv()
    {
        var rng = new Random(991122);

        // 15-digit IMSI with non-000 HLR prefix and safe bounds on malformed/long operatorNumeric.
        for (int i = 0; i < 100; i++)
        {
            var imsi = TelecomNumberingTables.MakeImsi("45204", "vn", rng);
            Assert.Equal(15, imsi.Length);
            Assert.StartsWith("45204", imsi, StringComparison.Ordinal);
            Assert.NotEqual("000", imsi[5..8]);
        }
        var safeImsi = TelecomNumberingTables.MakeImsi("262n/a", "de", rng);
        Assert.Equal(15, safeImsi.Length);
        Assert.All(safeImsi, c => Assert.True(char.IsAsciiDigit(c)));

        var overlongCustomImsi = TelecomNumberingTables.MakeImsi("310410999", "us", rng);
        Assert.Equal(15, overlongCustomImsi.Length);

        // Zero "35123456" fake TAC across all brands.
        string[] brands =
        [
            "samsung", "google", "Xiaomi", "Redmi", "POCO", "OnePlus", "OPPO", "realme", "vivo",
            "huawei", "HONOR", "motorola", "Sony", "asus", "Nothing", "nokia", "lge", "ZTE",
            "Nubia", "TECNO", "Infinix", "Itel", "Blackview", "Ulefone", "Doogee", "Razer",
        ];
        foreach (var b in brands)
        {
            var tac = TelecomNumberingTables.ResolveTac(b, null, rng);
            Assert.Equal(8, tac.Length);
            Assert.All(tac, c => Assert.True(char.IsAsciiDigit(c)));
            Assert.NotEqual("35123456", tac);
            Assert.NotEqual("35123456", BrandTacTable.ForBrand(b));
        }

        // Dual-SIM IMEI0 & IMEI1 share TAC, differ in SNR, both pass 15d Luhn; IMEI SV in 01..16.
        var gen = new ProfileCoherenceGenerator();
        var p = gen.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "2602DPT53G", CountryIso = "vn" }, rng);
        Assert.Equal(15, p.Telephony.Imei0.Length);
        Assert.Equal(15, p.Telephony.Imei1.Length);
        Assert.Equal(p.Telephony.Imei0[..8], p.Telephony.Imei1[..8]);
        Assert.NotEqual(p.Telephony.Imei0, p.Telephony.Imei1);
        Assert.True(LuhnValid(p.Telephony.Imei0));
        Assert.True(LuhnValid(p.Telephony.Imei1));
        Assert.Equal(2, p.Telephony.ImeiSv.Length);
        int sv = int.Parse(p.Telephony.ImeiSv, CultureInfo.InvariantCulture);
        Assert.InRange(sv, 1, 16);
    }

    [Fact]
    public void OemSerialAndOui_AuthenticHardwareSerials_UaaOemMacPair_RouterBssid_AndRegionalSsids()
    {
        var rng = new Random(778899);

        // 1. Xiaomi / OnePlus / OPPO / realme / vivo on Qualcomm -> 8 lowercase hex; on MediaTek -> 12/16-char factory without static [1],[6],[3],[9] signature.
        foreach (var brand in new[] { "Xiaomi", "POCO", "OnePlus", "OPPO", "realme", "vivo" })
        {
            var qcomSerial = OemSerialAndOuiTables.MakeHardwareSerial(brand, "Flagship", rng, 2025, socManufacturer: "Qualcomm");
            Assert.Matches("^[0-9a-f]{8}$", qcomSerial);
            Assert.NotEqual("00000000", qcomSerial);
        }

        // Across 40 MediaTek serials, position [3] and [9] must NOT all be digits (proving the old static [1],[6],[3],[9] signature is gone).
        var mtkSamples = Enumerable.Range(0, 40)
            .Select(_ => OemSerialAndOuiTables.MakeHardwareSerial("Xiaomi", "2602DPT53G", rng, 2026, socManufacturer: "MediaTek"))
            .ToList();
        Assert.All(mtkSamples, s => Assert.Matches("^[0-9A-Z]{12,16}$", s));
        Assert.Contains(mtkSamples, s => !char.IsAsciiDigit(s[3]) || !char.IsAsciiDigit(s[9]));

        // 2. Huawei / HONOR -> 16-char uppercase factory serial.
        foreach (var hBrand in new[] { "huawei", "HONOR" })
        {
            var hs = OemSerialAndOuiTables.MakeHardwareSerial(hBrand, "Magic6 Pro", rng, 2024);
            Assert.Equal(16, hs.Length);
            Assert.Matches("^[0-9A-Z]{16}$", hs);
        }

        // 3. Google Pixel -> 14-char codename-bound SKU + "00" + 3 digits, clamped <= OTA DateUtc!
        // March 15, 2024 UTC = 1710460800 -> month code for 2024 must be <= '3' (Jan..Mar)!
        for (int i = 0; i < 30; i++)
        {
            var px = OemSerialAndOuiTables.MakeHardwareSerial("google", "Pixel 8 Pro", rng, 2024, "Google", otaDateUtc: "1710460800", deviceCodename: "husky");
            Assert.Equal(14, px.Length);
            Assert.Equal('4', px[0]);
            Assert.Contains(px[1], new[] { '1', '2', '3' });
            Assert.Equal("00", px[9..11]);
        }

        // 4. Samsung -> region-matched plant + S20/S21/A54 year accuracy + clamped <= OTA DateUtc!
        var s20Us = OemSerialAndOuiTables.MakeHardwareSerial("samsung", "SM-G981U", rng, null, "Qualcomm");
        Assert.Equal(11, s20Us.Length);
        Assert.Contains(s20Us[..3], new[] { "R58", "RF8", "R38" });
        Assert.Equal('N', s20Us[3]); // 2020 = 'N'

        var s21Intl = OemSerialAndOuiTables.MakeHardwareSerial("samsung", "SM-G991B", rng, null, "Samsung");
        Assert.Equal('R', s21Intl[3]); // 2021 = 'R'

        // Feb 10, 2024 UTC = 1707523200 -> SM-S928B ('X' = 2024) month must be '1' or '2'!
        for (int i = 0; i < 30; i++)
        {
            var s24Clamped = OemSerialAndOuiTables.MakeHardwareSerial("samsung", "SM-S928B", rng, 2024, "Qualcomm", otaDateUtc: "1707523200");
            Assert.Equal('X', s24Clamped[3]);
            Assert.Contains(s24Clamped[4], new[] { '1', '2' });
        }

        // 5. IEEE UAA OEM WifiMac + paired BtMac (same OUI, NIC + 1) + UAA Router BSSID + non-HomeWifi SSID + 2 neighbors.
        var gen = new ProfileCoherenceGenerator();
        var profile = gen.Generate(new ProfileFilter { Brand = "Xiaomi", Model = "24129PN74G", CountryIso = "vn" }, rng);
        byte wifiB0 = Convert.ToByte(profile.Network.WifiMac[..2], 16);
        byte btB0 = Convert.ToByte(profile.Network.BtMac[..2], 16);
        byte bssidB0 = Convert.ToByte(profile.Network.WifiBssid[..2], 16);
        Assert.Equal(0, wifiB0 & 0x03);  // UAA unicast
        Assert.Equal(0, btB0 & 0x03);    // UAA unicast
        Assert.Equal(0, bssidB0 & 0x03); // UAA unicast
        Assert.Equal(profile.Network.WifiMac[..8], profile.Network.BtMac[..8]); // Same 3-byte OEM OUI
        int wifiNic = Convert.ToInt32(profile.Network.WifiMac[9..].Replace(":", ""), 16);
        int btNic = Convert.ToInt32(profile.Network.BtMac[9..].Replace(":", ""), 16);
        Assert.Equal((wifiNic + 1) & 0xFFFFFF, btNic);
        Assert.NotEqual("HomeWifi", profile.Network.WifiSsid);
        Assert.Equal(2, profile.Network.WifiScanSynthetic.Count);
    }

    [Fact]
    public void All17MissingKvKeys_10xBatteryDecipct_InlandGeo_RegionalEarfcn_AndHardenedValidator()
    {
        var gen = new ProfileCoherenceGenerator();
        var rng = new Random(424242);

        // US profile must NEVER emit European Band 3 EARFCN 1850; Sydney/Tokyo/Singapore must stay strictly inland.
        var usProfile = gen.Generate(new ProfileFilter { CountryIso = "us" }, rng);
        Assert.NotEqual(1850, usProfile.Telephony.CellEarfcn);
        Assert.True(usProfile.Telephony.CellEarfcn > 0);

        var auProfile = gen.Generate(new ProfileFilter { CountryIso = "au" }, rng);
        Assert.True(auProfile.Location.Longitude <= 151.15, $"Sydney point fell toward ocean: {auProfile.Location.Longitude}");

        var jpProfile = gen.Generate(new ProfileFilter { CountryIso = "jp" }, rng);
        Assert.True(jpProfile.Location.Longitude <= 139.74, $"Tokyo point fell toward Tokyo Bay: {jpProfile.Location.Longitude}");

        // Non-US countries get non-Verizon (1839) CarrierIds.
        Assert.NotEqual(1839, TelecomNumberingTables.ResolveCarrierId("20801", "fr"));
        Assert.NotEqual(1839, TelecomNumberingTables.ResolveCarrierId("52501", "sg"));
        Assert.NotEqual(1839, TelecomNumberingTables.ResolveCarrierId("50501", "au"));

        // Verify all newly required keys + 10x BATTERY_DRAIN_DECIPCT_HOUR on encoded profile.kv!
        var kv = ProfileKvEncoder.Encode(usProfile);
        string[] requiredNewKeys =
        [
            "LOCATION_ALTITUDE=",
            "LOCATION_LOCALE=",
            "BUILD_MARKET_NAME=",
            "TELEPHONY_IMEI1=",
            "TELEPHONY_IMEI_SV=",
            "TELEPHONY_EID=",
            "TELEPHONY_CELL_CI=",
            "TELEPHONY_CELL_PCI=",
            "TELEPHONY_CELL_TAC=",
            "TELEPHONY_CELL_EARFCN=",
            "META_VERIFIED_BOOT_KEY=",
            "IDENTIFIERS_ANDROID_ID_FIXED=",
            "IDENTIFIERS_GSF_ID=",
            "HARDWARE_SENSOR_NAME_MAP=",
            "HARDWARE_STORAGE_TOTAL_GB=",
            "HARDWARE_CPU_MAX_FREQ_LITTLE_KHZ=",
            "HARDWARE_CPU_MAX_FREQ_BIG_KHZ=",
            "PROP_RO_BUILD_USER=",
            "PROP_RO_BUILD_TAGS=release-keys",
            "PROP_RO_BUILD_TYPE=user",
            "PROP_RO_COM_GOOGLE_CLIENTIDBASE=",
            "PROP_RO_PRODUCT_FIRST_API_LEVEL=",
            "BATTERY_DRAIN_DECIPCT_HOUR=40\n",
        ];
        foreach (var req in requiredNewKeys)
            Assert.Contains(req, kv, StringComparison.Ordinal);

        // Optional TELEPHONY_MEID and TELEPHONY_GID1 emit when populated.
        var withMeidGid = usProfile with
        {
            Telephony = usProfile.Telephony with { Meid = "A0000012345678", Gid1 = "FF" },
            Hardware = usProfile.Hardware with { CpuMaxFreqPrimeKhz = 4320000 },
        };
        var kvFull = ProfileKvEncoder.Encode(withMeidGid);
        Assert.Contains("TELEPHONY_MEID=A0000012345678\n", kvFull, StringComparison.Ordinal);
        Assert.Contains("TELEPHONY_GID1=FF\n", kvFull, StringComparison.Ordinal);
        Assert.Contains("HARDWARE_CPU_MAX_FREQ_PRIME_KHZ=4320000\n", kvFull, StringComparison.Ordinal);

        // Sample profile + generated profile pass hardened ProfileValidator.
        var sample = ProfileV1.CreateSample();
        var sampleVal = ProfileValidator.Validate(sample, strictProvenance: true);
        Assert.True(sampleVal.IsValid, string.Join("; ", sampleVal.Errors));
        var usVal = ProfileValidator.Validate(usProfile, strictProvenance: true);
        Assert.True(usVal.IsValid, string.Join("; ", usVal.Errors));

        // Hardened ProfileValidator rejects empty/short IMEI, bad ICCID, non-15d IMSI, and out-of-range Longitude.
        Assert.False(ProfileValidator.Validate(sample with { Telephony = sample.Telephony with { Imei0 = "" } }).IsValid);
        Assert.False(ProfileValidator.Validate(sample with { Telephony = sample.Telephony with { Imei0 = "00" } }).IsValid);
        Assert.False(ProfileValidator.Validate(sample with { Telephony = sample.Telephony with { Iccid = "8901410123456789011" } }).IsValid); // bad Luhn
        Assert.False(ProfileValidator.Validate(sample with { Telephony = sample.Telephony with { Iccid = "1234567890123456782" } }).IsValid); // not 89*
        Assert.False(ProfileValidator.Validate(sample with { Telephony = sample.Telephony with { Imsi = "4520412345" } }).IsValid); // < 15 digits
        Assert.False(ProfileValidator.Validate(sample with { Location = sample.Location with { Longitude = 185.0 } }).IsValid);
        Assert.False(ProfileValidator.Validate(sample with { Location = sample.Location with { Longitude = -181.0 } }).IsValid);
    }
}
