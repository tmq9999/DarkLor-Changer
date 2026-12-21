using System.Diagnostics;
using System.Drawing;
using System.Text.Json;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class BackupRestoreTab : UserControl
{
    private readonly HostServices? _services;
    private readonly bool _backupEnabledByConfig;
    private readonly GroupBox _grpCreate = new SectionBox();
    private readonly Label _lblName = new();
    private readonly TextBox _txtName = new();
    private readonly CheckBox _chkIncludeApps = new();
    private readonly GroupBox _grpBackups = new SectionBox();
    private readonly DataGridView _grid = new();
    private readonly Button _backupBtn;
    private readonly Button _restoreBtn;
    private readonly Button _deleteBtn;
    private readonly Button _refreshBtn;
    private readonly Button _openFolderBtn;
    private readonly Label _statusLabel;
    private string? _selectedSerial;
    private int _busyFlag;
    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

    public void SetTargetDevice(string? serial)
    {
        _selectedSerial = serial;
        UpdateTargetCaption();
        SetBusyUi(IsBusy);
    }

    private void UpdateTargetCaption()
    {
        string title = IsVi ? "Tạo bản sao lưu" : "New backup";
        var target = _selectedSerial ?? (IsVi ? "Chọn một thiết bị" : "Select one device");
        _grpCreate.Text = $"{title}  ·  {target}";
    }

    public List<string> ListedFiles { get; } = new();
    public bool IsBackupButtonEnabled => _backupBtn.Enabled;
    public bool IsRestoreButtonEnabled => _restoreBtn.Enabled;
    public bool IsBusy => Volatile.Read(ref _busyFlag) == 1;
    public string StatusText => _statusLabel.Text;
    public OperationResult? LastResult { get; private set; }
    public OperationOutcome? LastOutcome => LastResult?.Outcome;

    public BackupRestoreTab() : this(null, enableVerifiedBackupRestore: false) { }

    // Default enableVerifiedBackupRestore=false preserves unit-test fail-closed default check;
    // MainForm explicitly passes enableVerifiedBackupRestore: true for verified darklor-v1 daemon archives.
    public BackupRestoreTab(HostServices? services, bool enableVerifiedBackupRestore = false)
    {
        _services = services;
        _backupEnabledByConfig = enableVerifiedBackupRestore;
        Dock = DockStyle.Fill;
        DarkLorTheme.StyleControl(this);
        AutoScroll = true;
        AutoScrollMinSize = new Size(800, 320);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = DarkLorTheme.BgApp,
            ColumnCount = 1, RowCount = 2,
            MinimumSize = AutoScrollMinSize,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _grpCreate.Dock = DockStyle.Fill;
        _grpCreate.Margin = new Padding(0, 0, 0, 12);
        layout.Controls.Add(_grpCreate, 0, 0);

        var toolbar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1,
            Font = DarkLorTheme.UiFont,
        };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _grpCreate.Controls.Add(toolbar);
        _lblName.AutoSize = true;
        _lblName.Anchor = AnchorStyles.Left;
        _lblName.ForeColor = DarkLorTheme.TextMuted;
        _lblName.Margin = new Padding(0, 0, 10, 0);

        _txtName.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _txtName.Margin = new Padding(0, 0, 20, 0);
        DarkLorTheme.StyleTextBox(_txtName);

        _chkIncludeApps.Checked = true;
        DarkLorTheme.StyleCheckBox(_chkIncludeApps);
        _chkIncludeApps.Anchor = AnchorStyles.Left;
        _chkIncludeApps.Margin = new Padding(0, 0, 20, 0);

        _backupBtn = DarkLorTheme.CreateButton("", DarkLorTheme.AccentBlue, width: 130, height: 34);
        _backupBtn.Anchor = AnchorStyles.Right;
        _backupBtn.Margin = Padding.Empty;
        _backupBtn.Enabled = enableVerifiedBackupRestore;
        _backupBtn.Click += async (_, _) => await BackupAsync();
        toolbar.Controls.Add(_lblName, 0, 0);
        toolbar.Controls.Add(new InputFrame(_txtName) { Margin = new Padding(0, 4, 20, 4) }, 1, 0);
        toolbar.Controls.Add(_chkIncludeApps, 2, 0);
        toolbar.Controls.Add(_backupBtn, 3, 0);

        _restoreBtn = DarkLorTheme.CreateButton("", DarkLorTheme.BgSurface, width: 116);
        _restoreBtn.Enabled = enableVerifiedBackupRestore;
        _restoreBtn.Click += async (_, _) =>
        {
            if (IsBusy || SelectedFile is not { } file || _selectedSerial is not { } serial) return;
            var question = IsVi
                ? $"Khôi phục “{file}” lên {serial}?\nDữ liệu hiện tại trên thiết bị có thể bị ghi đè."
                : $"Restore “{file}” to {serial}?\nThis may overwrite current device data.";
            if (MessageBox.Show(this, question, IsVi ? "Xác nhận khôi phục" : "Confirm restore",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes
                && _selectedSerial == serial && SelectedFile == file)
                await RestoreAsync(file, serial);
        };

        _deleteBtn = DarkLorTheme.CreateButton("", DarkLorTheme.BgSurface, width: 90);
        _deleteBtn.Name = "btnDeleteBackup";
        DarkLorTheme.StyleDestructive(_deleteBtn);
        _deleteBtn.Click += (_, _) => DeleteSelectedArchive();

        _refreshBtn = DarkLorTheme.CreateButton("", DarkLorTheme.BgSurface, width: 102);
        _refreshBtn.Click += (_, _) => RefreshList();

        _openFolderBtn = DarkLorTheme.CreateButton("", DarkLorTheme.BgSurface, width: 124);
        _openFolderBtn.Click += (_, _) =>
        {
            var dir = _services?.BackupManager.RootDir;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }
        };

        _grpBackups.Dock = DockStyle.Fill;
        _grpBackups.Margin = Padding.Empty;
        layout.Controls.Add(_grpBackups, 0, 1);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        DarkLorTheme.StyleGrid(_grid);
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 32, MinimumWidth = 172 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 16, MinimumWidth = 100 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 12, MinimumWidth = 112 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 18, MinimumWidth = 170 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { FillWeight = 22, MinimumWidth = 120 });
        _grid.Columns[4].DefaultCellStyle.Font = DarkLorTheme.MonoFont;
        _grid.Paint += (_, e) =>
        {
            if (_grid.Rows.Count != 0) return;
            var body = _grid.ClientRectangle;
            body.Y += _grid.ColumnHeadersHeight;
            body.Height -= _grid.ColumnHeadersHeight;
            if (body.Height < _grid.Font.Height) return;
            var emptyText = IsVi ? "Chưa có bản sao lưu nào." : "No backups yet.";
            TextRenderer.DrawText(e.Graphics, emptyText, DarkLorTheme.UiFont, body,
                DarkLorTheme.TextMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 44,
            ColumnCount = 5, RowCount = 1,
            Padding = new Padding(0, 12, 0, 0),
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _statusLabel = DarkLorTheme.CreateLabel(
            enableVerifiedBackupRestore ? Strings.Get("Msg_Ready") : Strings.Get("Msg_BackupDisabled"),
            muted: true);
        _statusLabel.AutoSize = false;
        _statusLabel.AutoEllipsis = true;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.Margin = Padding.Empty;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        if (!enableVerifiedBackupRestore) _statusLabel.ForeColor = DarkLorTheme.Warning;
        footer.Controls.Add(_statusLabel, 0, 0);
        foreach (var button in new[] { _refreshBtn, _openFolderBtn, _restoreBtn, _deleteBtn })
        {
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            button.Anchor = AnchorStyles.Right;
            button.Margin = new Padding(8, 0, 0, 0);
            footer.Controls.Add(button, footer.ColumnStyles.Count - 1, 0);
        }
        _grpBackups.Controls.Add(_grid);
        _grpBackups.Controls.Add(footer);
        Controls.Add(layout);

        _grid.SelectionChanged += (_, _) => SetBusyUi(IsBusy);
        if (services != null) RefreshList();
        SetBusyUi(false);
        ApplyLocalization();
    }

    public void ApplyLocalization()
    {
        var isVi = IsVi;
        UpdateTargetCaption();
        _lblName.Text = _txtName.AccessibleName = isVi ? "Tên bản sao lưu" : "Backup name";
        _txtName.PlaceholderText = isVi ? "Để trống để dùng số sê-ri và thời gian" : "Leave blank to use the serial number and time";
        _chkIncludeApps.Text = isVi ? "Bao gồm ứng dụng và dữ liệu" : "Include apps and data";
        _backupBtn.Text = isVi ? "Sao lưu" : "Back up";
        _restoreBtn.Text = Strings.Get("Btn_Restore");
        _deleteBtn.Text = isVi ? "Xóa" : "Delete";
        _deleteBtn.AccessibleName = isVi ? "Xóa bản sao lưu đã chọn" : "Delete selected backup";
        _refreshBtn.Text = Strings.Get("Btn_Refresh");
        _openFolderBtn.Text = isVi ? "Mở thư mục" : "Open folder";
        _grpBackups.Text = _grid.AccessibleName = isVi ? "Các bản sao lưu" : "Saved backups";
        _grid.AccessibleDescription = isVi ? "Tệp sao lưu .tar.zst" : "Backup archives (.tar.zst)";
        _grid.Invalidate();
        if (_grid.Columns.Count >= 5)
        {
            _grid.Columns[0].HeaderText = isVi ? "Tên tệp" : "File name";
            _grid.Columns[1].HeaderText = isVi ? "Thiết bị" : "Device";
            _grid.Columns[2].HeaderText = isVi ? "Dung lượng" : "Size";
            _grid.Columns[3].HeaderText = isVi ? "Thời gian tạo" : "Created";
            _grid.Columns[4].HeaderText = "SHA-256";
        }
        if (_statusLabel.Text is "Sẵn sàng" or "Ready")
            _statusLabel.Text = Strings.Get("Msg_Ready");
        else if (!_backupEnabledByConfig && LastResult == null)
            _statusLabel.Text = Strings.Get("Msg_BackupDisabled");
    }

    public void RefreshList()
    {
        if (_services == null) return;
        var dir = _services.BackupManager.RootDir;
        ListedFiles.Clear();
        _grid.Rows.Clear();
        if (!Directory.Exists(dir)) return;

        var files = Directory.GetFiles(dir, "*.tar.zst")
            .Select(p => new FileInfo(p))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .ThenByDescending(fi => fi.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var fi in files)
        {
            ListedFiles.Add(fi.Name);
            var (device, sha) = ReadMetaSummary(fi.FullName + ".meta.json");
            _grid.Rows.Add(
                fi.Name,
                device,
                FormatBytes(fi.Length),
                fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                sha);
        }
    }

    private static (string Device, string Sha256) ReadMetaSummary(string metaPath)
    {
        if (!File.Exists(metaPath)) return ("—", "—");
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
            var root = doc.RootElement;
            var dev = root.TryGetProperty("device", out var dp) ? dp.GetString() ?? "—" : "—";
            var sha = root.TryGetProperty("sha256", out var sp) ? sp.GetString() ?? "—" : "—";
            return (dev, sha);
        }
        catch
        {
            return ("—", "—");
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    private string? SelectedFile
    {
        get
        {
            if (_grid.CurrentRow != null && _grid.CurrentRow.Index >= 0)
                return _grid.CurrentRow.Cells[0].Value?.ToString();
            if (_grid.SelectedRows.Count > 0)
                return _grid.SelectedRows[0].Cells[0].Value?.ToString();
            return null;
        }
    }

    private static string? SanitizeBackupStem(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(t)) return null;
        if (t.EndsWith(".tar.zst", StringComparison.OrdinalIgnoreCase))
            t = t[..^8].Trim();
        foreach (var invalid in Path.GetInvalidFileNameChars())
            t = t.Replace(invalid, '-');
        t = t.Replace('/', '-').Replace('\\', '-').Replace("..", "-");
        return string.IsNullOrWhiteSpace(t) ? null : t;
    }

    private void DeleteSelectedArchive()
    {
        if (_services == null || IsBusy) return;
        var file = SelectedFile;
        if (string.IsNullOrWhiteSpace(file))
        {
            _statusLabel.Text = IsVi ? "Chọn bản sao lưu cần xóa." : "Select a backup to delete.";
            _statusLabel.ForeColor = DarkLorTheme.Warning;
            return;
        }
        var path = Path.Combine(_services.BackupManager.RootDir, file);
        if (!File.Exists(path))
        {
            RefreshList();
            return;
        }
        if (IsHandleCreated &&
            MessageBox.Show(this, IsVi ? $"Xóa bản sao lưu '{file}'?" : $"Delete backup '{file}'?",
                IsVi ? "Xác nhận xóa" : "Confirm deletion", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }
        try
        {
            File.Delete(path);
            var meta = path + ".meta.json";
            if (File.Exists(meta)) File.Delete(meta);
            RefreshList();
            _statusLabel.Text = IsVi ? $"Đã xóa {file}." : $"Deleted {file}.";
            _statusLabel.ForeColor = DarkLorTheme.TextMuted;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = IsVi ? $"Không thể xóa tệp. {ex.Message}" : $"Could not delete the file. {ex.Message}";
            _statusLabel.ForeColor = DarkLorTheme.Danger;
        }
    }

    private void SetBusyUi(bool busy)
    {
        var hasTarget = _services != null && !string.IsNullOrWhiteSpace(_selectedSerial);
        _backupBtn.Enabled = !busy && _backupEnabledByConfig && hasTarget;
        _restoreBtn.Enabled = _backupBtn.Enabled && _grid.CurrentRow != null;
        _deleteBtn.Enabled = !busy && _grid.CurrentRow != null;
        _chkIncludeApps.Enabled = !busy;
        _refreshBtn.Enabled = _openFolderBtn.Enabled = !busy && _services != null;
        _txtName.Enabled = !busy;
    }

    public async Task<OperationResult> BackupAsync(string? serialOverride = null, string? name = null, CancellationToken ct = default)
    {
        if (!_backupEnabledByConfig)
        {
            var disabled = OperationResult.Failed("BACKUP_UNAVAILABLE", Strings.Get("Msg_BackupDisabled"));
            ApplyOutcome(disabled);
            return disabled;
        }
        if (_services == null)
        {
            var unavailable = OperationResult.Failed("DEVICE_BACKEND_UNAVAILABLE", "DEVICE_BACKEND_UNAVAILABLE");
            ApplyOutcome(unavailable);
            return unavailable;
        }
        if (Interlocked.CompareExchange(ref _busyFlag, 1, 0) != 0)
        {
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện tác vụ Sao lưu / Khôi phục khác.");
        }

        SetBusyUi(true);
        try
        {
            var serial = serialOverride ?? _selectedSerial;
            if (string.IsNullOrWhiteSpace(serial))
            {
                var missing = OperationResult.Failed("MISSING_SERIAL", IsVi ? "Chọn một thiết bị." : "Select one device.");
                ApplyOutcome(missing);
                return missing;
            }

            var effectiveName = name ?? SanitizeBackupStem(_txtName.Text);
            _statusLabel.Text = IsVi ? $"Đang sao lưu {serial}…" : $"Backing up {serial}…";
            _statusLabel.ForeColor = DarkLorTheme.AccentBlue;

            var packages = _chkIncludeApps.Checked ? new[] { "__all_user__" } : null;
            var result = await _services.BackupManager.BackupFromDeviceOutcomeAsync(serial, new DeviceBackupRequest(effectiveName, packages), ct);
            ApplyOutcome(result);
            if (result.IsVerified)
            {
                _txtName.Text = string.Empty;
                RefreshList();
            }
            return result;
        }
        catch (Exception ex)
        {
            var failed = OperationResult.Failed("BACKUP_FAILED", ex.Message);
            ApplyOutcome(failed);
            return failed;
        }
        finally
        {
            Interlocked.Exchange(ref _busyFlag, 0);
            SetBusyUi(false);
        }
    }

    public async Task<OperationResult> RestoreAsync(string? fileOverride = null, string? serialOverride = null, CancellationToken ct = default)
    {
        if (!_backupEnabledByConfig)
        {
            var disabled = OperationResult.Failed("RESTORE_UNAVAILABLE", Strings.Get("Msg_BackupDisabled"));
            ApplyOutcome(disabled);
            return disabled;
        }
        if (_services == null)
        {
            var unavailable = OperationResult.Failed("DEVICE_BACKEND_UNAVAILABLE", "DEVICE_BACKEND_UNAVAILABLE");
            ApplyOutcome(unavailable);
            return unavailable;
        }
        var file = fileOverride ?? SelectedFile;
        if (string.IsNullOrWhiteSpace(file))
        {
            var missing = OperationResult.Failed("MISSING_FILENAME", "MISSING_FILENAME");
            ApplyOutcome(missing);
            return missing;
        }
        if (Interlocked.CompareExchange(ref _busyFlag, 1, 0) != 0)
        {
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện tác vụ Sao lưu / Khôi phục khác.");
        }

        SetBusyUi(true);
        try
        {
            var serial = serialOverride ?? _selectedSerial;
            if (string.IsNullOrWhiteSpace(serial))
            {
                var missing = OperationResult.Failed("MISSING_SERIAL", IsVi ? "Chọn một thiết bị." : "Select one device.");
                ApplyOutcome(missing);
                return missing;
            }

            _statusLabel.Text = IsVi ? $"Đang khôi phục '{file}' lên {serial}…" : $"Restoring '{file}' to {serial}…";
            _statusLabel.ForeColor = DarkLorTheme.AccentBlue;

            var path = Path.IsPathRooted(file) ? file : Path.Combine(_services.BackupManager.RootDir, file);
            var result = await _services.BackupManager.RestoreToDeviceOutcomeAsync(serial, path, ct);
            ApplyOutcome(result);
            return result;
        }
        catch (Exception ex)
        {
            var failed = OperationResult.Failed("RESTORE_FAILED", ex.Message);
            ApplyOutcome(failed);
            return failed;
        }
        finally
        {
            Interlocked.Exchange(ref _busyFlag, 0);
            SetBusyUi(false);
        }
    }

    private void ApplyOutcome(OperationResult result)
    {
        LastResult = result;
        _statusLabel.Text = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Unverified => $"{Strings.Get("Outcome_Unverified")} ({result.ErrorCode ?? "NO_PROOF"})",
            OperationOutcome.Accepted => $"{Strings.Get("Outcome_Accepted")} ({Strings.Get("Outcome_Unverified")})",
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        _statusLabel.ForeColor = result.Outcome switch
        {
            OperationOutcome.Verified => DarkLorTheme.Success,
            OperationOutcome.Unverified or OperationOutcome.Accepted => DarkLorTheme.Warning,
            _ => DarkLorTheme.Danger,
        };
    }
}
