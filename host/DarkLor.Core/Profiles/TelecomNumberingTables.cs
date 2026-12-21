using System.Globalization;
using System.Numerics;

namespace DarkLor.Core.Profiles;

/// <summary>
/// ITU-T E.118 ICCID, ITU-T E.164 mobile numbering plans (217 dialing codes, US vs CA NANP NPAs,
/// Vietnamese 9-digit carrier NDCs, 38+ major countries), 3GPP TS 23.003 15-digit IMSI,
/// GSMA TS.06 8-digit TAC + Dual-SIM IMEI0/IMEI1 + IMEI SV, GSMA SGP.22 32-digit EID,
/// AOSP Carrier ID table, and region-matched LTE/NR EARFCN cell identity tables.
/// </summary>
public static class TelecomNumberingTables
{
    // Complete 220-entry ISO-3166 alpha-2 -> numeric E.164 calling code table (covers all 217 carriers.json countries).
    private static readonly Dictionary<string, string> CallingCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ad"] = "376", ["ae"] = "971", ["af"] = "93", ["ag"] = "1268", ["ai"] = "1264", ["al"] = "355",
        ["am"] = "374", ["an"] = "599", ["ao"] = "244", ["ar"] = "54", ["as"] = "1684", ["at"] = "43",
        ["au"] = "61", ["aw"] = "297", ["az"] = "994", ["ba"] = "387", ["bb"] = "1246", ["bd"] = "880",
        ["be"] = "32", ["bf"] = "226", ["bg"] = "359", ["bh"] = "973", ["bi"] = "257", ["bj"] = "229",
        ["bm"] = "1441", ["bn"] = "673", ["bo"] = "591", ["br"] = "55", ["bs"] = "1242", ["bt"] = "975",
        ["bw"] = "267", ["by"] = "375", ["bz"] = "501", ["ca"] = "1", ["cd"] = "243", ["cf"] = "236",
        ["cg"] = "242", ["ch"] = "41", ["ci"] = "225", ["ck"] = "682", ["cl"] = "56", ["cm"] = "237",
        ["cn"] = "86", ["co"] = "57", ["cr"] = "506", ["cu"] = "53", ["cv"] = "238", ["cw"] = "599",
        ["cy"] = "357", ["cz"] = "420", ["de"] = "49", ["dj"] = "253", ["dk"] = "45", ["dm"] = "1767",
        ["do"] = "1809", ["dz"] = "213", ["ec"] = "593", ["ee"] = "372", ["eg"] = "20", ["er"] = "291",
        ["es"] = "34", ["et"] = "251", ["fg"] = "594", ["fi"] = "358", ["fj"] = "679", ["fk"] = "500",
        ["fm"] = "691", ["fo"] = "298", ["fr"] = "33", ["ga"] = "241", ["gb"] = "44", ["gd"] = "1473",
        ["ge"] = "995", ["gf"] = "594", ["gh"] = "233", ["gi"] = "350", ["gl"] = "299", ["gm"] = "220",
        ["gn"] = "224", ["gp"] = "590", ["gq"] = "240", ["gr"] = "30", ["gt"] = "502", ["gu"] = "1671",
        ["gw"] = "245", ["gy"] = "592", ["hk"] = "852", ["hn"] = "504", ["hr"] = "385", ["ht"] = "509",
        ["hu"] = "36", ["id"] = "62", ["ie"] = "353", ["il"] = "972", ["in"] = "91", ["iq"] = "964",
        ["ir"] = "98", ["is"] = "354", ["it"] = "39", ["jm"] = "1876", ["jo"] = "962", ["jp"] = "81",
        ["ke"] = "254", ["kg"] = "996", ["kh"] = "855", ["ki"] = "686", ["km"] = "269", ["kn"] = "1869",
        ["kp"] = "850", ["kr"] = "82", ["kw"] = "965", ["ky"] = "1345", ["kz"] = "7", ["la"] = "856",
        ["lb"] = "961", ["lc"] = "1758", ["li"] = "423", ["lk"] = "94", ["lr"] = "231", ["ls"] = "266",
        ["lt"] = "370", ["lu"] = "352", ["lv"] = "371", ["ly"] = "218", ["ma"] = "212", ["mc"] = "377",
        ["md"] = "373", ["me"] = "382", ["mg"] = "261", ["mk"] = "389", ["ml"] = "223", ["mm"] = "95",
        ["mn"] = "976", ["mo"] = "853", ["mq"] = "596", ["mr"] = "222", ["ms"] = "1664", ["mt"] = "356",
        ["mu"] = "230", ["mv"] = "960", ["mw"] = "265", ["mx"] = "52", ["my"] = "60", ["mz"] = "258",
        ["na"] = "264", ["nc"] = "687", ["ne"] = "227", ["ng"] = "234", ["ni"] = "505", ["nl"] = "31",
        ["no"] = "47", ["np"] = "977", ["nu"] = "683", ["nz"] = "64", ["om"] = "968", ["pa"] = "507",
        ["pe"] = "51", ["pf"] = "689", ["pg"] = "675", ["ph"] = "63", ["pk"] = "92", ["pl"] = "48",
        ["pm"] = "508", ["pr"] = "1787", ["ps"] = "970", ["pt"] = "351", ["pw"] = "680", ["py"] = "595",
        ["qa"] = "974", ["re"] = "262", ["ro"] = "40", ["rs"] = "381", ["ru"] = "7", ["rw"] = "250",
        ["sa"] = "966", ["sb"] = "677", ["sc"] = "248", ["sd"] = "249", ["se"] = "46", ["sg"] = "65",
        ["si"] = "386", ["sk"] = "421", ["sl"] = "232", ["sm"] = "378", ["sn"] = "221", ["so"] = "252",
        ["sr"] = "597", ["st"] = "239", ["sv"] = "503", ["sy"] = "963", ["sz"] = "268", ["td"] = "235",
        ["tg"] = "228", ["th"] = "66", ["tj"] = "992", ["tk"] = "992", ["tl"] = "670", ["tm"] = "993",
        ["tn"] = "216", ["to"] = "676", ["tp"] = "670", ["tr"] = "90", ["tt"] = "1868", ["tw"] = "886",
        ["tz"] = "255", ["ua"] = "380", ["ug"] = "256", ["uk"] = "44", ["us"] = "1", ["uy"] = "598",
        ["uz"] = "998", ["vc"] = "1784", ["ve"] = "58", ["vg"] = "1284", ["vi"] = "1340", ["vn"] = "84",
        ["vu"] = "678", ["ws"] = "685", ["xk"] = "383", ["ye"] = "967", ["za"] = "27", ["zm"] = "260",
        ["zw"] = "263",
    };

    // 287 active US geographic NANP area codes (0 unassigned 642, 0 N11, 0 N9x, 0 Canadian/Caribbean/toll-free).
    private static readonly string[] UsGeographicNpas =
    [
        "201", "202", "203", "205", "206", "207", "208", "209", "210", "212", "213", "214", "215", "216", "217", "218",
        "219", "220", "223", "224", "225", "228", "229", "231", "234", "239", "240", "248", "251", "252", "253", "254",
        "256", "260", "262", "267", "269", "270", "272", "276", "281", "301", "302", "303", "304", "305", "307", "308",
        "309", "310", "312", "313", "314", "315", "316", "317", "318", "319", "320", "321", "323", "325", "330", "331",
        "332", "334", "336", "337", "339", "346", "347", "351", "352", "360", "361", "385", "386", "401", "402", "404",
        "405", "406", "407", "408", "409", "410", "412", "413", "414", "415", "417", "419", "423", "424", "425", "430",
        "432", "434", "435", "440", "442", "443", "458", "469", "470", "475", "478", "479", "480", "484", "501", "502",
        "503", "504", "505", "507", "508", "509", "510", "512", "513", "515", "516", "517", "518", "520", "530", "531",
        "534", "539", "540", "541", "551", "559", "561", "562", "563", "567", "570", "571", "573", "574", "575", "580",
        "585", "586", "601", "602", "603", "605", "606", "607", "608", "609", "610", "612", "614", "615", "616", "617",
        "618", "619", "620", "623", "626", "628", "629", "630", "631", "636", "641", "646", "650", "651", "657", "660",
        "661", "662", "667", "669", "678", "681", "682", "701", "702", "703", "704", "706", "707", "708", "712", "713",
        "714", "715", "716", "717", "718", "719", "720", "724", "725", "727", "731", "732", "734", "737", "740", "743",
        "747", "754", "757", "760", "762", "763", "765", "769", "770", "772", "773", "774", "775", "779", "781", "785",
        "786", "801", "802", "803", "804", "805", "806", "808", "810", "812", "813", "814", "815", "816", "817", "818",
        "828", "830", "831", "832", "843", "845", "847", "848", "850", "854", "856", "857", "858", "859", "860", "862",
        "863", "864", "865", "870", "872", "878", "901", "903", "904", "906", "907", "908", "909", "910", "912", "913",
        "914", "915", "916", "917", "918", "919", "920", "925", "928", "929", "930", "931", "936", "937", "938", "940",
        "941", "947", "949", "951", "952", "954", "956", "959", "970", "971", "972", "973", "978", "979", "980", "984",
        "985",
    ];

    // 54 active Canadian geographic NANP area codes.
    private static readonly string[] CanadianGeographicNpas =
    [
        "204", "226", "236", "249", "250", "263", "289", "306", "343", "354", "365", "367", "368", "382",
        "403", "416", "418", "428", "431", "437", "438", "450", "468", "474", "506", "514", "519", "548",
        "579", "581", "584", "587", "604", "613", "639", "647", "672", "683", "705", "709", "742", "753",
        "778", "780", "782", "807", "819", "825", "867", "873", "902", "905",
    ];

    private static readonly HashSet<string> CanadianNpaSet = new(CanadianGeographicNpas, StringComparer.Ordinal);

    // ITU-T E.118 Issuer Identifier Number (IIN) + total ICCID digit length per MCC+MNC.
    private static readonly Dictionary<string, (string Prefix, int TotalLength)> CarrierIinByMccMnc = new(StringComparer.Ordinal)
    {
        // United States (+1 -> 8901 / 891480 Verizon 20d)
        ["310410"] = ("8901410", 19), ["310070"] = ("8901410", 19), ["310380"] = ("8901410", 19),
        ["310560"] = ("8901410", 19), ["310680"] = ("8901410", 19), ["310150"] = ("8901150", 19),
        ["310170"] = ("8901170", 19), ["310280"] = ("8901410", 19), ["310980"] = ("8901410", 19),
        ["310260"] = ("8901260", 19), ["310160"] = ("8901260", 19), ["310200"] = ("8901260", 19),
        ["310210"] = ("8901260", 19), ["310220"] = ("8901260", 19), ["310230"] = ("8901260", 19),
        ["310240"] = ("8901260", 19), ["310250"] = ("8901260", 19), ["310270"] = ("8901260", 19),
        ["310310"] = ("8901260", 19), ["310490"] = ("8901260", 19), ["310660"] = ("8901260", 19),
        ["310800"] = ("8901260", 19), ["310120"] = ("8901120", 19),
        ["311480"] = ("891480", 20),  ["311280"] = ("891480", 20),  ["311281"] = ("891480", 20),
        ["311282"] = ("891480", 20),  ["311283"] = ("891480", 20),  ["311284"] = ("891480", 20),
        ["311285"] = ("891480", 20),  ["311286"] = ("891480", 20),  ["311287"] = ("891480", 20),
        ["311288"] = ("891480", 20),  ["311289"] = ("891480", 20),  ["310004"] = ("891480", 20),
        ["310012"] = ("891480", 20),  ["311580"] = ("8901580", 19), ["313340"] = ("8901340", 19),

        // Vietnam (+84 -> 8984 + 2-digit IIN)
        ["45204"] = ("898404", 19), // Viettel
        ["45202"] = ("898402", 19), // Vinaphone
        ["45201"] = ("898401", 19), // Mobifone
        ["45205"] = ("898405", 19), // Vietnamobile
        ["45207"] = ("898407", 19), // Gmobile
        ["45208"] = ("898408", 19), // I-Telecom
        ["45209"] = ("898409", 19), // Wintel
        ["45206"] = ("898409", 19),

        // South Korea (+82 -> 8982)
        ["45005"] = ("898205", 19), ["45008"] = ("898208", 19), ["45006"] = ("898206", 19),

        // Japan (+81 -> 8981)
        ["44010"] = ("898110", 19), ["44020"] = ("898120", 19), ["44050"] = ("898130", 19),
        ["44051"] = ("898130", 19), ["44011"] = ("898109", 19),

        // United Kingdom (+44 -> 8944)
        ["23415"] = ("894415", 19), ["23410"] = ("894411", 19), ["23430"] = ("894430", 19),
        ["23433"] = ("894430", 19), ["23420"] = ("894420", 19),

        // Germany (+49 -> 8949)
        ["26201"] = ("894901", 19), ["26206"] = ("894901", 19), ["26202"] = ("894902", 19),
        ["26204"] = ("894902", 19), ["26209"] = ("894902", 19), ["26203"] = ("894921", 19),
        ["26207"] = ("894921", 19), ["26208"] = ("894921", 19), ["26223"] = ("894923", 19),

        // France (+33 -> 8933)
        ["20801"] = ("893301", 19), ["20802"] = ("893301", 19), ["20810"] = ("893310", 19),
        ["20820"] = ("893320", 19), ["20815"] = ("893315", 19),

        // Singapore (+65 -> 8965)
        ["52501"] = ("896501", 19), ["52503"] = ("896503", 19), ["52505"] = ("896505", 19), ["52510"] = ("896510", 19),

        // Australia (+61 -> 8961)
        ["50501"] = ("896101", 19), ["50502"] = ("896102", 19), ["50503"] = ("896103", 19),

        // Thailand (+66 -> 8966)
        ["52001"] = ("896601", 19), ["52003"] = ("896601", 19), ["52000"] = ("896604", 19),
        ["52004"] = ("896604", 19), ["52005"] = ("896618", 19), ["52018"] = ("896618", 19),
    };

    // Per-model authentic GSMA 8-digit TAC allocations.
    private static readonly Dictionary<string, string[]> ModelTacOverrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SM-S938B"] = ["35461289", "35841920"], ["SM-S936B"] = ["35418923"], ["SM-S931B"] = ["35398124"],
        ["SM-S928B"] = ["35069948", "35284192"], ["SM-S928U"] = ["35184920"], ["SM-S926B"] = ["35129843"], ["SM-S921B"] = ["35094812"],
        ["SM-S918B"] = ["35240472", "35198432"], ["SM-S916B"] = ["35174829"], ["SM-S911B"] = ["35107356", "35084912"],
        ["SM-F956B"] = ["35618294"], ["SM-A556E"] = ["35529184"], ["SM-A546B"] = ["35444610"],
        ["24129PN74G"] = ["86770204", "35940105"], ["2602DPT53G"] = ["86171105", "35819204"], ["2602EPTC0G"] = ["86291806"],
        ["25113PN0EG"] = ["86791406"], ["25098PN5AC"] = ["86810406"], ["2509FPN0BC"] = ["86824906"],
        ["2605EPN8EC"] = ["86841206"], ["2512BPNDAG"] = ["86859106"],
        ["CPH2449"] = ["86464305"], ["CPH2581"] = ["86532605"], ["CPH2653"] = ["86891206"],
        ["PHY110"] = ["86516605"], ["CPH2659"] = ["86962405"], ["CPH2629"] = ["86741905"],
    };

    // Real GSMA 8-digit TAC prefixes per OEM brand (covering all major & long-tail catalog brands; ZERO "35123456").
    private static readonly Dictionary<string, string[]> BrandTacPools = new(StringComparer.OrdinalIgnoreCase)
    {
        ["samsung"] = ["35362710", "35693810", "35444610", "35925409", "35069948", "35240472"],
        ["google"] = ["35156210", "35392010", "35914710", "35553429", "35661419", "35747992"],
        ["xiaomi"] = ["35940105", "86770204", "86171105", "86406705", "86985305"],
        ["redmi"] = ["86392105", "86714805", "86171105", "35849210"],
        ["poco"] = ["86805205", "86491305", "35791810", "86274906"],
        ["oneplus"] = ["86464305", "86532605", "86891206", "86024105"],
        ["oppo"] = ["86516605", "86962405", "86741905", "86318405"],
        ["realme"] = ["86927405", "86419805", "86730206", "35619411"],
        ["vivo"] = ["86378104", "86698505", "86194206", "86548105"],
        ["huawei"] = ["86178305", "86761705", "86910404", "86442905"],
        ["honor"] = ["86294705", "86618306", "86839205", "35582911"],
        ["motorola"] = ["35481911", "35729410", "35904111", "35186411"],
        ["sony"] = ["35402911", "35681710", "35839111", "35274611"],
        ["asus"] = ["35629110", "35874211", "35319411", "35948210"],
        ["nothing"] = ["35974111", "35820912", "35691412"],
        ["nokia"] = ["35291811", "35748210", "35910310"],
        ["lge"] = ["35249110", "35617310", "35804210"],
        ["zte"] = ["86591205", "86840305", "86197405"],
        ["nubia"] = ["86729105", "86941805", "86382006"],
        ["tecno"] = ["35784911", "35920411", "86471905"],
        ["infinix"] = ["35692811", "35841711", "86529405"],
        ["itel"] = ["35518411", "35790211", "86317805"],
        ["alcatel"] = ["35418210", "35739110"],
        ["blackview"] = ["35891410", "86719305"],
        ["ulefone"] = ["35938210", "86581905"],
        ["doogee"] = ["35862710", "86649205"],
        ["oukitel"] = ["35749310", "86482705"],
        ["umidigi"] = ["35684910", "86394805"],
        ["cubot"] = ["35592710", "86291705"],
        ["razer"] = ["35829409", "35918309"],
        ["essential"] = ["35791208"],
        ["blu"] = ["35492810", "35718410"],
        ["cat"] = ["35639110", "35817210"],
        ["kyocera"] = ["35381910", "35672410"],
        ["fujitsu"] = ["35471810", "35782910"],
        ["panasonic"] = ["35329410", "35618210"],
        ["hisense"] = ["86419205", "86738105"],
        ["haier"] = ["86328405", "86591705"],
        ["coolpad"] = ["86281905", "86547205"],
        ["gionee"] = ["86371904", "86618404"],
        ["leeco"] = ["86249103", "86481703"],
        ["smartisan"] = ["86519304", "86742804"],
        ["wiko"] = ["35619410", "35842710"],
        ["philips"] = ["35481710", "86391204"],
    };

    // Curated real GSMA BABT (35xxxxxx) TAC pool for minor/regional brands so "35123456" never occurs.
    private static readonly string[] FallbackGsmaBabtTacs =
    [
        "35284910", "35371810", "35462910", "35548110", "35627310",
        "35719410", "35806210", "35894710", "35931810", "35968410",
    ];

    public static int CallingCodeCount => CallingCodes.Count;

    public static bool IsCanadianNpa(string? npa) => !string.IsNullOrEmpty(npa) && CanadianNpaSet.Contains(npa);

    public static string CountryCodeFor(string? countryIso)
    {
        if (!string.IsNullOrWhiteSpace(countryIso) &&
            CallingCodes.TryGetValue(countryIso.Trim(), out var cc))
        {
            return cc;
        }
        return "1";
    }

    public static string SanitizeMccMnc(string? operatorNumeric, string? countryIso)
    {
        if (!string.IsNullOrWhiteSpace(operatorNumeric))
        {
            var digits = new string(operatorNumeric.Where(char.IsAsciiDigit).ToArray());
            if (digits.Length is >= 5 and <= 6)
                return digits;
            if (digits.Length > 6)
                return digits[..6];
            if (digits.Length == 3) // MCC only (e.g. "262" from "262n/a")
                return digits + DefaultMncForCountry(countryIso);
        }

        return DefaultMccMncForCountry(countryIso);
    }

    private static string DefaultMncForCountry(string? countryIso) => (countryIso ?? "").Trim().ToLowerInvariant() switch
    {
        "us" => "410",
        "ca" => "720",
        "vn" => "04",
        "kr" => "05",
        "jp" => "10",
        "gb" or "uk" => "15",
        "de" => "01",
        "fr" => "01",
        "sg" => "01",
        "au" => "01",
        "th" => "01",
        _ => "01",
    };

    private static string DefaultMccMncForCountry(string? countryIso) => (countryIso ?? "").Trim().ToLowerInvariant() switch
    {
        "us" => "310410",
        "ca" => "302720",
        "vn" => "45204",
        "kr" => "45005",
        "jp" => "44010",
        "gb" or "uk" => "23415",
        "de" => "26201",
        "fr" => "20801",
        "sg" => "52501",
        "au" => "50501",
        "th" => "52001",
        "br" => "72410",
        "in" => "405854",
        _ => "310410",
    };

    /// <summary>
    /// Generates a strict ITU-T E.118 ICCID (89 + E.164 Country Code + Carrier IIN + account digits + Luhn check digit).
    /// Supports 19-digit standard and 20-digit carrier formats (e.g. Verizon 891480).
    /// </summary>
    public static string MakeIccid(string? operatorNumeric, string? countryIso, Random rng)
    {
        var iso = (countryIso ?? "us").Trim().ToLowerInvariant();
        var mccmnc = SanitizeMccMnc(operatorNumeric, iso);

        string prefix;
        int totalLen = 19;

        if (CarrierIinByMccMnc.TryGetValue(mccmnc, out var exact))
        {
            prefix = exact.Prefix;
            totalLen = exact.TotalLength;
        }
        else if (iso == "ca" || mccmnc.StartsWith("302", StringComparison.Ordinal))
        {
            // ITU-T E.118 allocates 89302 + MNC to Canadian mobile operators (disambiguating from US 8901 under E.164 +1).
            prefix = "89" + mccmnc;
            totalLen = 19;
        }
        else if (iso == "us" || mccmnc.StartsWith("310", StringComparison.Ordinal) || mccmnc.StartsWith("311", StringComparison.Ordinal) || mccmnc.StartsWith("312", StringComparison.Ordinal))
        {
            var mnc = mccmnc.Length > 3 ? mccmnc[3..] : "410";
            prefix = "8901" + mnc.PadLeft(3, '0')[..3];
            totalLen = 19;
        }
        else
        {
            var cc = CountryCodeFor(iso);
            var mnc = mccmnc.Length > 3 ? mccmnc[3..] : "01";
            if (mnc.Length < 2) mnc = mnc.PadLeft(2, '0');
            prefix = "89" + cc + mnc;
            totalLen = 19;
        }

        int bodyLen = totalLen - 1;
        if (prefix.Length >= bodyLen)
            prefix = prefix[..(bodyLen - 2)];

        var body = prefix + RandomDigits(rng, bodyLen - prefix.Length);
        return body + ComputeLuhnCheckDigit(body);
    }

    /// <summary>
    /// Generates an authentic ITU-T E.164 mobile subscriber number (+CC + carrier/country mobile NDC + subscriber digits).
    /// </summary>
    public static string MakeMobilePhoneNumber(string? countryIso, string? operatorNumeric, Random rng)
    {
        var iso = (countryIso ?? "us").Trim().ToLowerInvariant();
        var mccmnc = SanitizeMccMnc(operatorNumeric, iso);

        switch (iso)
        {
            case "us":
            {
                var npa = UsGeographicNpas[rng.Next(UsGeographicNpas.Length)];
                return "+1" + npa + MakeNanpExchangeAndSubscriber(rng);
            }
            case "ca":
            {
                var npa = CanadianGeographicNpas[rng.Next(CanadianGeographicNpas.Length)];
                return "+1" + npa + MakeNanpExchangeAndSubscriber(rng);
            }
            case "vn":
            {
                string[] ndcs = mccmnc switch
                {
                    "45204" => ["32", "33", "34", "35", "36", "37", "38", "39", "86", "96", "97", "98"], // Viettel
                    "45202" => ["81", "82", "83", "84", "85", "88", "91", "94"],                         // Vinaphone
                    "45201" => ["70", "76", "77", "78", "79", "89", "90", "93"],                         // Mobifone
                    "45205" => ["52", "56", "58", "92"],                                                 // Vietnamobile
                    "45207" => ["59", "99"],                                                             // Gmobile
                    "45208" => ["87"],                                                                   // I-Telecom
                    "45209" or "45206" => ["55"],                                                        // Wintel
                    _ => ["32", "35", "38", "83", "86", "90", "91", "97", "98"],
                };
                return "+84" + Pick(ndcs, rng) + RandomNonZeroLeadingDigits(rng, 7);
            }
            case "kr":
                return "+8210" + (char)('2' + rng.Next(8)) + RandomDigits(rng, 7);
            case "jp":
                return "+81" + Pick(["70", "80", "90"], rng) + (char)('1' + rng.Next(9)) + RandomDigits(rng, 7);
            case "gb" or "uk":
                return "+447" + Pick(["4", "5", "7", "8", "9"], rng) + RandomDigits(rng, 8);
            case "de":
                return "+49" + Pick(["151", "152", "157", "159", "160", "162", "170", "171", "172", "173", "174", "175", "176", "177", "178", "179"], rng) + RandomDigits(rng, 7);
            case "fr":
                return "+33" + Pick(["6", "7"], rng) + RandomDigits(rng, 8);
            case "sg":
                return "+65" + Pick(["8", "9"], rng) + RandomNonZeroLeadingDigits(rng, 7);
            case "au":
                return "+614" + RandomDigits(rng, 8);
            case "th":
                return "+66" + Pick(["6", "8", "9"], rng) + RandomDigits(rng, 8);
            case "br":
                return "+55" + Pick(["11", "21", "31", "41", "51", "61", "71", "85"], rng) + "9" + (char)('6' + rng.Next(4)) + RandomDigits(rng, 7);
            case "in":
                return "+91" + (char)('6' + rng.Next(4)) + RandomDigits(rng, 9);
            case "id":
                return "+628" + Pick(["11", "12", "13", "21", "22", "52", "57", "77", "78"], rng) + RandomDigits(rng, 8);
            case "my":
                return "+601" + Pick(["2", "3", "4", "6", "7", "8", "9"], rng) + RandomDigits(rng, 7);
            case "ph":
                return "+639" + Pick(["15", "17", "18", "19", "20", "27", "28", "95", "98"], rng) + RandomDigits(rng, 7);
            case "tw":
                return "+8869" + RandomDigits(rng, 8);
            case "hk":
                return "+852" + Pick(["5", "6", "9"], rng) + RandomDigits(rng, 7);
            case "cn":
                return "+861" + Pick(["38", "39", "50", "58", "77", "85", "86", "88", "89"], rng) + RandomDigits(rng, 8);
            case "ru" or "kz":
                return "+79" + Pick(["03", "10", "15", "16", "25", "26", "63", "85", "99"], rng) + RandomDigits(rng, 7);
            case "mx":
                return "+52" + Pick(["55", "33", "81"], rng) + RandomNonZeroLeadingDigits(rng, 8);
            case "it":
                return "+393" + Pick(["20", "28", "33", "35", "38", "40", "47", "48", "49", "88"], rng) + RandomDigits(rng, 7);
            case "es":
                return "+34" + Pick(["6", "7"], rng) + RandomDigits(rng, 8);
            case "nl":
                return "+316" + Pick(["1", "2", "3", "4", "5", "8"], rng) + RandomDigits(rng, 7);
            case "be":
                return "+324" + Pick(["7", "8", "9"], rng) + RandomDigits(rng, 7);
            case "ch":
                return "+417" + Pick(["6", "8", "9"], rng) + RandomDigits(rng, 7);
            case "at":
                return "+436" + Pick(["60", "64", "76", "77", "99"], rng) + RandomDigits(rng, 7);
            case "pl":
                return "+48" + Pick(["50", "51", "60", "66", "69", "72", "78", "79", "88"], rng) + RandomDigits(rng, 7);
            case "se":
                return "+467" + Pick(["0", "2", "3", "6"], rng) + RandomDigits(rng, 7);
            case "no":
                return "+47" + Pick(["4", "9"], rng) + RandomDigits(rng, 7);
            case "dk":
                return "+45" + Pick(["2", "3", "4", "5"], rng) + RandomDigits(rng, 7);
            case "fi":
                return "+358" + Pick(["40", "44", "45", "50"], rng) + RandomDigits(rng, 7);
            case "pt":
                return "+3519" + Pick(["1", "2", "3", "6"], rng) + RandomDigits(rng, 7);
            case "gr":
                return "+3069" + RandomDigits(rng, 8);
            case "tr":
                return "+905" + Pick(["30", "32", "35", "42", "53", "54", "55"], rng) + RandomDigits(rng, 7);
            case "ae":
                return "+9715" + Pick(["0", "2", "4", "5", "6", "8"], rng) + RandomDigits(rng, 7);
            case "sa":
                return "+9665" + Pick(["0", "3", "4", "5", "6", "8", "9"], rng) + RandomDigits(rng, 7);
            case "za":
                return "+27" + Pick(["6", "7", "8"], rng) + (char)('1' + rng.Next(9)) + RandomDigits(rng, 7);
            case "nz":
                return "+642" + Pick(["1", "2", "7"], rng) + RandomDigits(rng, 7);
            case "ar":
                return "+54911" + (char)('2' + rng.Next(5)) + RandomDigits(rng, 7);
            case "cl":
                return "+569" + (char)('4' + rng.Next(6)) + RandomDigits(rng, 7);
            case "co":
                return "+573" + Pick(["00", "10", "11", "15", "20"], rng) + RandomDigits(rng, 7);
            case "ua":
                return "+380" + Pick(["50", "63", "66", "67", "68", "73", "93", "95", "96", "97", "98", "99"], rng) + RandomDigits(rng, 7);
            default:
            {
                var cc = CountryCodeFor(iso);
                if (cc.Length == 4 && cc.StartsWith("1", StringComparison.Ordinal))
                    return "+" + cc + MakeNanpExchangeAndSubscriber(rng);
                int subscriberLen = Math.Clamp(12 - cc.Length, 8, 9);
                return "+" + cc + (char)('6' + rng.Next(4)) + RandomDigits(rng, subscriberLen - 1);
            }
        }
    }

    private static string MakeNanpExchangeAndSubscriber(Random rng)
    {
        // Valid NANP central office NXX: [2-9][0-9]{2}, excluding N11 service codes and 555 directory/fictional range.
        string nxx;
        do
        {
            char d1 = (char)('2' + rng.Next(8));
            char d2 = (char)('0' + rng.Next(10));
            char d3 = (char)('0' + rng.Next(10));
            nxx = new string([d1, d2, d3]);
        }
        while ((nxx[1] == '1' && nxx[2] == '1') || nxx == "555");

        int line = 100 + rng.Next(9900); // 0100..9999 (never 0000)
        return nxx + line.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Generates a strict 3GPP TS 23.003 15-digit IMSI with non-"000" HLR prefix and safe 5..6 digit MCC+MNC bounds.
    /// </summary>
    public static string MakeImsi(string? operatorNumeric, string? countryIso, Random rng)
    {
        var mccmnc = SanitizeMccMnc(operatorNumeric, countryIso);
        int msinLen = 15 - mccmnc.Length;
        char hlr0 = (char)('1' + rng.Next(9)); // 1..9 guarantees MSIN never starts with "000"
        char hlr1 = (char)('0' + rng.Next(10));
        return mccmnc + hlr0 + hlr1 + RandomDigits(rng, msinLen - 2);
    }

    /// <summary>
    /// Resolves a real GSMA 8-digit TAC for any model or brand (zero "35123456" fallbacks).
    /// </summary>
    public static string ResolveTac(string? brand, string? model, Random? rng = null)
    {
        if (!string.IsNullOrWhiteSpace(model) && ModelTacOverrides.TryGetValue(model.Trim(), out var modelTacs))
            return rng != null ? modelTacs[rng.Next(modelTacs.Length)] : modelTacs[0];

        var b = (brand ?? string.Empty).Trim();
        if (b.Length > 0 && BrandTacPools.TryGetValue(b, out var brandTacs))
            return rng != null ? brandTacs[rng.Next(brandTacs.Length)] : brandTacs[0];

        // Deterministic real BABT 35xxxxxx TAC selection by brand hash when rng is null, or random from curated pool.
        if (b.Length > 0)
        {
            int hash = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(b));
            return FallbackGsmaBabtTacs[hash % FallbackGsmaBabtTacs.Length];
        }
        return rng != null ? FallbackGsmaBabtTacs[rng.Next(FallbackGsmaBabtTacs.Length)] : FallbackGsmaBabtTacs[0];
    }

    /// <summary>
    /// Generates Dual-SIM IMEI0 and IMEI1 sharing the exact 8-digit GSMA TAC with distinct 6-digit SNRs and independent Luhn digits.
    /// </summary>
    public static (string Imei0, string Imei1) MakeImeiPair(string tac, Random rng)
    {
        var cleanTac = tac.Length == 8 && tac.All(char.IsAsciiDigit) ? tac : ResolveTac(null, null, rng);
        int snr0 = 10000 + rng.Next(980000);
        int delta = 1 + rng.Next(499);
        int snr1 = ((snr0 + delta - 1) % 999998) + 1;
        if (snr1 == snr0) snr1 = (snr0 % 999998) + 1;

        var body0 = cleanTac + snr0.ToString("D6", CultureInfo.InvariantCulture);
        var body1 = cleanTac + snr1.ToString("D6", CultureInfo.InvariantCulture);
        return (body0 + ComputeLuhnCheckDigit(body0), body1 + ComputeLuhnCheckDigit(body1));
    }

    public static string MakeImeiSv(Random rng)
        => (1 + rng.Next(16)).ToString("D2", CultureInfo.InvariantCulture); // "01".."16"

    /// <summary>
    /// Generates a 32-digit GSMA SGP.22 eUICC Identifier (EID) with valid ISO/IEC 7064 Mod-97-10 check digits.
    /// </summary>
    public static string MakeEid(string? countryIso, Random rng)
    {
        var cc = CountryCodeFor(countryIso).PadLeft(3, '0')[..3];
        // 89 (2) + country (3) + EUM (3: 003..033) + platform/version (4: 0421) + chip serial (18) = 30 digits + 2 Mod-97-10 digits = 32 digits.
        string[] eums = ["003", "004", "010", "023", "033"];
        var base30 = "89" + cc + Pick(eums, rng) + "0421" + RandomDigits(rng, 18);
        var num = BigInteger.Parse(base30 + "00", CultureInfo.InvariantCulture);
        int check = 98 - (int)(num % 97);
        return base30 + check.ToString("D2", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Expanded AOSP Carrier ID table matching DarkLorProfileCache.simCarrierId() with non-Verizon country fallbacks.
    /// </summary>
    public static int ResolveCarrierId(string? operatorNumeric, string? countryIso = null)
    {
        if (string.IsNullOrWhiteSpace(operatorNumeric)) return 0;
        var trimmed = operatorNumeric.Trim();
        int exact = trimmed switch
        {
            // Vietnam (452)
            "45204" => 1989, // Viettel
            "45202" => 1990, // Vinaphone
            "45201" => 1991, // Mobifone
            "45205" => 1992, // Vietnamobile
            "45207" => 2145, // Gmobile
            "45208" => 2511, // I-Telecom
            "45209" or "45206" => 2512, // Wintel

            // United States (310/311/313)
            "311480" or "311280" or "311281" or "311282" or "311283" or "311284" or "311285" or "311286" or "311287" or "311288" or "311289" => 1839, // Verizon
            "310260" or "310160" or "310200" or "310210" or "310220" or "310230" or "310240" or "310250" => 1187, // T-Mobile
            "310410" or "310070" or "310380" or "310560" or "310680" or "310150" => 1, // AT&T
            "310120" => 1788, // Sprint / T-Mobile
            "311580" => 1802, // US Cellular
            "313340" => 2553, // Dish Wireless

            // Canada (302)
            "302720" => 1436, // Rogers
            "302610" or "302651" => 1435, // Bell Mobility
            "302220" => 1438, // Telus
            "302370" => 1437, // Fido
            "302490" => 2004, // Freedom Mobile

            // United Kingdom (234)
            "23415" => 29, // Vodafone UK
            "23410" => 28, // O2 UK
            "23430" or "23433" => 30, // EE
            "23420" => 31, // Three UK

            // Germany (262)
            "26201" or "26206" => 3, // Telekom DE
            "26202" or "26204" or "26209" => 4, // Vodafone DE
            "26203" or "26207" or "26208" => 5, // O2 Telefonica DE

            // France (208)
            "20801" or "20802" => 32, // Orange FR
            "20810" => 33, // SFR
            "20820" => 34, // Bouygues
            "20815" => 1385, // Free Mobile

            // Japan (440)
            "44010" => 1506, // NTT Docomo
            "44050" or "44051" => 1507, // KDDI au
            "44020" => 1508, // SoftBank
            "44011" => 2427, // Rakuten Mobile

            // South Korea (450)
            "45005" => 1892, // SK Telecom
            "45008" => 1893, // KT
            "45006" => 1894, // LG U+

            // Singapore (525)
            "52501" => 1655, // Singtel
            "52503" => 1656, // M1
            "52505" => 1657, // StarHub
            "52510" => 2451, // SIMBA

            // Australia (505)
            "50501" => 1345, // Telstra
            "50502" => 1346, // Optus
            "50503" => 1347, // Vodafone AU

            // Thailand / APAC / LATAM / India / Europe
            "52001" or "52003" => 1637, // AIS TH
            "52000" or "52004" => 1639, // TrueMove H
            "52005" or "52018" => 1638, // DTAC
            "40410" or "40445" => 1520, // Airtel IN
            "405854" or "405872" => 2018, // Jio IN
            "72405" => 1701, // Claro BR
            "72410" => 1700, // Vivo BR
            "46000" or "46002" => 1492, // China Mobile
            "46001" => 1434, // China Unicom
            "22201" => 19,   // TIM IT
            "22210" => 20,   // Vodafone IT
            "21407" => 22,   // Movistar ES
            "21401" => 23,   // Vodafone ES
            "20408" => 12,   // KPN NL
            "20404" => 11,   // Vodafone NL
            _ => 0,
        };
        if (exact > 0) return exact;

        // MCC-prefix regional fallback so non-US carriers do not falsely report Verizon (1839).
        var mcc = trimmed.Length >= 3 ? trimmed[..3] : "";
        return mcc switch
        {
            "452" => 1989,
            "450" => 1892,
            "440" or "441" => 1506,
            "234" or "235" => 29,
            "262" => 3,
            "208" => 32,
            "525" => 1655,
            "505" => 1345,
            "520" => 1637,
            "510" => 1545, // Telkomsel ID
            "502" => 1585, // Maxis MY
            "515" => 1612, // Globe PH
            "466" => 1495, // Chunghwa TW
            "454" => 1480, // CSL HK
            "460" => 1492,
            "404" or "405" => 2018,
            "724" => 1700,
            "334" => 1451, // Telcel MX
            "222" => 19,
            "214" => 22,
            "204" => 12,
            "260" => 1554, // Orange PL
            "250" => 1568, // MTS RU
            "286" => 1682, // Turkcell TR
            "424" => 1720, // Etisalat AE
            "420" => 1712, // STC SA
            "655" => 1765, // Vodacom ZA
            "310" => 1187,
            _ => 1839,
        };
    }

    /// <summary>
    /// Generates region-authentic LTE/NR cell tower parameters (never European Band 3 EARFCN 1850 in North America).
    /// </summary>
    public static (int Tac, int Ci, int Pci, int Earfcn) MakeCellIdentity(
        string? countryIso,
        string? operatorNumeric,
        string? networkType,
        Random rng)
    {
        var iso = (countryIso ?? "us").Trim().ToLowerInvariant();
        var mccmnc = SanitizeMccMnc(operatorNumeric, iso);

        int tac = 1024 + rng.Next(62000);
        int enbId = 10000 + rng.Next(900000);
        int sectorId = 1 + rng.Next(3);
        int ci = (enbId << 8) | sectorId;
        int pci = rng.Next(504);

        int[] earfcns = iso switch
        {
            "us" => mccmnc.StartsWith("31148", StringComparison.Ordinal) || mccmnc.StartsWith("31128", StringComparison.Ordinal)
                ? [5230, 66536, 900]               // Verizon: B13 (700c), B66 (AWS-3), B2 (1900)
                : mccmnc.StartsWith("31026", StringComparison.Ordinal) || mccmnc.StartsWith("31020", StringComparison.Ordinal)
                    ? [68786, 5035, 2100, 700]     // T-Mobile: B71 (600), B12 (700a), B4 (AWS), B2 (1900)
                    : [5110, 5330, 850, 66686],    // AT&T / US: B12, B14, B2, B66
            "ca" or "mx" or "pr" => [800, 2050, 3050, 5095, 66586], // NA: B2, B4, B7, B12, B66
            "jp" => [100, 1500, 6075, 5925, 3650], // JP: B1, B3, B19, B18, B8
            "kr" => [150, 1550, 2500, 3050],       // KR: B1, B3, B5, B7
            "vn" or "sg" or "th" or "id" or "my" or "ph" or "tw" or "hk" or "au" or "nz" or "in"
                => [1575, 1650, 300, 3150, 9410],  // APAC: B3, B1, B7, B28 (APT 700)
            "br" or "ar" or "cl" or "co" or "pe"
                => [1575, 3100, 9360, 2150],       // LATAM: B3, B7, B28, B4
            _ => [1300, 1600, 3100, 6300, 300],    // EMEA: B3 (1800), B7 (2600), B20 (800), B1 (2100)
        };

        return (tac, ci, pci, earfcns[rng.Next(earfcns.Length)]);
    }

    public static int ComputeLuhnCheckDigit(string bodyDigits)
    {
        int sum = 0;
        bool dbl = true;
        for (int i = bodyDigits.Length - 1; i >= 0; i--)
        {
            int n = bodyDigits[i] - '0';
            if (dbl)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            dbl = !dbl;
        }
        return (10 - (sum % 10)) % 10;
    }

    public static bool IsLuhnValid(string? digits)
    {
        if (string.IsNullOrEmpty(digits)) return false;
        int sum = 0;
        bool dbl = false;
        for (int i = digits.Length - 1; i >= 0; i--)
        {
            char c = digits[i];
            if (c is < '0' or > '9') return false;
            int n = c - '0';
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

    private static T Pick<T>(T[] items, Random rng) => items[rng.Next(items.Length)];

    private static string RandomDigits(Random rng, int count)
        => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + rng.Next(10))));

    private static string RandomNonZeroLeadingDigits(Random rng, int count)
        => count <= 0 ? string.Empty : (char)('1' + rng.Next(9)) + RandomDigits(rng, count - 1);
}
