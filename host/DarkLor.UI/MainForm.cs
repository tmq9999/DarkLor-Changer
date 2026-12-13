using DarkLor.Core;
using DarkLor.UI.Localization;
using DarkLor.UI.Tabs;

namespace DarkLor.UI;

public class MainForm : Form
{
    private readonly HostServices? _services;
    private readonly TabControl _tabs;
    private readonly DevicesChangeTab _devicesTab;
    private readonly BackupRestoreTab _backupTab;
    private readonly IntegrityAuditTab _integrityTab;
    private readonly AppsScriptsTab _appsTab;
    private readonly ApiSettingsTab _apiTab;
    private readonly Label _deviceCountBadge;
    private readonly Button _apiQuickBtn;
    private readonly ComboBox _langCombo;

    public int TabCount => _tabs.TabPages.Count;
    public DevicesChangeTab DevicesTab => _devicesTab;
    public IntegrityAuditTab IntegrityTab => _integrityTab;
    public ApiSettingsTab ApiTab => _apiTab;

    public MainForm() : this(null, null) { }

    public MainForm(HostServices? services, string? configPath = null)
    {
        _services = services;
        Text = "DarkLor Changer — Rootless ROM Fleet Controller";
        Width = 1360;
        Height = 860;
        MinimumSize = new Size(1120, 720);
        StartPosition = FormStartPosition.CenterScreen;
        DarkLorTheme.StyleControl(this);

        // Top application header bar (brand, online count, quick API toggle, quick Scrcpy, language).
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 52,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(14, 8, 14, 8),
        };
        var titleStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
        };
        var brandLbl = new Label
        {
            Text = "DARKLOR CHANGER",
            Font = DarkLorTheme.FontTitle,
            ForeColor = Color.FromArgb(96, 165, 250),
            AutoSize = true,
            Margin = new Padding(0, 6, 12, 0),
        };
        var subLbl = new Label
        {
            Text = services != null
                ? "Rootless LineageOS 20.0 · 5-Layer Spoofing · Kernel TPROXY"
                : "Read-only (thiếu appsettings.local.json / DARKLOR_AUTH_SECRET)",
            Font = DarkLorTheme.FontUi,
            ForeColor = services != null ? DarkLorTheme.TextMuted : DarkLorTheme.Warning,
            AutoSize = true,
            Margin = new Padding(0, 10, 12, 0),
        };
        titleStack.Controls.Add(brandLbl);
        titleStack.Controls.Add(subLbl);

        var rightBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
        };
        _deviceCountBadge = new Label
        {
            Text = "USB: 0",
            AutoSize = true,
            Font = DarkLorTheme.FontUiBold,
            ForeColor = DarkLorTheme.TextPrimary,
            BackColor = DarkLorTheme.BgElevated,
            Padding = new Padding(10, 6, 10, 6),
            Margin = new Padding(4, 3, 8, 0),
        };
        _apiQuickBtn = DarkLorTheme.CreateButton("API: OFF", DarkLorTheme.BgElevated, height: 32);
        var scrcpyQuickBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_RemoteScreen"), DarkLorTheme.AccentTeal, height: 32);
        _langCombo = DarkLorTheme.CreateCombo(74);
        _langCombo.Items.AddRange(new object[] { "VI", "EN" });
        _langCombo.SelectedIndex = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        _langCombo.SelectedIndexChanged += (_, _) =>
        {
            Strings.CurrentCulture = _langCombo.SelectedIndex == 0 ? "vi-VN" : "en-US";
            UpdateTabTitles();
        };

        rightBar.Controls.AddRange(new Control[] { _deviceCountBadge, _apiQuickBtn, scrcpyQuickBtn, _langCombo });
        header.Controls.Add(rightBar);
        header.Controls.Add(titleStack);

        var divider = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = DarkLorTheme.Border };

        _devicesTab = new DevicesChangeTab(services);
        _backupTab = new BackupRestoreTab(services);
        _integrityTab = new IntegrityAuditTab(services);
        _appsTab = new AppsScriptsTab(services);
        _apiTab = new ApiSettingsTab(services, configPath);

        _devicesTab.DevicesScanned += count =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                _deviceCountBadge.Text = $"USB: {count} online";
                _deviceCountBadge.BackColor = count > 0 ? DarkLorTheme.Success : DarkLorTheme.BgElevated;
            });
        };
        _devicesTab.SelectedDeviceChanged += serial =>
        {
            _integrityTab.SetSelectedSerial(serial);
            _appsTab.SetSelectedSerial(serial);
        };
        _apiTab.ApiStateChanged += (running, port) =>
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke(() =>
            {
                _apiQuickBtn.Text = running ? $"API: ON :{port}" : "API: OFF";
                _apiQuickBtn.BackColor = running ? DarkLorTheme.Success : DarkLorTheme.BgElevated;
            });
        };
        _apiQuickBtn.Click += async (_, _) =>
        {
            if (_services?.ApiRunning == true) await _apiTab.StopApiAsync();
            else await _apiTab.StartApiAsync();
        };
        scrcpyQuickBtn.Click += (_, _) => _devicesTab.LaunchScrcpy();

        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Font = DarkLorTheme.FontUiBold,
            Padding = new Point(14, 6),
        };
        _tabs.TabPages.Add(MakePage("Tab_Devices", _devicesTab));
        _tabs.TabPages.Add(MakePage("Tab_Integrity", _integrityTab));
        _tabs.TabPages.Add(MakePage("Tab_Apps", _appsTab));
        _tabs.TabPages.Add(MakePage("Tab_Backup", _backupTab));
        _tabs.TabPages.Add(MakePage("Tab_Api", _apiTab));

        Controls.Add(_tabs);
        Controls.Add(divider);
        Controls.Add(header);

        Shown += async (_, _) =>
        {
            if (_services != null)
            {
                await _devicesTab.RefreshDevicesAsync();
            }
        };
    }

    private void UpdateTabTitles()
    {
        if (_tabs.TabPages.Count < 5) return;
        _tabs.TabPages[0].Text = Strings.Get("Tab_Devices");
        _tabs.TabPages[1].Text = Strings.Get("Tab_Integrity");
        _tabs.TabPages[2].Text = Strings.Get("Tab_Apps");
        _tabs.TabPages[3].Text = Strings.Get("Tab_Backup");
        _tabs.TabPages[4].Text = Strings.Get("Tab_Api");
    }

    private static TabPage MakePage(string key, Control content)
    {
        content.Dock = DockStyle.Fill;
        var page = new TabPage(Strings.Get(key))
        {
            BackColor = DarkLorTheme.BgWindow,
            ForeColor = DarkLorTheme.TextPrimary,
            Padding = new Padding(6),
        };
        page.Controls.Add(content);
        return page;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _apiTab.StopApiAsync().GetAwaiter().GetResult(); } catch { }
        base.OnFormClosing(e);
    }
}
