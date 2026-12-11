using DarkLor.Core;
using DarkLor.Core.Automation;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

public class AppsScriptsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly TextBox _scriptBox;

    public AppsScriptsTab() : this(null) { }

    public AppsScriptsTab(HostServices? services)
    {
        _services = services;
        _scriptBox = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10) };
        var panel = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48 };
        var installBtn = new Button { Text = Strings.Get("Btn_Install"), Width = 170 };
        installBtn.Click += async (_, _) => await InstallDialogAsync();
        var runBtn = new Button { Text = Strings.Get("Btn_RunScript"), Width = 140 };
        runBtn.Click += async (_, _) => await RunScriptAsync();
        panel.Controls.Add(installBtn);
        panel.Controls.Add(runBtn);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(_scriptBox, 0, 0);
        layout.Controls.Add(panel, 0, 1);
        Controls.Add(layout);
    }

    public async Task<bool> InstallAsync(string apkPath, string serial)
    {
        if (_services == null) return false;
        var installer = new AppInstallerService(_services.Backend.TransportFor(serial));
        return await installer.InstallAsync(serial, apkPath, CancellationToken.None);
    }

    private async Task InstallDialogAsync()
    {
        using var dlg = new OpenFileDialog { Filter = "APK/XAPK|*.apk;*.xapk;*.apkm;*.apks" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var serial = _services != null ? (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault() : null;
        if (serial != null) await InstallAsync(dlg.FileName, serial);
    }

    private async Task RunScriptAsync()
    {
        if (_services == null) return;
        var serial = (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
        if (serial == null) return;
        var runner = new ScriptRunnerService(_services.Backend.TransportFor(serial));
        await runner.ExecuteAsync(serial, _scriptBox.Text, CancellationToken.None);
    }
}
