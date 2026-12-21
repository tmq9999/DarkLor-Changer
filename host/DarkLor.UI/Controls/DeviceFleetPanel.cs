using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Controls;

public sealed class DeviceFleetPanel : UserControl
{
    private readonly HostServices? _services;
    private readonly UiPreferences _prefs;

    private readonly Label _lblTitle = new();
    private readonly Label _lblOnline = new();
    private readonly Label _lblSelected = new();
    private readonly Button _btnRefresh = new();
    private readonly CheckBox _chkSelectAll = new();
    private readonly Label _lblStatus = new();
    private readonly DataGridView _grid = new();
    private readonly ContextMenuStrip _rowMenu = new();
    private DataGridViewRow? _pendingMenuRow;
    private (DataGridViewRow Row, string Serial)? _menuTarget;
    private bool _operationLocked;
    private bool _selectingAll;
    private bool _hasScanned;
    private bool _refreshing;
    private readonly HashSet<string> _checked = new(StringComparer.OrdinalIgnoreCase);
    public event Action? TargetsChanged;

    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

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
    internal int DeviceRowHeight => _grid.RowTemplate.Height;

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

    // Focus is for viewing a row. Only checked rows are targets of batch actions.
    public IReadOnlyList<string> CheckedSerials => _refreshing ? [] : _grid.Rows.Count > 0
        ? _grid.Rows.Cast<DataGridViewRow>().Where(row => row.Cells[0].Value is true)
            .Select(row => row.Cells[2].Value?.ToString()).OfType<string>()
            .Where(serial => !string.IsNullOrWhiteSpace(serial)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        : _deviceRows.Where(_checked.Contains).ToArray();

    public string? SingleTarget => CheckedSerials is [var serial] ? serial : null;

    public DeviceFleetPanel(HostServices? services, UiPreferences prefs)
    {
        _services = services;
        _prefs = prefs;
        Dock = DockStyle.Fill;
        BackColor = DarkLorTheme.BgSurface;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        BuildUi();
        ApplyLocalization();
        Disposed += (_, _) => _rowMenu.Dispose();
    }

    private void BuildUi()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 38,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(12, 0, 10, 0),
        };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < bar.ColumnCount; i++)
            bar.ColumnStyles.Add(i == 2 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));

        foreach (var label in new[] { _lblTitle, _lblOnline, _lblSelected })
        {
            label.AutoSize = true;
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 0, 14, 0);
            label.ForeColor = DarkLorTheme.TextMuted;
            label.Font = DarkLorTheme.SmallFont;
        }
        _lblTitle.Font = DarkLorTheme.FontSection;
        _lblTitle.ForeColor = DarkLorTheme.TextPrimary;

        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoEllipsis = true;
        _lblStatus.UseMnemonic = false;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblStatus.Margin = new Padding(0, 0, 12, 0);

        DarkLorTheme.StyleButton(_btnRefresh, DarkLorTheme.BgSurface, 92, 28);
        _btnRefresh.Anchor = AnchorStyles.Right;
        _btnRefresh.Margin = Padding.Empty;
        _btnRefresh.Click += async (_, _) =>
        {
            if (!_operationLocked) await RefreshDevicesAsync();
        };

        DarkLorTheme.StyleCheckBox(_chkSelectAll);
        _chkSelectAll.Anchor = AnchorStyles.Right;
        _chkSelectAll.Margin = new Padding(0, 0, 16, 0);
        _chkSelectAll.AutoCheck = false;
        _chkSelectAll.Click += (_, _) => SelectAllRows(_chkSelectAll.CheckState != CheckState.Checked);

        bar.Controls.Add(_lblTitle, 0, 0);
        bar.Controls.Add(_lblOnline, 1, 0);
        bar.Controls.Add(_lblStatus, 2, 0);
        bar.Controls.Add(_lblSelected, 3, 0);
        bar.Controls.Add(_chkSelectAll, 4, 0);
        bar.Controls.Add(_btnRefresh, 5, 0);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = false;
        _grid.EditMode = DataGridViewEditMode.EditOnEnter;
        DarkLorTheme.StyleGrid(_grid);
        _grid.BorderStyle = BorderStyle.None;
        _grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        _grid.ColumnHeadersDefaultCellStyle.ForeColor = DarkLorTheme.TextMuted;
        _grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = DarkLorTheme.TextMuted;
        _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        BuildColumns();
        BindGridEvents();
        Controls.Add(_grid);
        Controls.Add(bar);
    }

    private void BuildColumns()
    {
        _grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Width = 42,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = false,
        });
        _grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "#",
            Width = 38,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
            ReadOnly = true,
        });

        void AddText(string header, int minWidth, int weight, bool editable = false) =>
            _grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                MinimumWidth = minWidth,
                FillWeight = weight,
                ReadOnly = !editable,
            });

        AddText("Serial", 116, 15);
        AddText("Model", 112, 18);
        AddText("", 90, 12);
        AddText("Proxy / SOCKS5", 144, 22, editable: true);
        for (int i = 0; i < 2; i++)
        {
            _grid.Columns.Add(new DataGridViewButtonColumn
            {
                UseColumnTextForButtonValue = true,
                Width = 56,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                FlatStyle = FlatStyle.Flat,
                DefaultCellStyle = { Padding = new Padding(3, 4, 3, 4) },
            });
        }
        AddText("Integrity", 120, 15);
        AddText("", 120, 18);
        foreach (int i in new[] { 0, 1, 6, 7 })
        {
            var column = _grid.Columns[i];
            column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            column.HeaderCell.Style.Padding = Padding.Empty;
            column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        }
    }

    private void BindGridEvents()
    {
        _grid.Paint += PaintEmptyState;
        _grid.SizeChanged += (_, _) => { if (_grid.Rows.Count == 0) _grid.Invalidate(); };
        _grid.RowsAdded += (_, _) => UpdateCounts();
        _grid.RowsRemoved += (_, _) => UpdateCounts();
        _grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_grid.IsCurrentCellDirty && _grid.CurrentCell is DataGridViewCheckBoxCell)
                _grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _grid.CellValueChanged += (_, e) =>
        {
            if (!_selectingAll && e.RowIndex >= 0 && e.ColumnIndex == 0)
                UpdateCounts();
        };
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
            _pendingMenuRow = null;
            if (e.Button != MouseButtons.Right || _refreshing || _operationLocked) return;
            var hit = _grid.HitTest(e.X, e.Y);
            if (hit.Type != DataGridViewHitTestType.Cell || hit.RowIndex < 0) return;
            var row = _grid.Rows[hit.RowIndex];
            _grid.ClearSelection();
            _grid.CurrentCell = row.Cells[2];
            row.Selected = true;
            _pendingMenuRow = row;
        };
        _grid.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Apps || e.KeyData == (Keys.Shift | Keys.F10))
                _pendingMenuRow = _operationLocked || _refreshing ? null : _grid.CurrentRow;
        };
        _rowMenu.Opening += (_, e) =>
        {
            // The context menu belongs to one gesture. Never fall back to a focused or first row.
            var row = _pendingMenuRow;
            _pendingMenuRow = null;
            _menuTarget = row is not null && row.Cells[2].Value is string serial ? (row, serial) : null;
            if (MenuSerial is not { } target)
            {
                _menuTarget = null;
                e.Cancel = true;
                return;
            }
            _rowMenu.Items[0].Text = target.Replace("&", "&&");
        };
        _grid.ContextMenuStrip = _rowMenu;
    }

    private string? MenuSerial => !_refreshing && !_operationLocked && !IsDisposed &&
        _menuTarget is { } target && target.Row.DataGridView == _grid && target.Row.Index >= 0 &&
        !string.IsNullOrWhiteSpace(target.Serial) && target.Row.Cells[2].Value as string == target.Serial
            ? target.Serial : null;

    private void ResetMenuTarget()
    {
        _pendingMenuRow = null;
        _menuTarget = null;
        _rowMenu.Close();
    }

    private void UpdateCounts()
    {
        int total = _grid.Rows.Count;
        int count = _grid.Rows.Cast<DataGridViewRow>().Count(row => row.Cells[0].Value is true);
        _lblOnline.Text = IsVi ? $"{total} đã kết nối" : $"{total} online";
        _lblSelected.Visible = total > 0;
        _lblSelected.Text = IsVi ? $"Đã chọn {count}" : $"{count} selected";
        _chkSelectAll.CheckState = count == 0 ? CheckState.Unchecked
            : count == total ? CheckState.Checked : CheckState.Indeterminate;
        _chkSelectAll.Enabled = !_operationLocked && !_refreshing && total > 0;
        if (!_refreshing) TargetsChanged?.Invoke();
    }

    private void PaintEmptyState(object? sender, PaintEventArgs e)
    {
        if (_grid.Rows.Count != 0) return;
        int top = _grid.ColumnHeadersHeight;
        int height = _grid.ClientSize.Height - top;
        if (height <= 0) return;

        var title = IsVi ? "Chưa có thiết bị" : "No devices connected";
        var hint = _services == null
            ? (IsVi ? "Kiểm tra cấu hình kết nối trên máy tính." : "Check the connection settings on this PC.")
            : (IsVi ? "Kết nối qua USB hoặc LAN rồi nhấn Làm mới." : "Connect via USB or LAN, then click Refresh.");
        int centerX = _grid.ClientSize.Width / 2;
        int centerY = top + height / 2;
        int titleHeight = DarkLorTheme.FontUiBold.Height;
        int hintHeight = DarkLorTheme.SmallFont.Height;
        int ScalePx(int value) => _grid.LogicalToDeviceUnits(value);
        int textHeight = titleHeight + hintHeight + ScalePx(3);
        int phoneWidth = ScalePx(17);
        int phoneHeight = ScalePx(28);
        int gap = ScalePx(8);
        bool compact = height < textHeight + phoneHeight + 3 * gap;
        int textTop = centerY - textHeight / 2 + (compact ? 0 : (phoneHeight + gap) / 2);
        int iconX = centerX - phoneWidth / 2;
        int iconY = textTop - gap - phoneHeight;
        if (compact)
        {
            int hintWidth = TextRenderer.MeasureText(e.Graphics, hint, DarkLorTheme.SmallFont).Width;
            centerX += (phoneWidth + 2 * gap) / 2;
            iconX = centerX - hintWidth / 2 - phoneWidth - 2 * gap;
            iconY = centerY - phoneHeight / 2;
        }

        var state = e.Graphics.Save();
        e.Graphics.SetClip(new Rectangle(0, top, _grid.ClientSize.Width, height), CombineMode.Intersect);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(DarkLorTheme.TextMuted, 1.5f * _grid.DeviceDpi / 96f);
        var phone = new Rectangle(iconX, iconY, phoneWidth, phoneHeight);
        e.Graphics.DrawRoundedRectangle(pen, phone, new Size(ScalePx(3), ScalePx(3)));
        e.Graphics.DrawLine(pen, phone.Left + ScalePx(6), phone.Bottom - ScalePx(4),
            phone.Right - ScalePx(6), phone.Bottom - ScalePx(4));
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping;
        var textBounds = new Rectangle(0, textTop, centerX * 2, titleHeight);
        TextRenderer.DrawText(e.Graphics, title, DarkLorTheme.FontUiBold, textBounds, DarkLorTheme.TextPrimary, flags);
        textBounds.Y += titleHeight + ScalePx(3);
        textBounds.Height = hintHeight;
        TextRenderer.DrawText(e.Graphics, hint, DarkLorTheme.SmallFont, textBounds, DarkLorTheme.TextMuted, flags);
        e.Graphics.Restore(state);
    }

    private void BuildContextMenu()
    {
        ResetMenuTarget();
        while (_rowMenu.Items.Count > 0) _rowMenu.Items[0].Dispose();
        _rowMenu.BackColor = DarkLorTheme.BgSurface;
        _rowMenu.ForeColor = DarkLorTheme.TextPrimary;
        _rowMenu.Font = DarkLorTheme.UiFont;
        _rowMenu.ShowImageMargin = false;
        var root = _rowMenu.Items;
        root.Add(new ToolStripMenuItem { Enabled = false, Font = DarkLorTheme.BoldFont });
        root.Add(new ToolStripSeparator());

        ToolStripItemCollection Group(string vi, string en)
        {
            var group = new ToolStripMenuItem(IsVi ? vi : en);
            root.Add(group);
            group.DropDown.BackColor = DarkLorTheme.BgSurface;
            if (group.DropDown is ToolStripDropDownMenu menu) menu.ShowImageMargin = false;
            return group.DropDownItems;
        }

        void Add(ToolStripItemCollection items, string vi, string en, Func<string, Task?> action, bool destructive = false)
        {
            var item = new ToolStripMenuItem(IsVi ? vi : en)
            {
                ForeColor = destructive ? DarkLorTheme.Danger : DarkLorTheme.TextPrimary,
            };
            item.Click += async (_, _) =>
            {
                if (MenuSerial is { } serial && action(serial) is { } task) await task;
            };
            items.Add(item);
        }

        Add(root, "Mở màn hình (Scrcpy)", "Open screen (Scrcpy)", s => { ScrcpyRequested?.Invoke(s); return null; });
        Add(root, "Quản lý ứng dụng…", "Manage apps…", s => { PackageManagerRequested?.Invoke(s); return null; });
        Add(root, "Sao chép serial", "Copy serial", s => { Clipboard.SetText(s); return null; });
        root.Add(new ToolStripSeparator());

        var profiles = Group("Đổi thông tin", "Change info");
        Add(profiles, "Áp dụng hồ sơ", "Apply profile", s => SingleChangeRequested?.Invoke(s));
        Add(profiles, "Tạo và áp dụng hồ sơ ngẫu nhiên", "Apply random profile", s => SingleRandomChangeRequested?.Invoke(s));
        profiles.Add(new ToolStripSeparator());
        Add(profiles, "Chỉ đổi SIM", "Change SIM only", s => SingleSimRequested?.Invoke(s));
        Add(profiles, "Chỉ đổi vị trí", "Change location only", s => SingleLocationRequested?.Invoke(s));
        Add(profiles, "Chỉ đổi pin", "Change battery only", s => SingleBatteryRequested?.Invoke(s));
        profiles.Add(new ToolStripSeparator());
        Add(profiles, "Đổi + Factory (gỡ app & xóa thẻ)…", "Change + Factory reset…", s => SingleDeepWipeChangeRequested?.Invoke(s), true);

        var proxy = Group("Proxy", "Proxy");
        Add(proxy, "Bật proxy", "Set proxy", s => RowSetProxyRequested?.Invoke(s, GetProxyForSerial(s)));
        Add(proxy, "Kiểm tra IP", "Check IP", s => RowCheckIpRequested?.Invoke(s, GetProxyForSerial(s)));
        Add(proxy, "Xóa proxy", "Clear proxy", s => RowClearProxyRequested?.Invoke(s));

        var files = Group("Cài đặt và truyền tệp", "Install and transfer");
        Add(files, "Cài APK / XAPK…", "Install APK / XAPK…", s => InstallApkRequested?.Invoke(s));
        Add(files, "Gửi tệp đến thiết bị…", "Send file to device…", s => PushFileRequested?.Invoke(s));
        Add(files, "Cài ADB Keyboard", "Install ADB Keyboard", s => InstallAdbKeyboardRequested?.Invoke(s));

        var maintenance = Group("Bảo trì", "Maintenance");
        Add(maintenance, "Kiểm tra toàn vẹn (5 lớp)", "Self-audit (5 layers)", s => SelfAuditRequested?.Invoke(s));
        Add(maintenance, "Cập nhật Integrity (Keybox / PIF)", "Update integrity (Keybox / PIF)", s => UpdateIntegrityRequested?.Invoke(s));
        maintenance.Add(new ToolStripSeparator());
        Add(maintenance, "Tắt ADB (chỉ USB-Direct)", "Disable ADB (USB-Direct only)", s => SetAdbModeRequested?.Invoke(s, "off"));
        Add(maintenance, "Bật ADB (USB-Direct + ADB)", "Enable ADB (USB-Direct + ADB)", s => SetAdbModeRequested?.Invoke(s, "on"));
        maintenance.Add(new ToolStripSeparator());
        Add(maintenance, "Khởi động lại…", "Restart device…", s => RebootRequested?.Invoke(s));
    }

    public void ApplyLocalization()
    {
        _lblTitle.Text = IsVi ? "Thiết bị" : "Devices";
        _btnRefresh.Text = Strings.Get("Btn_Refresh");
        _chkSelectAll.Text = IsVi ? "Chọn tất cả" : "Select all";
        _grid.AccessibleName = _lblTitle.Text;
        _grid.AccessibleDescription = IsVi
            ? "Nhấp đúp để mở Scrcpy. Nhấp chuột phải để xem các thao tác."
            : "Double-click to open Scrcpy. Right-click for device actions.";
        _grid.Columns[0].ToolTipText = IsVi ? "Chọn thiết bị" : "Select device";
        _grid.Columns[3].HeaderText = IsVi ? "Mẫu máy" : "Model";
        _grid.Columns[4].HeaderText = IsVi ? "Kết nối" : "Link";
        _grid.Columns[5].ToolTipText = "host:port[:username:password]";
        var set = (DataGridViewButtonColumn)_grid.Columns[6];
        var clear = (DataGridViewButtonColumn)_grid.Columns[7];
        set.HeaderText = set.Text = IsVi ? "Bật" : "Set";
        clear.HeaderText = clear.Text = IsVi ? "Xóa" : "Clear";
        _grid.Columns[9].HeaderText = IsVi ? "Trạng thái" : "Status";
        UpdateCounts();
        _grid.Invalidate();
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
        if (locked) ResetMenuTarget();
        _btnRefresh.Enabled = !locked && !_refreshing;
        _chkSelectAll.Enabled = !locked && !_refreshing && _grid.Rows.Count > 0;
        _rowMenu.Enabled = !locked && !_refreshing;
    }

    public void SelectAllRows(bool check)
    {
        if (_refreshing) return;
        if (_grid.Rows.Count == 0)
        {
            _checked.Clear();
            if (check) _checked.UnionWith(_deviceRows);
            TargetsChanged?.Invoke();
            return;
        }
        _selectingAll = true;
        try
        {
            foreach (DataGridViewRow row in _grid.Rows)
                row.Cells[0].Value = check;
        }
        finally
        {
            _selectingAll = false;
            UpdateCounts();
        }
    }

    private void InvalidateDeviceList(string message)
    {
        _checked.Clear();
        _deviceRows.Clear();
        _grid.Rows.Clear();
        SetStatus(message, DarkLorTheme.Warning);
        OnlineCountChanged?.Invoke(0);
    }

    public async Task RefreshDevicesAsync()
    {
        if (_refreshing || _operationLocked) return;
        bool hadDevices = _grid.Rows.Count > 0 || _deviceRows.Count > 0;
        var previous = CheckedSerials.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _refreshing = true;
        ResetMenuTarget();
        _btnRefresh.Enabled = _chkSelectAll.Enabled = _rowMenu.Enabled = false;
        if (IsHandleCreated) _grid.Enabled = false;
        TargetsChanged?.Invoke();
        SetStatus(IsVi ? "Đang quét USB và LAN…" : "Scanning USB and LAN…");
        try
        {
            if (_services == null)
            {
                InvalidateDeviceList(IsVi ? "Thiếu cấu hình kết nối trên máy tính." : "Connection settings unavailable on this PC.");
                return;
            }
            var prevSel = SelectedSerial;
            var endpoints = await _services.DeviceManager.ScanEndpointsAsync(CancellationToken.None);
            var serials = endpoints.Select(e => e.Serial).ToArray();
            if (IsDisposed) return;
            // A later scan must never add a device the operator did not select.
            _checked.Clear();
            if (!_hasScanned && serials.Length == 1) _checked.Add(serials[0]);
            else _checked.UnionWith(serials.Where(previous.Contains));
            _hasScanned |= serials.Length > 0;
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
                    bool checkedState = _checked.Contains(serial);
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

                    if (IsDisposed) return;
                    var rowIdx = _grid.Rows.Add(checkedState, idx, serial, model, status, savedProxy, "", "", integrity, msg);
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
            SetStatus(hadDevices && serials.Length == 0
                ? IsVi ? "Không tìm thấy máy. Kiểm tra kết nối USB hoặc LAN." : "No devices found. Check USB or LAN."
                : string.Empty);
        }
        catch (Exception ex)
        {
            if (!IsDisposed)
                InvalidateDeviceList(IsVi ? $"Quét thất bại. Hãy thử Làm mới. {ex.Message}"
                    : $"Scan failed. Try Refresh. {ex.Message}");
        }
        finally
        {
            _refreshing = false;
            if (!IsDisposed)
            {
                if (IsHandleCreated) _grid.Enabled = true;
                SetOperationLocked(_operationLocked);
                UpdateCounts();
            }
        }
    }
}
