using System.Drawing;
using System.Windows.Forms;
using DarkLor.Api;
using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public sealed class ApiSettingsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly UiPreferences _prefs;
    private DarkLorApiServer? _server;

    private readonly GroupBox _grpAutoApk = new();
    private readonly Label _lblApk = new();
    private readonly TextBox _txtApkFolder = new();
    private readonly Button _btnBrowseApk = new();
    private readonly Button _btnClearApk = new();

    private readonly GroupBox _grpApi = new();
    private readonly Label _lblPort = new();
    private readonly NumericUpDown _numPort = new();
    private readonly Button _btnStart = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnCopyBase = new();
    private readonly Label _lblApiStatus = new();

    private readonly GroupBox _grpEndpoints = new();
    private readonly DataGridView _endpointsGrid = new();
    private readonly GroupBox _grpLog = new();
    private readonly TextBox _txtLog = new();

    public event Action<bool, int>? ApiStateChanged;
    public event Action<IReadOnlyList<DarkLor.Core.Catalog.DeviceCatalogEntry>>? CatalogSynced
    {
        add { }
        remove { }
    }

    public ApiSettingsTab(HostServices? services, UiPreferences? prefs = null)
    {
        _services = services;
        _prefs = prefs ?? UiPreferences.Load();

        Dock = DockStyle.Fill;
        AutoScroll = true;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(820, 400),
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = DarkLorTheme.BgApp,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 72f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // SECTION 1: Auto-Install APK Folder after Change (Keybox/PIF provisioning is server-managed automatically)
        _grpAutoApk.Dock = DockStyle.Fill;
        _grpAutoApk.Padding = new Padding(10, 4, 10, 6);
        DarkLorTheme.StyleGroupBox(_grpAutoApk);

        var apkTbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = DarkLorTheme.BgSurface };
        apkTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 168f));
        apkTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        apkTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 106f));
        apkTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118f));
        apkTbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _lblApk.AutoSize = false;
        _lblApk.Dock = DockStyle.Fill;
        _lblApk.ForeColor = DarkLorTheme.TextMuted;
        _lblApk.TextAlign = ContentAlignment.MiddleRight;
        _lblApk.Padding = new Padding(0, 0, 8, 0);

        _txtApkFolder.Dock = DockStyle.Fill;
        _txtApkFolder.Margin = new Padding(2, 6, 6, 4);
        _txtApkFolder.Text = _prefs.AutoInstallApkFolder;
        DarkLorTheme.StyleTextBox(_txtApkFolder);
        _txtApkFolder.TextChanged += (_, _) => { _prefs.AutoInstallApkFolder = _txtApkFolder.Text.Trim(); _prefs.Save(); };

        _btnBrowseApk.Dock = DockStyle.Fill;
        _btnBrowseApk.Margin = new Padding(2, 4, 4, 4);
        DarkLorTheme.StyleButton(_btnBrowseApk, DarkLorTheme.BgElevated, 98, 28);
        _btnBrowseApk.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog();
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                _txtApkFolder.Text = dlg.SelectedPath;
        };

        _btnClearApk.Dock = DockStyle.Fill;
        _btnClearApk.Margin = new Padding(2, 4, 0, 4);
        DarkLorTheme.StyleButton(_btnClearApk, DarkLorTheme.BgElevated, 110, 28);
        _btnClearApk.Click += (_, _) => _txtApkFolder.Text = string.Empty;

        apkTbl.Controls.Add(_lblApk, 0, 0);
        apkTbl.Controls.Add(_txtApkFolder, 1, 0);
        apkTbl.Controls.Add(_btnBrowseApk, 2, 0);
        apkTbl.Controls.Add(_btnClearApk, 3, 0);
        _grpAutoApk.Controls.Add(apkTbl);
        layout.Controls.Add(_grpAutoApk, 0, 0);

        // SECTION 2: Local HTTP Automation API Control Bar
        _grpApi.Dock = DockStyle.Fill;
        _grpApi.Padding = new Padding(10, 4, 10, 4);
        _grpApi.Margin = new Padding(0, 6, 0, 6);
        DarkLorTheme.StyleGroupBox(_grpApi);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(2, 4, 2, 2),
        };
        _lblPort.Text = "Port:";
        _lblPort.AutoSize = true;
        _lblPort.ForeColor = DarkLorTheme.TextMuted;
        _lblPort.Margin = new Padding(0, 6, 6, 0);

        _numPort.Minimum = 1024;
        _numPort.Maximum = 65535;
        _numPort.Value = services?.Config.Api.Port is >= 1024 and <= 65535 ? services.Config.Api.Port : 8889;
        _numPort.Width = 76;
        _numPort.BackColor = DarkLorTheme.BgInput;
        _numPort.ForeColor = DarkLorTheme.TextPrimary;
        _numPort.Margin = new Padding(0, 3, 10, 0);

        DarkLorTheme.StyleButton(_btnStart, DarkLorTheme.AccentBlue, 112, 28);
        _btnStart.Click += async (_, _) => await StartApiAsync();

        DarkLorTheme.StyleButton(_btnStop, DarkLorTheme.BgElevated, 104, 28);
        _btnStop.Click += async (_, _) => await StopApiAsync();

        _btnCopyBase.Text = "Copy Base URL";
        DarkLorTheme.StyleButton(_btnCopyBase, DarkLorTheme.BgElevated, 118, 28);
        _btnCopyBase.Click += (_, _) =>
        {
            var port = _services?.ApiRunning == true ? _services.ApiPort : (int)_numPort.Value;
            Clipboard.SetText($"http://127.0.0.1:{port}");
        };

        _lblApiStatus.Text = "API: OFF";
        _lblApiStatus.AutoSize = true;
        _lblApiStatus.ForeColor = DarkLorTheme.AccentAmber;
        _lblApiStatus.Font = DarkLorTheme.BoldFont;
        _lblApiStatus.Margin = new Padding(14, 6, 0, 0);

        bar.Controls.AddRange(new Control[] { _lblPort, _numPort, _btnStart, _btnStop, _btnCopyBase, _lblApiStatus });
        _grpApi.Controls.Add(bar);
        layout.Controls.Add(_grpApi, 0, 1);

        // SECTION 3: Split Endpoints Reference (left) + Live Activity Log (right)
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DarkLorTheme.BgApp };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        _grpEndpoints.Dock = DockStyle.Fill;
        _grpEndpoints.Padding = new Padding(6);
        _grpEndpoints.Margin = new Padding(0, 0, 6, 0);
        DarkLorTheme.StyleGroupBox(_grpEndpoints);
        _endpointsGrid.Dock = DockStyle.Fill;
        _endpointsGrid.ReadOnly = true;
        DarkLorTheme.StyleGrid(_endpointsGrid);
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Endpoint", Width = 148, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Params", Width = 180, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Description", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
        _grpEndpoints.Controls.Add(_endpointsGrid);

        _grpLog.Dock = DockStyle.Fill;
        _grpLog.Padding = new Padding(6);
        _grpLog.Margin = new Padding(6, 0, 0, 0);
        DarkLorTheme.StyleGroupBox(_grpLog);
        _txtLog.Dock = DockStyle.Fill;
        _txtLog.Multiline = true;
        _txtLog.ReadOnly = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        DarkLorTheme.StyleTextBox(_txtLog);
        _txtLog.Font = DarkLorTheme.MonoFont;
        _grpLog.Controls.Add(_txtLog);

        bottom.Controls.Add(_grpEndpoints, 0, 0);
        bottom.Controls.Add(_grpLog, 1, 0);
        layout.Controls.Add(bottom, 0, 2);

        Controls.Add(layout);
        ApplyLocalization();
    }

    public void ApplyLocalization()
    {
        var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        _grpAutoApk.Text = isVi
            ? "Tự động cài đặt APK sau khi Change"
            : "Auto-Install APKs After Change";
        _lblApk.Text = isVi ? "Folder APK cài sau Change:" : "Auto-install APK folder:";
        _txtApkFolder.PlaceholderText = isVi
            ? "Tùy chọn: thư mục chứa .apk/.xapk tự động cài vào máy sau khi Change xong"
            : "Optional: folder of .apk/.xapk files to auto-install after Change";
        _btnBrowseApk.Text = isVi ? "Thư mục" : "Browse";
        _btnClearApk.Text = isVi ? "Xóa đường dẫn" : "Clear Path";

        _grpApi.Text = isVi
            ? "Local HTTP Automation API (Tương thích MiChanger + DarkLor)"
            : "Local HTTP Automation API (MiChanger + DarkLor Compatible)";
        _btnStart.Text = isVi ? "Bật API" : "Start API";
        _btnStop.Text = isVi ? "Tắt API" : "Stop API";
        _btnCopyBase.Text = "Copy Base URL";

        _grpEndpoints.Text = isVi ? "Danh sách HTTP Endpoints" : "HTTP Endpoints";
        _grpLog.Text = isVi ? "Nhật ký hoạt động" : "Live Activity Log";
        if (_endpointsGrid.Columns.Count >= 3)
        {
            _endpointsGrid.Columns[0].HeaderText = "Endpoint";
            _endpointsGrid.Columns[1].HeaderText = isVi ? "Tham số chính" : "Key Parameters";
            _endpointsGrid.Columns[2].HeaderText = isVi ? "Chức năng" : "Description";
        }
        PopulateEndpoints(isVi);
    }

    private void PopulateEndpoints(bool isVi)
    {
        _endpointsGrid.Rows.Clear();
        var endpoints = new (string Path, string Query, string Vi, string En)[]
        {
            ("GET /listdevices", "—", "Liệt kê thiết bị kết nối", "List connected devices"),
            ("GET /getdeviceinfo", "deviceid", "Đọc STATUS & hồ sơ hiện tại", "Read STATUS & active profile"),
            ("GET /changedevice", "deviceid, brand, model, os, country, sdk_mode, wipe", "Đổi danh tính 5 lớp + Reboot + Xác minh", "5-layer identity change + reboot + verify"),
            ("GET /changesiminfo", "deviceid, country, carrier", "Đổi SIM nóng không cần reboot", "Hot-update SIM without reboot"),
            ("GET /changelocation", "deviceid, lat, lon, tz", "Đổi GPS + Timezone nóng", "Hot-update GPS + Timezone"),
            ("GET /setsocks", "deviceid, host, port, user, pass, type", "Bật Kernel TPROXY SOCKS5/HTTP", "Enable Kernel TPROXY SOCKS5/HTTP"),
            ("GET /clearsocks", "deviceid", "Tắt Kernel TPROXY", "Disable Kernel TPROXY"),
            ("GET /wipeclean", "deviceid, mode, packages", "Wipe dữ liệu ứng dụng & quảng cáo", "Wipe app data & ad identifiers"),
            ("GET /setbattery", "deviceid, pct, temp, hide_usb", "Giả lập pin & ẩn sạc USB", "Simulate battery & hide USB charging"),
            ("GET /selfaudit", "deviceid", "Chạy tự kiểm tra toàn vẹn 5 lớp", "Run 5-layer self-audit"),
            ("GET /installapk", "deviceid, path", "Cài APK/XAPK từ máy tính", "Install APK/XAPK from host"),
            ("GET /backup | /restore", "deviceid, name", "Sao lưu & khôi phục thiết bị + app", "Backup & restore device + apps"),
        };
        foreach (var ep in endpoints)
            _endpointsGrid.Rows.Add(ep.Path, ep.Query, isVi ? ep.Vi : ep.En);
    }

    public void AppendLog(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        if (_txtLog.IsHandleCreated && _txtLog.InvokeRequired)
            _txtLog.BeginInvoke(() => _txtLog.AppendText($"[{stamp}] {line}{Environment.NewLine}"));
        else
            _txtLog.AppendText($"[{stamp}] {line}{Environment.NewLine}");
    }

    public async Task StartApiAsync()
    {
        if (_services == null || _server != null) return;
        var requestedPort = _services.Config.Api.Port > 0 ? (int)_numPort.Value : 0;
        _server = new DarkLorApiServer(requestedPort, _services.Backend, backupManager: _services.BackupManager);
        await _server.StartAsync();
        _services.ApiRunning = true;
        _services.ApiPort = _server.BaseAddress.Port;
        _lblApiStatus.Text = $"API: ON — http://127.0.0.1:{_services.ApiPort}";
        _lblApiStatus.ForeColor = DarkLorTheme.AccentGreen;
        ApiStateChanged?.Invoke(true, _services.ApiPort);
        AppendLog($"HTTP API đã bật tại http://127.0.0.1:{_services.ApiPort}");
    }

    public async Task StopApiAsync()
    {
        if (_server != null)
        {
            await _server.DisposeAsync();
            _server = null;
        }
        if (_services != null)
        {
            _services.ApiRunning = false;
            _services.ApiPort = 0;
        }
        _lblApiStatus.Text = "API: OFF";
        _lblApiStatus.ForeColor = DarkLorTheme.AccentAmber;
        ApiStateChanged?.Invoke(false, 0);
        AppendLog("HTTP API đã tắt.");
    }
}
