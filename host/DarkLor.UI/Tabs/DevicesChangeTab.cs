using DarkLor.Core;
using DarkLor.Core.Models;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// Devices table + identity-change controls: SDK spoof mode, wipe mode, proxy guard, CLEAR_PROXY.
public class DevicesChangeTab : UserControl
{
    private readonly HostServices? _services;
    private readonly DataGridView _grid;
    private readonly Label _proxyBadge;
    private readonly ComboBox _sdkCombo;
    private readonly ComboBox _wipeCombo;
    private readonly Button _changeBtn;
    private readonly Button _clearProxyBtn;
    private readonly Button _refreshBtn;

    public List<string> DeviceRows { get; } = new();

    public DevicesChangeTab() : this(null) { }

    public DevicesChangeTab(HostServices? services)
    {
        _services = services;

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
        foreach (var mode in Enum.GetNames<SdkSpoofMode>()) _sdkCombo.Items.Add(mode);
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

        panel.Controls.AddRange(new Control[] { sdkLabel, _sdkCombo, wipeLabel, _wipeCombo, _refreshBtn, _changeBtn, _clearProxyBtn, _proxyBadge });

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

    private async Task ChangeAsync()
    {
        if (_services == null) return;
        var serial = SelectedSerial;
        if (serial == null) return;
        var mode = Enum.Parse<SdkSpoofMode>(_sdkCombo.SelectedItem!.ToString()!);
        var wipe = new WipeSpec { Mode = _wipeCombo.SelectedItem!.ToString()! };
        var profile = DarkLor.Core.Models.ProfileV1.CreateSample();
        _changeBtn.Enabled = false;
        try
        {
            await _services.Backend.WriteAsync(serial, "change", async (client, ct) =>
                await client.ApplyAndRebootAsync(profile, wipe, ProxyAction.Keep, null, TimeSpan.FromMinutes(3), ct), CancellationToken.None);
        }
        finally { _changeBtn.Enabled = true; }
    }

    private async Task ClearProxyAsync()
    {
        if (_services == null) return;
        var serial = SelectedSerial;
        if (serial == null) return;
        var result = await _services.Backend.WriteAsync(serial, "clearproxy", (client, ct) => client.ClearProxyAsync(ct), CancellationToken.None);
        _proxyBadge.Text = result.Accepted ? $"{Strings.Get("Lbl_ProxyStatus")}: off" : $"{Strings.Get("Lbl_ProxyStatus")}: {result.ErrorCode}";
    }
}
