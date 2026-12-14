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
    private readonly TextBox _txtName = new();
    private readonly DataGridView _grid = new();
    private readonly Button _backupBtn;
    private readonly Button _restoreBtn;
    private readonly Button _deleteBtn;
    private readonly Button _refreshBtn;
    private readonly Button _openFolderBtn;
    private readonly Label _statusLabel;
    private string? _selectedSerial;
    private int _busyFlag;

    public void SetTargetDevice(string? serial) => _selectedSerial = serial;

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
        Padding = new Padding(8, 6, 8, 6);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(8, 7, 8, 7),
        };

        var lblName = DarkLorTheme.MakeMutedLabel("Tên bản sao lưu:");
        lblName.Margin = new Padding(0, 6, 6, 0);

        _txtName.Width = 230;
        _txtName.PlaceholderText = "Tự động (Serial + ngày giờ)...";
        _txtName.Margin = new Padding(0, 3, 10, 0);
        DarkLorTheme.StyleTextBox(_txtName);

        _backupBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_Backup"), DarkLorTheme.AccentBlue, width: 128, height: 30);
        _backupBtn.Enabled = enableVerifiedBackupRestore;
        _backupBtn.Click += async (_, _) => await BackupAsync();

        _restoreBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_Restore"), DarkLorTheme.BgElevated, width: 128, height: 30);
        _restoreBtn.Enabled = enableVerifiedBackupRestore;
        _restoreBtn.Click += async (_, _) => await RestoreAsync();

        _deleteBtn = DarkLorTheme.CreateButton("Xóa bản chọn", DarkLorTheme.BgElevated, width: 132, height: 30);
        _deleteBtn.Click += (_, _) => DeleteSelectedArchive();

        _refreshBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_Refresh"), DarkLorTheme.BgElevated, width: 100, height: 30);
        _refreshBtn.Click += (_, _) => RefreshList();

        _openFolderBtn = DarkLorTheme.CreateButton("Mở thư mục", DarkLorTheme.BgElevated, width: 118, height: 30);
        _openFolderBtn.Click += (_, _) =>
        {
            var dir = _services?.BackupManager.RootDir;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }
        };

        toolbar.Controls.AddRange(new Control[]
        {
            lblName, _txtName, _backupBtn, _restoreBtn, _deleteBtn, _refreshBtn, _openFolderBtn,
        });

        var grp = DarkLorTheme.CreateGroup("Danh sách bản sao lưu danh tính và chứng chỉ (.tar.zst — định dạng darklor-v1)");
        grp.Dock = DockStyle.Fill;
        grp.Margin = new Padding(0, 6, 0, 6);

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.MultiSelect = false;
        DarkLorTheme.StyleGrid(_grid);
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Tên file", FillWeight = 28 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Thiết bị", FillWeight = 16 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Dung lượng", FillWeight = 11 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Thời gian tạo", FillWeight = 17 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "SHA-256", FillWeight = 28 });
        grp.Controls.Add(_grid);

        var statusPanel = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 32,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(10, 6, 10, 4),
        };
        _statusLabel = DarkLorTheme.CreateLabel(
            enableVerifiedBackupRestore ? Strings.Get("Msg_Ready") : Strings.Get("Msg_BackupDisabled"),
            bold: true);
        _statusLabel.ForeColor = enableVerifiedBackupRestore ? DarkLorTheme.Success : DarkLorTheme.Warning;
        statusPanel.Controls.Add(_statusLabel);

        Controls.Add(grp);
        Controls.Add(statusPanel);
        Controls.Add(toolbar);

        if (services != null) RefreshList();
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
            _statusLabel.Text = "Chưa chọn file sao lưu để xóa.";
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
            MessageBox.Show(this, $"Xóa bản sao lưu '{file}'?", "Xác nhận xóa", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }
        try
        {
            File.Delete(path);
            var meta = path + ".meta.json";
            if (File.Exists(meta)) File.Delete(meta);
            RefreshList();
            _statusLabel.Text = $"Đã xóa {file}.";
            _statusLabel.ForeColor = DarkLorTheme.TextMuted;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = $"Lỗi xóa file: {ex.Message}";
            _statusLabel.ForeColor = DarkLorTheme.Danger;
        }
    }

    private void SetBusyUi(bool busy)
    {
        _backupBtn.Enabled = !busy && _backupEnabledByConfig;
        _restoreBtn.Enabled = !busy && _backupEnabledByConfig;
        _deleteBtn.Enabled = !busy;
        _refreshBtn.Enabled = !busy;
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
            var serial = serialOverride ?? _selectedSerial ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(serial))
            {
                var missing = OperationResult.Failed("MISSING_SERIAL", "MISSING_SERIAL");
                ApplyOutcome(missing);
                return missing;
            }

            var effectiveName = name ?? SanitizeBackupStem(_txtName.Text);
            _statusLabel.Text = $"Đang sao lưu [{serial}]...";
            _statusLabel.ForeColor = DarkLorTheme.AccentBlue;

            var result = await _services.BackupManager.BackupFromDeviceOutcomeAsync(serial, new DeviceBackupRequest(effectiveName), ct);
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
            var serial = serialOverride ?? _selectedSerial ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(serial))
            {
                var missing = OperationResult.Failed("MISSING_SERIAL", "MISSING_SERIAL");
                ApplyOutcome(missing);
                return missing;
            }

            _statusLabel.Text = $"Đang khôi phục '{file}' lên [{serial}]...";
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
