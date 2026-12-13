using DarkLor.Api;
using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

/// <summary>
/// Local Kestrel HTTP API control + MiChanger-compatible & DarkLor extension endpoint directory
/// + Host environment diagnostics.
/// </summary>
public class ApiSettingsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly Label _status;
    private readonly NumericUpDown _portNum;
    private readonly TextBox _baseUrlBox;
    private readonly DataGridView _endpointsGrid;
    private DarkLorApiServer? _server;

    public event Action<bool, int>? ApiStateChanged;

    public ApiSettingsTab() : this(null, null) { }

    public ApiSettingsTab(HostServices? services, string? configPath = null)
    {
        _services = services;
        DarkLorTheme.StyleControl(this);

        // Top: API Server control bar
        var apiGrp = DarkLorTheme.CreateGroup("Local HTTP API Server (tương thích MiChanger Pro + DarkLor Extensions)");
        apiGrp.Dock = DockStyle.Top;
        apiGrp.Height = 112;

        var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, BackColor = Color.Transparent };
        _portNum = DarkLorTheme.CreateNumeric(1024, 65535, services?.Config.Api.Port is > 1024 and <= 65535 ? services.Config.Api.Port : 8899, 86);
        var startBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_StartApi"), DarkLorTheme.Success, width: 120, height: 30);
        startBtn.Click += async (_, _) => await StartApiAsync();
        var stopBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_StopApi"), DarkLorTheme.Danger, width: 120, height: 30);
        stopBtn.Click += async (_, _) => await StopApiAsync();
        _status = DarkLorTheme.CreateLabel(Strings.Get("Lbl_ApiStatus"), bold: true);
        _status.ForeColor = Color.FromArgb(251, 191, 36);
        _status.Margin = new Padding(12, 8, 6, 0);
        row1.Controls.AddRange(new Control[] { DarkLorTheme.CreateLabel("Port:"), _portNum, startBtn, stopBtn, _status });

        var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, BackColor = Color.Transparent };
        _baseUrlBox = DarkLorTheme.CreateTextBox($"http://127.0.0.1:{(int)_portNum.Value}", 300, readOnly: true, mono: true);
        _baseUrlBox.Text = $"http://127.0.0.1:{(int)_portNum.Value}";
        var copyUrlBtn = DarkLorTheme.CreateButton("Copy Base URL", height: 28);
        copyUrlBtn.Click += (_, _) => { try { Clipboard.SetText(_baseUrlBox.Text); } catch { } };
        var copySelectedBtn = DarkLorTheme.CreateButton("Copy Endpoint đang chọn", height: 28);
        copySelectedBtn.Click += (_, _) => CopySelectedEndpoint();
        row2.Controls.AddRange(new Control[] { DarkLorTheme.CreateLabel("Base URL:"), _baseUrlBox, copyUrlBtn, copySelectedBtn });

        apiGrp.Controls.Add(row2);
        apiGrp.Controls.Add(row1);

        // Middle: Interactive Endpoint Reference Table
        var docGrp = DarkLorTheme.CreateGroup("Danh mục API Endpoints (nhấp đúp dòng để copy URL mẫu)");
        docGrp.Dock = DockStyle.Fill;
        _endpointsGrid = new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false, ReadOnly = true };
        DarkLorTheme.StyleGrid(_endpointsGrid);
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Endpoint", Name = "Path", FillWeight = 34 });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Mô tả", Name = "Desc", FillWeight = 32 });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "URL mẫu", Name = "Example", FillWeight = 34 });
        _endpointsGrid.CellDoubleClick += (_, _) => CopySelectedEndpoint();
        PopulateEndpoints();
        docGrp.Controls.Add(_endpointsGrid);

        // Bottom: Environment Diagnostics
        var envGrp = DarkLorTheme.CreateGroup("Cấu hình & Môi trường Host");
        envGrp.Dock = DockStyle.Bottom;
        envGrp.Height = 118;
        var envBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            BackColor = DarkLorTheme.BgInput,
            ForeColor = DarkLorTheme.TextMuted,
            BorderStyle = BorderStyle.None,
            Font = DarkLorTheme.FontMono,
            Text = string.Join(Environment.NewLine, new[]
            {
                $"Config File : {configPath ?? "(auto-discovered / env)"}",
                $"Auth Secret : {(services != null ? "CONFIGURED (HMAC-SHA256)" : "MISSING — copy host/appsettings.local.json or set DARKLOR_AUTH_SECRET")}",
                $"ADB Binary  : {DarkLorTheme.ResolveAssetPath("adb.exe") ?? "PATH (adb.exe)"}",
                $"Scrcpy      : {DarkLorTheme.ResolveAssetPath("scrcpy.exe") ?? "(not found in Assets/)"}",
                $"Backup Root : {services?.BackupManager.RootDir ?? "(unavailable)"}",
            }),
        };
        envGrp.Controls.Add(envBox);

        Controls.Add(docGrp);
        Controls.Add(envGrp);
        Controls.Add(apiGrp);
    }

    private void PopulateEndpoints()
    {
        var b = _baseUrlBox.Text;
        (string Path, string Desc, string Query)[] rows =
        [
            ("/test", "Kiểm tra API sống", ""),
            ("/status", "Đọc STATUS daemon (profile, model, proxy, keybox, pif)", "?serial=SERIAL&raw=true"),
            ("/change", "Đổi danh tính + wipe + proxy tùy chọn + reboot & xác minh", "?serial=SERIAL&filter_brand=Xiaomi&filter_country=us&sdk_mode=strict_match&wipe_mode=standard"),
            ("/changesimonly", "Đổi SIM/nhà mạng nóng (không reboot)", "?serial=SERIAL&filter_country=vn&filter_carrier=Viettel-04"),
            ("/changelocationonly", "Đổi tọa độ GPS nóng (không reboot)", "?serial=SERIAL&lat=37.7749&long=-122.4194"),
            ("/setsocks", "Bật Kernel TPROXY SOCKS5 (zero-VPN)", "?serial=SERIAL&socks=host:port:user:pass"),
            ("/clearsocks", "Tắt Proxy / SOCKS5", "?serial=SERIAL"),
            ("/setbattery", "Giả lập % pin, nhiệt độ & ẩn sạc USB", "?serial=SERIAL&level=72&temp=300&hide_usb=1"),
            ("/wipe", "Wipe dữ liệu ứng dụng theo chế độ", "?serial=SERIAL&mode=standard"),
            ("/setpif", "Nạp pif.json lên máy", "?serial=SERIAL&json={...}"),
            ("/setkeybox", "Nạp keybox.xml lên máy", "?serial=SERIAL&file=C:\\path\\keybox.xml"),
            ("/clearkeybox", "Xóa keybox.xml (về Basic Integrity keyboxless)", "?serial=SERIAL"),
            ("/inspectkeybox", "Kiểm định keybox.xml (X.509 + Google CRL + RKP CBOR)", "?file=C:\\path\\keybox.xml"),
            ("/audit", "Chạy tự kiểm tra 5 lớp (DarkLorAudit)", "?serial=SERIAL"),
            ("/getcarrier", "Danh sách nhà mạng theo quốc gia", "?country=vn"),
            ("/installapp", "Cài APK/XAPK lên thiết bị", "?serial=SERIAL&file=C:\\path\\app.apk"),
        ];
        _endpointsGrid.Rows.Clear();
        foreach (var r in rows)
            _endpointsGrid.Rows.Add(r.Path, r.Desc, $"{b}{r.Path}{r.Query}");
    }

    private void CopySelectedEndpoint()
    {
        if (_endpointsGrid.SelectedRows.Count == 0) return;
        var url = _endpointsGrid.SelectedRows[0].Cells[2].Value?.ToString();
        if (!string.IsNullOrEmpty(url)) try { Clipboard.SetText(url); } catch { }
    }

    public async Task StartApiAsync()
    {
        if (_services == null || _server != null) return;
        var requestedPort = _services.Config.Api.Port > 0 ? (int)_portNum.Value : 0;
        _server = new DarkLorApiServer(requestedPort, _services.Backend, backupManager: _services.BackupManager);
        await _server.StartAsync();
        _services.ApiRunning = true;
        _services.ApiPort = _server.BaseAddress.Port;
        _baseUrlBox.Text = $"http://127.0.0.1:{_services.ApiPort}";
        _status.Text = $"{Strings.Get("Lbl_ApiRunning")} (:{_services.ApiPort})";
        _status.ForeColor = Color.FromArgb(74, 222, 128);
        PopulateEndpoints();
        ApiStateChanged?.Invoke(true, _services.ApiPort);
    }

    public async Task StopApiAsync()
    {
        if (_server != null)
        {
            await _server.DisposeAsync();
            _server = null;
        }
        if (_services != null) _services.ApiRunning = false;
        _status.Text = Strings.Get("Lbl_ApiStatus");
        _status.ForeColor = Color.FromArgb(251, 191, 36);
        ApiStateChanged?.Invoke(false, 0);
    }
}
