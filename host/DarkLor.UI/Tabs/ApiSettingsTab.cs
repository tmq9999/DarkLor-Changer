using DarkLor.Api;
using DarkLor.Core;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// HTTP API toggle + host settings.
public class ApiSettingsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly Label _status;
    private readonly Label _portLabel;
    private DarkLorApiServer? _server;

    public ApiSettingsTab() : this(null) { }

    public ApiSettingsTab(HostServices? services)
    {
        _services = services;
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 120, FlowDirection = FlowDirection.TopDown };
        _status = new Label { Text = Strings.Get("Lbl_ApiStatus"), AutoSize = true };
        _portLabel = new Label { Text = $"Port: {services?.Config.Api.Port ?? 8899}", AutoSize = true };
        var startBtn = new Button { Text = Strings.Get("Btn_StartApi"), Width = 130 };
        startBtn.Click += async (_, _) => await StartApiAsync();
        var stopBtn = new Button { Text = Strings.Get("Btn_StopApi"), Width = 130 };
        stopBtn.Click += async (_, _) => await StopApiAsync();
        panel.Controls.AddRange(new Control[] { _status, _portLabel, startBtn, stopBtn });
        Controls.Add(panel);
    }

    public async Task StartApiAsync()
    {
        if (_services == null || _server != null) return;
        _server = new DarkLorApiServer(_services.Config.Api.Port, _services.Backend, backupManager: _services.BackupManager);
        await _server.StartAsync();
        _services.ApiRunning = true;
        _services.ApiPort = _server.BaseAddress.Port;
        _status.Text = Strings.Get("Lbl_ApiRunning");
        _portLabel.Text = $"Port: {_services.ApiPort}";
    }

    public async Task StopApiAsync()
    {
        if (_server != null)
        {
            await _server.DisposeAsync();
            _server = null;
        }
        if (_services != null) _services.ApiRunning = false;
        _status.Text = Strings.Get("Lbl_ApiStatus");
    }
}
