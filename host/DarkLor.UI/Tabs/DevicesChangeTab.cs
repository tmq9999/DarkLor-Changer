using System.ComponentModel;
using DarkLor.Core;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// Devices table + identity-change controls: SDK spoof mode, wipe mode, proxy guard, CLEAR_PROXY.
public class DevicesChangeTab : UserControl
{
    private readonly HostServices? _services;
    private ProfileCoherenceGenerator? _generator;
    private readonly DataGridView _grid;
    private readonly Label _proxyBadge;
    private readonly Label _statusLabel;
    private readonly ComboBox _sdkCombo;
    private readonly ComboBox _wipeCombo;
    private readonly Button _changeBtn;
    private readonly Button _clearProxyBtn;
    private readonly Button _refreshBtn;
    private readonly List<string> _progressLog = new();

    public List<string> DeviceRows { get; } = new();
    public IReadOnlyList<string> ProgressLog => _progressLog;
    public ProfileV1? LastGeneratedProfile { get; private set; }
    public OperationResult? LastChangeResult { get; private set; }
    public string LastStatusText => _statusLabel.Text;
    public string ProxyBadgeText => _proxyBadge.Text;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TimeSpan BootTimeout { get; set; } = TimeSpan.FromMinutes(3);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedSdkMode
    {
        get => _sdkCombo.SelectedItem?.ToString() ?? "strict_match";
        set
        {
            if (ProfileCoherenceGenerator.TryParseSdkSpoofMode(value, out var mode))
            {
                var wire = ProfileCoherenceGenerator.FormatSdkSpoofMode(mode);
                var idx = _sdkCombo.Items.IndexOf(wire);
                if (idx >= 0) _sdkCombo.SelectedIndex = idx;
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedWipeMode
    {
        get => _wipeCombo.SelectedItem?.ToString() ?? "standard";
        set
        {
            var idx = _wipeCombo.Items.IndexOf(value);
            if (idx >= 0) _wipeCombo.SelectedIndex = idx;
        }
    }

    public DevicesChangeTab() : this(null, null) { }

    public DevicesChangeTab(HostServices? services, ProfileCoherenceGenerator? generator = null)
    {
        _services = services;
        _generator = generator;

        _grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AutoGenerateColumns = false,
            ReadOnly = true,
            AllowUserToAddRows = false,
        };
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Serial", Name = "Serial" });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Model", Name = "Model" });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Status" });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Progress", Name = "Progress" });

        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 90, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoScroll = true };

        var sdkLabel = new Label { Text = Strings.Get("Lbl_SdkMode"), AutoSize = true, Margin = new Padding(6, 10, 2, 2) };
        _sdkCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(2, 7, 10, 2) };
        _sdkCombo.Items.AddRange(new object[] { "strict_match", "downward_full", "upward_safe", "pin_a13" });
        _sdkCombo.SelectedIndex = 0;

        var wipeLabel = new Label { Text = Strings.Get("Lbl_WipeMode"), AutoSize = true, Margin = new Padding(6, 10, 2, 2) };
        _wipeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Margin = new Padding(2, 7, 10, 2) };
        _wipeCombo.Items.AddRange(new object[] { "lite", "standard", "deep" });
        _wipeCombo.SelectedIndex = 1;

        _refreshBtn = new Button { Text = Strings.Get("Btn_Refresh"), Width = 110, Margin = new Padding(8, 6, 8, 2) };
        _refreshBtn.Click += async (_, _) => await RefreshDevicesAsync();
        _changeBtn = new Button { Text = Strings.Get("Btn_Change"), Width = 150, Margin = new Padding(8, 6, 8, 2) };
        _changeBtn.Click += async (_, _) => await ChangeAsync();
        _clearProxyBtn = new Button { Text = Strings.Get("Btn_ClearProxy"), Width = 130, Margin = new Padding(8, 6, 8, 2) };
        _clearProxyBtn.Click += async (_, _) => await ClearProxyAsync();
        _proxyBadge = new Label { Text = $"{Strings.Get("Lbl_ProxyStatus")}: —", AutoSize = true, Margin = new Padding(10, 10, 2, 2), ForeColor = Color.DarkGreen };
        _statusLabel = new Label { Text = Strings.Get("Msg_Ready"), AutoSize = true, Margin = new Padding(10, 10, 2, 2), ForeColor = Color.DarkSlateGray };

        panel.Controls.AddRange(new Control[] { sdkLabel, _sdkCombo, wipeLabel, _wipeCombo, _refreshBtn, _changeBtn, _clearProxyBtn, _proxyBadge, _statusLabel });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_grid, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }

    public async Task RefreshDevicesAsync()
    {
        if (_services == null) return;
        var serials = await _services.DeviceManager.ScanDevicesAsync();
        DeviceRows.Clear();
        DeviceRows.AddRange(serials);
        if (!IsDisposed && IsHandleCreated)
        {
            _grid.Rows.Clear();
            foreach (var s in serials)
                _grid.Rows.Add(s, "—", "device", "—");
        }
    }

    private string? SelectedSerial => _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Cells[0].Value?.ToString() : (DeviceRows.Count > 0 ? DeviceRows[0] : null);

    public async Task<OperationResult?> ChangeAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;

        var sdkText = _sdkCombo.SelectedItem?.ToString();
        if (!ProfileCoherenceGenerator.TryParseSdkSpoofMode(sdkText, out var mode))
            mode = SdkSpoofMode.StrictMatch;
        var wipe = new WipeSpec { Mode = _wipeCombo.SelectedItem?.ToString() ?? "standard" };

        _progressLog.Clear();
        _changeBtn.Enabled = false;
        try
        {
            ReportStep(serial, "generate_profile", Strings.Get("Step_GenerateProfile"), null);
            _generator ??= new ProfileCoherenceGenerator();
            var profile = _generator.Generate(new ProfileFilter { SdkSpoofMode = mode });
            LastGeneratedProfile = profile;
            var modelLabel = $"{profile.Build.Brand} {profile.Build.Model}";
            UpdateRow(serial, modelLabel, "changing", Strings.Get("Step_GenerateProfile"));

            var progress = new SynchronousProgress<ChangeStepProgress>(step =>
            {
                var localized = LocalizeStep(step.Step, step.Message);
                ReportStep(serial, step.Step, localized, modelLabel);
            });

            var result = await _services.Backend.ChangeAndVerifyAsync(
                serial,
                profile,
                wipe,
                ProxyAction.Keep,
                null,
                BootTimeout,
                progress,
                ct);

            LastChangeResult = result;
            ApplyOutcome(serial, modelLabel, result);
            return result;
        }
        catch (Exception ex)
        {
            var failed = OperationResult.Failed("CHANGE_FAILED", ex.Message);
            LastChangeResult = failed;
            ApplyOutcome(serial, LastGeneratedProfile != null ? $"{LastGeneratedProfile.Build.Brand} {LastGeneratedProfile.Build.Model}" : null, failed);
            return failed;
        }
        finally
        {
            _changeBtn.Enabled = true;
        }
    }

    public async Task<OperationResult?> ClearProxyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var result = await _services.Backend.ExecuteWriteAsync(serial, "clearproxy", (client, token) => client.ClearProxyAsync(token), ct);
        _proxyBadge.Text = result.Outcome switch
        {
            OperationOutcome.Verified or OperationOutcome.Accepted => $"{Strings.Get("Lbl_ProxyStatus")}: off ({Strings.Get(result.IsVerified ? "Outcome_Verified" : "Outcome_Accepted")})",
            OperationOutcome.Unverified => $"{Strings.Get("Lbl_ProxyStatus")}: {Strings.Get("Outcome_Unverified")}",
            _ => $"{Strings.Get("Lbl_ProxyStatus")}: {result.ErrorCode ?? result.Message}",
        };
        _proxyBadge.ForeColor = result.Outcome switch
        {
            OperationOutcome.Verified => Color.DarkGreen,
            OperationOutcome.Accepted or OperationOutcome.Unverified => Color.DarkOrange,
            _ => Color.Firebrick,
        };
        return result;
    }

    private void ReportStep(string serial, string step, string text, string? modelLabel)
    {
        lock (_progressLog) _progressLog.Add($"{step}: {text}");
        RunOnUi(() =>
        {
            _statusLabel.Text = text;
            UpdateRow(serial, modelLabel, "running", text);
        });
    }

    private void ApplyOutcome(string serial, string? modelLabel, OperationResult result)
    {
        var text = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Unverified => $"{Strings.Get("Outcome_Unverified")} ({result.ErrorCode ?? "NO_PROOF"})",
            OperationOutcome.Accepted => $"{Strings.Get("Outcome_Accepted")} ({Strings.Get("Outcome_Unverified")})",
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        lock (_progressLog) _progressLog.Add($"outcome:{result.OutcomeWireName}: {text}");
        RunOnUi(() =>
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = result.Outcome switch
            {
                OperationOutcome.Verified => Color.DarkGreen,
                OperationOutcome.Unverified or OperationOutcome.Accepted => Color.DarkOrange,
                _ => Color.Firebrick,
            };
            UpdateRow(serial, modelLabel, result.OutcomeWireName, text);
        });
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired)
        {
            Invoke(action);
            return;
        }
        action();
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SynchronousProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }

    private void UpdateRow(string serial, string? modelLabel, string status, string progress)
    {
        if (IsDisposed || !IsHandleCreated) return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (string.Equals(row.Cells[0].Value?.ToString(), serial, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(modelLabel)) row.Cells[1].Value = modelLabel;
                row.Cells[2].Value = status;
                row.Cells[3].Value = progress;
                break;
            }
        }
    }

    private static string LocalizeStep(string step, string fallback) => step switch
    {
        "connect" => Strings.Get("Step_Connect"),
        "apply_reboot" => Strings.Get("Step_ApplyReboot"),
        "verify_status" => Strings.Get("Step_VerifyStatus"),
        "verify_early_init" => Strings.Get("Step_VerifyEarlyInit"),
        "verify_identity" => Strings.Get("Step_VerifyIdentity"),
        "verified" => Strings.Get("Outcome_Verified"),
        _ => fallback,
    };
}
