using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class BackupRestoreTab : UserControl
{
    private readonly HostServices? _services;
    private readonly ListBox _list;

    public List<string> ListedFiles { get; } = new();

    public BackupRestoreTab() : this(null) { }

    public BackupRestoreTab(HostServices? services)
    {
        _services = services;
        _list = new ListBox { Dock = DockStyle.Fill };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        var backupBtn = new Button { Text = Strings.Get("Btn_Backup"), Width = 130 };
        backupBtn.Click += async (_, _) => await BackupAsync();
        var restoreBtn = new Button { Text = Strings.Get("Btn_Restore"), Width = 130 };
        restoreBtn.Click += async (_, _) => await RestoreAsync();
        panel.Controls.Add(backupBtn);
        panel.Controls.Add(restoreBtn);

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

    private async Task BackupAsync()
    {
        if (_services == null) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        await _services.BackupManager.BackupFromDeviceAsync(serial, new DarkLor.Core.Backup.DeviceBackupRequest(null), CancellationToken.None);
        RefreshList();
    }

    private async Task RestoreAsync()
    {
        if (_services == null) return;
        var file = SelectedFile;
        if (file == null) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        var path = Path.Combine(_services.BackupManager.RootDir, file);
        await _services.BackupManager.RestoreToDeviceAsync(serial, path, CancellationToken.None);
    }
}
