using DarkLor.Core;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// 5-layer visual self-audit pass/fail grid + Keybox/PIF loader.
public class IntegrityAuditTab : UserControl
{
    private readonly HostServices? _services;
    private readonly KeyboxInspector _inspector = new();
    private readonly Label _statusLabel;

    public string StatusText => _statusLabel.Text;
    public OperationResult? LastResult { get; private set; }
    public OperationOutcome? LastOutcome => LastResult?.Outcome;
    public KeyboxInspectionReport? LastKeyboxReport { get; private set; }

    public IntegrityAuditTab() : this(null) { }

    public IntegrityAuditTab(HostServices? services)
    {
        _services = services;
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
        };
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Layer", Name = "Layer" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Expected", Name = "Expected" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Observed", Name = "Observed" });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Pass", Name = "Pass" });
        foreach (var layer in new[] { "1 build_props", "2 settings", "3 telephony", "4 runtime_services", "5 hardware_signalling" })
            grid.Rows.Add(layer, "—", "—", "—");

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 52, AutoScroll = true, WrapContents = false };
        var auditBtn = new Button { Text = Strings.Get("Btn_Audit"), Width = 170 };
        auditBtn.Click += async (_, _) => await AuditAsync();
        var pifBtn = new Button { Text = Strings.Get("Btn_LoadPif"), Width = 150 };
        pifBtn.Click += async (_, _) => await LoadPifAsync();
        var inspectKbBtn = new Button { Text = Strings.Get("Btn_InspectKeybox"), Width = 140 };
        inspectKbBtn.Click += async (_, _) => await InspectKeyboxDialogAsync();
        var clearKbBtn = new Button { Text = Strings.Get("Btn_ClearKeybox"), Width = 120 };
        clearKbBtn.Click += async (_, _) => await ClearKeyboxAsync();
        _statusLabel = new Label { Text = Strings.Get("Msg_Ready"), AutoSize = true, Margin = new Padding(10, 8, 2, 2), ForeColor = Color.DarkSlateGray };
        panel.Controls.Add(auditBtn);
        panel.Controls.Add(pifBtn);
        panel.Controls.Add(inspectKbBtn);
        panel.Controls.Add(clearKbBtn);
        panel.Controls.Add(_statusLabel);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(grid, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }

    public async Task<OperationResult?> AuditAsync(string? serialOverride = null, CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = serialOverride ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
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
            OperationOutcome.Verified => Color.DarkGreen,
            OperationOutcome.Unverified or OperationOutcome.Accepted => Color.DarkOrange,
            _ => Color.Firebrick,
        };
        return result;
    }

    public async Task<KeyboxInspectionReport> InspectKeyboxFileAsync(string path, bool checkOnlineCrl = true, CancellationToken ct = default)
    {
        var report = await _inspector.InspectFileAsync(path, checkOnlineCrl: checkOnlineCrl, ct: ct);
        LastKeyboxReport = report;
        _statusLabel.Text = report.Summary;
        _statusLabel.ForeColor = report.Verdict == KeyboxVerdict.ValidHardware
            ? Color.DarkGreen
            : (report.Verdict is KeyboxVerdict.Revoked or KeyboxVerdict.Expired or KeyboxVerdict.KeyMismatch or KeyboxVerdict.InvalidChain or KeyboxVerdict.Malformed
                ? Color.Firebrick
                : Color.DarkOrange);
        return report;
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
        var serial = serialOverride ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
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
            ? Color.DarkGreen
            : Color.Firebrick;
        return result;
    }

    private async Task LoadPifAsync()
    {
        if (_services == null) return;
        using var dlg = new OpenFileDialog { Filter = "PIF/Keybox|*.json;*.xml" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        var ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
        KeyboxInspectionReport? kbReport = null;
        if (ext == ".xml")
            kbReport = await InspectKeyboxFileAsync(dlg.FileName);
        var result = await _services.Backend.ExecuteWriteAsync(serial, "loadpif", async (client, ct) =>
        {
            if (ext == ".xml")
            {
                await using var fs = File.OpenRead(dlg.FileName);
                await client.SetKeyboxAsync(fs, ct);
            }
            else
            {
                await client.SetPifAsync(await File.ReadAllTextAsync(dlg.FileName, ct), ct);
            }
        }, CancellationToken.None);
        LastResult = result;
        var outcomeText = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Accepted => Strings.Get("Outcome_Accepted"),
            OperationOutcome.Unverified => Strings.Get("Outcome_Unverified"),
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        _statusLabel.Text = kbReport != null ? $"{outcomeText} | {kbReport.Summary}" : outcomeText;
    }
}
