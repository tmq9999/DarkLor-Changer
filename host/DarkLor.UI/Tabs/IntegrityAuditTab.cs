using System.Text;
using System.Text.Json;
using DarkLor.Core;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

/// <summary>
/// 5-layer self-audit parser/grid + Keybox Inspector (X.509 chain, Google CRL, RKP CBOR OID .2.1.30)
/// + Keybox/PIF deployment and CLEAR_KEYBOX management.
/// </summary>
public class IntegrityAuditTab : UserControl
{
    private readonly HostServices? _services;
    private readonly KeyboxInspector _inspector = new();
    private readonly DataGridView _grid;
    private readonly TextBox _detailBox;
    private readonly Label _statusLabel;
    private string? _selectedSerial;

    public string StatusText => _statusLabel.Text;
    public OperationResult? LastResult { get; private set; }
    public OperationOutcome? LastOutcome => LastResult?.Outcome;
    public KeyboxInspectionReport? LastKeyboxReport { get; private set; }

    public IntegrityAuditTab() : this(null) { }

    public IntegrityAuditTab(HostServices? services)
    {
        _services = services;
        DarkLorTheme.StyleControl(this);

        // Top toolbar: Audit + Keybox Inspector + Load Keybox + Clear Keybox + Load PIF
        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(8, 7, 8, 7),
            WrapContents = false,
            AutoScroll = true,
        };
        var auditBtn = DarkLorTheme.CreateButton($"🛡 {Strings.Get("Btn_Audit")}", DarkLorTheme.AccentBlue, width: 175, height: 32);
        auditBtn.Click += async (_, _) => await AuditAsync();
        var inspectKbBtn = DarkLorTheme.CreateButton($"🔍 {Strings.Get("Btn_InspectKeybox")}", DarkLorTheme.AccentTeal, width: 150, height: 32);
        inspectKbBtn.Click += async (_, _) => await InspectKeyboxDialogAsync();
        var loadKbBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_LoadKeybox"), DarkLorTheme.Success, width: 150, height: 32);
        loadKbBtn.Click += async (_, _) => await LoadKeyboxAsync();
        var clearKbBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_ClearKeybox"), DarkLorTheme.Warning, width: 120, height: 32);
        clearKbBtn.Click += async (_, _) => await ClearKeyboxAsync();
        var pifBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_LoadPif"), width: 135, height: 32);
        pifBtn.Click += async (_, _) => await LoadPifAsync();

        _statusLabel = DarkLorTheme.CreateLabel(Strings.Get("Msg_Ready"), bold: true);
        _statusLabel.Margin = new Padding(12, 8, 4, 0);
        toolbar.Controls.AddRange(new Control[] { auditBtn, inspectKbBtn, loadKbBtn, clearKbBtn, pifBtn, _statusLabel });

        // 5-layer Self-Audit Grid
        _grid = new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true };
        DarkLorTheme.StyleGrid(_grid);
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Layer / Field", Name = "Layer", FillWeight = 22 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Category", Name = "Expected", FillWeight = 16 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Observed Value", Name = "Observed", FillWeight = 50 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Pass", FillWeight = 12 });
        ResetDefaultRows();

        // Bottom Keybox Inspector / Raw Audit Detail Panel
        var detailGrp = DarkLorTheme.CreateGroup("Chi tiết Kiểm định Keybox (X.509 / Google CRL / RKP CBOR) & Báo cáo Self-Audit");
        detailGrp.Dock = DockStyle.Fill;
        _detailBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BackColor = DarkLorTheme.BgInput,
            ForeColor = Color.FromArgb(186, 230, 253),
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkLorTheme.FontMono,
            Text = "Bấm 'Kiểm tra Keybox' để xem trạng thái sống/revoked/RKP verifiedBootHash của file keybox.xml, hoặc bấm 'Tự kiểm tra (5 lớp)' để đọc báo cáo trực tiếp từ DarkLorAudit trên điện thoại.",
        };
        detailGrp.Controls.Add(_detailBox);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 5,
            BackColor = DarkLorTheme.Border,
        };
        split.Panel1.Controls.Add(_grid);
        split.Panel2.Controls.Add(detailGrp);
        Load += (_, _) => { if (Height > 300) split.SplitterDistance = (int)(Height * 0.55); };

        Controls.Add(split);
        Controls.Add(toolbar);
    }

    public void SetSelectedSerial(string? serial) => _selectedSerial = serial;

    private void ResetDefaultRows()
    {
        _grid.Rows.Clear();
        foreach (var layer in new[] { "1 build_props", "2 settings", "3 telephony", "4 runtime_services", "5 hardware_signalling" })
            _grid.Rows.Add(layer, "—", "Chưa chạy audit", "—");
    }

    private async Task<string?> ResolveSerialAsync(string? serialOverride, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(serialOverride)) return serialOverride;
        if (!string.IsNullOrWhiteSpace(_selectedSerial)) return _selectedSerial;
        if (_services == null) return null;
        return (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
    }

    public async Task<OperationResult?> AuditAsync(string? serialOverride = null, CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = await ResolveSerialAsync(serialOverride, ct);
        if (serial == null) return null;

        var result = await _services.Backend.RunSelfAuditAsync(serial, ct);
        LastResult = result;
        _statusLabel.Text = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Unverified => $"{Strings.Get("Outcome_Unverified")} ({result.ErrorCode ?? "AUDIT_PENDING"})",
            OperationOutcome.Accepted => $"{Strings.Get("Outcome_Accepted")} ({Strings.Get("Outcome_Unverified")})",
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        _statusLabel.ForeColor = result.Outcome switch
        {
            OperationOutcome.Verified => Color.FromArgb(74, 222, 128),
            OperationOutcome.Unverified or OperationOutcome.Accepted => Color.FromArgb(251, 191, 36),
            _ => Color.FromArgb(248, 113, 113),
        };

        if (result.Evidence != null && result.Evidence.TryGetValue("audit", out var rawJson) && !string.IsNullOrWhiteSpace(rawJson))
            PopulateAuditFromJson(rawJson);

        return result;
    }

    private void PopulateAuditFromJson(string rawJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (IsHandleCreated && !IsDisposed)
            {
                _grid.Rows.Clear();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var sub in prop.Value.EnumerateObject())
                        {
                            var val = sub.Value.ToString();
                            var status = EvaluateAuditCheck(sub.Name, val);
                            var rowIdx = _grid.Rows.Add(sub.Name, prop.Name, val, status);
                            StyleAuditStatusCell(_grid.Rows[rowIdx].Cells[3], status);
                        }
                    }
                    else
                    {
                        var val = prop.Value.ToString();
                        _grid.Rows.Add(prop.Name, "meta", val, "INFO");
                    }
                }
                _detailBox.Text = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
        }
        catch
        {
            if (IsHandleCreated && !IsDisposed) _detailBox.Text = rawJson;
        }
    }

    private static string EvaluateAuditCheck(string key, string value)
    {
        if (key.Equals("can_read_cache", StringComparison.OrdinalIgnoreCase))
            return value.Equals("false", StringComparison.OrdinalIgnoreCase) ? "PASS" : "FAIL";
        if (key.Equals("adb_visible", StringComparison.OrdinalIgnoreCase) || key.Equals("adb_enabled", StringComparison.OrdinalIgnoreCase))
            return value is "0" or "false" or "False" ? "PASS" : "WARN";
        if (key.Contains("mali", StringComparison.OrdinalIgnoreCase) || value.Contains("Mali-G72", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("star2lte", StringComparison.OrdinalIgnoreCase) || value.Contains("lineage", StringComparison.OrdinalIgnoreCase))
            return "WARN";
        return string.IsNullOrWhiteSpace(value) ? "—" : "OK";
    }

    private static void StyleAuditStatusCell(DataGridViewCell cell, string status)
    {
        cell.Style.ForeColor = status switch
        {
            "PASS" or "OK" => Color.FromArgb(74, 222, 128),
            "WARN" => Color.FromArgb(251, 191, 36),
            "FAIL" => Color.FromArgb(248, 113, 113),
            _ => DarkLorTheme.TextMuted,
        };
    }

    public async Task<KeyboxInspectionReport> InspectKeyboxFileAsync(string path, bool checkOnlineCrl = true, CancellationToken ct = default)
    {
        var report = await _inspector.InspectFileAsync(path, checkOnlineCrl: checkOnlineCrl, ct: ct);
        LastKeyboxReport = report;
        _statusLabel.Text = report.Summary;
        _statusLabel.ForeColor = report.Verdict == KeyboxVerdict.ValidHardware && !report.IsBootloaderUnlocked
            ? Color.FromArgb(74, 222, 128)
            : (report.IsBootloaderUnlocked || report.Verdict is KeyboxVerdict.UnlockedBootloader or KeyboxVerdict.Revoked or KeyboxVerdict.Expired or KeyboxVerdict.KeyMismatch or KeyboxVerdict.InvalidChain or KeyboxVerdict.Malformed
                ? Color.FromArgb(248, 113, 113)
                : Color.FromArgb(251, 191, 36));
        if (IsHandleCreated && !IsDisposed)
            _detailBox.Text = FormatKeyboxReport(path, report);
        return report;
    }

    private static string FormatKeyboxReport(string path, KeyboxInspectionReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== KEYBOX INSPECTOR: {Path.GetFileName(path)} ===");
        sb.AppendLine($"Verdict        : {r.Verdict}");
        sb.AppendLine($"Type / Level   : {(r.IsRkp ? "RKP (KeyMint 3.0)" : "Factory Batch (KM 4.1)")} · {r.SecurityLevel}");
        sb.AppendLine($"Root Authority : {r.RootAuthority}");
        sb.AppendLine($"Google CRL     : {(r.RevocationChecked ? (r.AnyRevoked ? "REVOKED" : "CLEAN (not revoked)") : "OFFLINE (not checked)")}");
        if (r.IsBootloaderUnlocked)
            sb.AppendLine($"Bootloader     : UNLOCKED ({r.BootState ?? "orange/unverified"}) — INELIGIBLE for Play Integrity!");
        if (!string.IsNullOrEmpty(r.RkpStatus))
            sb.AppendLine($"RKP Status     : {r.RkpStatus}{(string.Equals(r.RkpStatus, "NOT_APPROVED", StringComparison.OrdinalIgnoreCase) ? " (usable for DEVICE testing, not STRONG)" : "")}");
        if (r.EarliestNotAfterUtc.HasValue)
            sb.AppendLine($"Expires (UTC)  : {r.EarliestNotAfterUtc.Value:yyyy-MM-dd HH:mm:ss}Z ({(r.EarliestNotAfterUtc.Value - DateTimeOffset.UtcNow).TotalDays:F1} days left)");
        if (!string.IsNullOrEmpty(r.VerifiedBootHash))
            sb.AppendLine($"RKP Boot Hash  : {r.VerifiedBootHash}  (auto-synced to RootOfTrust & ro.boot.vbmeta.digest)");
        if (!string.IsNullOrEmpty(r.BuildFingerprint))
            sb.AppendLine($"RKP Fingerprint: {r.BuildFingerprint}");
        if (!string.IsNullOrEmpty(r.Error))
            sb.AppendLine($"Error          : {r.Error}");
        sb.AppendLine();
        foreach (var k in r.Keys)
        {
            sb.AppendLine($"[Key algorithm={k.Algorithm} | enc={k.PrivateKeyEncoding ?? "none"} | matchesLeaf={k.PrivateKeyMatchesLeaf} | linkage={k.ChainLinkageValid} | sigs={k.ChainSignaturesValid} | verdict={k.Verdict}]");
            foreach (var c in k.Certs)
            {
                sb.AppendLine($"  Cert[{c.Index}]: {c.KeyAlgorithm}-{c.KeySizeBits} | serial={c.SerialHex} | valid={c.NotBeforeUtc:yyyy-MM-dd}..{c.NotAfterUtc:yyyy-MM-dd} | sigOk={c.SignatureValid} | revoked={c.Revoked}{(c.Revoked ? $" ({c.RevocationReason})" : "")}");
                sb.AppendLine($"           Subject: {c.Subject}");
                sb.AppendLine($"           Issuer : {c.Issuer}");
            }
        }
        return sb.ToString();
    }

    private async Task InspectKeyboxDialogAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "Keybox XML|*.xml" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        await InspectKeyboxFileAsync(dlg.FileName);
    }

    public async Task<OperationResult?> ClearKeyboxAsync(string? serialOverride = null, CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = await ResolveSerialAsync(serialOverride, ct);
        if (serial == null) return null;
        var result = await _services.Backend.ExecuteWriteAsync(serial, "clearkeybox",
            (client, token) => client.ClearKeyboxAsync(token), ct);
        LastResult = result;
        _statusLabel.Text = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Accepted => Strings.Get("Outcome_Accepted"),
            OperationOutcome.Unverified => Strings.Get("Outcome_Unverified"),
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        _statusLabel.ForeColor = result.Outcome is OperationOutcome.Verified or OperationOutcome.Accepted
            ? Color.FromArgb(74, 222, 128)
            : Color.FromArgb(248, 113, 113);
        return result;
    }

    private async Task LoadKeyboxAsync()
    {
        if (_services == null) return;
        using var dlg = new OpenFileDialog { Filter = "Keybox XML|*.xml" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var kbReport = await InspectKeyboxFileAsync(dlg.FileName);
        if (!kbReport.IsEligibleForPlayIntegrity)
        {
            var ans = MessageBox.Show(
                $"Keybox báo trạng thái {kbReport.Verdict} ({kbReport.Summary}).\nVẫn tiếp tục nạp lên máy?",
                "DarkLor Keybox Warning", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ans != DialogResult.Yes) return;
        }
        var serial = await ResolveSerialAsync(null, CancellationToken.None);
        if (serial == null) return;
        var result = await _services.Backend.ExecuteWriteAsync(serial, "setkeybox", async (client, ct) =>
        {
            await using var fs = File.OpenRead(dlg.FileName);
            await client.SetKeyboxAsync(fs, ct);
        }, CancellationToken.None);
        LastResult = result;
        _statusLabel.Text = $"{result.OutcomeWireName.ToUpperInvariant()} | {kbReport.Summary}";
    }

    private async Task LoadPifAsync()
    {
        if (_services == null) return;
        using var dlg = new OpenFileDialog { Filter = "PIF JSON / Keybox XML|*.json;*.xml" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var serial = await ResolveSerialAsync(null, CancellationToken.None);
        if (serial == null) return;
        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        KeyboxInspectionReport? kbReport = null;
        string? pifContent = null;
        if (ext == ".xml")
            kbReport = await InspectKeyboxFileAsync(dlg.FileName);
        else
            pifContent = await File.ReadAllTextAsync(dlg.FileName);

        var result = await _services.Backend.ExecuteWriteAsync(serial, "loadpif", async (client, ct) =>
        {
            if (ext == ".xml")
            {
                await using var fs = File.OpenRead(dlg.FileName);
                await client.SetKeyboxAsync(fs, ct);
            }
            else
            {
                await client.SetPifAsync(pifContent!, ct);
            }
        }, CancellationToken.None);
        LastResult = result;
        if (pifContent != null && IsHandleCreated && !IsDisposed)
            _detailBox.Text = $"=== PIF LOADED ({Path.GetFileName(dlg.FileName)}) ===\r\n{pifContent}";
        var outcomeText = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Accepted => Strings.Get("Outcome_Accepted"),
            OperationOutcome.Unverified => Strings.Get("Outcome_Unverified"),
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        _statusLabel.Text = kbReport != null ? $"{outcomeText} | {kbReport.Summary}" : outcomeText;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inspector.Dispose();
        base.Dispose(disposing);
    }
}
