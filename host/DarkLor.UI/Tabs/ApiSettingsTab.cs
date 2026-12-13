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

    private readonly TextBox _txtProfileServerUrl = new();
    private readonly TextBox _txtProfileServerToken = new();
    private readonly TextBox _txtKeyboxSource = new();
    private readonly CheckBox _chkAutoKeybox = new();
    private readonly CheckBox _chkAutoPif = new();
    private readonly Label _lblKeyboxStatus = new();
    private readonly TextBox _txtApkFolder = new();

    private readonly NumericUpDown _numPort = new();
    private readonly Button _btnStart = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnCopyBase = new();
    private readonly Label _lblApiStatus = new();
    private readonly DataGridView _endpointsGrid = new();
    private readonly TextBox _txtLog = new();

    public event Action<bool, int>? ApiStateChanged;
    public event Action<IReadOnlyList<DarkLor.Core.Catalog.DeviceCatalogEntry>>? CatalogSynced;

    public ApiSettingsTab(HostServices? services, UiPreferences? prefs = null)
    {
        _services = services;
        _prefs = prefs ?? UiPreferences.Load();

        Dock = DockStyle.Fill;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10, 8, 10, 8),
            BackColor = DarkLorTheme.BgApp,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 184f));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70f));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // SECTION 1: Admin Profile Server + Auto Keybox / PIF + Auto-Install APK Folder
        var autoBox = new GroupBox
        {
            Dock = DockStyle.Fill,
            Text = "Tự động khi Change (Profile & PIF Server, Keybox & Folder APK cài sẵn)",
            Padding = new Padding(10, 4, 10, 6),
        };
        DarkLorTheme.StyleGroupBox(autoBox);

        var autoTbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4, BackColor = DarkLorTheme.BgSurface };
        autoTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 175f));
        autoTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        autoTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130f));
        autoTbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126f));
        autoTbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        autoTbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        autoTbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        autoTbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));

        var lblSrv = DarkLorTheme.MakeMutedLabel("Profile Server URL:");
        lblSrv.Dock = DockStyle.Fill; lblSrv.TextAlign = ContentAlignment.MiddleRight; lblSrv.Padding = new Padding(0, 0, 8, 0);
        _txtProfileServerUrl.Dock = DockStyle.Fill;
        _txtProfileServerUrl.Margin = new Padding(2, 4, 6, 4);
        _txtProfileServerUrl.PlaceholderText = "http://127.0.0.1:8910 (DarkLor.ProfileServer — Catalog thật + PIF + Keybox)";
        _txtProfileServerUrl.Text = _prefs.ProfileServerUrl;
        DarkLorTheme.StyleTextBox(_txtProfileServerUrl);
        _txtProfileServerUrl.TextChanged += (_, _) => { _prefs.ProfileServerUrl = _txtProfileServerUrl.Text.Trim(); _prefs.Save(); };

        _txtProfileServerToken.Dock = DockStyle.Fill;
        _txtProfileServerToken.Margin = new Padding(2, 4, 4, 4);
        _txtProfileServerToken.PlaceholderText = "Bearer token...";
        _txtProfileServerToken.UseSystemPasswordChar = true;
        _txtProfileServerToken.Text = _prefs.ProfileServerToken;
        DarkLorTheme.StyleTextBox(_txtProfileServerToken);
        _txtProfileServerToken.TextChanged += (_, _) => { _prefs.ProfileServerToken = _txtProfileServerToken.Text.Trim(); _prefs.Save(); };

        var btnSyncSrv = new Button { Text = "Đồng bộ Server", Dock = DockStyle.Fill, Margin = new Padding(2, 3, 0, 3) };
        DarkLorTheme.StyleButton(btnSyncSrv, DarkLorTheme.AccentBlue, 120, 26);
        btnSyncSrv.Click += async (_, _) => await SyncProfileServerAsync();

        autoTbl.Controls.Add(lblSrv, 0, 0);
        autoTbl.Controls.Add(_txtProfileServerUrl, 1, 0);
        autoTbl.Controls.Add(_txtProfileServerToken, 2, 0);
        autoTbl.Controls.Add(btnSyncSrv, 3, 0);

        var lblKb = DarkLorTheme.MakeMutedLabel("Keybox URL / file .xml:");
        lblKb.Dock = DockStyle.Fill; lblKb.TextAlign = ContentAlignment.MiddleRight; lblKb.Padding = new Padding(0, 0, 8, 0);
        _txtKeyboxSource.Dock = DockStyle.Fill;
        _txtKeyboxSource.Margin = new Padding(2, 4, 6, 4);
        _txtKeyboxSource.PlaceholderText = "Để trống nếu lấy từ Profile Server, hoặc nhập URL / đường dẫn .xml local...";
        _txtKeyboxSource.Text = _prefs.KeyboxSource;
        DarkLorTheme.StyleTextBox(_txtKeyboxSource);
        _txtKeyboxSource.TextChanged += (_, _) => { _prefs.KeyboxSource = _txtKeyboxSource.Text.Trim(); _prefs.Save(); };

        var btnBrowseKb = new Button { Text = "Chọn file", Dock = DockStyle.Fill, Margin = new Padding(2, 3, 4, 3) };
        DarkLorTheme.StyleButton(btnBrowseKb, DarkLorTheme.BgElevated, 90, 26);
        btnBrowseKb.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Keybox XML (*.xml)|*.xml|All files (*.*)|*.*" };
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                _txtKeyboxSource.Text = dlg.FileName;
        };

        var btnTestKb = new Button { Text = "Kiểm tra CRL", Dock = DockStyle.Fill, Margin = new Padding(2, 3, 0, 3) };
        DarkLorTheme.StyleButton(btnTestKb, DarkLorTheme.AccentTeal, 120, 26);
        btnTestKb.Click += async (_, _) => await TestKeyboxSourceAsync();

        autoTbl.Controls.Add(lblKb, 0, 1);
        autoTbl.Controls.Add(_txtKeyboxSource, 1, 1);
        autoTbl.Controls.Add(btnBrowseKb, 2, 1);
        autoTbl.Controls.Add(btnTestKb, 3, 1);

        var lblApk = DarkLorTheme.MakeMutedLabel("Folder APK cài sau Change:");
        lblApk.Dock = DockStyle.Fill; lblApk.TextAlign = ContentAlignment.MiddleRight; lblApk.Padding = new Padding(0, 0, 8, 0);
        _txtApkFolder.Dock = DockStyle.Fill;
        _txtApkFolder.Margin = new Padding(2, 4, 6, 4);
        _txtApkFolder.PlaceholderText = "Tùy chọn: thư mục chứa .apk/.xapk tự động cài vào máy sau khi Change xong";
        _txtApkFolder.Text = _prefs.AutoInstallApkFolder;
        DarkLorTheme.StyleTextBox(_txtApkFolder);
        _txtApkFolder.TextChanged += (_, _) => { _prefs.AutoInstallApkFolder = _txtApkFolder.Text.Trim(); _prefs.Save(); };

        var btnBrowseApk = new Button { Text = "Thư mục", Dock = DockStyle.Fill, Margin = new Padding(2, 3, 4, 3) };
        DarkLorTheme.StyleButton(btnBrowseApk, DarkLorTheme.BgElevated, 90, 26);
        btnBrowseApk.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog();
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                _txtApkFolder.Text = dlg.SelectedPath;
        };

        var btnClearApk = new Button { Text = "Xóa đường dẫn", Dock = DockStyle.Fill, Margin = new Padding(2, 3, 0, 3) };
        DarkLorTheme.StyleButton(btnClearApk, DarkLorTheme.BgElevated, 120, 26);
        btnClearApk.Click += (_, _) => _txtApkFolder.Text = string.Empty;

        autoTbl.Controls.Add(lblApk, 0, 2);
        autoTbl.Controls.Add(_txtApkFolder, 1, 2);
        autoTbl.Controls.Add(btnBrowseApk, 2, 2);
        autoTbl.Controls.Add(btnClearApk, 3, 2);

        var optRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = DarkLorTheme.BgSurface, Padding = new Padding(12, 6, 0, 0) };
        _chkAutoKeybox.Text = "Tự động áp Keybox từ nguồn trên khi Change";
        _chkAutoKeybox.Checked = _prefs.AutoApplyKeyboxOnChange;
        DarkLorTheme.StyleCheckBox(_chkAutoKeybox);
        _chkAutoKeybox.Margin = new Padding(0, 0, 18, 0);
        _chkAutoKeybox.CheckedChanged += (_, _) => { _prefs.AutoApplyKeyboxOnChange = _chkAutoKeybox.Checked; _prefs.Save(); };

        _chkAutoPif.Text = "Tự động áp PIF khi Change";
        _chkAutoPif.Checked = _prefs.AutoApplyPifOnChange;
        DarkLorTheme.StyleCheckBox(_chkAutoPif);
        _chkAutoPif.Margin = new Padding(0, 0, 18, 0);
        _chkAutoPif.CheckedChanged += (_, _) => { _prefs.AutoApplyPifOnChange = _chkAutoPif.Checked; _prefs.Save(); };

        _lblKeyboxStatus.AutoSize = true;
        _lblKeyboxStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblKeyboxStatus.Margin = new Padding(8, 2, 0, 0);
        _lblKeyboxStatus.Text = string.IsNullOrWhiteSpace(_prefs.KeyboxSource) && string.IsNullOrWhiteSpace(_prefs.ProfileServerUrl)
            ? "Keybox/Server: chưa đặt nguồn"
            : "Keybox/Server: đã cấu hình";

        optRow.Controls.AddRange(new Control[] { _chkAutoKeybox, _chkAutoPif, _lblKeyboxStatus });
        autoTbl.Controls.Add(optRow, 0, 3);
        autoTbl.SetColumnSpan(optRow, 4);
        autoBox.Controls.Add(autoTbl);
        layout.Controls.Add(autoBox, 0, 0);

        // SECTION 2: Local HTTP API Control Bar
        var apiBox = new GroupBox
        {
            Dock = DockStyle.Fill,
            Text = "Local HTTP Automation API (Tương thích MiChanger + DarkLor)",
            Padding = new Padding(10, 4, 10, 4),
            Margin = new Padding(0, 6, 0, 6),
        };
        DarkLorTheme.StyleGroupBox(apiBox);

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(2, 4, 2, 2),
        };
        var lblPort = DarkLorTheme.MakeMutedLabel("Port:");
        lblPort.Margin = new Padding(0, 6, 6, 0);
        _numPort.Minimum = 1024; _numPort.Maximum = 65535;
        _numPort.Value = services?.Config.Api.Port is >= 1024 and <= 65535 ? services.Config.Api.Port : 8889;
        _numPort.Width = 76;
        _numPort.BackColor = DarkLorTheme.BgInput; _numPort.ForeColor = DarkLorTheme.TextPrimary;
        _numPort.Margin = new Padding(0, 3, 10, 0);

        _btnStart.Text = Strings.Get("Btn_StartApi");
        DarkLorTheme.StyleButton(_btnStart, DarkLorTheme.AccentGreen, 118, 28);
        _btnStart.Click += async (_, _) => await StartApiAsync();

        _btnStop.Text = Strings.Get("Btn_StopApi");
        DarkLorTheme.StyleButton(_btnStop, DarkLorTheme.AccentRed, 112, 28);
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

        bar.Controls.AddRange(new Control[] { lblPort, _numPort, _btnStart, _btnStop, _btnCopyBase, _lblApiStatus });
        apiBox.Controls.Add(bar);
        layout.Controls.Add(apiBox, 0, 1);

        // SECTION 3: Split Endpoints Reference (left) + Live Activity Log (right)
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DarkLorTheme.BgApp };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        var epBox = new GroupBox { Dock = DockStyle.Fill, Text = "Danh sách HTTP Endpoints", Padding = new Padding(6), Margin = new Padding(0, 0, 6, 0) };
        DarkLorTheme.StyleGroupBox(epBox);
        _endpointsGrid.Dock = DockStyle.Fill;
        _endpointsGrid.ReadOnly = true;
        DarkLorTheme.StyleGrid(_endpointsGrid);
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Endpoint", Width = 148, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Tham số chính", Width = 180, AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Chức năng", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });

        var endpoints = new (string Path, string Query, string Desc)[]
        {
            ("GET /listdevices", "—", "Liệt kê thiết bị USB online"),
            ("GET /getdeviceinfo", "deviceid", "Đọc darklord STATUS & hồ sơ hiện tại"),
            ("GET /changedevice", "deviceid, brand, model, os, country, sdk_mode, wipe", "Đổi danh tính 5 lớp + Reboot + Xác minh"),
            ("GET /changesiminfo", "deviceid, country, carrier", "Đổi SIM nóng không cần reboot"),
            ("GET /changelocation", "deviceid, lat, lon, tz", "Đổi GPS + Timezone nóng"),
            ("GET /setsocks", "deviceid, host, port, user, pass, type", "Bật Kernel TPROXY SOCKS5/HTTP"),
            ("GET /clearsocks", "deviceid", "Tắt Kernel TPROXY"),
            ("GET /wipeclean", "deviceid, mode, packages", "Wipe dữ liệu ứng dụng & quảng cáo"),
            ("GET /setbattery", "deviceid, pct, temp, hide_usb", "Giả lập pin & ẩn sạc USB"),
            ("GET /setkeybox", "deviceid, path", "Nạp Keybox XML mới"),
            ("GET /clearkeybox", "deviceid", "Xóa Keybox XML khỏi máy"),
            ("GET /inspectkeybox", "path", "Kiểm tra X.509 + Google CRL + RKP CBOR"),
            ("GET /setpif", "deviceid, path", "Nạp PIF JSON"),
            ("GET /selfaudit", "deviceid", "Chạy tự kiểm tra toàn vẹn 5 lớp"),
            ("GET /installapk", "deviceid, path", "Cài APK/XAPK từ máy tính"),
            ("GET /backup | /restore", "deviceid, name", "Sao lưu & khôi phục (fail-closed T1)"),
        };
        foreach (var ep in endpoints)
            _endpointsGrid.Rows.Add(ep.Path, ep.Query, ep.Desc);
        epBox.Controls.Add(_endpointsGrid);

        var logBox = new GroupBox { Dock = DockStyle.Fill, Text = "Nhật ký hoạt động (Live Activity Log)", Padding = new Padding(6), Margin = new Padding(6, 0, 0, 0) };
        DarkLorTheme.StyleGroupBox(logBox);
        _txtLog.Dock = DockStyle.Fill;
        _txtLog.Multiline = true;
        _txtLog.ReadOnly = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        DarkLorTheme.StyleTextBox(_txtLog);
        _txtLog.Font = DarkLorTheme.MonoFont;
        logBox.Controls.Add(_txtLog);

        bottom.Controls.Add(epBox, 0, 0);
        bottom.Controls.Add(logBox, 1, 0);
        layout.Controls.Add(bottom, 0, 2);

        Controls.Add(layout);
    }

    public void AppendLog(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        if (_txtLog.IsHandleCreated && _txtLog.InvokeRequired)
            _txtLog.BeginInvoke(() => _txtLog.AppendText($"[{stamp}] {line}{Environment.NewLine}"));
        else
            _txtLog.AppendText($"[{stamp}] {line}{Environment.NewLine}");
    }

    private async Task SyncProfileServerAsync()
    {
        if (string.IsNullOrWhiteSpace(_prefs.ProfileServerUrl))
        {
            _lblKeyboxStatus.Text = "Chưa nhập URL Profile Server.";
            _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentAmber;
            return;
        }
        _lblKeyboxStatus.Text = "Đang đồng bộ Catalog & PIF từ Profile Server...";
        _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentBlue;
        try
        {
            using var client = new DarkLor.Core.Server.ProfileServerClient(_prefs.ProfileServerUrl, _prefs.ProfileServerToken);
            var (profiles, res) = await client.FetchCatalogAsync();
            var (pifJson, pifFromServer) = await client.FetchLatestPifAsync();
            _lblKeyboxStatus.Text = $"{res.Message} | PIF {(pifFromServer ? "tươi" : "cache")} ({pifJson.Length}B)";
            _lblKeyboxStatus.ForeColor = res.FromServer ? DarkLorTheme.AccentGreen : DarkLorTheme.AccentAmber;
            AppendLog($"Profile Server Sync: {_lblKeyboxStatus.Text}");
            if (profiles.Count > 0)
                CatalogSynced?.Invoke(profiles);
        }
        catch (Exception ex)
        {
            _lblKeyboxStatus.Text = $"Lỗi đồng bộ Server: {ex.Message}";
            _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentRed;
            AppendLog(_lblKeyboxStatus.Text);
        }
    }

    private async Task TestKeyboxSourceAsync()
    {
        if (string.IsNullOrWhiteSpace(_txtKeyboxSource.Text))
        {
            _lblKeyboxStatus.Text = "Chưa nhập URL hoặc file Keybox.";
            _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentAmber;
            return;
        }
        _lblKeyboxStatus.Text = "Đang kiểm tra X.509 & Google CRL...";
        _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentBlue;
        try
        {
            var r = await IntegrityProvisioner.InspectSourceAsync(_txtKeyboxSource.Text);
            _lblKeyboxStatus.Text = r.Summary;
            _lblKeyboxStatus.ForeColor = r.Verdict == DarkLor.Core.Integrity.KeyboxVerdict.ValidHardware
                ? DarkLorTheme.AccentGreen
                : DarkLorTheme.AccentRed;
            AppendLog($"Keybox Check: {_lblKeyboxStatus.Text}");
        }
        catch (Exception ex)
        {
            _lblKeyboxStatus.Text = $"Lỗi kiểm tra: {ex.Message}";
            _lblKeyboxStatus.ForeColor = DarkLorTheme.AccentRed;
        }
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
