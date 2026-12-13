using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using DarkLor.Core;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Proxy;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

/// <summary>
/// Fleet device manager + full identity-change control center matching and surpassing MiChangerPro:
/// multi-device batch selection, 4,091-device Brand/OS/Model filter, 217-country/1,521-carrier picker,
/// Lat/Lon/Timezone + auto-Geo from Proxy IP, Kernel TPROXY SOCKS5/HTTP, hot SIM/Location/Battery,
/// custom Wipe/Uninstall packages, live Profile Inspector, Scrcpy screen mirror, and activity log.
/// </summary>
public class DevicesChangeTab : UserControl
{
    private const string AllOption = "All";
    private const string RandomOption = "Random";

    private readonly HostServices? _services;
    private readonly CatalogRepository? _catalog;
    private readonly ProxyGeoService _geoService = new();
    private ProfileCoherenceGenerator? _generator;

    // Fleet grid
    private readonly DataGridView _grid;
    private readonly TextBox _logBox;

    // Device filter controls
    private readonly ComboBox _brandCombo;
    private readonly ComboBox _osCombo;
    private readonly ComboBox _modelCombo;
    private readonly ComboBox _sdkCombo;
    private readonly ComboBox _wipeCombo;
    private readonly TextBox _wipePackagesBox;
    private readonly TextBox _uninstallPackagesBox;

    // SIM / Country / Carrier / Location / Battery controls
    private readonly ComboBox _countryCombo;
    private readonly ComboBox _carrierCombo;
    private readonly TextBox _latBox;
    private readonly TextBox _lonBox;
    private readonly TextBox _tzBox;
    private readonly NumericUpDown _batteryPctNum;
    private readonly NumericUpDown _batteryTempNum;
    private readonly CheckBox _hideUsbCheck;

    // Proxy controls
    private readonly ComboBox _proxySchemeCombo;
    private readonly TextBox _proxyBox;
    private readonly CheckBox _failClosedCheck;
    private readonly CheckBox _applyProxyOnChangeCheck;
    private readonly CheckBox _autoGeoProxyCheck;

    // Inspector & status
    private readonly TextBox _inspectorBox;
    private readonly Label _proxyBadge;
    private readonly Label _statusLabel;
    private readonly Button _changeBtn;
    private readonly Button _randomChangeBtn;
    private readonly Button _clearProxyBtn;
    private readonly Button _refreshBtn;
    private readonly List<string> _progressLog = new();
    private readonly List<CountryItem> _countries = new();
    private readonly List<DeviceCatalogEntry> _filteredModels = new();
    private bool _suppressFilterEvents;

    public List<string> DeviceRows { get; } = new();
    public IReadOnlyList<string> ProgressLog => _progressLog;
    public ProfileV1? LastGeneratedProfile { get; private set; }
    public OperationResult? LastChangeResult { get; private set; }
    public string LastStatusText => _statusLabel.Text;
    public string ProxyBadgeText => _proxyBadge.Text;

    public event Action<int>? DevicesScanned;
    public event Action<string?>? SelectedDeviceChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TimeSpan BootTimeout { get; set; } = TimeSpan.FromMinutes(3);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedSdkMode
    {
        get => _sdkCombo.SelectedItem?.ToString() ?? "strict_match";
        set
        {
            if (ProfileCoherenceGenerator.TryParseSdkSpoofMode(value, out var mode))
            {
                var wire = ProfileCoherenceGenerator.FormatSdkSpoofMode(mode);
                var idx = _sdkCombo.Items.IndexOf(wire);
                if (idx >= 0) _sdkCombo.SelectedIndex = idx;
            }
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedWipeMode
    {
        get => _wipeCombo.SelectedItem?.ToString() ?? "standard";
        set
        {
            var idx = _wipeCombo.Items.IndexOf(value);
            if (idx >= 0) _wipeCombo.SelectedIndex = idx;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedBrand
    {
        get => _brandCombo.SelectedItem is string s && s != AllOption ? s : null;
        set
        {
            var target = string.IsNullOrWhiteSpace(value) ? AllOption : value;
            var idx = _brandCombo.Items.IndexOf(target);
            if (idx >= 0) _brandCombo.SelectedIndex = idx;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedOs
    {
        get => _osCombo.SelectedItem is string s && s != AllOption ? s : null;
        set
        {
            var target = string.IsNullOrWhiteSpace(value) ? AllOption : value;
            var idx = _osCombo.Items.IndexOf(target);
            if (idx >= 0) _osCombo.SelectedIndex = idx;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedModel
    {
        get
        {
            if (_modelCombo.SelectedItem is ModelItem mi) return mi.Model;
            var txt = _modelCombo.Text?.Trim();
            if (string.IsNullOrEmpty(txt) || txt.Equals(AllOption, StringComparison.OrdinalIgnoreCase)) return null;
            var matched = _filteredModels.FirstOrDefault(d =>
                d.Model.Equals(txt, StringComparison.OrdinalIgnoreCase) ||
                FormatModelLabel(d).Equals(txt, StringComparison.OrdinalIgnoreCase));
            return matched?.Model;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedCountryIso
    {
        get => (_countryCombo.SelectedItem as CountryItem)?.Iso ?? "us";
        set
        {
            var idx = _countries.FindIndex(c => c.Iso.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0 && idx < _countryCombo.Items.Count) _countryCombo.SelectedIndex = idx;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? SelectedCarrier
        => _carrierCombo.SelectedItem is CarrierItem ci ? ci.CarrierName : null;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ProxyInput
    {
        get => _proxyBox.Text.Trim();
        set => _proxyBox.Text = value ?? string.Empty;
    }

    public DevicesChangeTab() : this(null, null) { }

    public DevicesChangeTab(HostServices? services, ProfileCoherenceGenerator? generator = null)
    {
        _services = services;
        _generator = generator;
        try { _catalog = new CatalogRepository(); } catch { _catalog = null; }
        if (_generator == null && _catalog != null)
            _generator = new ProfileCoherenceGenerator(_catalog);

        DarkLorTheme.StyleControl(this);

        // === TOP: Device Fleet Table + Toolbar ===
        var fleetPanel = new Panel { Dock = DockStyle.Fill, BackColor = DarkLorTheme.BgWindow };

        var fleetToolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(6, 4, 6, 4),
            WrapContents = false,
        };
        _refreshBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_Refresh"), DarkLorTheme.AccentBlue, height: 30);
        _refreshBtn.Click += async (_, _) => await RefreshDevicesAsync();
        var selectAllBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_SelectAll"), height: 30);
        selectAllBtn.Click += (_, _) => SetAllChecks(true);
        var selectNoneBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_SelectNone"), height: 30);
        selectNoneBtn.Click += (_, _) => SetAllChecks(false);
        var scrcpyBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_RemoteScreen"), DarkLorTheme.AccentTeal, height: 30);
        scrcpyBtn.Click += (_, _) => LaunchScrcpy();
        _proxyBadge = DarkLorTheme.CreateLabel($"{Strings.Get("Lbl_ProxyStatus")}: —", bold: true);
        _proxyBadge.ForeColor = Color.FromArgb(74, 222, 128);
        _proxyBadge.Margin = new Padding(12, 7, 8, 0);
        _statusLabel = DarkLorTheme.CreateLabel(Strings.Get("Msg_Ready"), muted: false, bold: true);
        _statusLabel.Margin = new Padding(8, 7, 4, 0);

        fleetToolbar.Controls.AddRange(new Control[] { _refreshBtn, selectAllBtn, selectNoneBtn, scrcpyBtn, _proxyBadge, _statusLabel });

        _grid = new DataGridView { Dock = DockStyle.Fill, AutoGenerateColumns = false };
        DarkLorTheme.StyleGrid(_grid);
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "✓", Name = "Select", Width = 36, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, ReadOnly = false });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Serial", Name = "Serial", FillWeight = 16, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Active Model", Name = "Model", FillWeight = 22, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Proxy", Name = "Proxy", FillWeight = 10, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Keybox", Name = "Keybox", FillWeight = 10, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "PIF", Name = "PIF", FillWeight = 8, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Status", Name = "Status", FillWeight = 12, ReadOnly = true });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Progress", Name = "Progress", FillWeight = 22, ReadOnly = true });
        _grid.SelectionChanged += (_, _) => SelectedDeviceChanged?.Invoke(SelectedSerial);
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) LaunchScrcpy(); };
        _grid.ContextMenuStrip = BuildGridContextMenu();

        fleetPanel.Controls.Add(_grid);
        fleetPanel.Controls.Add(fleetToolbar);

        // === BOTTOM WORKSPACE: 3-Column MiChanger-Pro+ Config + Profile Inspector + Action Bar ===
        var configScroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = DarkLorTheme.BgWindow };
        var configGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 415,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = DarkLorTheme.BgWindow,
            Padding = new Padding(2),
        };
        configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        configGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        configGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 286));
        configGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 122));

        // -- Group 1: Device Filter --
        var grpDevice = DarkLorTheme.CreateGroup(Strings.Get("Grp_DeviceFilter"));
        grpDevice.Dock = DockStyle.Fill;
        var devTbl = MakeFormTable();
        _brandCombo = DarkLorTheme.CreateCombo(210);
        _osCombo = DarkLorTheme.CreateCombo(210);
        _modelCombo = DarkLorTheme.CreateCombo(210, ComboBoxStyle.DropDown);
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            _modelCombo.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
            _modelCombo.AutoCompleteSource = AutoCompleteSource.ListItems;
        }
        _sdkCombo = DarkLorTheme.CreateCombo(210);
        _sdkCombo.Items.AddRange(new object[] { "strict_match", "downward_full", "upward_safe", "pin_a13" });
        _sdkCombo.SelectedIndex = 0;
        _wipeCombo = DarkLorTheme.CreateCombo(210);
        _wipeCombo.Items.AddRange(new object[] { "lite", "standard", "deep", "factory_reset" });
        _wipeCombo.SelectedIndex = 1;
        _wipePackagesBox = DarkLorTheme.CreateTextBox("com.app1, com.app2", 210);
        _uninstallPackagesBox = DarkLorTheme.CreateTextBox("pkg.to.uninstall", 210);

        AddFormRow(devTbl, 0, Strings.Get("Lbl_Brand"), _brandCombo);
        AddFormRow(devTbl, 1, Strings.Get("Lbl_Os"), _osCombo);
        AddFormRow(devTbl, 2, Strings.Get("Lbl_Model"), _modelCombo);
        AddFormRow(devTbl, 3, Strings.Get("Lbl_SdkMode"), _sdkCombo);
        AddFormRow(devTbl, 4, Strings.Get("Lbl_WipeMode"), _wipeCombo);
        AddFormRow(devTbl, 5, Strings.Get("Lbl_WipePackages"), _wipePackagesBox);
        AddFormRow(devTbl, 6, "Uninstall gói", _uninstallPackagesBox);
        grpDevice.Controls.Add(devTbl);

        // -- Group 2: SIM, Country, Carrier, Location, Battery --
        var grpSim = DarkLorTheme.CreateGroup(Strings.Get("Grp_SimLocation"));
        grpSim.Dock = DockStyle.Fill;
        var simTbl = MakeFormTable();
        _countryCombo = DarkLorTheme.CreateCombo(210);
        _carrierCombo = DarkLorTheme.CreateCombo(210);
        _latBox = DarkLorTheme.CreateTextBox("Auto (theo Quốc gia/IP)", 210);
        _lonBox = DarkLorTheme.CreateTextBox("Auto (theo Quốc gia/IP)", 210);
        _tzBox = DarkLorTheme.CreateTextBox("Auto (e.g. America/New_York)", 210);

        var batFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = new Padding(0) };
        _batteryPctNum = DarkLorTheme.CreateNumeric(5, 100, 72, 62);
        _batteryTempNum = DarkLorTheme.CreateNumeric(15, 48, 30, 58);
        _hideUsbCheck = DarkLorTheme.CreateCheckBox("Ẩn sạc USB", true);
        batFlow.Controls.AddRange(new Control[] { DarkLorTheme.CreateLabel("%:"), _batteryPctNum, DarkLorTheme.CreateLabel("°C:"), _batteryTempNum, _hideUsbCheck });

        var hotBtnFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent, Margin = new Padding(0, 2, 0, 0) };
        var simOnlyBtn = DarkLorTheme.CreateButton("Đổi SIM", height: 28);
        simOnlyBtn.Padding = new Padding(7, 0, 7, 0);
        simOnlyBtn.Click += async (_, _) => await ChangeSimOnlyAsync();
        var locOnlyBtn = DarkLorTheme.CreateButton("Đổi Vị trí", height: 28);
        locOnlyBtn.Padding = new Padding(7, 0, 7, 0);
        locOnlyBtn.Click += async (_, _) => await ChangeLocationOnlyAsync();
        var batBtn = DarkLorTheme.CreateButton("Đổi Pin", height: 28);
        batBtn.Padding = new Padding(7, 0, 7, 0);
        batBtn.Click += async (_, _) => await ApplyBatteryAsync();
        hotBtnFlow.Controls.AddRange(new Control[] { simOnlyBtn, locOnlyBtn, batBtn });

        AddFormRow(simTbl, 0, Strings.Get("Lbl_Country"), _countryCombo);
        AddFormRow(simTbl, 1, Strings.Get("Lbl_Carrier"), _carrierCombo);
        AddFormRow(simTbl, 2, Strings.Get("Lbl_Lat"), _latBox);
        AddFormRow(simTbl, 3, Strings.Get("Lbl_Lon"), _lonBox);
        AddFormRow(simTbl, 4, Strings.Get("Lbl_Timezone"), _tzBox);
        AddFormRow(simTbl, 5, "Pin giả lập", batFlow);
        AddFormRow(simTbl, 6, "Hot-update", hotBtnFlow);
        grpSim.Controls.Add(simTbl);

        // -- Group 3: Profile Inspector + Proxy --
        var grpInspector = DarkLorTheme.CreateGroup(Strings.Get("Grp_ProfileInfo"));
        grpInspector.Dock = DockStyle.Fill;
        _inspectorBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkLorTheme.BgInput,
            ForeColor = Color.FromArgb(186, 230, 253),
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkLorTheme.FontMono,
            Text = "Bấm 'Random xem trước' hoặc 'ĐỔI DANH TÍNH' để xem chi tiết hồ sơ 5 lớp (Build, SoC, GPU, IMEI/SIM, MAC, Geo).",
        };
        grpInspector.Controls.Add(_inspectorBox);

        // -- Row 2: Proxy Bar spanning 2 columns + Activity Log in column 3 --
        var grpProxy = DarkLorTheme.CreateGroup(Strings.Get("Grp_Proxy"));
        grpProxy.Dock = DockStyle.Fill;
        var proxyWrap = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, BackColor = Color.Transparent };
        var proxyRow1 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, BackColor = Color.Transparent };
        _proxySchemeCombo = DarkLorTheme.CreateCombo(84);
        _proxySchemeCombo.Items.AddRange(new object[] { "socks5", "http" });
        _proxySchemeCombo.SelectedIndex = 0;
        _proxyBox = DarkLorTheme.CreateTextBox("host:port hoặc host:port:user:pass", 280, mono: true);
        var setProxyBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_SetProxy"), DarkLorTheme.AccentTeal, height: 30);
        setProxyBtn.Click += async (_, _) => await SetProxyAsync();
        _clearProxyBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_ClearProxy"), DarkLorTheme.Warning, height: 30);
        _clearProxyBtn.Click += async (_, _) => await ClearProxyAsync();
        var checkProxyBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_CheckProxy"), height: 30);
        checkProxyBtn.Click += async (_, _) => await CheckProxyGeoAsync();
        proxyRow1.Controls.AddRange(new Control[] { _proxySchemeCombo, _proxyBox, setProxyBtn, _clearProxyBtn, checkProxyBtn });

        var proxyRow2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, BackColor = Color.Transparent };
        _failClosedCheck = DarkLorTheme.CreateCheckBox("Fail-closed (chặn rò rỉ IP thật)", true);
        _applyProxyOnChangeCheck = DarkLorTheme.CreateCheckBox("Áp dụng Proxy khi Đổi danh tính", false);
        _autoGeoProxyCheck = DarkLorTheme.CreateCheckBox("Auto Lat/Lon/Timezone theo IP Proxy", true);
        proxyRow2.Controls.AddRange(new Control[] { _failClosedCheck, _applyProxyOnChangeCheck, _autoGeoProxyCheck });

        proxyWrap.Controls.Add(proxyRow1, 0, 0);
        proxyWrap.Controls.Add(proxyRow2, 0, 1);
        grpProxy.Controls.Add(proxyWrap);

        var grpLog = DarkLorTheme.CreateGroup("Nhật ký hoạt động (Live Log)");
        grpLog.Dock = DockStyle.Fill;
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkLorTheme.BgInput,
            ForeColor = DarkLorTheme.TextMuted,
            BorderStyle = BorderStyle.None,
            Font = DarkLorTheme.FontMono,
            Height = 76,
        };
        grpLog.Controls.Add(_logBox);

        configGrid.Controls.Add(grpDevice, 0, 0);
        configGrid.Controls.Add(grpSim, 1, 0);
        configGrid.Controls.Add(grpInspector, 2, 0);
        configGrid.Controls.Add(grpProxy, 0, 1);
        configGrid.SetColumnSpan(grpProxy, 2);
        configGrid.Controls.Add(grpLog, 2, 1);
        configScroll.Controls.Add(configGrid);

        // === PRIMARY ACTION BAR ===
        var actionBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 52,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(8, 8, 8, 8),
            WrapContents = false,
            AutoScroll = true,
        };
        _changeBtn = DarkLorTheme.CreateButton($"⚡ {Strings.Get("Btn_Change")}", DarkLorTheme.AccentBlue, height: 36);
        _changeBtn.Click += async (_, _) => await ChangeAsync();
        _randomChangeBtn = DarkLorTheme.CreateButton($"🎲 {Strings.Get("Btn_RandomChange")}", DarkLorTheme.Success, height: 36);
        _randomChangeBtn.Click += async (_, _) => await RandomAndChangeAsync();
        var previewBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_RandomPreview"), height: 36);
        previewBtn.Click += (_, _) => PreviewRandomProfile();
        var wipeOnlyBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_WipeOnly"), DarkLorTheme.Danger, height: 36);
        wipeOnlyBtn.Click += async (_, _) => await WipeOnlyAsync();
        actionBar.Controls.AddRange(new Control[] { _changeBtn, _randomChangeBtn, previewBtn, wipeOnlyBtn });

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 5,
            BackColor = DarkLorTheme.Border,
            Panel1MinSize = 25,
            Panel2MinSize = 25,
        };
        split.Panel1.BackColor = DarkLorTheme.BgWindow;
        split.Panel2.BackColor = DarkLorTheme.BgWindow;
        split.Panel1.Controls.Add(fleetPanel);
        split.Panel2.Controls.Add(configScroll);
        split.Panel2.Controls.Add(actionBar);
        Controls.Add(split);

        PopulateCatalogCombos();
        _brandCombo.SelectedIndexChanged += (_, _) => { if (!_suppressFilterEvents) RefreshModelCombo(); };
        _osCombo.SelectedIndexChanged += (_, _) => { if (!_suppressFilterEvents) RefreshModelCombo(); };
        _countryCombo.SelectedIndexChanged += (_, _) => { if (!_suppressFilterEvents) RefreshCarrierCombo(); };

        Load += (_, _) =>
        {
            if (split.Height > 420)
                split.SplitterDistance = Math.Clamp(split.Height - 472, 165, 270);
        };
    }

    private ContextMenuStrip BuildGridContextMenu()
    {
        var menu = new ContextMenuStrip { BackColor = DarkLorTheme.BgElevated, ForeColor = DarkLorTheme.TextPrimary };
        menu.Items.Add(Strings.Get("Btn_RemoteScreen"), null, (_, _) => LaunchScrcpy());
        menu.Items.Add(Strings.Get("Btn_Change"), null, async (_, _) => await ChangeAsync());
        menu.Items.Add(Strings.Get("Btn_ChangeSimOnly"), null, async (_, _) => await ChangeSimOnlyAsync());
        menu.Items.Add(Strings.Get("Btn_ChangeLocOnly"), null, async (_, _) => await ChangeLocationOnlyAsync());
        menu.Items.Add(Strings.Get("Btn_ClearProxy"), null, async (_, _) => await ClearProxyAsync());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Copy Serial", null, (_, _) =>
        {
            var s = SelectedSerial;
            if (!string.IsNullOrEmpty(s)) try { Clipboard.SetText(s); } catch { }
        });
        menu.Items.Add("Reboot (ADB)", null, async (_, _) =>
        {
            var s = SelectedSerial;
            if (s != null && _services != null)
            {
                AppendLog($"[{s}] ADB reboot...");
                try { await _services.Backend.TransportFor(s).RunAsync(s, "reboot", CancellationToken.None); }
                catch (Exception ex) { AppendLog($"[{s}] Reboot error: {ex.Message}"); }
            }
        });
        return menu;
    }

    private void PopulateCatalogCombos()
    {
        _suppressFilterEvents = true;
        try
        {
            _brandCombo.Items.Clear();
            _brandCombo.Items.Add(AllOption);
            _osCombo.Items.Clear();
            _osCombo.Items.Add(AllOption);

            if (_catalog != null)
            {
                foreach (var b in _catalog.Devices.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    _brandCombo.Items.Add(b);
                foreach (var os in _catalog.Devices.Select(d => d.Release).Distinct().OrderByDescending(x => int.TryParse(x, out var n) ? n : 0))
                    _osCombo.Items.Add(os);
            }
            _brandCombo.SelectedIndex = 0;
            _osCombo.SelectedIndex = 0;

            _countries.Clear();
            _countryCombo.Items.Clear();
            if (_catalog != null)
            {
                string[] pinned = ["us", "vn", "kr", "gb", "jp", "de", "sg", "ca", "au", "fr"];
                var all = _catalog.Carriers
                    .GroupBy(c => c.CountryIso.ToLowerInvariant())
                    .Select(g => new CountryItem(g.Key, g.First().CountryName))
                    .OrderBy(c =>
                    {
                        var idx = Array.IndexOf(pinned, c.Iso);
                        return idx >= 0 ? idx : 100;
                    })
                    .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _countries.AddRange(all);
                foreach (var c in all) _countryCombo.Items.Add(c);
            }
            if (_countryCombo.Items.Count == 0)
            {
                var us = new CountryItem("us", "United States");
                _countries.Add(us);
                _countryCombo.Items.Add(us);
            }
            _countryCombo.SelectedIndex = 0;
        }
        finally
        {
            _suppressFilterEvents = false;
        }

        RefreshModelCombo();
        RefreshCarrierCombo();
    }

    private void RefreshModelCombo()
    {
        var brand = SelectedBrand;
        var os = SelectedOs;
        _filteredModels.Clear();
        _modelCombo.BeginUpdate();
        try
        {
            _modelCombo.Items.Clear();
            _modelCombo.Items.Add(AllOption);
            if (_catalog != null)
            {
                var q = _catalog.Devices.Where(d =>
                    (brand == null || d.Brand.Equals(brand, StringComparison.OrdinalIgnoreCase)) &&
                    (os == null || d.Release == os));
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var d in q.OrderBy(d => d.Brand).ThenBy(d => d.MarketName))
                {
                    if (!seen.Add($"{d.Brand}|{d.Model}|{d.Release}")) continue;
                    _filteredModels.Add(d);
                    _modelCombo.Items.Add(new ModelItem(d.Model, FormatModelLabel(d)));
                }
            }
            _modelCombo.SelectedIndex = 0;
        }
        finally
        {
            _modelCombo.EndUpdate();
        }
    }

    private void RefreshCarrierCombo()
    {
        var iso = SelectedCountryIso;
        _carrierCombo.BeginUpdate();
        try
        {
            _carrierCombo.Items.Clear();
            _carrierCombo.Items.Add(RandomOption);
            if (_catalog != null)
            {
                var carriers = _catalog.Carriers
                    .Where(c => c.CountryIso.Equals(iso, StringComparison.OrdinalIgnoreCase))
                    .GroupBy(c => $"{c.CarrierName}|{c.OperatorNumeric}", StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .OrderBy(c => c.CarrierName, StringComparer.OrdinalIgnoreCase);
                foreach (var c in carriers)
                    _carrierCombo.Items.Add(new CarrierItem(c.CarrierName, $"{c.CarrierName} ({c.OperatorNumeric})"));
            }
            _carrierCombo.SelectedIndex = 0;
        }
        finally
        {
            _carrierCombo.EndUpdate();
        }
    }

    private void SetAllChecks(bool check)
    {
        if (IsDisposed || !IsHandleCreated) return;
        foreach (DataGridViewRow r in _grid.Rows) r.Cells[0].Value = check;
    }

    public async Task RefreshDevicesAsync()
    {
        if (_services == null) return;
        var serials = await _services.DeviceManager.ScanDevicesAsync();
        DeviceRows.Clear();
        DeviceRows.AddRange(serials);
        DevicesScanned?.Invoke(serials.Count);

        if (!IsDisposed && IsHandleCreated)
        {
            _grid.Rows.Clear();
            foreach (var s in serials)
                _grid.Rows.Add(true, s, "—", "—", "—", "—", "online", "—");

            SelectedDeviceChanged?.Invoke(SelectedSerial);
            AppendLog($"Quét USB: tìm thấy {serials.Count} thiết bị.");

            // Best-effort live darklord STATUS readback per online device.
            foreach (var s in serials)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1800));
                    var st = await _services.Backend.StatusAsync(s, cts.Token);
                    var model = st.TryGetValue("brand", out var br) && st.TryGetValue("model", out var mo)
                        ? $"{br} {mo}"
                        : (st.TryGetValue("model", out var m2) ? m2 : "—");
                    var proxy = st.TryGetValue("proxy_active", out var pa) && pa == "true" ? "ON" : "off";
                    var kb = st.TryGetValue("keybox_present", out var kp) && kp == "true" ? "Yes" : "No";
                    var pif = st.TryGetValue("pif_present", out var pp) && pp == "true" ? "Yes" : "No";
                    UpdateRowFull(s, model, proxy, kb, pif, "ready", "darklord OK", checkedState: true);
                }
                catch
                {
                    UpdateRowFull(s, null, null, null, null, "online", "daemon n/a", checkedState: false);
                }
            }
        }
    }

    private string? SelectedSerial
    {
        get
        {
            if (IsHandleCreated && _grid.SelectedRows.Count > 0)
                return _grid.SelectedRows[0].Cells[1].Value?.ToString();
            return DeviceRows.Count > 0 ? DeviceRows[0] : null;
        }
    }

    private List<string> GetTargetSerials()
    {
        if (IsHandleCreated && _grid.Rows.Count > 0)
        {
            var ticked = new List<string>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.Cells[0].Value is true && row.Cells[1].Value is string s && !string.IsNullOrWhiteSpace(s))
                    ticked.Add(s);
            }
            if (ticked.Count > 0) return ticked;
        }
        var sel = SelectedSerial;
        return sel != null ? [sel] : [];
    }

    public ProfileV1 PreviewRandomProfile()
    {
        var profile = GenerateCurrentProfile();
        LastGeneratedProfile = profile;
        RenderProfileInspector(profile);
        AppendLog($"Preview: {profile.Build.Brand} {profile.Build.Model} (Android {profile.Build.Release}, {profile.Telephony.SimOperatorName}/{profile.Telephony.SimCountryIso})");
        return profile;
    }

    private ProfileV1 GenerateCurrentProfile(bool ignoreDeviceFilter = false)
    {
        _generator ??= _catalog != null ? new ProfileCoherenceGenerator(_catalog) : new ProfileCoherenceGenerator();
        var sdkText = _sdkCombo.SelectedItem?.ToString();
        if (!ProfileCoherenceGenerator.TryParseSdkSpoofMode(sdkText, out var mode))
            mode = SdkSpoofMode.StrictMatch;

        var filter = new ProfileFilter
        {
            Brand = ignoreDeviceFilter ? null : SelectedBrand,
            Model = ignoreDeviceFilter ? null : SelectedModel,
            Os = ignoreDeviceFilter ? null : SelectedOs,
            SdkSpoofMode = mode,
            CountryIso = SelectedCountryIso,
            CarrierFilter = SelectedCarrier,
            Lat = TryParseDouble(_latBox.Text),
            Lon = TryParseDouble(_lonBox.Text),
            Timezone = string.IsNullOrWhiteSpace(_tzBox.Text) ? null : _tzBox.Text.Trim(),
        };

        var p = _generator.Generate(filter);
        return p with
        {
            Battery = p.Battery with
            {
                SpoofEnabled = true,
                LevelStart = (int)_batteryPctNum.Value,
                TempDecidegc = (int)_batteryTempNum.Value * 10,
                HideUsbCharging = _hideUsbCheck.Checked,
            },
        };
    }

    public Task<OperationResult?> RandomAndChangeAsync(CancellationToken ct = default)
        => ChangeInternalAsync(ignoreDeviceFilter: true, ct);

    public Task<OperationResult?> ChangeAsync(CancellationToken ct = default)
        => ChangeInternalAsync(ignoreDeviceFilter: false, ct);

    private async Task<OperationResult?> ChangeInternalAsync(bool ignoreDeviceFilter, CancellationToken ct)
    {
        if (_services == null) return null;
        var targets = GetTargetSerials();
        if (targets.Count == 0) return null;

        var wipe = new WipeSpec
        {
            Mode = _wipeCombo.SelectedItem?.ToString() ?? "standard",
            WipePackages = SplitCsv(_wipePackagesBox.Text),
            UninstallPackages = SplitCsv(_uninstallPackagesBox.Text),
        };

        ProxyAction proxyAction = ProxyAction.Keep;
        ProxySpec? proxySpec = null;
        ProxyProbeResult? proxyGeo = null;
        if (_applyProxyOnChangeCheck.Checked && !string.IsNullOrWhiteSpace(_proxyBox.Text))
        {
            proxySpec = ParseProxyInput(_proxyBox.Text, _proxySchemeCombo.SelectedItem?.ToString() ?? "socks5", _failClosedCheck.Checked);
            if (proxySpec != null)
            {
                proxyAction = ProxyAction.Replace;
                if (_autoGeoProxyCheck.Checked)
                {
                    AppendLog("Đang kiểm tra Geo/Timezone theo IP Proxy...");
                    proxyGeo = await _geoService.ProbeAndResolveAsync(_proxyBox.Text.Trim(), TimeSpan.FromSeconds(4), ct);
                }
            }
        }

        _progressLog.Clear();
        SetActionsEnabled(false);
        try
        {
            var tasks = targets.Select(serial => RunSingleChangeAsync(serial, ignoreDeviceFilter, wipe, proxyAction, proxySpec, proxyGeo, ct)).ToList();
            var results = await Task.WhenAll(tasks);
            return results.FirstOrDefault();
        }
        finally
        {
            SetActionsEnabled(true);
        }
    }

    private async Task<OperationResult> RunSingleChangeAsync(
        string serial, bool ignoreDeviceFilter, WipeSpec wipe,
        ProxyAction proxyAction, ProxySpec? proxySpec, ProxyProbeResult? proxyGeo, CancellationToken ct)
    {
        try
        {
            ReportStep(serial, "generate_profile", Strings.Get("Step_GenerateProfile"), null);
            var profile = GenerateCurrentProfile(ignoreDeviceFilter);
            if (proxyGeo != null) profile = ProxyGeoService.EnrichFromProbe(profile, proxyGeo);
            LastGeneratedProfile = profile;
            RunOnUi(() => RenderProfileInspector(profile));
            var modelLabel = $"{profile.Build.Brand} {profile.Build.Model}";
            UpdateRow(serial, modelLabel, "changing", Strings.Get("Step_GenerateProfile"));

            var progress = new SynchronousProgress<ChangeStepProgress>(step =>
            {
                var localized = LocalizeStep(step.Step, step.Message);
                ReportStep(serial, step.Step, localized, modelLabel);
            });

            var result = await _services!.Backend.ChangeAndVerifyAsync(
                serial, profile, wipe, proxyAction, proxySpec, BootTimeout, progress, ct);

            LastChangeResult = result;
            ApplyOutcome(serial, modelLabel, result);
            return result;
        }
        catch (Exception ex)
        {
            var failed = OperationResult.Failed("CHANGE_FAILED", ex.Message);
            LastChangeResult = failed;
            ApplyOutcome(serial, LastGeneratedProfile != null ? $"{LastGeneratedProfile.Build.Brand} {LastGeneratedProfile.Build.Model}" : null, failed);
            return failed;
        }
    }

    public async Task<OperationResult?> SetProxyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var spec = ParseProxyInput(_proxyBox.Text, _proxySchemeCombo.SelectedItem?.ToString() ?? "socks5", _failClosedCheck.Checked);
        if (spec == null)
        {
            AppendLog("Proxy sai định dạng (cần host:port hoặc host:port:user:pass).");
            return OperationResult.Failed("BAD_PROXY", "Invalid proxy format");
        }
        var result = await _services.Backend.ExecuteWriteAsync(serial, "setproxy", (c, t) => c.SetProxyAsync(spec, t), ct);
        ApplyProxyBadge(result, $"{spec.Scheme}://{spec.Host}:{spec.Port}");
        AppendLog($"[{serial}] SET_PROXY -> {result.OutcomeWireName}");
        return result;
    }

    public async Task<OperationResult?> ClearProxyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var result = await _services.Backend.ExecuteWriteAsync(serial, "clearproxy", (client, token) => client.ClearProxyAsync(token), ct);
        ApplyProxyBadge(result, "off");
        AppendLog($"[{serial}] CLEAR_PROXY -> {result.OutcomeWireName}");
        return result;
    }

    private async Task CheckProxyGeoAsync()
    {
        var raw = _proxyBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            AppendLog("Nhập proxy trước khi Check IP.");
            return;
        }
        AppendLog($"Đang probe Geo cho proxy {raw.Split(':')[0]}...");
        var geo = await _geoService.ProbeAndResolveAsync(raw, TimeSpan.FromSeconds(5), CancellationToken.None);
        if (!geo.Reachable)
        {
            AppendLog("Probe IP proxy thất bại hoặc timeout.");
            return;
        }
        if (geo.Latitude.HasValue) _latBox.Text = geo.Latitude.Value.ToString("F4", CultureInfo.InvariantCulture);
        if (geo.Longitude.HasValue) _lonBox.Text = geo.Longitude.Value.ToString("F4", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(geo.Timezone)) _tzBox.Text = geo.Timezone;
        if (!string.IsNullOrWhiteSpace(geo.CountryIso)) SelectedCountryIso = geo.CountryIso;
        AppendLog($"Proxy Geo OK: IP={geo.ExitIp} Country={geo.CountryIso} TZ={geo.Timezone} ({geo.Latitude:F3},{geo.Longitude:F3})");
    }

    public async Task<OperationResult?> ChangeSimOnlyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var p = GenerateCurrentProfile(ignoreDeviceFilter: true);
        var res = await _services.Backend.ExecuteWriteAsync(serial, "hotsim", (c, t) => c.HotUpdateSimAsync(p.Telephony, t), ct);
        AppendLog($"[{serial}] HOT_UPDATE_SIM ({p.Telephony.SimOperatorName} {p.Telephony.SimCountryIso} IMEI={p.Telephony.Imei0}) -> {res.OutcomeWireName}");
        ApplyOutcome(serial, null, res);
        return res;
    }

    public async Task<OperationResult?> ChangeLocationOnlyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var p = GenerateCurrentProfile(ignoreDeviceFilter: true);
        var res = await _services.Backend.ExecuteWriteAsync(serial, "hotloc", (c, t) => c.HotUpdateLocationAsync(p.Location, t), ct);
        AppendLog($"[{serial}] HOT_UPDATE_LOCATION ({p.Location.Latitude:F4},{p.Location.Longitude:F4} {p.Location.Timezone}) -> {res.OutcomeWireName}");
        ApplyOutcome(serial, null, res);
        return res;
    }

    public async Task<OperationResult?> ApplyBatteryAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var bat = new BatteryInfo
        {
            SpoofEnabled = true,
            LevelStart = (int)_batteryPctNum.Value,
            DrainPctPerHour = 4,
            TempDecidegc = (int)_batteryTempNum.Value * 10,
            VoltageMv = 4050,
            HideUsbCharging = _hideUsbCheck.Checked,
        };
        var res = await _services.Backend.ExecuteWriteAsync(serial, "battery", (c, t) => c.SetBatteryAsync(bat, t), ct);
        AppendLog($"[{serial}] SET_BATTERY ({bat.LevelStart}% {bat.TempDecidegc / 10.0:F1}C hideUsb={bat.HideUsbCharging}) -> {res.OutcomeWireName}");
        ApplyOutcome(serial, null, res);
        return res;
    }

    public async Task<OperationResult?> WipeOnlyAsync(CancellationToken ct = default)
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (serial == null) return null;
        var wipe = new WipeSpec
        {
            Mode = _wipeCombo.SelectedItem?.ToString() ?? "standard",
            WipePackages = SplitCsv(_wipePackagesBox.Text),
            UninstallPackages = SplitCsv(_uninstallPackagesBox.Text),
        };
        var res = await _services.Backend.ExecuteWriteAsync(serial, "wipe", (c, t) => c.WipeCleanAsync(wipe, t), ct);
        AppendLog($"[{serial}] WIPE_CLEAN ({wipe.Mode}) -> {res.OutcomeWireName}");
        ApplyOutcome(serial, null, res);
        return res;
    }

    public void LaunchScrcpy(string? serialOverride = null)
    {
        var serial = serialOverride ?? SelectedSerial;
        if (string.IsNullOrWhiteSpace(serial))
        {
            AppendLog("Chưa chọn thiết bị để mở màn hình Scrcpy.");
            return;
        }
        var scrcpyPath = DarkLorTheme.ResolveAssetPath("scrcpy.exe");
        if (scrcpyPath == null)
        {
            AppendLog("Không tìm thấy Assets/scrcpy.exe.");
            return;
        }
        var adbPath = DarkLorTheme.ResolveAssetPath("adb.exe");
        var psi = new ProcessStartInfo
        {
            FileName = scrcpyPath,
            Arguments = $"-s {serial} --window-title \"DarkLor · {serial}\" --max-size 960 --max-fps 60",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(scrcpyPath) ?? AppContext.BaseDirectory,
        };
        if (adbPath != null) psi.Environment["ADB"] = adbPath;
        try
        {
            Process.Start(psi);
            AppendLog($"[{serial}] Đã mở cửa sổ điều khiển màn hình Scrcpy.");
        }
        catch (Exception ex)
        {
            AppendLog($"[{serial}] Lỗi mở Scrcpy: {ex.Message}");
        }
    }

    private void RenderProfileInspector(ProfileV1 p)
    {
        _inspectorBox.Text = string.Join(Environment.NewLine, new[]
        {
            $"Device    : {p.Build.Brand} {p.Build.Model} ({p.Build.MarketName})",
            $"Product   : {p.Build.Product} / {p.Build.Device} ({p.Build.Hardware})",
            $"Android   : {p.Build.Release} (SDK {p.Build.Sdk}, mode={ProfileCoherenceGenerator.FormatSdkSpoofMode(p.Build.SdkSpoofMode)})",
            $"Patch     : {p.Build.SecurityPatch} · ID={p.Build.BuildId}",
            $"Fingerprint: {p.Build.Fingerprint}",
            $"SoC / GPU : {p.Build.SocModel} · {p.Hardware.GlRenderer} / {p.Hardware.VkDeviceName}",
            $"IMEI / SIM: {p.Telephony.Imei0} · {p.Telephony.SimOperatorName} ({p.Telephony.SimOperatorNumeric}, {p.Telephony.SimCountryIso})",
            $"IMSI/ICCID: {p.Telephony.Imsi} · {p.Telephony.Iccid}",
            $"Phone     : {p.Telephony.PhoneNumber}",
            $"Serial/MAC: {p.Hardware.SerialNo} · WiFi {p.Network.WifiMac} · BT {p.Network.BtMac}",
            $"Geo / TZ  : {p.Location.Latitude:F4}, {p.Location.Longitude:F4} · {p.Location.Timezone}",
            $"Battery   : {p.Battery.LevelStart}% · {p.Battery.TempDecidegc / 10.0:F1}°C · HideUSB={p.Battery.HideUsbCharging}",
        });
    }

    private void ApplyProxyBadge(OperationResult result, string label)
    {
        RunOnUi(() =>
        {
            _proxyBadge.Text = result.Outcome switch
            {
                OperationOutcome.Verified or OperationOutcome.Accepted => $"{Strings.Get("Lbl_ProxyStatus")}: {label} ({Strings.Get(result.IsVerified ? "Outcome_Verified" : "Outcome_Accepted")})",
                OperationOutcome.Unverified => $"{Strings.Get("Lbl_ProxyStatus")}: {Strings.Get("Outcome_Unverified")}",
                _ => $"{Strings.Get("Lbl_ProxyStatus")}: {result.ErrorCode ?? result.Message}",
            };
            _proxyBadge.ForeColor = result.Outcome switch
            {
                OperationOutcome.Verified => Color.FromArgb(74, 222, 128),
                OperationOutcome.Accepted or OperationOutcome.Unverified => Color.FromArgb(251, 191, 36),
                _ => Color.FromArgb(248, 113, 113),
            };
        });
    }

    private void SetActionsEnabled(bool enabled) => RunOnUi(() =>
    {
        _changeBtn.Enabled = enabled;
        _randomChangeBtn.Enabled = enabled;
    });

    private void AppendLog(string message) => RunOnUi(() =>
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (_logBox.TextLength > 8000) _logBox.Text = _logBox.Text[^4000..];
        _logBox.AppendText(line + Environment.NewLine);
    });

    private void ReportStep(string serial, string step, string text, string? modelLabel)
    {
        lock (_progressLog) _progressLog.Add($"{step}: {text}");
        RunOnUi(() =>
        {
            _statusLabel.Text = text;
            UpdateRow(serial, modelLabel, "running", text);
        });
        AppendLog($"[{serial}] {text}");
    }

    private void ApplyOutcome(string serial, string? modelLabel, OperationResult result)
    {
        var text = result.Outcome switch
        {
            OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
            OperationOutcome.Unverified => $"{Strings.Get("Outcome_Unverified")} ({result.ErrorCode ?? "NO_PROOF"})",
            OperationOutcome.Accepted => $"{Strings.Get("Outcome_Accepted")} ({Strings.Get("Outcome_Unverified")})",
            _ => $"{Strings.Get("Outcome_Failed")}: {result.ErrorCode ?? result.Message}",
        };
        lock (_progressLog) _progressLog.Add($"outcome:{result.OutcomeWireName}: {text}");
        RunOnUi(() =>
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = result.Outcome switch
            {
                OperationOutcome.Verified => Color.FromArgb(74, 222, 128),
                OperationOutcome.Unverified or OperationOutcome.Accepted => Color.FromArgb(251, 191, 36),
                _ => Color.FromArgb(248, 113, 113),
            };
            UpdateRow(serial, modelLabel, result.OutcomeWireName, text);
        });
        AppendLog($"[{serial}] => {text}");
    }

    private void RunOnUi(Action action)
    {
        if (IsDisposed) return;
        if (IsHandleCreated && InvokeRequired)
        {
            Invoke(action);
            return;
        }
        action();
    }

    private void UpdateRow(string serial, string? modelLabel, string status, string progress)
        => UpdateRowFull(serial, modelLabel, null, null, null, status, progress);

    private void UpdateRowFull(string serial, string? model, string? proxy, string? keybox, string? pif, string? status, string? progress, bool? checkedState = null)
    {
        if (IsDisposed || !IsHandleCreated) return;
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (string.Equals(row.Cells[1].Value?.ToString(), serial, StringComparison.Ordinal))
            {
                if (checkedState.HasValue) row.Cells[0].Value = checkedState.Value;
                if (!string.IsNullOrWhiteSpace(model)) row.Cells[2].Value = model;
                if (!string.IsNullOrWhiteSpace(proxy)) row.Cells[3].Value = proxy;
                if (!string.IsNullOrWhiteSpace(keybox)) row.Cells[4].Value = keybox;
                if (!string.IsNullOrWhiteSpace(pif)) row.Cells[5].Value = pif;
                if (!string.IsNullOrWhiteSpace(status)) row.Cells[6].Value = status;
                if (!string.IsNullOrWhiteSpace(progress)) row.Cells[7].Value = progress;
                break;
            }
        }
    }

    private static TableLayoutPanel MakeFormTable()
    {
        var tbl = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoSize = true,
            BackColor = Color.Transparent,
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return tbl;
    }

    private static void AddFormRow(TableLayoutPanel tbl, int row, string label, Control input)
    {
        tbl.RowCount = Math.Max(tbl.RowCount, row + 1);
        var lbl = DarkLorTheme.CreateLabel(label, muted: true);
        lbl.Anchor = AnchorStyles.Left;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        tbl.Controls.Add(lbl, 0, row);
        tbl.Controls.Add(input, 1, row);
    }

    private static string FormatModelLabel(DeviceCatalogEntry d)
        => string.IsNullOrWhiteSpace(d.MarketName) || d.MarketName.Equals(d.Model, StringComparison.OrdinalIgnoreCase)
            ? $"{d.Brand} {d.Model} (A{d.Release})"
            : $"{d.MarketName} [{d.Model}] (A{d.Release})";

    private static double? TryParseDouble(string? s)
        => double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static List<string> SplitCsv(string? s)
        => string.IsNullOrWhiteSpace(s) ? [] : s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static ProxySpec? ParseProxyInput(string? raw, string defaultScheme, bool failClosed)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        var scheme = defaultScheme;
        if (s.Contains("://", StringComparison.Ordinal))
        {
            var idx = s.IndexOf("://", StringComparison.Ordinal);
            scheme = s[..idx].ToLowerInvariant();
            s = s[(idx + 3)..];
        }
        var parts = s.Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[1], out var port) || port <= 0 || port > 65535) return null;
        return new ProxySpec
        {
            Scheme = scheme == "socks" ? "socks5" : scheme,
            Host = parts[0],
            Port = port,
            User = parts.Length > 2 ? parts[2] : null,
            Pass = parts.Length > 3 ? parts[3] : null,
            FailClosed = failClosed,
        };
    }

    private static string LocalizeStep(string step, string fallback) => step switch
    {
        "connect" => Strings.Get("Step_Connect"),
        "apply_reboot" => Strings.Get("Step_ApplyReboot"),
        "verify_status" => Strings.Get("Step_VerifyStatus"),
        "verify_early_init" => Strings.Get("Step_VerifyEarlyInit"),
        "verify_identity" => Strings.Get("Step_VerifyIdentity"),
        "verified" => Strings.Get("Outcome_Verified"),
        _ => fallback,
    };

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private sealed record CountryItem(string Iso, string Name)
    {
        public override string ToString() => $"{Iso.ToUpperInvariant()} — {Name}";
    }

    private sealed record CarrierItem(string CarrierName, string Display)
    {
        public override string ToString() => Display;
    }

    private sealed record ModelItem(string Model, string Display)
    {
        public override string ToString() => Display;
    }
}
