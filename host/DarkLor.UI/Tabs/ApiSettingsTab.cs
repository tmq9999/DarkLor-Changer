using System.Drawing;
using System.Windows.Forms;
using DarkLor.Api;
using DarkLor.Core;
using DarkLor.Core.Server;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public sealed class ApiSettingsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly UiPreferences _prefs;
    private DarkLorApiServer? _server;
    private bool _startingApi;
    private Task? _stopTask;

    private readonly GroupBox _grpHost = new SectionBox();
    private readonly Label _lblHostUrl = new();
    private readonly TextBox _txtHostUrl = new();
    private readonly Label _lblHostToken = new();
    private readonly TextBox _txtHostToken = new();
    private readonly Button _btnCheckHost = new();
    private readonly Label _lblHostStatus = new();

    private readonly GroupBox _grpAutoApk = new SectionBox();
    private readonly TextBox _txtApkFolder = new();
    private readonly Button _btnBrowseApk = new();
    private readonly Button _btnClearApk = new();

    private readonly GroupBox _grpApi = new SectionBox();
    private readonly Label _lblPort = new();
    private readonly NumericUpDown _numPort = new();
    private readonly Button _btnStart = new();
    private readonly Button _btnStop = new();
    private readonly Button _btnCopyBase = new();
    private readonly Label _lblApiStatus = new();

    private readonly GroupBox _grpEndpoints = new SectionBox();
    private readonly DataGridView _endpointsGrid = new();
    private readonly GroupBox _grpLog = new SectionBox();
    private readonly Label _emptyLog = new();
    private readonly TextBox _txtLog = new();
    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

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

        AutoScrollMinSize = new Size(840, 412);
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            MinimumSize = AutoScrollMinSize,
            ColumnCount = 2, RowCount = 3,
            BackColor = DarkLorTheme.BgApp,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 138));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _grpHost.Dock = DockStyle.Fill;
        _grpHost.Margin = new Padding(0, 0, 0, 10);
        _grpApi.Dock = DockStyle.Fill;
        _grpApi.Margin = new Padding(0, 0, 6, 12);
        _grpAutoApk.Dock = DockStyle.Fill;
        _grpAutoApk.Margin = new Padding(6, 0, 0, 12);
        _grpEndpoints.Dock = DockStyle.Fill;
        _grpEndpoints.Margin = new Padding(0, 0, 6, 0);
        _grpLog.Dock = DockStyle.Fill;
        _grpLog.Margin = new Padding(6, 0, 0, 0);
        layout.Controls.Add(_grpHost, 0, 0);
        layout.SetColumnSpan(_grpHost, 2);
        layout.Controls.Add(_grpApi, 0, 1);
        layout.Controls.Add(_grpAutoApk, 1, 1);
        layout.Controls.Add(_grpEndpoints, 0, 2);
        layout.Controls.Add(_grpLog, 1, 2);

        var (initHostUrl, initHostToken) = IntegrityProvisioner.ResolveProfileServer(_services, _prefs);
        var hostRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1,
            Font = DarkLorTheme.UiFont,
        };
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hostRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        hostRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblHostUrl.Anchor = AnchorStyles.Left;
        _lblHostUrl.AutoSize = true;
        _lblHostUrl.ForeColor = DarkLorTheme.TextMuted;
        _lblHostUrl.Margin = new Padding(0, 0, 8, 0);
        _txtHostUrl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtHostUrl.Margin = Padding.Empty;
        _txtHostUrl.Text = initHostUrl;
        DarkLorTheme.StyleTextBox(_txtHostUrl);
        _txtHostUrl.TextChanged += (_, _) => { _prefs.ProfileServerUrl = _txtHostUrl.Text.Trim(); _prefs.Save(); };

        _lblHostToken.Anchor = AnchorStyles.Left;
        _lblHostToken.AutoSize = true;
        _lblHostToken.ForeColor = DarkLorTheme.TextMuted;
        _lblHostToken.Margin = new Padding(12, 0, 8, 0);
        _txtHostToken.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtHostToken.Margin = Padding.Empty;
        _txtHostToken.UseSystemPasswordChar = true;
        _txtHostToken.Text = initHostToken;
        DarkLorTheme.StyleTextBox(_txtHostToken);
        _txtHostToken.TextChanged += (_, _) => { _prefs.ProfileServerToken = _txtHostToken.Text.Trim(); _prefs.Save(); };

        DarkLorTheme.StyleButton(_btnCheckHost, DarkLorTheme.AccentBlue, 124, 32);
        _btnCheckHost.Anchor = AnchorStyles.Left;
        _btnCheckHost.Margin = new Padding(10, 0, 8, 0);
        _btnCheckHost.Click += async (_, _) => await CheckHostKeyboxStatusAsync();

        _lblHostStatus.Dock = DockStyle.Fill;
        _lblHostStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblHostStatus.AutoEllipsis = true;
        _lblHostStatus.ForeColor = DarkLorTheme.TextMuted;

        hostRow.Controls.Add(_lblHostUrl, 0, 0);
        hostRow.Controls.Add(new InputFrame(_txtHostUrl), 1, 0);
        hostRow.Controls.Add(_lblHostToken, 2, 0);
        hostRow.Controls.Add(new InputFrame(_txtHostToken), 3, 0);
        hostRow.Controls.Add(_btnCheckHost, 4, 0);
        hostRow.Controls.Add(_lblHostStatus, 5, 0);
        _grpHost.Controls.Add(hostRow);

        var connection = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
            Font = DarkLorTheme.UiFont,
        };
        connection.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        connection.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
        connection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        connection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _lblPort.Anchor = AnchorStyles.Left;
        _lblPort.AutoSize = true;
        _lblPort.ForeColor = DarkLorTheme.TextMuted;
        _lblPort.Margin = new Padding(0, 0, 10, 0);

        _numPort.Minimum = 1024;
        _numPort.Maximum = 65535;
        _numPort.Value = services?.Config.Api.Port is >= 1024 and <= 65535 ? services.Config.Api.Port : 8889;
        _numPort.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _numPort.Margin = Padding.Empty;
        _numPort.BackColor = DarkLorTheme.BgInput;
        _numPort.ForeColor = DarkLorTheme.TextPrimary;
        _numPort.BorderStyle = BorderStyle.FixedSingle;

        _lblApiStatus.Dock = DockStyle.Fill;
        _lblApiStatus.TextAlign = ContentAlignment.MiddleRight;
        _lblApiStatus.AutoEllipsis = true;
        _lblApiStatus.Margin = new Padding(10, 0, 0, 0);
        connection.Controls.Add(_lblPort, 0, 0);
        connection.Controls.Add(_numPort, 1, 0);
        connection.Controls.Add(_lblApiStatus, 2, 0);
        _grpApi.Controls.Add(connection);

        DarkLorTheme.StyleButton(_btnStart, DarkLorTheme.AccentBlue, 110, 34);
        _btnStart.Click += async (_, _) => await StartApiAsync();
        DarkLorTheme.StyleButton(_btnStop, DarkLorTheme.BgSurface, 104, 34);
        _btnStop.Click += async (_, _) => await StopApiAsync();
        DarkLorTheme.StyleButton(_btnCopyBase, DarkLorTheme.BgSurface, 140, 34);
        _btnCopyBase.Click += (_, _) =>
        {
            var port = _services?.ApiRunning == true ? _services.ApiPort : (int)_numPort.Value;
            Clipboard.SetText($"http://127.0.0.1:{port}");
        };
        _grpApi.Controls.Add(CreateActions(_btnStart, _btnStop, _btnCopyBase));

        var folder = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1 };
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folder.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _txtApkFolder.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtApkFolder.Margin = Padding.Empty;
        _txtApkFolder.Text = _prefs.AutoInstallApkFolder;
        DarkLorTheme.StyleTextBox(_txtApkFolder);
        _txtApkFolder.TextChanged += (_, _) => { _prefs.AutoInstallApkFolder = _txtApkFolder.Text.Trim(); _prefs.Save(); };
        folder.Controls.Add(new InputFrame(_txtApkFolder), 0, 0);
        _grpAutoApk.Controls.Add(folder);

        DarkLorTheme.StyleButton(_btnBrowseApk, DarkLorTheme.BgSurface, 134, 34);
        _btnBrowseApk.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog();
            if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                _txtApkFolder.Text = dlg.SelectedPath;
        };
        DarkLorTheme.StyleButton(_btnClearApk, DarkLorTheme.BgSurface, 106, 34);
        _btnClearApk.Click += (_, _) => _txtApkFolder.Text = string.Empty;
        _grpAutoApk.Controls.Add(CreateActions(_btnBrowseApk, _btnClearApk));

        _endpointsGrid.Dock = DockStyle.Fill;
        _endpointsGrid.ReadOnly = true;
        DarkLorTheme.StyleGrid(_endpointsGrid);
        _endpointsGrid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCellsExceptHeaders;
        _endpointsGrid.RowTemplate.MinimumHeight = 34;
        _endpointsGrid.DefaultCellStyle.Padding = new Padding(6, 5, 6, 5);
        _endpointsGrid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 29, MinimumWidth = 172 });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 30, MinimumWidth = 120 });
        _endpointsGrid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 41, MinimumWidth = 148 });
        _endpointsGrid.Columns[0].DefaultCellStyle.Font = DarkLorTheme.MonoFont;
        _grpEndpoints.Controls.Add(_endpointsGrid);

        _txtLog.Dock = DockStyle.Fill;
        _txtLog.Multiline = true;
        _txtLog.ReadOnly = true;
        _txtLog.ScrollBars = ScrollBars.Vertical;
        DarkLorTheme.StyleTextBox(_txtLog);
        _txtLog.Font = DarkLorTheme.MonoFont;
        _txtLog.BorderStyle = BorderStyle.None;
        _txtLog.BackColor = DarkLorTheme.BgSurface;
        _emptyLog.Dock = DockStyle.Fill;
        _emptyLog.Font = DarkLorTheme.UiFont;
        _emptyLog.TextAlign = ContentAlignment.MiddleCenter;
        _emptyLog.ForeColor = DarkLorTheme.TextMuted;
        _txtLog.TabStop = false;
        _txtLog.TextChanged += (_, _) =>
        {
            _emptyLog.Visible = _txtLog.TextLength == 0;
            _txtLog.Visible = _txtLog.TabStop = _txtLog.TextLength != 0;
        };
        _txtLog.Visible = false;
        _grpLog.Controls.Add(_emptyLog);
        _grpLog.Controls.Add(_txtLog);

        Controls.Add(layout);
        ApplyLocalization();
    }

    private static FlowLayoutPanel CreateActions(params Button[] buttons)
    {
        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 40,
            Padding = new Padding(0, 6, 0, 0),
            WrapContents = false,
        };
        foreach (var button in buttons)
        {
            button.Margin = new Padding(0, 0, 8, 0);
            row.Controls.Add(button);
        }
        return row;
    }

    public void ApplyLocalization()
    {
        var isVi = IsVi;
        _grpHost.Text = isVi
            ? "Host cấp Keybox & Profile (tự động kéo qua RAM khi Change — không lưu file phía người dùng)"
            : "Keybox & Profile Host (fetched in-memory on Change — zero local keybox files)";
        _lblHostUrl.Text = isVi ? "URL Host" : "Host URL";
        _txtHostUrl.PlaceholderText = "http://127.0.0.1:8910";
        _lblHostToken.Text = "Token";
        _txtHostToken.PlaceholderText = isVi ? "Bearer token (tùy chọn)" : "Bearer token (optional)";
        _btnCheckHost.Text = isVi ? "Kiểm tra Host" : "Check Host";
        if (string.IsNullOrEmpty(_lblHostStatus.Text))
            _lblHostStatus.Text = string.IsNullOrWhiteSpace(_txtHostUrl.Text)
                ? (isVi ? "Chưa nhập URL Host" : "Host URL not set")
                : (isVi ? "Sẵn sàng kéo từ Host" : "Ready to pull from Host");

        _grpAutoApk.Text = isVi ? "Tự cài ứng dụng sau khi đổi thông tin" : "Auto-install apps after identity change";
        _txtApkFolder.AccessibleName = isVi ? "Thư mục ứng dụng" : "App folder";
        _txtApkFolder.PlaceholderText = isVi ? "Thư mục APK hoặc XAPK (tùy chọn)" : "APK or XAPK folder (optional)";
        _btnBrowseApk.Text = isVi ? "Chọn thư mục" : "Browse folders";
        _btnClearApk.Text = isVi ? "Bỏ chọn" : "Clear path";

        _grpApi.Text = isVi ? "API HTTP cục bộ" : "Local HTTP API";
        _grpApi.AccessibleDescription = isVi ? "Tương thích MiChanger và DarkLor" : "Compatible with MiChanger and DarkLor";
        _lblPort.Text = _numPort.AccessibleName = isVi ? "Cổng" : "Port";
        _btnStart.Text = Strings.Get("Btn_StartApi");
        _btnStop.Text = Strings.Get("Btn_StopApi");
        _btnCopyBase.Text = isVi ? "Sao chép URL" : "Copy base URL";
        UpdateApiStatus();

        _grpEndpoints.Text = _endpointsGrid.AccessibleName = isVi ? "Tra cứu API" : "API reference";
        _grpLog.Text = _txtLog.AccessibleName = isVi ? "Nhật ký hoạt động" : "Activity log";
        _emptyLog.Text = isVi ? "Chưa có hoạt động nào." : "No activity yet.";
        _endpointsGrid.Columns[0].HeaderText = isVi ? "Đường dẫn" : "Endpoint";
        _endpointsGrid.Columns[1].HeaderText = isVi ? "Tham số" : "Parameters";
        _endpointsGrid.Columns[2].HeaderText = isVi ? "Chức năng" : "Description";
        PopulateEndpoints(isVi);
    }

    private async Task CheckHostKeyboxStatusAsync()
    {
        var url = _txtHostUrl.Text.Trim();
        var token = _txtHostToken.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            _lblHostStatus.ForeColor = DarkLorTheme.Warning;
            _lblHostStatus.Text = IsVi ? "Nhập URL Host trước." : "Enter Host URL first.";
            return;
        }

        _btnCheckHost.Enabled = false;
        _lblHostStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblHostStatus.Text = IsVi ? "Đang kiểm tra Host..." : "Checking Host...";
        try
        {
            using var client = new ProfileServerClient(url, token);
            var status = await client.FetchKeyboxStatusAsync();
            if (status == null || !status.Present)
            {
                _lblHostStatus.ForeColor = DarkLorTheme.Warning;
                _lblHostStatus.Text = IsVi ? "Host online · Chưa nạp Keybox" : "Host online · No Keybox";
                AppendLog($"Keybox Host ({url}): chưa có Keybox đang bật.");
            }
            else if (status.Eligible && !status.AnyRevoked)
            {
                _lblHostStatus.ForeColor = DarkLorTheme.Success;
                _lblHostStatus.Text = IsVi
                    ? $"Keybox OK ({status.Verdict}{(status.IsRkp ? " · RKP" : "")})"
                    : $"Keybox OK ({status.Verdict}{(status.IsRkp ? " · RKP" : "")})";
                AppendLog($"Keybox Host ({url}): OK — {status.Summary}");
            }
            else
            {
                _lblHostStatus.ForeColor = DarkLorTheme.Danger;
                _lblHostStatus.Text = IsVi ? $"Keybox lỗi ({status.Verdict})" : $"Keybox invalid ({status.Verdict})";
                AppendLog($"Keybox Host ({url}): cảnh báo — {status.Summary}");
            }
        }
        catch (Exception ex)
        {
            _lblHostStatus.ForeColor = DarkLorTheme.Danger;
            _lblHostStatus.Text = IsVi ? "Không kết nối được Host" : "Host unreachable";
            AppendLog($"Keybox Host ({url}) lỗi: {ex.Message}");
        }
        finally
        {
            if (!IsDisposed) _btnCheckHost.Enabled = true;
        }
    }

    private void UpdateApiStatus()
    {
        var running = _services?.ApiRunning == true;
        var ready = !_startingApi && _stopTask is not { IsCompleted: false };
        _btnStart.Enabled = ready && _services != null && !running;
        _btnStop.Enabled = ready && running;
        _numPort.Enabled = ready && !running;
        _lblApiStatus.Text = running
            ? $"{Strings.Get("Lbl_ApiRunning")} · http://127.0.0.1:{_services!.ApiPort}"
            : Strings.Get("Lbl_ApiStatus");
        _lblApiStatus.ForeColor = running ? DarkLorTheme.Success : DarkLorTheme.TextMuted;
    }

    private void PopulateEndpoints(bool isVi)
    {
        _endpointsGrid.Rows.Clear();
        var endpoints = new (string Path, string Query, string Vi, string En)[]
        {
            ("GET /listdevices", "—", "Liệt kê thiết bị đang kết nối", "List connected devices"),
            ("GET /getdeviceinfo", "deviceid", "Xem trạng thái và hồ sơ hiện tại", "Read status and active profile"),
            ("GET /changedevice", "deviceid, brand, model, os, country, sdk_mode, wipe", "Đổi danh tính 5 lớp, khởi động lại và xác minh", "Change 5-layer identity, reboot and verify"),
            ("GET /changesiminfo", "deviceid, country, carrier", "Đổi SIM không cần khởi động lại", "Update SIM without rebooting"),
            ("GET /changelocation", "deviceid, lat, lon, tz", "Cập nhật GPS và múi giờ", "Update GPS and time zone"),
            ("GET /setsocks", "deviceid, host, port, user, pass, type", "Bật Kernel TPROXY SOCKS5/HTTP", "Enable Kernel TPROXY SOCKS5/HTTP"),
            ("GET /clearsocks", "deviceid", "Tắt Kernel TPROXY", "Disable Kernel TPROXY"),
            ("GET /wipeclean", "deviceid, mode, packages", "Xóa dữ liệu ứng dụng và mã quảng cáo", "Clear app data and advertising IDs"),
            ("GET /setbattery", "deviceid, pct, temp, hide_usb", "Giả lập pin và ẩn sạc USB", "Simulate battery and hide USB charging"),
            ("GET /selfaudit", "deviceid", "Kiểm tra toàn vẹn 5 lớp", "Run a 5-layer integrity check"),
            ("GET /installapk", "deviceid, path", "Cài APK hoặc XAPK từ máy tính", "Install an APK or XAPK from this PC"),
            ("GET /backup | /restore", "deviceid, name", "Sao lưu hoặc khôi phục thiết bị và ứng dụng", "Back up or restore the device and apps"),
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
        if (_services == null || _server != null || _startingApi) return;
        _startingApi = true;
        UpdateApiStatus();
        var requestedPort = _services.Config.Api.Port > 0 ? (int)_numPort.Value : 0;
        var server = new DarkLorApiServer(requestedPort, _services.Backend, backupManager: _services.BackupManager);
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex)
        {
            await server.DisposeAsync();
            if (IsDisposed) return;
            _startingApi = false;
            UpdateApiStatus();
            _lblApiStatus.Text = IsVi ? $"Không thể mở cổng {requestedPort}." : $"Could not open port {requestedPort}.";
            _lblApiStatus.ForeColor = DarkLorTheme.Danger;
            AppendLog($"{_lblApiStatus.Text} {ex.Message}");
            return;
        }
        _startingApi = false;
        if (IsDisposed)
        {
            await server.DisposeAsync();
            return;
        }
        _server = server;
        _services.ApiRunning = true;
        _services.ApiPort = _server.BaseAddress.Port;
        UpdateApiStatus();
        ApiStateChanged?.Invoke(true, _services.ApiPort);
        AppendLog($"{Strings.Get("Lbl_ApiRunning")} · http://127.0.0.1:{_services.ApiPort}");
    }

    public Task StopApiAsync() => _stopTask is { IsCompleted: false } ? _stopTask : _stopTask = StopServerAsync();

    private async Task StopServerAsync()
    {
        if (_server != null)
        {
            _btnStop.Enabled = false;
            try { await _server.DisposeAsync(); }
            finally { _stopTask = null; }
            _server = null;
        }
        if (_services != null)
        {
            _services.ApiRunning = false;
            _services.ApiPort = 0;
        }
        UpdateApiStatus();
        ApiStateChanged?.Invoke(false, 0);
        AppendLog(IsVi ? "Đã tắt API." : "API stopped.");
    }
}
