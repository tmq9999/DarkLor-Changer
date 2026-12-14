using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Controls;

public sealed class DeviceFleetPanel : UserControl
{
    private readonly HostServices? _services;
    private readonly UiPreferences _prefs;

    private readonly GroupBox _grpFleet = new();
    private readonly Button _btnRefresh = new();
    private readonly CheckBox _chkSelectAll = new();
    private readonly Label _lblStatus = new();
    private readonly DataGridView _grid = new();
    private readonly ContextMenuStrip _rowMenu = new();
    private bool _operationLocked;

    public event Action<string>? SelectedDeviceChanged;
    public event Action<int>? OnlineCountChanged;
    public event Func<string, Task>? SingleChangeRequested;
    public event Func<string, Task>? SingleRandomChangeRequested;
    public event Func<string, Task>? SingleDeepWipeChangeRequested;
    public event Func<string, Task>? SingleSimRequested;
    public event Func<string, Task>? SingleLocationRequested;
    public event Func<string, Task>? SingleBatteryRequested;
    public event Func<string, string, Task>? RowSetProxyRequested;
    public event Func<string, Task>? RowClearProxyRequested;
    public event Func<string, string, Task>? RowCheckIpRequested;
    public event Action<string>? ScrcpyRequested;
    public event Action<string>? PackageManagerRequested;
    public event Func<string, Task>? InstallApkRequested;
    public event Func<string, Task>? PushFileRequested;
    public event Func<string, Task>? InstallAdbKeyboardRequested;
    public event Func<string, Task>? UpdateIntegrityRequested;
    public event Func<string, Task>? SelfAuditRequested;
    public event Func<string, Task>? RebootRequested;
    public event Func<string, string, Task>? SetAdbModeRequested;

    private readonly List<string> _deviceRows = new();

    public IReadOnlyList<string> DeviceRows =>
        IsHandleCreated && _grid.Rows.Count > 0
            ? _grid.Rows.Cast<DataGridViewRow>()
                .Select(r => r.Cells[2].Value?.ToString() ?? "")
                .Where(s => s.Length > 0)
                .ToList()
            : _deviceRows.ToList();

    public string? SelectedSerial
    {
        get
        {
            if (IsHandleCreated)
            {
                if (_grid.CurrentRow != null)
                    return _grid.CurrentRow.Cells[2].Value?.ToString();
                if (_grid.Rows.Count > 0)
                    return _grid.Rows[0].Cells[2].Value?.ToString();
            }
            return _deviceRows.Count > 0 ? _deviceRows[0] : null;
        }
    }

    public IReadOnlyList<string> CheckedSerials
    {
        get
        {
            var list = new List<string>();
            if (IsHandleCreated)
            {
                foreach (DataGridViewRow row in _grid.Rows)
                {
                    if (row.Cells[0].Value is true)
                    {
                        var serial = row.Cells[2].Value?.ToString();
                        if (!string.IsNullOrEmpty(serial)) list.Add(serial);
                    }
                }
            }
            if (list.Count == 0 && SelectedSerial is { Length: > 0 } sel)
                list.Add(sel);
            return list;
        }
    }

    public DeviceFleetPanel(HostServices? services, UiPreferences prefs)
    {
        _services = services;
        _prefs = prefs;
        Dock = DockStyle.Fill;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        BuildUi();
        BuildContextMenu();
    }

    private void BuildUi()
    {
        _grpFleet.Dock = DockStyle.Fill;
        _grpFleet.Text = "Danh sách thiết bị kết nối (Double-click mở Scrcpy · Chuột phải để cài APK, truyền file, Integrity, Audit...)";
        _grpFleet.Padding = new Padding(8, 6, 8, 6);
        DarkLorTheme.StyleGroupBox(_grpFleet);
        var box = _grpFleet;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = DarkLorTheme.BgSurface,
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var bar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(0, 2, 0, 2),
        };

        _btnRefresh.Text = "Làm mới thiết bị";
        DarkLorTheme.StyleButton(_btnRefresh, DarkLorTheme.BgElevated, 128, 28);
        _btnRefresh.Click += async (_, _) =>
        {
            if (!_operationLocked) await RefreshDevicesAsync();
        };

        _chkSelectAll.Text = "Chọn tất cả";
        _chkSelectAll.Checked = true;
        DarkLorTheme.StyleCheckBox(_chkSelectAll);
        _chkSelectAll.Margin = new Padding(10, 5, 6, 0);
        _chkSelectAll.CheckedChanged += (_, _) => SelectAllRows(_chkSelectAll.Checked);

        _lblStatus.Text = "Sẵn sàng";
        _lblStatus.AutoSize = true;
        _lblStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblStatus.Font = DarkLorTheme.BoldFont;
        _lblStatus.Margin = new Padding(12, 5, 0, 0);

        bar.Controls.AddRange(new Control[]
        {
            _btnRefresh, _chkSelectAll, _lblStatus,
        });

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = false;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        DarkLorTheme.StyleGrid(_grid);

        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            HeaderText = "✓",
            Width = 34,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = false,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "#",
            Width = 34,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Serial",
            Width = 152,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Active Model",
            Width = 165,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Kết nối",
            Width = 86,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Proxy / Socks5 (host:port[:u:p])",
            Width = 235,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = false,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            HeaderText = "Set",
            Text = "Bật",
            UseColumnTextForButtonValue = true,
            Width = 56,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            FlatStyle = FlatStyle.Flat,
        });
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            HeaderText = "Clear",
            Text = "Xóa",
            UseColumnTextForButtonValue = true,
            Width = 60,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            FlatStyle = FlatStyle.Flat,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Integrity",
            Width = 124,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Action Message",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            ReadOnly = true,
        });

        _grid.SelectionChanged += (_, _) =>
        {
            if (SelectedSerial is { Length: > 0 } s)
                SelectedDeviceChanged?.Invoke(s);
        };
        _grid.CellEndEdit += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex == 5)
            {
                var serial = _grid.Rows[e.RowIndex].Cells[2].Value?.ToString();
                var proxy = _grid.Rows[e.RowIndex].Cells[5].Value?.ToString()?.Trim() ?? string.Empty;
                if (!string.IsNullOrEmpty(serial))
                {
                    _prefs.DeviceProxies[serial] = proxy;
                    _prefs.Save();
                }
            }
        };
        _grid.CellContentClick += async (_, e) =>
        {
            if (_operationLocked || e.RowIndex < 0) return;
            var serial = _grid.Rows[e.RowIndex].Cells[2].Value?.ToString();
            if (string.IsNullOrEmpty(serial)) return;
            var proxy = _grid.Rows[e.RowIndex].Cells[5].Value?.ToString()?.Trim() ?? string.Empty;
            if (e.ColumnIndex == 6 && RowSetProxyRequested != null)
            {
                await RowSetProxyRequested(serial, proxy);
            }
            else if (e.ColumnIndex == 7 && RowClearProxyRequested != null)
            {
                await RowClearProxyRequested(serial);
            }
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && e.ColumnIndex != 0 && e.ColumnIndex != 5 && e.ColumnIndex != 6 && e.ColumnIndex != 7)
            {
                var serial = _grid.Rows[e.RowIndex].Cells[2].Value?.ToString();
                if (!string.IsNullOrEmpty(serial)) ScrcpyRequested?.Invoke(serial);
            }
        };
        _grid.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right)
            {
                var hit = _grid.HitTest(e.X, e.Y);
                if (hit.RowIndex >= 0)
                {
                    _grid.ClearSelection();
                    _grid.Rows[hit.RowIndex].Selected = true;
                    _grid.CurrentCell = _grid.Rows[hit.RowIndex].Cells[2];
                }
            }
        };
        _grid.ContextMenuStrip = _rowMenu;

        layout.Controls.Add(bar, 0, 0);
        layout.Controls.Add(_grid, 0, 1);
        box.Controls.Add(layout);
        Controls.Add(box);
    }

    private void BuildContextMenu()
    {
        _rowMenu.Items.Clear();
        _rowMenu.BackColor = DarkLorTheme.BgElevated;
        _rowMenu.ForeColor = DarkLorTheme.TextPrimary;
        _rowMenu.ShowImageMargin = false;
        var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

        void AddItem(string vi, string en, Func<string, Task> action)
        {
            var item = new ToolStripMenuItem(isVi ? vi : en) { ForeColor = DarkLorTheme.TextPrimary };
            item.Click += async (_, _) =>
            {
                if (SelectedSerial is { Length: > 0 } s) await action(s);
            };
            _rowMenu.Items.Add(item);
        }

        void AddSync(string vi, string en, Action<string> action)
        {
            var item = new ToolStripMenuItem(isVi ? vi : en) { ForeColor = DarkLorTheme.TextPrimary };
            item.Click += (_, _) =>
            {
                if (SelectedSerial is { Length: > 0 } s) action(s);
            };
            _rowMenu.Items.Add(item);
        }

        AddSync("Mở màn hình (Scrcpy)", "Remote Screen (Scrcpy)", s => ScrcpyRequested?.Invoke(s));
        AddSync("Quản lý Package (Wipe / Uninstall)...", "Package Manager (Wipe / Uninstall)...", s => PackageManagerRequested?.Invoke(s));
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Đổi danh tính (Change)", "Change Identity", async s => { if (SingleChangeRequested != null) await SingleChangeRequested(s); });
        AddItem("Random + Đổi danh tính", "Random + Change", async s => { if (SingleRandomChangeRequested != null) await SingleRandomChangeRequested(s); });
        AddItem("Đổi danh tính + Factory Wipe", "Change + Factory Wipe", async s => { if (SingleDeepWipeChangeRequested != null) await SingleDeepWipeChangeRequested(s); });
        AddItem("Đổi SIM ngay (không reboot)", "Change SIM Only (no reboot)", async s => { if (SingleSimRequested != null) await SingleSimRequested(s); });
        AddItem("Đổi Vị trí ngay (không reboot)", "Change Location (no reboot)", async s => { if (SingleLocationRequested != null) await SingleLocationRequested(s); });
        AddItem("Đổi Pin ngay (không reboot)", "Change Battery (no reboot)", async s => { if (SingleBatteryRequested != null) await SingleBatteryRequested(s); });
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Bật Proxy dòng này", "Set Proxy (this row)", async s =>
        {
            if (RowSetProxyRequested != null) await RowSetProxyRequested(s, GetProxyForSerial(s));
        });
        AddItem("Xóa Proxy dòng này", "Clear Proxy (this row)", async s =>
        {
            if (RowClearProxyRequested != null) await RowClearProxyRequested(s);
        });
        AddItem("Check IP Proxy dòng này", "Check Proxy IP", async s =>
        {
            if (RowCheckIpRequested != null) await RowCheckIpRequested(s, GetProxyForSerial(s));
        });
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Cài đặt APK / XAPK...", "Install APK / XAPK...", async s => { if (InstallApkRequested != null) await InstallApkRequested(s); });
        AddItem("Truyền file vào điện thoại...", "Push File to Device...", async s => { if (PushFileRequested != null) await PushFileRequested(s); });
        AddItem("Cài đặt ADB Keyboard", "Install ADB Keyboard", async s => { if (InstallAdbKeyboardRequested != null) await InstallAdbKeyboardRequested(s); });
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Update Integrity (Auto Keybox / PIF)", "Update Integrity (Auto Keybox / PIF)", async s => { if (UpdateIntegrityRequested != null) await UpdateIntegrityRequested(s); });
        AddItem("Tự kiểm tra toàn vẹn (5 lớp)", "Self-Audit (5 layers)", async s => { if (SelfAuditRequested != null) await SelfAuditRequested(s); });
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Chế độ Zero-ADB (USB-Direct, tắt ADB)", "Zero-ADB Mode (USB-Direct, disable ADB)", async s => { if (SetAdbModeRequested != null) await SetAdbModeRequested(s, "off"); });
        AddItem("Bật ADB bảo trì (USB-Direct + ADB)", "Enable Maintenance ADB (USB-Direct + ADB)", async s => { if (SetAdbModeRequested != null) await SetAdbModeRequested(s, "on"); });
        _rowMenu.Items.Add(new ToolStripSeparator());
        AddItem("Khởi động lại (Reboot)", "Reboot Device", async s => { if (RebootRequested != null) await RebootRequested(s); });
        AddSync("Copy Serial", "Copy Serial", s => Clipboard.SetText(s));
    }

    public void ApplyLocalization()
    {
        var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        _grpFleet.Text = isVi
            ? "Danh sách thiết bị kết nối (Double-click mở Scrcpy · Chuột phải để cài APK, truyền file, Integrity, Audit...)"
            : "Connected Devices (Double-click for Scrcpy · Right-click for APK, Push File, Integrity, Audit...)";
        _btnRefresh.Text = isVi ? "Làm mới thiết bị" : "Refresh Devices";
        _chkSelectAll.Text = isVi ? "Chọn tất cả" : "Select All";
        if (_lblStatus.Text is "Sẵn sàng" or "Ready")
            _lblStatus.Text = isVi ? "Sẵn sàng" : "Ready";
        if (_grid.Columns.Count >= 10)
        {
            _grid.Columns[4].HeaderText = isVi ? "Kết nối" : "Link";
            if (_grid.Columns[6] is DataGridViewButtonColumn setCol) setCol.Text = isVi ? "Bật" : "Set";
            if (_grid.Columns[7] is DataGridViewButtonColumn clrCol) clrCol.Text = isVi ? "Xóa" : "Clear";
        }
        BuildContextMenu();
    }

    public string GetProxyForSerial(string serial)
    {
        if (IsHandleCreated)
        {
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (string.Equals(row.Cells[2].Value?.ToString(), serial, StringComparison.OrdinalIgnoreCase))
                    return row.Cells[5].Value?.ToString()?.Trim() ?? string.Empty;
            }
        }
        return _prefs.DeviceProxies.TryGetValue(serial, out var saved) ? saved : string.Empty;
    }

    public void SetProxyForSerial(string serial, string proxy)
    {
        _prefs.DeviceProxies[serial] = proxy;
        if (!IsHandleCreated) return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (string.Equals(row.Cells[2].Value?.ToString(), serial, StringComparison.OrdinalIgnoreCase))
            {
                row.Cells[5].Value = proxy;
                break;
            }
        }
    }

    public void SetStatus(string text, Color? color = null)
    {
        if (IsDisposed || !IsHandleCreated) return;
        _lblStatus.Text = text;
        _lblStatus.ForeColor = color ?? DarkLorTheme.TextMuted;
    }

    public void SetRowMessage(string serial, string message, string? status = null, string? integrity = null)
    {
        if (IsDisposed || !IsHandleCreated) return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (string.Equals(row.Cells[2].Value?.ToString(), serial, StringComparison.OrdinalIgnoreCase))
            {
                row.Cells[9].Value = message;
                if (status != null) row.Cells[4].Value = status;
                if (integrity != null) row.Cells[8].Value = integrity;
                break;
            }
        }
    }

    public void SetOperationLocked(bool locked)
    {
        _operationLocked = locked;
        if (IsDisposed) return;
        _btnRefresh.Enabled = !locked;
        _chkSelectAll.Enabled = !locked;
        _rowMenu.Enabled = !locked;
    }

    public void SelectAllRows(bool check)
    {
        if (!IsHandleCreated) return;
        foreach (DataGridViewRow row in _grid.Rows)
            row.Cells[0].Value = check;
    }

    public async Task RefreshDevicesAsync()
    {
        if (_services == null)
        {
            SetStatus("Thiếu cấu hình Host", DarkLorTheme.AccentAmber);
            return;
        }

        if (IsHandleCreated) _btnRefresh.Enabled = false;
        SetStatus("Đang quét USB / LAN...", DarkLorTheme.AccentBlue);
        try
        {
            var prevSel = SelectedSerial;
            var endpoints = await _services.DeviceManager.ScanEndpointsAsync(CancellationToken.None);
            var serials = endpoints.Select(e => e.Serial).ToArray();
            _deviceRows.Clear();
            _deviceRows.AddRange(serials);

            if (!IsDisposed && IsHandleCreated)
            {
                _grid.Rows.Clear();
                int idx = 0;
                int selectRow = 0;
                foreach (var ep in endpoints)
                {
                    var serial = ep.Serial;
                    idx++;
                    string model = !string.IsNullOrWhiteSpace(ep.Model) ? ep.Model! : "—";
                    string status = ep.TransportLabel;
                    string integrity = "—";
                    string msg = ep.IsDirectTcp ? $"{ep.TransportLabel} {ep.Host}:{ep.Port}" : "ADB online";
                    bool checkedState = true;
                    string savedProxy = _prefs.DeviceProxies.TryGetValue(serial, out var p) ? p : string.Empty;

                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
                        var st = await _services.Backend.StatusAsync(serial, cts.Token);
                        st.TryGetValue("active_model", out var activeModel);
                        st.TryGetValue("model", out var m);
                        st.TryGetValue("active_brand", out var activeBrand);
                        st.TryGetValue("brand", out var b);
                        model = !string.IsNullOrWhiteSpace(activeModel) ? activeModel : (!string.IsNullOrWhiteSpace(m) ? m : "DarkLor");
                        var brand = !string.IsNullOrWhiteSpace(activeBrand) ? activeBrand : b;
                        if (!string.IsNullOrWhiteSpace(brand) && !model.StartsWith(brand, StringComparison.OrdinalIgnoreCase))
                            model = $"{brand} {model}";

                        var kbLoaded = (st.TryGetValue("keybox_present", out var kbv) || st.TryGetValue("keybox_loaded", out kbv)) && (kbv == "true" || kbv == "1");
                        var pifLoaded = (st.TryGetValue("pif_present", out var pv) || st.TryGetValue("pif_loaded", out pv)) && (pv == "true" || pv == "1");
                        var proxyOn = st.TryGetValue("proxy_active", out var px) && (px == "true" || px == "1");
                        var adbdOff = st.TryGetValue("adbd_running", out var adbRun) && adbRun == "false";
                        integrity = $"KB:{(kbLoaded ? "Yes" : "No")} · PIF:{(pifLoaded ? "Yes" : "No")}";
                        var liveEp = _services.Backend.GetEndpoint(serial) ?? ep;
                        status = liveEp.TransportLabel;
                        var hostTag = liveEp.IsDirectTcp ? $" ({liveEp.Host})" : "";
                        var zeroTag = adbdOff ? " · Zero-ADB" : "";
                        msg = proxyOn ? $"darklord OK{hostTag}{zeroTag} · Proxy ON" : $"darklord OK{hostTag}{zeroTag}";
                    }
                    catch
                    {
                        msg = "daemon n/a";
                        checkedState = false;
                    }

                    var rowIdx = _grid.Rows.Add(checkedState, idx, serial, model, status, savedProxy, "Bật", "Xóa", integrity, msg);
                    if (!string.IsNullOrEmpty(prevSel) && string.Equals(serial, prevSel, StringComparison.OrdinalIgnoreCase))
                        selectRow = rowIdx;
                }

                if (_grid.Rows.Count > 0)
                {
                    _grid.ClearSelection();
                    _grid.Rows[selectRow].Selected = true;
                    _grid.CurrentCell = _grid.Rows[selectRow].Cells[2];
                    SelectedDeviceChanged?.Invoke(_grid.Rows[selectRow].Cells[2].Value?.ToString() ?? string.Empty);
                }
            }
            else if (serials.Length > 0)
            {
                SelectedDeviceChanged?.Invoke(serials[0]);
            }

            OnlineCountChanged?.Invoke(serials.Length);
            SetStatus($"Đã quét: {serials.Length} thiết bị", serials.Length > 0 ? DarkLorTheme.AccentGreen : DarkLorTheme.TextMuted);
        }
        catch (Exception ex)
        {
            SetStatus($"Lỗi quét USB: {ex.Message}", DarkLorTheme.AccentRed);
        }
        finally
        {
            if (IsHandleCreated && !_operationLocked) _btnRefresh.Enabled = true;
        }
    }
}
