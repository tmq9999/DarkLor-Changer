using System.Drawing;
using System.Globalization;
using System.Net.Http;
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
            ["spoofVendingSdk"] = false,
            ["spoofVendingFinger"] = false,
            ["forcePifWithKeybox"] = false,
            ["provenance"] = "profile_unified",
        };
        return JsonSerializer.Serialize(payload, PifJsonOptions);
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

            var relRaw = ReadStringProperty(parsed, "RELEASE", "release");
            if (!int.TryParse(relRaw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var relNum) ||
                relNum <= 0 || relNum > 13)
            {
                parsed.Remove("release");
                parsed["RELEASE"] = "13";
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

        return parsed.ToJsonString(PifJsonOptions);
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
        string? RejectedKeyboxReason = null);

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

        var bundledKeyboxPath = ResolveBundledKeyboxPath();
        if (prefs.AutoApplyKeyboxOnChange &&
            (!string.IsNullOrWhiteSpace(prefs.KeyboxSource) ||
             !string.IsNullOrWhiteSpace(prefs.ProfileServerUrl) ||
             bundledKeyboxPath != null))
        {
            string? xml = null;
            if (!string.IsNullOrWhiteSpace(prefs.KeyboxSource))
            {
                var src = prefs.KeyboxSource.Trim();
                if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    xml = await Http.GetStringAsync(src, ct);
                }
                else
                {
                    if (!File.Exists(src))
                        return new(false, $"Keybox file không tồn tại: {Path.GetFileName(src)}", false, false, "KEYBOX_FILE_NOT_FOUND");
                    xml = await File.ReadAllTextAsync(src, ct);
                }
            }
            else if (!string.IsNullOrWhiteSpace(prefs.ProfileServerUrl))
            {
                using var client = new ProfileServerClient(prefs.ProfileServerUrl, prefs.ProfileServerToken);
                var (kbDto, _) = await client.FetchActiveKeyboxAsync(ct);
                if (kbDto != null && kbDto.Present && !string.IsNullOrWhiteSpace(kbDto.Xml))
                    xml = kbDto.Xml;
            }
            else if (bundledKeyboxPath != null)
            {
                xml = await File.ReadAllTextAsync(bundledKeyboxPath, ct);
            }

            if (!string.IsNullOrWhiteSpace(xml))
            {
                if (!xml.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
                    return new(false, "Keybox không hợp lệ (thiếu <AndroidAttestation>).", false, false, "MISSING_ANDROID_ATTESTATION");

                // Inspect before pushing so an unlocked/orange/revoked/broken keybox can NEVER overwrite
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
                var kbRes = await services.Backend.ExecuteWriteAsync(
                    serial,
                    "set_keybox",
                    async (client, ct2) =>
                    {
                        using var ms = new MemoryStream(kbBytes);
                        await client.SetKeyboxAsync(ms, ct2);
                    },
                    ct);
                if (kbRes.Outcome is OperationOutcome.Failed or OperationOutcome.Unverified)
                    return new(false, $"Nạp Keybox thất bại: {kbRes.ErrorCode ?? kbRes.Message}", false, false, kbRes.ErrorCode ?? kbRes.Message);
                anyApplied = true;
                keyboxApplied = true;
                messages.Add(string.Equals(kbReport.RkpStatus, "NOT_APPROVED", StringComparison.OrdinalIgnoreCase)
                    ? "Keybox OK (RKP=NOT_APPROVED)"
                    : "Keybox OK");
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
        if (prefs.AutoApplyPifOnChange)
        {
            string? pifJson = null;
            // Unified profile-aligned PIF is ONLY valid when profile.Build.Sdk == 33 (matches A13 base ROM)
            // and an eligible Keybox is active; SDK != 33 profiles MUST stay on sanitized certified Pixel Beta PIF.
            if (prefs.UseUnifiedIdentityWithKeybox &&
                hasActiveKeybox &&
                targetProfile != null &&
                targetProfile.Build.Sdk == 33)
            {
                pifJson = BuildUnifiedProfilePifJson(targetProfile);
                usedUnifiedPif = true;
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(prefs.ProfileServerUrl))
                {
                    try
                    {
                        using var client = new ProfileServerClient(prefs.ProfileServerUrl, prefs.ProfileServerToken);
                        var (fetched, _) = await client.FetchLatestPifAsync(ct);
                        if (!string.IsNullOrWhiteSpace(fetched)) pifJson = fetched;
                    }
                    catch
                    {
                        // Fall back to local PIF file below.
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
                    messages.Add(usedUnifiedPif
                        ? "PIF OK (unified)"
                        : (hasActiveKeybox ? "PIF OK (keybox-split)" : "PIF OK (keyboxless)"));
                }
            }
        }

        if (!anyApplied && string.IsNullOrWhiteSpace(prefs.KeyboxSource) && string.IsNullOrWhiteSpace(prefs.ProfileServerUrl))
            return new(false, "Chưa cấu hình Profile Server / Keybox trong tab Cài đặt & API.", hasActiveKeybox, usedUnifiedPif);

        return new(anyApplied, string.Join(" · ", messages), hasActiveKeybox, usedUnifiedPif);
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

    public static bool HasBundledPif() => ResolveDefaultPifPath(includeRepoShared: false) != null;

    public static bool HasBundledKeybox() => ResolveBundledKeyboxPath() != null;

    private static string? ResolveBundledKeyboxPath()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Assets", "keybox.xml"),
            Path.Combine(AppContext.BaseDirectory, "keybox.xml"),
        ];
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
