using System.Drawing;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.Core.Server;

namespace DarkLor.UI;

// Admin-driven auto Keybox / PIF provisioning + on-demand 5-layer Self-Audit popup dialog.
public static class IntegrityProvisioner
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    public static async Task<(bool Applied, string Message)> ApplyConfiguredIntegrityAsync(
        HostServices services,
        UiPreferences prefs,
        string serial,
        CancellationToken ct = default)
    {
        var messages = new List<string>();
        bool anyApplied = false;

        if (prefs.AutoApplyKeyboxOnChange &&
            (!string.IsNullOrWhiteSpace(prefs.KeyboxSource) || !string.IsNullOrWhiteSpace(prefs.ProfileServerUrl)))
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
                        return (false, $"Keybox file không tồn tại: {Path.GetFileName(src)}");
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

            if (!string.IsNullOrWhiteSpace(xml))
            {
                if (!xml.Contains("<AndroidAttestation", StringComparison.OrdinalIgnoreCase))
                    return (false, "Keybox không hợp lệ (thiếu <AndroidAttestation>).");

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
                    return (false, $"Nạp Keybox thất bại: {kbRes.ErrorCode ?? kbRes.Message}");
                anyApplied = true;
                messages.Add("Keybox OK");
            }
        }

        if (prefs.AutoApplyPifOnChange)
        {
            string? pifJson = null;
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
                var pifRes = await services.Backend.ExecuteWriteAsync(
                    serial,
                    "set_pif",
                    (client, ct2) => client.SetPifAsync(pifJson, ct2),
                    ct);
                if (pifRes.Outcome is OperationOutcome.Verified or OperationOutcome.Accepted)
                {
                    anyApplied = true;
                    messages.Add("PIF OK");
                }
            }
        }

        if (!anyApplied && string.IsNullOrWhiteSpace(prefs.KeyboxSource) && string.IsNullOrWhiteSpace(prefs.ProfileServerUrl))
            return (false, "Chưa cấu hình Profile Server / Keybox trong tab Cài đặt & API.");

        return (anyApplied, string.Join(" · ", messages));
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
