using System.Drawing;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.Core.Models;
using DarkLor.Core.Server;

namespace DarkLor.UI;

// Admin-driven auto Keybox / PIF provisioning + on-demand 5-layer Self-Audit popup dialog.
public static class IntegrityProvisioner
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    private static readonly JsonSerializerOptions PifJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Builds a profile-aligned pif.json for Android 13 (SDK 33) unified Keybox mode.
    public static string BuildUnifiedProfilePifJson(ProfileV1 profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var initialSdk = profile.Build.FirstApiLevel > 0 ? profile.Build.FirstApiLevel : profile.Build.Sdk;
        var payload = new Dictionary<string, object?>
        {
            ["FINGERPRINT"] = profile.Build.Fingerprint,
            ["BRAND"] = profile.Build.Brand,
            ["MANUFACTURER"] = profile.Build.Manufacturer,
            ["MODEL"] = profile.Build.Model,
            ["DEVICE"] = profile.Build.Device,
            ["PRODUCT"] = profile.Build.Product,
            ["BOARD"] = profile.Build.Board,
            ["HARDWARE"] = profile.Build.Hardware,
            ["PLATFORM"] = profile.Build.Platform,
            ["SOC_MANUFACTURER"] = profile.Build.SocManufacturer,
            ["SOC_MODEL"] = profile.Build.SocModel,
            ["RELEASE"] = profile.Build.Release,
            ["ID"] = profile.Build.BuildId,
            ["INCREMENTAL"] = profile.Build.Incremental,
            ["SECURITY_PATCH"] = profile.Build.SecurityPatch,
            ["DEVICE_INITIAL_SDK_INT"] = initialSdk.ToString(CultureInfo.InvariantCulture),
            ["osVersion"] = 130000,
            ["spoofVendingSdk"] = false,
            ["spoofVendingFinger"] = false,
            ["forcePifWithKeybox"] = false,
            ["provenance"] = "profile_unified",
        };
        if (DateOnly.TryParse(profile.Build.SecurityPatch?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var unifiedPatchDate))
        {
            payload["osPatchLevel"] = unifiedPatchDate.Year * 100 + unifiedPatchDate.Month;
            var fullPatch = unifiedPatchDate.Year * 10000 + unifiedPatchDate.Month * 100 + unifiedPatchDate.Day;
            payload["vendorPatchLevel"] = fullPatch;
            payload["bootPatchLevel"] = fullPatch;
        }
        return JsonSerializer.Serialize(payload, PifJsonOptions);
    }

    // Selects the best matching official Pixel Beta PIF entry from pixel_beta_pool.json:
    // - Keyboxless (<A13): prefers the pool's authentic keyboxless_device (bluejay / Pixel 6a, DEVICE_INITIAL_SDK_INT=32).
    // - Keybox-active + Pixel target profile: exact codename match (e.g. kodiak -> kodiak_beta, blazer -> blazer_beta).
    // - Keybox-active + non-Pixel or unlisted codename: falls back to pool's default_device (grizzly / Pixel 11 Pro).
    public static string? ResolvePifFromPoolJson(string poolJson, ProfileV1? targetProfile, bool hasActiveKeybox)
    {
        if (string.IsNullOrWhiteSpace(poolJson))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(poolJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("devices", out var devicesEl) || devicesEl.ValueKind != JsonValueKind.Array)
                return null;

            var byDevice = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? firstRaw = null;
            foreach (var item in devicesEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var raw = item.GetRawText();
                firstRaw ??= raw;
                if (item.TryGetProperty("DEVICE", out var devEl) && devEl.ValueKind == JsonValueKind.String)
                {
                    var dev = devEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(dev))
                        byDevice[dev] = raw;
                }
            }
            if (byDevice.Count == 0)
                return firstRaw;

            var defaultDev = root.TryGetProperty("default_device", out var defEl) && defEl.ValueKind == JsonValueKind.String
                ? defEl.GetString()?.Trim()
                : null;
            var keyboxlessDev = root.TryGetProperty("keyboxless_device", out var kblEl) && kblEl.ValueKind == JsonValueKind.String
                ? kblEl.GetString()?.Trim()
                : "bluejay";

            if (!hasActiveKeybox)
            {
                if (!string.IsNullOrEmpty(keyboxlessDev) && byDevice.TryGetValue(keyboxlessDev, out var kblMatch))
                    return kblMatch;
                if (byDevice.TryGetValue("bluejay", out var bluejayMatch))
                    return bluejayMatch;
            }

            if (targetProfile != null &&
                string.Equals(targetProfile.Build.Brand, "google", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(targetProfile.Build.Device) &&
                byDevice.TryGetValue(targetProfile.Build.Device.Trim(), out var exactPixelMatch))
            {
                return exactPixelMatch;
            }

            if (!string.IsNullOrEmpty(defaultDev) && byDevice.TryGetValue(defaultDev, out var defMatch))
                return defMatch;

            if (byDevice.TryGetValue("kodiak", out var kodiakDefault))
                return kodiakDefault;

            if (byDevice.TryGetValue("bluejay", out var bluejayDefault))
                return bluejayDefault;

            return firstRaw;
        }
        catch
        {
            return null;
        }
    }

    // Deterministically normalizes a certified Pixel Beta/Canary pif.json for the Android 13 base ROM:
    // - Keybox-active: disables spoofVendingSdk (which would block KeyMint attestation), enables forcePifWithKeybox
    //   & spoofVendingFinger, clamps RELEASE <= 13, sets osVersion=130000, and syncs os/vendor/boot patch levels.
    // - Keyboxless: enables spoofVendingSdk & spoofVendingFinger and clears forcePifWithKeybox.
    public static string SanitizePifJsonForDevice(string rawPifJson, bool hasActiveKeybox)
    {
        if (string.IsNullOrWhiteSpace(rawPifJson))
            throw new ArgumentException("PIF JSON must not be empty.", nameof(rawPifJson));

        var parsed = JsonNode.Parse(rawPifJson) as JsonObject
            ?? throw new ArgumentException("PIF JSON root must be a JSON object.", nameof(rawPifJson));

        // Remove conflicting snake_case aliases so camelCase flags are unambiguous across C++ & Java readers.
        parsed.Remove("spoof_vending_sdk");
        parsed.Remove("spoof_vending_finger");
        parsed.Remove("force_pif_with_keybox");

        if (hasActiveKeybox)
        {
            parsed["spoofVendingSdk"] = false;
            parsed["spoofVendingFinger"] = true;
            parsed["forcePifWithKeybox"] = true;
            parsed["osVersion"] = 130000;

            var fpRaw = ReadStringProperty(parsed, "FINGERPRINT", "fingerprint") ?? string.Empty;
            var relRaw = ReadStringProperty(parsed, "RELEASE", "release");
            var isCanary = fpRaw.Contains(":CANARY/", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(relRaw?.Trim(), "CANARY", StringComparison.OrdinalIgnoreCase);
            if (isCanary)
            {
                parsed.Remove("release");
                parsed["RELEASE"] = "CANARY";
            }
            else if (!string.IsNullOrWhiteSpace(relRaw) &&
                     int.TryParse(relRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var relNum) &&
                     relNum > 0)
            {
                parsed.Remove("release");
                parsed["RELEASE"] = relNum.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                // Preserve numeric release segment from FINGERPRINT (e.g. ":17/DP11...") if RELEASE was missing or non-numeric.
                string? fpRel = null;
                var colonIdx = fpRaw.IndexOf(':');
                if (colonIdx > 0 && colonIdx + 1 < fpRaw.Length)
                {
                    var slashIdx = fpRaw.IndexOf('/', colonIdx + 1);
                    if (slashIdx > colonIdx + 1)
                    {
                        var seg = fpRaw.Substring(colonIdx + 1, slashIdx - colonIdx - 1).Trim();
                        if (int.TryParse(seg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedFpRel) && parsedFpRel > 0)
                            fpRel = parsedFpRel.ToString(CultureInfo.InvariantCulture);
                    }
                }
                parsed.Remove("release");
                parsed["RELEASE"] = fpRel ?? "13";
            }

            var patchRaw = ReadStringProperty(parsed, "SECURITY_PATCH", "security_patch", "securityPatch");
            if (!string.IsNullOrWhiteSpace(patchRaw) &&
                DateOnly.TryParse(patchRaw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var patchDate))
            {
                var osPatch = patchDate.Year * 100 + patchDate.Month;
                var fullPatch = patchDate.Year * 10000 + patchDate.Month * 100 + patchDate.Day;
                parsed["osPatchLevel"] = osPatch;
                parsed["vendorPatchLevel"] = fullPatch;
                parsed["bootPatchLevel"] = fullPatch;
            }
        }
        else
        {
            // Keyboxless <A13 mode spoofs sdkVersion=32 via spoofVendingSdk=true; a Pixel 11/10/9/8/7 print
            // with DEVICE_INITIAL_SDK_INT >= 33 cannot legitimately report sdkVersion=32, so project onto
            // Pixel 6a (bluejay_beta, DEVICE_INITIAL_SDK_INT=32) preserving the active Beta train & patch.
            var initSdkRaw = ReadStringProperty(parsed, "DEVICE_INITIAL_SDK_INT", "device_initial_sdk_int");
            if (int.TryParse(initSdkRaw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var initSdk) &&
                initSdk > 32)
            {
                var buildId = ReadStringProperty(parsed, "ID") ?? "DP11.261109.008.A1";
                var incr = ReadStringProperty(parsed, "INCREMENTAL") ?? "17161117";
                var rel = ReadStringProperty(parsed, "RELEASE", "release") ?? "17";
                parsed["FINGERPRINT"] = $"google/bluejay_beta/bluejay:{rel}/{buildId}/{incr}:user/release-keys";
                parsed["BRAND"] = "google";
                parsed["MANUFACTURER"] = "Google";
                parsed["MODEL"] = "Pixel 6a";
                parsed["DEVICE"] = "bluejay";
                parsed["PRODUCT"] = "bluejay_beta";
                parsed["DEVICE_INITIAL_SDK_INT"] = "32";
            }

            parsed["spoofVendingSdk"] = true;
            parsed["spoofVendingFinger"] = true;
            parsed["forcePifWithKeybox"] = false;
        }

        // Match ro.board.first_api_level with DEVICE_INITIAL_SDK_INT (or "32" when <= 32 or missing)
        // on Google Pixel PIF identities while never fabricating HARDWARE/BOARD/SOC_MODEL.
        var effectiveFp = ReadStringProperty(parsed, "FINGERPRINT", "fingerprint") ?? string.Empty;
        var effectiveBrand = ReadStringProperty(parsed, "BRAND", "brand");
        if (string.IsNullOrWhiteSpace(effectiveBrand) && effectiveFp.Contains(':', StringComparison.Ordinal))
        {
            var left = effectiveFp.Split(':')[0].Split('/');
            if (left.Length == 3) effectiveBrand = left[0];
        }
        var effectiveInitSdkRaw = ReadStringProperty(parsed, "DEVICE_INITIAL_SDK_INT", "device_initial_sdk_int");
        var effectiveBoardFirstApi =
            int.TryParse(effectiveInitSdkRaw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInitSdk) &&
            parsedInitSdk > 32
                ? parsedInitSdk.ToString(CultureInfo.InvariantCulture)
                : "32";
        if (string.Equals(effectiveBrand?.Trim(), "google", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(ReadStringProperty(
                parsed, "ro.board.first_api_level", "BOARD_FIRST_API_LEVEL", "board_first_api_level")))
        {
            parsed["ro.board.first_api_level"] = effectiveBoardFirstApi;
        }

        return parsed.ToJsonString(PifJsonOptions);
    }

    private static int TryReadInitialSdk(string itemJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(itemJson);
            if (doc.RootElement.TryGetProperty("DEVICE_INITIAL_SDK_INT", out var el))
            {
                var raw = el.ValueKind == JsonValueKind.String ? el.GetString() : el.GetRawText();
                if (int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                    return val;
            }
        }
        catch { }
        return 99;
    }

    private static string? ReadStringProperty(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetPropertyValue(name, out var node) && node != null)
            {
                if (node is JsonValue jv && jv.TryGetValue<string>(out var str))
                    return str;
                return node.ToJsonString().Trim('"');
            }
        }
        return null;
    }

    public sealed record IntegrityProvisionResult(
        bool Applied,
        string Message,
        bool KeyboxActive,
        bool UsedUnifiedPif,
        string? RejectedKeyboxReason = null,
        string? AppliedPifSecurityPatch = null);

    public static Task<(bool Applied, string Message)> ApplyConfiguredIntegrityAsync(
        HostServices services,
        UiPreferences prefs,
        string serial,
        CancellationToken ct)
        => ApplyConfiguredIntegrityAsync(services, prefs, serial, targetProfile: null, ct: ct);

    public static async Task<(bool Applied, string Message)> ApplyConfiguredIntegrityAsync(
        HostServices services,
        UiPreferences prefs,
        string serial,
        ProfileV1? targetProfile = null,
        CancellationToken ct = default)
    {
        var detailed = await ApplyConfiguredIntegrityDetailedAsync(services, prefs, serial, targetProfile, ct);
        return (detailed.Applied, detailed.Message);
    }

    public static (string Url, string Token) ResolveProfileServer(HostServices? services, UiPreferences? prefs)
    {
        var prefUrl = prefs?.ProfileServerUrl?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(prefUrl))
        {
            var prefTok = !string.IsNullOrWhiteSpace(prefs?.ProfileServerToken)
                ? prefs!.ProfileServerToken.Trim()
                : (services?.Config.ProfileServer.Token?.Trim() ?? string.Empty);
            return (prefUrl, prefTok);
        }

        var cfgUrl = services?.Config.ProfileServer.Url?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(cfgUrl))
            return (cfgUrl, services?.Config.ProfileServer.Token?.Trim() ?? string.Empty);

        var envUrl = Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_URL")?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(envUrl))
            return (envUrl, Environment.GetEnvironmentVariable("DARKLOR_PROFILE_SERVER_TOKEN")?.Trim() ?? string.Empty);

        return (string.Empty, string.Empty);
    }

    public static async Task<IntegrityProvisionResult> ApplyConfiguredIntegrityDetailedAsync(
        HostServices services,
        UiPreferences prefs,
        string serial,
        ProfileV1? targetProfile = null,
        CancellationToken ct = default)
    {
        var messages = new List<string>();
        bool anyApplied = false;
        bool keyboxApplied = false;
        bool kbRequiresLegacyFirstApiPif = false;

        var (serverUrl, serverToken) = ResolveProfileServer(services, prefs);
        if (prefs.AutoApplyKeyboxOnChange &&
            (!string.IsNullOrWhiteSpace(prefs.KeyboxSource) ||
             !string.IsNullOrWhiteSpace(serverUrl)))
        {
            string? xml = null;
            if (!string.IsNullOrWhiteSpace(prefs.KeyboxSource))
            {
                var src = prefs.KeyboxSource.Trim();
                if (!src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    return new(
                        false,
                        "Keybox phải được kéo từ Host (Profile Server) — không hỗ trợ nạp file keybox.xml cục bộ ở phía tool người dùng.",
                        false,
                        false,
                        "KEYBOX_LOCAL_FILE_FORBIDDEN");
                }
                xml = await Http.GetStringAsync(src, ct);
            }
            else if (!string.IsNullOrWhiteSpace(serverUrl))
            {
                using var client = new ProfileServerClient(serverUrl, serverToken);
                var (kbDto, _) = await client.FetchActiveKeyboxAsync(ct);
                if (kbDto != null && kbDto.Present && !string.IsNullOrWhiteSpace(kbDto.Xml))
                    xml = kbDto.Xml;
            }

            if (!string.IsNullOrWhiteSpace(xml))
            {
                if (!xml.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
                    return new(false, "Keybox không hợp lệ (thiếu <AndroidAttestation>).", false, false, "MISSING_ANDROID_ATTESTATION");

                // Inspect in-memory before pushing so an unlocked/revoked/broken keybox can NEVER overwrite
                // a working /cache/darklor/keybox.xml already installed on the device.
                using var inspector = new KeyboxInspector();
                var kbReport = await inspector.InspectXmlAsync(xml, checkOnlineCrl: false, ct: ct);
                if (!kbReport.IsEligibleForPlayIntegrity)
                {
                    var detail = kbReport.IsBootloaderUnlocked
                        ? $"bootloader unlocked ({kbReport.BootState ?? "orange/unverified"})"
                        : kbReport.Summary;
                    return new(
                        false,
                        $"Từ chối nạp Keybox không đạt chuẩn Play Integrity ({detail}) — giữ nguyên Keybox hiện tại trên máy.",
                        false,
                        false,
                        detail);
                }

                var kbBytes = Encoding.UTF8.GetBytes(xml);
                OperationResult kbRes;
                try
                {
                    kbRes = await services.Backend.ExecuteWriteAsync(
                        serial,
                        "set_keybox",
                        async (client, ct2) =>
                        {
                            using var ms = new MemoryStream(kbBytes);
                            await client.SetKeyboxAsync(ms, ct2);
                        },
                        ct);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(kbBytes);
                }
                if (kbRes.Outcome is OperationOutcome.Failed or OperationOutcome.Unverified)
                    return new(false, $"Nạp Keybox thất bại: {kbRes.ErrorCode ?? kbRes.Message}", false, false, kbRes.ErrorCode ?? kbRes.Message);
                anyApplied = true;
                keyboxApplied = true;
                kbRequiresLegacyFirstApiPif = kbReport.RequiresLegacyFirstApiPif;
                messages.Add(kbReport.RequiresLegacyFirstApiPif
                    ? $"Keybox Host OK (RKP={kbReport.RkpStatus ?? "OK"}{(kbReport.IsBootloaderUnlocked ? ",orange->Canary32" : "")})"
                    : "Keybox Host OK");
            }
        }

        // Determine whether an active keybox is installed on the device (either just applied or already present).
        bool hasActiveKeybox = keyboxApplied;
        if (!hasActiveKeybox)
        {
            try
            {
                var status = await services.Backend.StatusAsync(serial, ct);
                if (status.TryGetValue("keybox_present", out var kbPresent) &&
                    string.Equals(kbPresent, "true", StringComparison.OrdinalIgnoreCase))
                {
                    hasActiveKeybox = true;
                }
            }
            catch
            {
                // Fall back to keyboxless PIF sanitization when device status is unavailable.
            }
        }

        bool usedUnifiedPif = false;
        string? appliedPifSecurityPatch = null;
        if (prefs.AutoApplyPifOnChange)
        {
            string? pifJson = null;
            // Unified profile-aligned PIF is ONLY valid when profile.Build.Sdk == 33 (matches A13 base ROM)
            // and an eligible Keybox is active; SDK != 33 profiles MUST stay on sanitized certified Pixel Beta PIF.
            if (prefs.UseUnifiedIdentityWithKeybox &&
                hasActiveKeybox &&
                !kbRequiresLegacyFirstApiPif &&
                targetProfile != null &&
                targetProfile.Build.Sdk == 33)
            {
                pifJson = BuildUnifiedProfilePifJson(targetProfile);
                usedUnifiedPif = true;
            }
            else
            {
                string? preferredDevice = !hasActiveKeybox
                    ? "bluejay"
                    : (targetProfile != null &&
                       string.Equals(targetProfile.Build.Brand, "google", StringComparison.OrdinalIgnoreCase) &&
                       !string.IsNullOrWhiteSpace(targetProfile.Build.Device)
                        ? targetProfile.Build.Device.Trim()
                        : "kodiak");

                if (!string.IsNullOrWhiteSpace(serverUrl))
                {
                    try
                    {
                        using var client = new ProfileServerClient(serverUrl, serverToken);
                        var (fetched, _) = await client.FetchLatestPifAsync(preferredDevice, ct);
                        if (!string.IsNullOrWhiteSpace(fetched)) pifJson = fetched;
                    }
                    catch
                    {
                        // Fall back to local PIF pool / file below.
                    }
                }
                if (string.IsNullOrWhiteSpace(pifJson))
                {
                    var poolPath = ResolveDefaultPifPoolPath();
                    if (poolPath != null)
                    {
                        var poolRaw = await File.ReadAllTextAsync(poolPath, ct);
                        pifJson = ResolvePifFromPoolJson(poolRaw, targetProfile, hasActiveKeybox);
                    }
                }
                if (string.IsNullOrWhiteSpace(pifJson))
                {
                    var pifPath = ResolveDefaultPifPath();
                    if (pifPath != null)
                        pifJson = await File.ReadAllTextAsync(pifPath, ct);
                }
                if (!string.IsNullOrWhiteSpace(pifJson))
                {
                    pifJson = SanitizePifJsonForDevice(pifJson, hasActiveKeybox);
                }
            }

            if (!string.IsNullOrWhiteSpace(pifJson))
            {
                var pifRes = await services.Backend.ExecuteWriteAsync(
                    serial,
                    "set_pif",
                    (client, ct2) => client.SetPifAsync(pifJson, ct2),
                    ct);
                if (pifRes.Outcome is OperationOutcome.Verified or OperationOutcome.Accepted)
                {
                    anyApplied = true;
                    try
                    {
                        if (JsonNode.Parse(pifJson) is JsonObject pifNode)
                            appliedPifSecurityPatch = ReadStringProperty(pifNode, "SECURITY_PATCH", "security_patch", "securityPatch");
                    }
                    catch { }
                    messages.Add(usedUnifiedPif
                        ? "PIF OK (unified)"
                        : (hasActiveKeybox ? "PIF OK (keybox-split)" : "PIF OK (keyboxless)"));
                }
            }
        }

        if (!anyApplied && string.IsNullOrWhiteSpace(prefs.KeyboxSource) && string.IsNullOrWhiteSpace(serverUrl))
            return new(false, "Chưa cấu hình Host (Profile Server URL) trong tab Cài đặt & API hoặc appsettings.local.json.", hasActiveKeybox, usedUnifiedPif);

        return new(anyApplied, string.Join(" · ", messages), hasActiveKeybox, usedUnifiedPif, null, appliedPifSecurityPatch);
    }

    public static async Task<ProfileServerSyncResult> SyncCatalogFromServerAsync(
        UiPreferences prefs,
        CatalogRepository? catalog = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prefs.ProfileServerUrl))
            return new ProfileServerSyncResult(false, 0, null, "Chưa cấu hình URL của DarkLor Profile Server.");

        using var client = new ProfileServerClient(prefs.ProfileServerUrl, prefs.ProfileServerToken);
        var (profiles, result) = await client.FetchCatalogAsync(ct);
        if (catalog != null && profiles.Count > 0)
            catalog.ReplaceDevices(profiles);
        return result;
    }

    public static async Task<KeyboxInspectionReport> InspectSourceAsync(string source, CancellationToken ct = default)
    {
        var src = source.Trim();
        string xml = (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                      src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            ? await Http.GetStringAsync(src, ct)
            : await File.ReadAllTextAsync(src, ct);
        using var inspector = new KeyboxInspector();
        return await inspector.InspectXmlAsync(xml, checkOnlineCrl: true, ct: ct);
    }

    public static void ShowAuditDialog(IWin32Window? owner, string serial, string outcomeText, string rawJson)
    {
        using var dlg = new Form
        {
            Text = $"Tự kiểm tra toàn vẹn (5 lớp) — {serial}",
            Icon = DarkLorTheme.AppIcon,
            Size = new Size(780, 520),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = DarkLorTheme.BgApp,
            ForeColor = DarkLorTheme.TextPrimary,
            Font = DarkLorTheme.UiFont,
            ShowInTaskbar = false,
        };

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

        var lbl = new Label { Text = $"Kết quả: {outcomeText}", Dock = DockStyle.Fill, Font = DarkLorTheme.BoldFont, ForeColor = DarkLorTheme.AccentBlue };
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        DarkLorTheme.StyleGrid(grid);
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Lớp", Width = 140, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Trạng thái", Width = 95, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Chi tiết", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });

        PopulateAuditGrid(grid, rawJson);

        var btnClose = new Button { Text = "Đóng", Dock = DockStyle.Right };
        DarkLorTheme.StyleButton(btnClose, DarkLorTheme.BgElevated, 96, 30);
        btnClose.Click += (_, _) => dlg.Close();
        var footer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 6, 0, 0) };
        footer.Controls.Add(btnClose);

        layout.Controls.Add(lbl, 0, 0);
        layout.Controls.Add(grid, 0, 1);
        layout.Controls.Add(footer, 0, 2);
        dlg.Controls.Add(layout);
        dlg.ShowDialog(owner);
    }

    private static void PopulateAuditGrid(DataGridView grid, string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            grid.Rows.Add("Daemon", "INFO", "Không có dữ liệu chi tiết.");
            return;
        }
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    var st = prop.Value.TryGetProperty("status", out var sv) ? sv.ToString().ToUpperInvariant() : "INFO";
                    var idx = grid.Rows.Add(prop.Name, st, prop.Value.GetRawText());
                    grid.Rows[idx].Cells[1].Style.ForeColor = st is "PASS" or "OK"
                        ? DarkLorTheme.AccentGreen
                        : st is "WARN" or "PENDING" ? DarkLorTheme.AccentAmber : DarkLorTheme.AccentRed;
                }
                else
                {
                    grid.Rows.Add(prop.Name, "INFO", prop.Value.ToString());
                }
            }
        }
        catch
        {
            grid.Rows.Add("Raw", "INFO", rawJson);
        }
    }

    public static bool HasBundledPif()
        => ResolveDefaultPifPoolPath(includeRepoShared: false) != null
           || ResolveDefaultPifPath(includeRepoShared: false) != null;

    // Keybox is NEVER bundled on the user tool side — always pulled in-memory from DarkLor.ProfileServer.
    public static bool HasBundledKeybox() => false;

    private static string? ResolveDefaultPifPoolPath(bool includeRepoShared = true)
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "pif-pool.json"),
            Path.Combine(AppContext.BaseDirectory, "pif-pool.json"),
        };
        if (includeRepoShared)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                candidates.Add(Path.Combine(dir.FullName, "shared", "pif", "pixel_beta_pool.json"));
                dir = dir.Parent;
            }
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string? ResolveDefaultPifPath(bool includeRepoShared = true)
    {
        var candidates = new List<string>
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "pif.json"),
            Path.Combine(AppContext.BaseDirectory, "pif.json"),
        };
        if (includeRepoShared)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                candidates.Add(Path.Combine(dir.FullName, "shared", "pif", "pixel_beta_latest.json"));
                dir = dir.Parent;
            }
        }
        return candidates.FirstOrDefault(File.Exists);
    }
}
