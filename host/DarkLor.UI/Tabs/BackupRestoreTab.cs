using DarkLor.Core;
using DarkLor.Core.Backup;
using DarkLor.Core.Devices;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class BackupRestoreTab : UserControl
{
    private readonly HostServices? _services;
    private readonly ListBox _list;
    private readonly Button _backupBtn;
    private readonly Button _restoreBtn;
    private readonly Label _statusLabel;

    public List<string> ListedFiles { get; } = new();
    public bool IsBackupButtonEnabled => _backupBtn.Enabled;
    public bool IsRestoreButtonEnabled => _restoreBtn.Enabled;
    public string StatusText => _statusLabel.Text;
    public OperationResult? LastResult { get; private set; }
    public OperationOutcome? LastOutcome => LastResult?.Outcome;

    public BackupRestoreTab() : this(null, enableVerifiedBackupRestore: false) { }

    // Backup/Restore device actions are disabled by default until verified end-to-end
    // on hardware (Stabilization T1). Callers/tests with a verified daemon may opt in.
    public BackupRestoreTab(HostServices? services, bool enableVerifiedBackupRestore = false)
    {
        _services = services;
        _list = new ListBox { Dock = DockStyle.Fill };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 56, AutoScroll = true, WrapContents = false };
        _backupBtn = new Button { Text = Strings.Get("Btn_Backup"), Width = 130, Enabled = enableVerifiedBackupRestore };
        _backupBtn.Click += async (_, _) => await BackupAsync();
        _restoreBtn = new Button { Text = Strings.Get("Btn_Restore"), Width = 130, Enabled = enableVerifiedBackupRestore };
        _restoreBtn.Click += async (_, _) => await RestoreAsync();
        _statusLabel = new Label
        {
            Text = enableVerifiedBackupRestore ? Strings.Get("Msg_Ready") : Strings.Get("Msg_BackupDisabled"),
            AutoSize = true,
            Margin = new Padding(10, 8, 2, 2),
            ForeColor = enableVerifiedBackupRestore ? Color.DarkSlateGray : Color.DarkOrange,
        };
        panel.Controls.Add(_backupBtn);
        panel.Controls.Add(_restoreBtn);
        panel.Controls.Add(_statusLabel);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_list, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);

        if (services != null) RefreshList();
    }

    public void RefreshList()
    {
        if (_services == null) return;
        var dir = _services.BackupManager.RootDir;
        ListedFiles.Clear();
        _list.Items.Clear();
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*.tar.zst").Select(Path.GetFileName).OrderByDescending(x => x))
        {
            ListedFiles.Add(f!);
            _list.Items.Add(f!);
        }
    }

    private string? SelectedFile => _list.SelectedItem?.ToString();

    public async Task<OperationResult> BackupAsync(string? serialOverride = null, string? name = null, CancellationToken ct = default)
    {
        if (!_backupBtn.Enabled)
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
        var serial = serialOverride ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(serial))
        {
            var missing = OperationResult.Failed("MISSING_SERIAL", "MISSING_SERIAL");
            ApplyOutcome(missing);
            return missing;
        }

        _backupBtn.Enabled = false;
        try
        {
            var result = await _services.BackupManager.BackupFromDeviceOutcomeAsync(serial, new DeviceBackupRequest(name), ct);
            ApplyOutcome(result);
            if (result.IsVerified) RefreshList();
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
            _backupBtn.Enabled = true;
        }
    }

    public async Task<OperationResult> RestoreAsync(string? fileOverride = null, string? serialOverride = null, CancellationToken ct = default)
    {
        if (!_restoreBtn.Enabled)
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
        var serial = serialOverride ?? (await _services.DeviceManager.ScanDevicesAsync(ct)).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(serial))
        {
            var missing = OperationResult.Failed("MISSING_SERIAL", "MISSING_SERIAL");
            ApplyOutcome(missing);
            return missing;
        }

        _restoreBtn.Enabled = false;
        try
        {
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
            _restoreBtn.Enabled = true;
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
            OperationOutcome.Verified => Color.DarkGreen,
            OperationOutcome.Unverified or OperationOutcome.Accepted => Color.DarkOrange,
            _ => Color.Firebrick,
        };
    }
}
