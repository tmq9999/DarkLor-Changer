using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Proxy;
using DarkLor.UI.Controls;
using DarkLor.UI.Forms;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

// Main Change Info workstation modeled directly on MiChangerPro's proven 2-column layout:
// Left: structured copyable Device Information fields
// Right: Text/URL/ADB Keyboard + Phone Settings (editable Country/Carrier + Package Manager button)
//        + Editable live-search Device Filter (Brand/Model/OS + Catalog) + 2x3 Actions grid.
public sealed class DevicesChangeTab : UserControl
{
    private readonly HostServices? _services;
    private readonly DeviceFleetPanel _fleet;
    private readonly UiPreferences _prefs;
    private readonly CatalogRepository? _catalog;

    // Device Information (Left panel)
    private readonly TextBox _infoBrand = new();
    private readonly TextBox _infoModel = new();
    private readonly TextBox _infoMarket = new();
    private readonly TextBox _infoOs = new();
    private readonly TextBox _infoImei = new();
    private readonly TextBox _infoSimCode = new();
    private readonly TextBox _infoIccid = new();
    private readonly TextBox _infoImsi = new();
    private readonly TextBox _infoPhone = new();
    private readonly TextBox _infoLat = new();
    private readonly TextBox _infoLon = new();
    private readonly TextBox _infoTz = new();
    private readonly TextBox _infoWifiMac = new();
    private readonly TextBox _infoSerial = new();

    // Text / URL / ADB Keyboard (Right top)
    private readonly TextBox _txtQuickInput = new();
    private readonly CheckBox _chkUseAdbKeyboard = new();
    private readonly Button _btnTypeText = new();
    private readonly Button _btnOpenLink = new();

    // Phone Settings (Right middle)
    private readonly ComboBox _cboCountry = new();
    private readonly ComboBox _cboCarrier = new();
    private readonly ComboBox _cboSdk = new();
    private readonly ComboBox _cboWipe = new();
    private readonly TextBox _txtLat = new();
    private readonly TextBox _txtLon = new();
    private readonly TextBox _txtTz = new();
    private readonly NumericUpDown _numBatteryPct = new();
    private readonly NumericUpDown _numBatteryTemp = new();
    private readonly CheckBox _chkHideUsb = new();
    private readonly CheckBox _chkHideDevOptions = new();
    private readonly CheckBox _chkRandomCarrier = new();
    private readonly CheckBox _chkProxyFailClosed = new();
    private readonly CheckBox _chkProxyOnChange = new();
    private readonly CheckBox _chkProxyAutoGeo = new();
    private readonly Button _btnPackageManager = new();
    private readonly Label _lblPackageCount = new();

    // Device Filter (Right bottom-left)
    private readonly ComboBox _cboBrand = new();
    private readonly ComboBox _cboModel = new();
    private readonly ComboBox _cboOs = new();
    private readonly Button _btnOpenCatalog = new();
    private readonly Label _lblFilterMatch = new();

    // Section GroupBoxes & Labels for full VI/EN localization
    private readonly GroupBox _grpDeviceInfo = new();
    private readonly GroupBox _grpQuickInput = new();
    private readonly GroupBox _grpPhoneSettings = new();
    private readonly GroupBox _grpDeviceFilter = new();
    private readonly GroupBox _grpActions = new();
    private readonly Label _lblCountry = MakeRightLabel("Quốc gia");
    private readonly Label _lblCarrier = MakeRightLabel("Nhà mạng");
    private readonly Label _lblSdk = MakeRightLabel("SDK Mode");
    private readonly Label _lblWipe = MakeRightLabel("Wipe");
    private readonly Label _lblGeoTz = MakeRightLabel("Vị trí / TZ");
    private readonly Label _lblBattery = MakeRightLabel("Pin giả lập");
    private readonly Label _lblBrand = MakeRightLabel("Hãng");
    private readonly Label _lblModel = MakeRightLabel("Model");
    private readonly Label _lblOs = MakeRightLabel("Android");

    // Actions (Right bottom-right — clean core actions, hot SIM/Loc/Battery live in right-click menu)
    private readonly Button _btnRandomPreview = new();
    private readonly Button _btnChange = new();
    private readonly Button _btnChangeWipe = new();
    private readonly Button _btnRandomChange = new();
    private readonly Button _btnChangeFactory = new();

    private readonly List<string> _progressLog = new();
    private readonly Dictionary<string, string> _countryDisplayToIso = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _isoToCountryDisplay = new(StringComparer.OrdinalIgnoreCase);
    private string _fallbackProxyInput = string.Empty;
    private bool _suppressFilterEvents;
    private ProfileV1? _stagedPreviewProfile;
    private int _busyFlag;

    public event Action<string>? ActivityLogged;

    public IReadOnlyList<string> DeviceRows => _fleet.DeviceRows;
    public IReadOnlyList<string> ProgressLog => _progressLog;
    public ProfileV1? LastGeneratedProfile { get; private set; }
    public bool IsBusy => Volatile.Read(ref _busyFlag) == 1;
    public bool IsActionButtonEnabled => _btnChange.Enabled;
    public string LastStatusText { get; private set; } = string.Empty;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public TimeSpan BootTimeout { get; set; } = TimeSpan.FromSeconds(120);
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ApplyProxyOnChange
    {
        get => _chkProxyOnChange.Checked;
        set => _chkProxyOnChange.Checked = value;
    }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, TimeSpan, CancellationToken, Task<ProxyProbeResult>>? ProxyProbeOverride { get; set; }

    public string? SelectedSerial => _fleet.SelectedSerial;

    private static string ReadComboText(ComboBox cb)
    {
        if (!cb.IsHandleCreated && cb.SelectedIndex >= 0 && cb.SelectedIndex < cb.Items.Count)
            return cb.Items[cb.SelectedIndex]?.ToString() ?? cb.Text;
        return cb.Text;
    }

    private static void WriteComboText(ComboBox cb, string value)
    {
        cb.SelectedIndex = -1;
        cb.Text = value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedSdkMode
    {
        get => ReadComboText(_cboSdk);
        set
        {
            var idx = _cboSdk.Items.IndexOf(value);
            if (idx >= 0) _cboSdk.SelectedIndex = idx;
            else WriteComboText(_cboSdk, value);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedWipeMode
    {
        get => ReadComboText(_cboWipe);
        set
        {
            var idx = _cboWipe.Items.IndexOf(value);
            if (idx >= 0) _cboWipe.SelectedIndex = idx;
            else WriteComboText(_cboWipe, value);
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedBrand
    {
        get => NormalizeFilter(ReadComboText(_cboBrand));
        set => WriteComboText(_cboBrand, string.IsNullOrWhiteSpace(value) ? "All" : value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedModel
    {
        get => NormalizeFilter(ReadComboText(_cboModel));
        set => WriteComboText(_cboModel, string.IsNullOrWhiteSpace(value) ? "All" : value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedOs
    {
        get => NormalizeFilter(ReadComboText(_cboOs));
        set => WriteComboText(_cboOs, string.IsNullOrWhiteSpace(value) ? "All" : value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedCountryIso
    {
        get => ResolveCountryIso(ReadComboText(_cboCountry));
        set
        {
            var iso = (value ?? "us").Trim().ToLowerInvariant();
            WriteComboText(_cboCountry, _isoToCountryDisplay.TryGetValue(iso, out var disp) ? disp : iso.ToUpperInvariant());
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ProxyInput
    {
        get
        {
            if (SelectedSerial is { Length: > 0 } s)
            {
                var rowProxy = _fleet.GetProxyForSerial(s);
                if (!string.IsNullOrWhiteSpace(rowProxy)) return rowProxy;
            }
            return _fallbackProxyInput;
        }
        set
        {
            _fallbackProxyInput = value ?? string.Empty;
            if (SelectedSerial is { Length: > 0 } s)
                _fleet.SetProxyForSerial(s, _fallbackProxyInput);
        }
    }

    public DevicesChangeTab(HostServices? services, DeviceFleetPanel? fleet = null, UiPreferences? prefs = null)
    {
        _services = services;
        _prefs = prefs ?? UiPreferences.Load();
        _fleet = fleet ?? new DeviceFleetPanel(services, _prefs);
        try { _catalog = new CatalogRepository(); } catch { _catalog = null; }

        Dock = DockStyle.Fill;
        AutoScroll = true;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        BuildLayout();
        PopulateCatalogDropdowns();
        UpdatePackageBadge();
        UpdateMatchCounter();
        ApplyLocalization();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(980, 440),
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(8, 6, 8, 6),
            BackColor = DarkLorTheme.BgApp,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 73f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        root.Controls.Add(BuildDeviceInfoGroup(), 0, 0);

        var rightCol = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = DarkLorTheme.BgApp,
            Margin = new Padding(8, 0, 0, 0),
        };
        rightCol.RowStyles.Add(new RowStyle(SizeType.Absolute, 92f));
        rightCol.RowStyles.Add(new RowStyle(SizeType.Absolute, 206f));
        rightCol.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        rightCol.Controls.Add(BuildQuickInputGroup(), 0, 0);
        rightCol.Controls.Add(BuildPhoneSettingsGroup(), 0, 1);
        rightCol.Controls.Add(BuildFilterAndActionsRow(), 0, 2);

        root.Controls.Add(rightCol, 1, 0);
        Controls.Add(root);
    }

    private GroupBox BuildDeviceInfoGroup()
    {
        _grpDeviceInfo.Dock = DockStyle.Fill;
        _grpDeviceInfo.Text = "Thông tin thiết bị";
        _grpDeviceInfo.Padding = new Padding(8, 6, 8, 6);
        DarkLorTheme.StyleGroupBox(_grpDeviceInfo);
        var box = _grpDeviceInfo;

        var tbl = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 14,
            BackColor = DarkLorTheme.BgSurface,
        };
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92f));
        tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        void AddFieldRow(int row, string label, TextBox tb, bool editable = false)
        {
            tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
            var lbl = DarkLorTheme.MakeMutedLabel(label);
            lbl.AutoSize = false;
            lbl.Dock = DockStyle.Fill;
            lbl.TextAlign = ContentAlignment.MiddleRight;
            lbl.Padding = new Padding(0, 0, 6, 0);

            tb.Dock = DockStyle.Fill;
            tb.ReadOnly = !editable;
            tb.Margin = new Padding(2, 2, 2, 2);
            DarkLorTheme.StyleTextBox(tb);
            tb.Font = DarkLorTheme.MonoFont;

            tbl.Controls.Add(lbl, 0, row);
            tbl.Controls.Add(tb, 1, row);
        }

        AddFieldRow(0, "Brand", _infoBrand);
        AddFieldRow(1, "Model", _infoModel);
        AddFieldRow(2, "Name", _infoMarket);
        AddFieldRow(3, "Android", _infoOs);
        AddFieldRow(4, "IMEI", _infoImei, editable: true);
        AddFieldRow(5, "SIM Code", _infoSimCode);
        AddFieldRow(6, "ICCID", _infoIccid, editable: true);
        AddFieldRow(7, "Sub ID", _infoImsi, editable: true);
        AddFieldRow(8, "Phone", _infoPhone, editable: true);

        // Row 9: Lat + Lon side-by-side just like MiChanger!
        tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
        var lblGeo = DarkLorTheme.MakeMutedLabel("Lat / Lon");
        lblGeo.AutoSize = false;
        lblGeo.Dock = DockStyle.Fill;
        lblGeo.TextAlign = ContentAlignment.MiddleRight;
        lblGeo.Padding = new Padding(0, 0, 6, 0);
        var geoPair = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = DarkLorTheme.BgSurface };
        geoPair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        geoPair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        foreach (var tb in new[] { _infoLat, _infoLon })
        {
            tb.Dock = DockStyle.Fill;
            tb.ReadOnly = false;
            tb.Margin = new Padding(2, 2, 2, 2);
            DarkLorTheme.StyleTextBox(tb);
            tb.Font = DarkLorTheme.MonoFont;
        }
        geoPair.Controls.Add(_infoLat, 0, 0);
        geoPair.Controls.Add(_infoLon, 1, 0);
        tbl.Controls.Add(lblGeo, 0, 9);
        tbl.Controls.Add(geoPair, 1, 9);

        AddFieldRow(10, "Timezone", _infoTz, editable: true);
        AddFieldRow(11, "Wi-Fi MAC", _infoWifiMac, editable: true);
        AddFieldRow(12, "Serial", _infoSerial, editable: true);
        tbl.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        box.Controls.Add(tbl);
        return box;
    }

    private GroupBox BuildQuickInputGroup()
    {
        _grpQuickInput.Dock = DockStyle.Fill;
        _grpQuickInput.Text = "Text · URL · ADB Keyboard";
        _grpQuickInput.Padding = new Padding(10, 4, 10, 4);
        _grpQuickInput.Margin = new Padding(0, 0, 0, 6);
        DarkLorTheme.StyleGroupBox(_grpQuickInput);
        var box = _grpQuickInput;

        var tbl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = DarkLorTheme.BgSurface };
        tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
        tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));

        _txtQuickInput.Dock = DockStyle.Fill;
        _txtQuickInput.PlaceholderText = "Nhập text cần gõ vào điện thoại hoặc dán link URL (https://...)...";
        DarkLorTheme.StyleTextBox(_txtQuickInput);

        var row = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(0, 4, 0, 0),
        };
        _btnOpenLink.Text = "Open Link";
        DarkLorTheme.StyleButton(_btnOpenLink, DarkLorTheme.BgElevated, 102, 28);
        _btnOpenLink.Margin = new Padding(6, 0, 0, 0);
        _btnOpenLink.Click += async (_, _) => await OpenQuickLinkAsync();

        _btnTypeText.Text = "Type Text";
        DarkLorTheme.StyleButton(_btnTypeText, DarkLorTheme.BgElevated, 102, 28);
        _btnTypeText.Margin = new Padding(6, 0, 0, 0);
        _btnTypeText.Click += async (_, _) => await SendQuickTextAsync();

        _chkUseAdbKeyboard.Text = "Use ADB Keyboard (hỗ trợ Unicode/tiếng Việt)";
        _chkUseAdbKeyboard.Checked = true;
        DarkLorTheme.StyleCheckBox(_chkUseAdbKeyboard);
        _chkUseAdbKeyboard.Margin = new Padding(0, 5, 14, 0);

        row.Controls.AddRange(new Control[] { _btnOpenLink, _btnTypeText, _chkUseAdbKeyboard });
        tbl.Controls.Add(_txtQuickInput, 0, 0);
        tbl.Controls.Add(row, 0, 1);
        box.Controls.Add(tbl);
        return box;
    }

    private GroupBox BuildPhoneSettingsGroup()
    {
        _grpPhoneSettings.Dock = DockStyle.Fill;
        _grpPhoneSettings.Text = "Cài đặt thiết bị";
        _grpPhoneSettings.Padding = new Padding(10, 4, 10, 6);
        _grpPhoneSettings.Margin = new Padding(0, 0, 0, 6);
        DarkLorTheme.StyleGroupBox(_grpPhoneSettings);
        var box = _grpPhoneSettings;

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = DarkLorTheme.BgSurface };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 178f));

        // Left settings grid
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 4, BackColor = DarkLorTheme.BgSurface };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36f));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // Row 0: Country (editable!) + Carrier (editable!)
        grid.Controls.Add(_lblCountry, 0, 0);
        _cboCountry.Dock = DockStyle.Fill;
        _cboCountry.Margin = new Padding(2, 4, 8, 4);
        DarkLorTheme.StyleCombo(_cboCountry);
        grid.Controls.Add(_cboCountry, 1, 0);

        grid.Controls.Add(_lblCarrier, 2, 0);
        _cboCarrier.Dock = DockStyle.Fill;
        _cboCarrier.Margin = new Padding(2, 4, 8, 4);
        DarkLorTheme.StyleCombo(_cboCarrier);
        grid.Controls.Add(_cboCarrier, 3, 0);

        // Row 1: SDK Mode + Wipe Mode
        grid.Controls.Add(_lblSdk, 0, 1);
        _cboSdk.Dock = DockStyle.Fill;
        _cboSdk.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboSdk.Margin = new Padding(2, 4, 8, 4);
        DarkLorTheme.StyleCombo(_cboSdk);
        _cboSdk.Items.AddRange(new object[] { "strict_match", "upward_safe", "pin_a13" });
        _cboSdk.SelectedIndex = 0;
        _cboSdk.SelectedIndexChanged += (_, _) => { if (!_suppressFilterEvents) _stagedPreviewProfile = null; };
        grid.Controls.Add(_cboSdk, 1, 1);

        grid.Controls.Add(_lblWipe, 2, 1);
        _cboWipe.Dock = DockStyle.Fill;
        _cboWipe.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboWipe.Margin = new Padding(2, 4, 8, 4);
        DarkLorTheme.StyleCombo(_cboWipe);
        _cboWipe.Items.AddRange(new object[] { "none", "lite", "standard", "deep" });
        _cboWipe.SelectedIndex = 0;
        grid.Controls.Add(_cboWipe, 3, 1);

        // Row 2: Optional Geo override + Battery simulation
        grid.Controls.Add(_lblGeoTz, 0, 2);
        var geoWrap = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 2, 8, 2), BackColor = DarkLorTheme.BgSurface };
        geoWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));
        geoWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28f));
        geoWrap.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44f));
        _txtLat.Dock = DockStyle.Fill; _txtLat.PlaceholderText = "Lat"; DarkLorTheme.StyleTextBox(_txtLat);
        _txtLon.Dock = DockStyle.Fill; _txtLon.PlaceholderText = "Lon"; DarkLorTheme.StyleTextBox(_txtLon);
        _txtTz.Dock = DockStyle.Fill; _txtTz.PlaceholderText = "Timezone (Auto)"; DarkLorTheme.StyleTextBox(_txtTz);
        geoWrap.Controls.Add(_txtLat, 0, 0);
        geoWrap.Controls.Add(_txtLon, 1, 0);
        geoWrap.Controls.Add(_txtTz, 2, 0);
        grid.Controls.Add(geoWrap, 1, 2);

        grid.Controls.Add(_lblBattery, 2, 2);
        var batRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, BackColor = DarkLorTheme.BgSurface, Margin = new Padding(0, 4, 0, 0) };
        _numBatteryPct.Minimum = 5; _numBatteryPct.Maximum = 100; _numBatteryPct.Value = 72; _numBatteryPct.Width = 48;
        _numBatteryPct.BackColor = DarkLorTheme.BgInput; _numBatteryPct.ForeColor = DarkLorTheme.TextPrimary;
        _numBatteryTemp.Minimum = 20; _numBatteryTemp.Maximum = 45; _numBatteryTemp.Value = 30; _numBatteryTemp.Width = 44;
        _numBatteryTemp.BackColor = DarkLorTheme.BgInput; _numBatteryTemp.ForeColor = DarkLorTheme.TextPrimary;
        _chkHideUsb.Text = "Ẩn sạc USB"; _chkHideUsb.Checked = true; DarkLorTheme.StyleCheckBox(_chkHideUsb); _chkHideUsb.Margin = new Padding(6, 3, 0, 0);
        batRow.Controls.AddRange(new Control[] { DarkLorTheme.MakeMutedLabel("%"), _numBatteryPct, DarkLorTheme.MakeMutedLabel("°C"), _numBatteryTemp, _chkHideUsb });
        grid.Controls.Add(batRow, 3, 2);

        // Row 3: Farm checkboxes (responsive wrap so nothing clips when window is narrowed!)
        var chkRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(4, 4, 0, 0),
        };
        _chkHideDevOptions.Text = "Ẩn Dev Options";
        _chkHideDevOptions.Checked = _prefs.HideDeveloperOptions;
        DarkLorTheme.StyleCheckBox(_chkHideDevOptions);
        _chkHideDevOptions.Margin = new Padding(0, 2, 10, 0);
        _chkHideDevOptions.CheckedChanged += async (_, _) =>
        {
            _prefs.HideDeveloperOptions = _chkHideDevOptions.Checked;
            _prefs.Save();
            if (_services != null && SelectedSerial is { Length: > 0 } s && IsHandleCreated)
            {
                try
                {
                    await _services.Backend.SetHideDevOptionsAsync(s, _chkHideDevOptions.Checked, CancellationToken.None);
                    Log($"Ẩn Developer Options [{s}] = {(_chkHideDevOptions.Checked ? "ON" : "OFF")}");
                }
                catch
                {
                    // Applied on next Change if daemon does not yet support hot toggle.
                }
            }
        };
        _chkRandomCarrier.Text = "Random nhà mạng"; _chkRandomCarrier.Checked = true; DarkLorTheme.StyleCheckBox(_chkRandomCarrier); _chkRandomCarrier.Margin = new Padding(0, 2, 10, 0);
        _chkProxyFailClosed.Text = "Fail-closed Proxy"; _chkProxyFailClosed.Checked = true; DarkLorTheme.StyleCheckBox(_chkProxyFailClosed); _chkProxyFailClosed.Margin = new Padding(0, 2, 10, 0);
        _chkProxyAutoGeo.Text = "Auto Geo IP"; _chkProxyAutoGeo.Checked = true; DarkLorTheme.StyleCheckBox(_chkProxyAutoGeo); _chkProxyAutoGeo.Margin = new Padding(0, 2, 10, 0);
        _chkProxyOnChange.Text = "Bật Proxy khi Change"; _chkProxyOnChange.Checked = false; DarkLorTheme.StyleCheckBox(_chkProxyOnChange); _chkProxyOnChange.Margin = new Padding(0, 2, 0, 0);
        chkRow.Controls.AddRange(new Control[] { _chkHideDevOptions, _chkRandomCarrier, _chkProxyFailClosed, _chkProxyAutoGeo, _chkProxyOnChange });
        grid.Controls.Add(chkRow, 0, 3);
        grid.SetColumnSpan(chkRow, 4);

        // Right single clean Package Manager card (no duplicate Wipe button!)
        var pkgCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = DarkLorTheme.BgApp,
            Padding = new Padding(8, 14, 8, 8),
            Margin = new Padding(8, 4, 0, 4),
        };
        pkgCard.RowStyles.Add(new RowStyle(SizeType.Absolute, 62f));
        pkgCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        _btnPackageManager.Text = "Package Manager\n(Chọn app Wipe / Gỡ)";
        _btnPackageManager.Dock = DockStyle.Fill;
        DarkLorTheme.StyleButton(_btnPackageManager, DarkLorTheme.BgElevated, 174, 58);
        _btnPackageManager.Font = DarkLorTheme.BoldFont;
        _btnPackageManager.Click += (_, _) => OpenPackageManager();

        _lblPackageCount.Dock = DockStyle.Fill;
        _lblPackageCount.TextAlign = ContentAlignment.MiddleCenter;
        _lblPackageCount.ForeColor = DarkLorTheme.TextMuted;
        _lblPackageCount.Font = DarkLorTheme.SmallFont;

        pkgCard.Controls.Add(_btnPackageManager, 0, 0);
        pkgCard.Controls.Add(_lblPackageCount, 0, 1);

        split.Controls.Add(grid, 0, 0);
        split.Controls.Add(pkgCard, 1, 0);
        box.Controls.Add(split);
        return box;
    }

    private TableLayoutPanel BuildFilterAndActionsRow()
    {
        var row = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = DarkLorTheme.BgApp,
            Margin = new Padding(0),
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59f));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // LEFT: Editable live-search Device Filter
        _grpDeviceFilter.Dock = DockStyle.Fill;
        _grpDeviceFilter.Text = "Bộ lọc thiết bị";
        _grpDeviceFilter.Padding = new Padding(8, 4, 8, 6);
        _grpDeviceFilter.Margin = new Padding(0, 0, 6, 0);
        DarkLorTheme.StyleGroupBox(_grpDeviceFilter);
        var grpFilter = _grpDeviceFilter;

        var ft = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4, BackColor = DarkLorTheme.BgSurface };
        ft.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68f));
        ft.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        ft.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88f));
        ft.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
        ft.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
        ft.RowStyles.Add(new RowStyle(SizeType.Absolute, 32f));
        ft.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        ft.Controls.Add(_lblBrand, 0, 0);
        _cboBrand.Dock = DockStyle.Fill;
        _cboBrand.Margin = new Padding(2, 4, 4, 4);
        DarkLorTheme.StyleCombo(_cboBrand);
        ft.Controls.Add(_cboBrand, 1, 0);

        _btnOpenCatalog.Text = "Danh mục";
        _btnOpenCatalog.Dock = DockStyle.Fill;
        _btnOpenCatalog.Margin = new Padding(2, 3, 0, 3);
        DarkLorTheme.StyleButton(_btnOpenCatalog, DarkLorTheme.BgElevated, 84, 26);
        _btnOpenCatalog.Click += (_, _) => OpenCatalogBrowser();
        ft.Controls.Add(_btnOpenCatalog, 2, 0);

        ft.Controls.Add(_lblModel, 0, 1);
        _cboModel.Dock = DockStyle.Fill;
        _cboModel.Margin = new Padding(2, 4, 0, 4);
        DarkLorTheme.StyleCombo(_cboModel);
        ft.Controls.Add(_cboModel, 1, 1);
        ft.SetColumnSpan(_cboModel, 2);

        ft.Controls.Add(_lblOs, 0, 2);
        _cboOs.Dock = DockStyle.Fill;
        _cboOs.Margin = new Padding(2, 4, 0, 4);
        DarkLorTheme.StyleCombo(_cboOs);
        ft.Controls.Add(_cboOs, 1, 2);
        ft.SetColumnSpan(_cboOs, 2);

        _lblFilterMatch.Dock = DockStyle.Fill;
        _lblFilterMatch.ForeColor = DarkLorTheme.AccentGreen;
        _lblFilterMatch.Font = DarkLorTheme.SmallFont;
        _lblFilterMatch.TextAlign = ContentAlignment.MiddleLeft;
        _lblFilterMatch.Padding = new Padding(4, 2, 0, 0);
        ft.Controls.Add(_lblFilterMatch, 0, 3);
        ft.SetColumnSpan(_lblFilterMatch, 3);

        grpFilter.Controls.Add(ft);

        // RIGHT: Clean 5-button core Actions grid (SIM/Location/Battery live in right-click Context Menu)
        _grpActions.Dock = DockStyle.Fill;
        _grpActions.Text = "Thao tác";
        _grpActions.Padding = new Padding(10, 8, 10, 8);
        _grpActions.Margin = new Padding(6, 0, 0, 0);
        DarkLorTheme.StyleGroupBox(_grpActions);
        var grpAct = _grpActions;

        var actGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 6,
            RowCount = 2,
            BackColor = DarkLorTheme.BgSurface,
        };
        for (int c = 0; c < 6; c++) actGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.666f));
        actGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        actGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        Button PrepAction(Button b, string text, Color bg)
        {
            b.Text = text;
            b.Dock = DockStyle.Fill;
            b.Margin = new Padding(4);
            DarkLorTheme.StyleButton(b, bg, 120, 42);
            b.Font = DarkLorTheme.BoldFont;
            return b;
        }

        PrepAction(_btnRandomPreview, "Random Device", DarkLorTheme.BgElevated);
        _btnRandomPreview.Click += (_, _) =>
        {
            if (IsBusy) return;
            try
            {
                PreviewRandomProfile();
            }
            catch (InvalidOperationException)
            {
                // Status message is already displayed cleanly by PreviewRandomProfile().
            }
        };

        PrepAction(_btnChange, "Change Device", DarkLorTheme.AccentBlue);
        _btnChange.Click += async (_, _) => await ChangeAsync();

        PrepAction(_btnRandomChange, "Random + Change", DarkLorTheme.AccentGreen);
        _btnRandomChange.Click += async (_, _) => await ChangeWithOverrideAsync(randomFresh: true, deepWipe: false);

        PrepAction(_btnChangeWipe, "Change + Wipe", DarkLorTheme.AccentAmber);
        _btnChangeWipe.Click += async (_, _) => await ChangeBatchAsync(_fleet.CheckedSerials, randomFresh: false, deepWipe: false, wipeModeOverride: "standard");

        PrepAction(_btnChangeFactory, "Change + Factory", DarkLorTheme.AccentRed);
        _btnChangeFactory.Click += async (_, _) => await ChangeWithOverrideAsync(randomFresh: false, deepWipe: true);

        actGrid.Controls.Add(_btnRandomPreview, 0, 0);
        actGrid.SetColumnSpan(_btnRandomPreview, 2);
        actGrid.Controls.Add(_btnChange, 2, 0);
        actGrid.SetColumnSpan(_btnChange, 2);
        actGrid.Controls.Add(_btnRandomChange, 4, 0);
        actGrid.SetColumnSpan(_btnRandomChange, 2);
        actGrid.Controls.Add(_btnChangeWipe, 0, 1);
        actGrid.SetColumnSpan(_btnChangeWipe, 3);
        actGrid.Controls.Add(_btnChangeFactory, 3, 1);
        actGrid.SetColumnSpan(_btnChangeFactory, 3);

        grpAct.Controls.Add(actGrid);

        row.Controls.Add(grpFilter, 0, 0);
        row.Controls.Add(grpAct, 1, 0);
        return row;
    }

    public void ApplyLocalization()
    {
        var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        _grpDeviceInfo.Text = isVi ? "Thông tin thiết bị" : "Device Information";
        _grpQuickInput.Text = "Text · URL · ADB Keyboard";
        _txtQuickInput.PlaceholderText = isVi
            ? "Nhập text cần gõ vào điện thoại hoặc dán link URL (https://...)..."
            : "Enter text to type on device or paste URL (https://...)...";
        _chkUseAdbKeyboard.Text = isVi
            ? "Use ADB Keyboard (hỗ trợ Unicode/tiếng Việt)"
            : "Use ADB Keyboard (Unicode support)";
        _btnTypeText.Text = isVi ? "Gõ chữ" : "Type Text";
        _btnOpenLink.Text = isVi ? "Mở Link" : "Open Link";

        _grpPhoneSettings.Text = isVi ? "Cài đặt thiết bị" : "Phone Settings";
        _lblCountry.Text = isVi ? "Quốc gia" : "Country";
        _lblCarrier.Text = isVi ? "Nhà mạng" : "Carrier";
        _lblSdk.Text = "SDK Mode";
        _lblWipe.Text = "Wipe";
        _lblGeoTz.Text = isVi ? "Vị trí / TZ" : "Location / TZ";
        _lblBattery.Text = isVi ? "Pin giả lập" : "Sim Battery";
        _chkHideUsb.Text = isVi ? "Ẩn sạc USB" : "Hide USB";
        _chkHideDevOptions.Text = isVi ? "Ẩn Dev Options" : "Hide Dev Options";
        _chkRandomCarrier.Text = isVi ? "Random nhà mạng" : "Random Carrier";
        _chkProxyFailClosed.Text = "Fail-closed Proxy";
        _chkProxyAutoGeo.Text = "Auto Geo IP";
        _chkProxyOnChange.Text = isVi ? "Bật Proxy khi Change" : "Proxy on Change";
        _btnPackageManager.Text = isVi
            ? "Package Manager\n(Chọn app Wipe / Gỡ)"
            : "Package Manager\n(Select Wipe / Uninstall)";

        _grpDeviceFilter.Text = isVi ? "Bộ lọc thiết bị" : "Device Filter";
        _lblBrand.Text = isVi ? "Hãng" : "Brand";
        _lblModel.Text = "Model";
        _lblOs.Text = "Android";
        _btnOpenCatalog.Text = isVi ? "Danh mục" : "Catalog";

        _grpActions.Text = isVi ? "Thao tác" : "Actions";
        _btnRandomPreview.Text = "Random Device";
        _btnChange.Text = "Change Device";
        _btnRandomChange.Text = "Random + Change";
        _btnChangeWipe.Text = "Change + Wipe";
        _btnChangeFactory.Text = "Change + Factory";
        UpdateMatchCounter();
    }

    private static Label MakeRightLabel(string text)
    {
        var l = DarkLorTheme.MakeMutedLabel(text);
        l.AutoSize = false;
        l.Dock = DockStyle.Fill;
        l.TextAlign = ContentAlignment.MiddleRight;
        l.Padding = new Padding(0, 0, 6, 0);
        return l;
    }

    public void ReplaceCatalog(IReadOnlyList<DeviceCatalogEntry> auditedDevices)
    {
        if (_catalog == null || auditedDevices.Count == 0) return;
        _catalog.ReplaceDevices(auditedDevices);
        PopulateCatalogDropdowns();
        UpdateMatchCounter();
        PreviewRandomProfile();
    }

    private void PopulateCatalogDropdowns()
    {
        if (_catalog == null) return;

        var allBrands = _catalog.Devices
            .Select(d => d.Brand)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(b => b, StringComparer.OrdinalIgnoreCase)
            .Prepend("All")
            .ToArray();

        var allOses = _catalog.Devices
            .Select(d => d.Release)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => int.TryParse(r, out var n) ? n : 0)
            .Prepend("All")
            .ToArray();

        // Editable live-search + multi-token Brand/Model/OS ComboBoxes (MiChanger parity!)
        _cboBrand.Text = "All";
        ComboSearchHelper.Attach(_cboBrand, () => allBrands, multiToken: true, maxSuggestions: 100);

        _cboOs.Text = "All";
        ComboSearchHelper.Attach(_cboOs, () => allOses, multiToken: true, maxSuggestions: 20);

        _cboModel.Text = "All";
        ComboSearchHelper.Attach(_cboModel, () =>
        {
            var scoped = _catalog.FilterDevices(NormalizeFilter(_cboBrand.Text), null, NormalizeFilter(_cboOs.Text));
            return scoped
                .Select(d => string.IsNullOrWhiteSpace(d.MarketName) || d.MarketName.Equals(d.Model, StringComparison.OrdinalIgnoreCase)
                    ? d.Model
                    : $"{d.Model} — {d.MarketName}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Prepend("All");
        }, multiToken: false, maxSuggestions: 120);

        _cboBrand.TextChanged += (_, _) => { if (!_suppressFilterEvents) { _stagedPreviewProfile = null; UpdateMatchCounter(); } };
        _cboModel.TextChanged += (_, _) => { if (!_suppressFilterEvents) { _stagedPreviewProfile = null; UpdateMatchCounter(); } };
        _cboOs.TextChanged += (_, _) => { if (!_suppressFilterEvents) { _stagedPreviewProfile = null; UpdateMatchCounter(); } };

        // Countries (pinned top markets + all 217 countries, editable live search!)
        var priorityIsos = new[] { "us", "vn", "kr", "gb", "jp", "de", "sg", "ca", "au", "fr" };
        var countryGroups = _catalog.Carriers
            .GroupBy(c => c.CountryIso.ToLowerInvariant())
            .Select(g => (Iso: g.Key, Name: g.First().CountryName))
            .OrderBy(x =>
            {
                var p = Array.IndexOf(priorityIsos, x.Iso);
                return p >= 0 ? p : 100;
            })
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var countryDisplays = new List<string>();
        foreach (var (iso, name) in countryGroups)
        {
            var display = $"{iso.ToUpperInvariant()} — {name}";
            _countryDisplayToIso[display] = iso;
            _isoToCountryDisplay[iso] = display;
            countryDisplays.Add(display);
        }

        _cboCountry.Text = _isoToCountryDisplay.TryGetValue("us", out var usDisp) ? usDisp : "US — United States";
        ComboSearchHelper.Attach(_cboCountry, () => countryDisplays, multiToken: false, maxSuggestions: 250);

        _cboCarrier.Text = "Random";
        ComboSearchHelper.Attach(_cboCarrier, () =>
        {
            var iso = ResolveCountryIso(_cboCountry.Text);
            return _catalog.Carriers
                .Where(c => c.CountryIso.Equals(iso, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.CarrierName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Prepend("Random");
        }, multiToken: false, maxSuggestions: 150);

        _cboCountry.TextChanged += (_, _) =>
        {
            if (!_suppressFilterEvents) _stagedPreviewProfile = null;
            if (_chkRandomCarrier.Checked) _cboCarrier.Text = "Random";
        };
        _cboCarrier.TextChanged += (_, _) =>
        {
            if (!_suppressFilterEvents) _stagedPreviewProfile = null;
        };
    }

    public void OpenPackageManager()
    {
        using var dlg = new PackageManagerForm(_services, SelectedSerial ?? string.Empty, _prefs);
        dlg.ShowDialog(FindForm());
        UpdatePackageBadge();
    }

    public void OpenCatalogBrowser()
    {
        if (_catalog == null) return;
        using var dlg = new DeviceCatalogForm(_catalog.Devices, NormalizeFilter(_cboBrand.Text));
        if (dlg.ShowDialog(FindForm()) == DialogResult.OK && dlg.SelectedDevice != null)
        {
            var d = dlg.SelectedDevice;
            _suppressFilterEvents = true;
            try
            {
                _cboBrand.Text = d.Brand;
                _cboModel.Text = d.Model;
                _cboOs.Text = d.Release;
            }
            finally
            {
                _suppressFilterEvents = false;
            }
            UpdateMatchCounter();
            PreviewRandomProfile();
        }
    }

    public void UpdatePackageBadge()
    {
        _lblPackageCount.Text = $"Wipe: {_prefs.WipePackages.Count} · Uninstall: {_prefs.UninstallPackages.Count}";
    }

    private void UpdateMatchCounter()
    {
        if (_catalog == null)
        {
            _lblFilterMatch.Text = "Không tải được catalog.";
            return;
        }
        var matches = _catalog.FilterDevices(NormalizeFilter(ReadComboText(_cboBrand)), NormalizeFilter(ReadComboText(_cboModel)), NormalizeFilter(ReadComboText(_cboOs)));
        var brandCount = matches.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _lblFilterMatch.Text = matches.Count > 0
            ? $"Khớp: {matches.Count:N0} máy · {brandCount} hãng (có thể gõ nhiều hãng bằng dấu ,)"
            : "Không có máy nào khớp bộ lọc — sửa lại Brand / Model / OS";
        _lblFilterMatch.ForeColor = matches.Count > 0 ? DarkLorTheme.AccentGreen : DarkLorTheme.AccentRed;
    }

    private static string NormalizeFilter(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (t.Length == 0 || t.Equals("All", StringComparison.OrdinalIgnoreCase) || t == "*")
            return string.Empty;
        return t;
    }

    private string ResolveCountryIso(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(t)) return "us";
        if (_countryDisplayToIso.TryGetValue(t, out var mapped)) return mapped;
        var dash = t.IndexOf(" — ", StringComparison.Ordinal);
        if (dash > 0)
        {
            var prefix = VietnameseTextMatcher.FoldAscii(t[..dash]).Trim();
            if (prefix.Length == 2) return prefix;
        }
        var folded = VietnameseTextMatcher.FoldAscii(t).Trim();
        if (folded.Length == 2 && _isoToCountryDisplay.ContainsKey(folded)) return folded;
        if (folded is "viet nam" or "vietnam") return "vn";
        if (folded is "han quoc" or "korea" or "south korea") return "kr";
        if (folded is "nhat ban" or "japan") return "jp";
        if (folded is "my" or "hoa ky" or "united states" or "usa") return "us";
        var byName = _catalog?.Carriers.FirstOrDefault(c => VietnameseTextMatcher.MatchesContains(c.CountryName, t));
        return byName != null ? byName.CountryIso.ToLowerInvariant() : (folded.Length == 2 ? folded : "us");
    }

    private ProfileFilter BuildCurrentFilter(bool ignoreModel)
    {
        var brand = NormalizeFilter(ReadComboText(_cboBrand));
        var model = ignoreModel ? string.Empty : NormalizeFilter(ReadComboText(_cboModel));
        var os = NormalizeFilter(ReadComboText(_cboOs));
        var carrierRaw = ReadComboText(_cboCarrier).Trim();
        var carrier = (_chkRandomCarrier.Checked || string.IsNullOrEmpty(carrierRaw) || carrierRaw.Equals("Random", StringComparison.OrdinalIgnoreCase))
            ? null
            : carrierRaw;

        ProfileCoherenceGenerator.TryParseSdkSpoofMode(ReadComboText(_cboSdk), out var sdkMode);
        double? lat = double.TryParse(_txtLat.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lv) ? lv : null;
        double? lon = double.TryParse(_txtLon.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ov) ? ov : null;
        var tz = string.IsNullOrWhiteSpace(_txtTz.Text) ? null : _txtTz.Text.Trim();

        return new ProfileFilter
        {
            Brand = string.IsNullOrEmpty(brand) ? null : brand,
            Model = string.IsNullOrEmpty(model) ? null : model,
            Os = string.IsNullOrEmpty(os) ? null : os,
            SdkSpoofMode = sdkMode,
            CountryIso = ResolveCountryIso(ReadComboText(_cboCountry)),
            CarrierFilter = carrier,
            Lat = lat,
            Lon = lon,
            Timezone = tz,
        };
    }

    public ProfileV1 PreviewRandomProfile()
    {
        var gen = new ProfileCoherenceGenerator(_catalog ?? new CatalogRepository());
        ProfileV1 profile;
        try
        {
            profile = gen.Generate(BuildCurrentFilter(ignoreModel: false));
        }
        catch (InvalidOperationException ex)
        {
            SetOutcomeStatus($"Bộ lọc không khớp: {ex.Message}", DarkLorTheme.AccentRed);
            throw;
        }
        LastGeneratedProfile = profile;
        _stagedPreviewProfile = profile;
        DisplayProfile(profile);
        Log($"Random xem trước: {profile.Build.Brand} {profile.Build.Model} (Android {profile.Build.Release}, {profile.Telephony.SimCountryIso.ToUpperInvariant()}/{profile.Telephony.SimOperatorName})");
        return profile;
    }

    private ProfileV1 ApplyUserEditsFromInfoBoxes(ProfileV1 p)
    {
        var imei = _infoImei.Text.Trim();
        var iccid = _infoIccid.Text.Trim();
        var imsi = _infoImsi.Text.Trim();
        var phone = _infoPhone.Text.Trim();
        var tz = _infoTz.Text.Trim();
        var mac = _infoWifiMac.Text.Trim();
        var serial = _infoSerial.Text.Trim();

        double lat = double.TryParse(_infoLat.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lv)
            ? lv
            : p.Location.Latitude;
        double lon = double.TryParse(_infoLon.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ov)
            ? ov
            : p.Location.Longitude;

        var edited = p with
        {
            Hardware = p.Hardware with
            {
                SerialNo = !string.IsNullOrWhiteSpace(serial) ? serial : p.Hardware.SerialNo,
            },
            Telephony = p.Telephony with
            {
                Imei0 = !string.IsNullOrWhiteSpace(imei) ? imei : p.Telephony.Imei0,
                Iccid = !string.IsNullOrWhiteSpace(iccid) ? iccid : p.Telephony.Iccid,
                Imsi = !string.IsNullOrWhiteSpace(imsi) ? imsi : p.Telephony.Imsi,
                PhoneNumber = !string.IsNullOrWhiteSpace(phone) ? phone : p.Telephony.PhoneNumber,
            },
            Location = p.Location with
            {
                Latitude = lat,
                Longitude = lon,
                Timezone = !string.IsNullOrWhiteSpace(tz) ? tz : p.Location.Timezone,
            },
            Network = p.Network with
            {
                WifiMac = !string.IsNullOrWhiteSpace(mac) ? mac : p.Network.WifiMac,
            },
        };

        // Only apply manual field edits if the resulting profile still passes ProfileValidator; otherwise retain valid staged profile.
        return ProfileValidator.Validate(edited).IsValid ? edited : p;
    }

    private bool TryEnterBusy()
    {
        if (Interlocked.CompareExchange(ref _busyFlag, 1, 0) != 0)
            return false;
        SetBusyState(true);
        return true;
    }

    private void ExitBusy()
    {
        Interlocked.Exchange(ref _busyFlag, 0);
        SetBusyState(false);
    }

    private void SetBusyState(bool busy)
    {
        if (IsDisposed) return;
        Control[] controls =
        [
            _btnRandomPreview, _btnChange, _btnChangeWipe, _btnRandomChange,
            _btnChangeFactory,
            _btnPackageManager, _btnOpenCatalog, _btnTypeText, _btnOpenLink,
            _cboBrand, _cboModel, _cboOs, _cboCountry, _cboCarrier, _cboSdk, _cboWipe,
        ];
        foreach (var c in controls)
            c.Enabled = !busy;
        _fleet.SetOperationLocked(busy);
    }

    private void DisplayProfile(ProfileV1 p)
    {
        _infoBrand.Text = p.Build.Brand;
        _infoModel.Text = p.Build.Model;
        _infoMarket.Text = string.IsNullOrWhiteSpace(p.Build.MarketName) ? p.Build.Device : $"{p.Build.MarketName} ({p.Build.Device})";
        _infoOs.Text = $"Android {p.Build.Release} (SDK {p.Build.Sdk}) · {ProfileCoherenceGenerator.FormatSdkSpoofMode(p.Build.SdkSpoofMode)}";
        _infoImei.Text = p.Telephony.Imei0;
        _infoSimCode.Text = $"{p.Telephony.SimOperatorNumeric} ({p.Telephony.SimOperatorName})";
        _infoIccid.Text = p.Telephony.Iccid;
        _infoImsi.Text = p.Telephony.Imsi;
        _infoPhone.Text = p.Telephony.PhoneNumber;
        _infoLat.Text = p.Location.Latitude.ToString("F5", CultureInfo.InvariantCulture);
        _infoLon.Text = p.Location.Longitude.ToString("F5", CultureInfo.InvariantCulture);
        _infoTz.Text = p.Location.Timezone;
        _infoWifiMac.Text = p.Network.WifiMac;
        _infoSerial.Text = p.Hardware.SerialNo;
    }

    public Task RefreshDevicesAsync() => _fleet.RefreshDevicesAsync();

    public Task<OperationResult?> ChangeAsync()
        => ChangeBatchAsync(_fleet.CheckedSerials, randomFresh: false, deepWipe: false);

    public Task<OperationResult?> ChangeSingleAsync(string serial, bool randomFresh, bool deepWipe)
        => ChangeBatchAsync([serial], randomFresh, deepWipe);

    public Task<OperationResult?> ChangeWithOverrideAsync(bool randomFresh, bool deepWipe)
        => ChangeBatchAsync(_fleet.CheckedSerials, randomFresh, deepWipe);

    public async Task<OperationResult?> ChangeBatchAsync(IReadOnlyList<string> serials, bool randomFresh, bool deepWipe, string? wipeModeOverride = null)
    {
        if (_services == null) return null;
        if (serials.Count == 0)
        {
            SetOutcomeStatus("Chưa có thiết bị USB nào được chọn.", DarkLorTheme.AccentAmber);
            return null;
        }
        if (!TryEnterBusy())
        {
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện lệnh trên thiết bị, vui lòng chờ hoàn tất.");
        }

        try
        {
            if (randomFresh)
                _stagedPreviewProfile = null;

            OperationResult? lastResult = null;
            var selectedWipe = ReadComboText(_cboWipe);
            var wipeMode = !string.IsNullOrWhiteSpace(wipeModeOverride)
                ? wipeModeOverride
                : (deepWipe ? "deep" : (selectedWipe.Length > 0 ? selectedWipe : "none"));

            foreach (var serial in serials)
            {
                var filter = BuildCurrentFilter(ignoreModel: randomFresh);
                bool proxyOverrodeGeo = false;

                // Resolve row proxy and probe exit IP BEFORE profile generation so Carrier
                // (MCC/MNC/IMSI/ICCID/Phone), GPS, and Timezone match the proxy's exit country.
                var rowProxy = _fleet.GetProxyForSerial(serial);
                var proxyAction = ProxyAction.Keep;
                ProxySpec? proxySpec = null;
                if (_chkProxyOnChange.Checked && !string.IsNullOrWhiteSpace(rowProxy) &&
                    TryParseProxy(rowProxy, out var pt, out var ph, out var pp, out var pu, out var pw))
                {
                    proxyAction = ProxyAction.Replace;
                    proxySpec = new ProxySpec { Scheme = pt, Host = ph, Port = pp, User = pu, Pass = pw, FailClosed = _chkProxyFailClosed.Checked };
                    try
                    {
                        var probeSpec = $"{pt}://{ph}:{pp}";
                        var probeFn = ProxyProbeOverride ?? ((spec, timeout, token) => new ProxyGeoService().ProbeAndResolveAsync(spec, timeout, token));
                        var probe = await probeFn(probeSpec, TimeSpan.FromSeconds(4), CancellationToken.None);
                        if (probe.Reachable)
                        {
                            filter = ProxyGeoService.ApplyProbeToFilter(filter, probe, _catalog);
                            proxyOverrodeGeo = true;
                            if (!string.IsNullOrWhiteSpace(probe.CountryIso) || !string.IsNullOrWhiteSpace(probe.Timezone))
                            {
                                Log($"Proxy Geo [{serial}]: exit={probe.ExitIp ?? "ok"} country={probe.CountryIso ?? filter.CountryIso} tz={probe.Timezone ?? filter.Timezone ?? "?"}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"Proxy Geo [{serial}] bỏ qua (dùng cấu hình hiện tại): {ex.Message}");
                    }
                }

                ProfileV1 profile;
                if (!randomFresh && !proxyOverrodeGeo && _stagedPreviewProfile != null)
                {
                    profile = ApplyUserEditsFromInfoBoxes(_stagedPreviewProfile);
                    _stagedPreviewProfile = null;
                }
                else
                {
                    _stagedPreviewProfile = null;
                    try
                    {
                        profile = new ProfileCoherenceGenerator(_catalog ?? new CatalogRepository()).Generate(filter);
                    }
                    catch (InvalidOperationException ex)
                    {
                        SetOutcomeStatus($"Lỗi bộ lọc: {ex.Message}", DarkLorTheme.AccentRed);
                        return null;
                    }
                }

                var initialIntegrityMode = (_prefs.UseUnifiedIdentityWithKeybox && profile.Build.Sdk == 33)
                    ? "unified"
                    : "pif_split";
                profile = profile with
                {
                    Identifiers = profile.Identifiers with
                    {
                        HideDevOptions = _chkHideDevOptions.Checked,
                        HideAdb = _chkHideDevOptions.Checked,
                        IntegrityIdentityMode = initialIntegrityMode,
                    },
                    Battery = profile.Battery with
                    {
                        LevelStart = (int)_numBatteryPct.Value,
                        TempDecidegc = (int)_numBatteryTemp.Value * 10,
                        HideUsbCharging = _chkHideUsb.Checked,
                    },
                };
                LastGeneratedProfile = profile;
                DisplayProfile(profile);
                _progressLog.Clear();
                _progressLog.Add($"generate_profile:{profile.Build.Brand} {profile.Build.Model}");

                Log($"Bắt đầu Đổi danh tính [{serial}] -> {profile.Build.Brand} {profile.Build.Model} (Android {profile.Build.Release}, wipe={wipeMode})");

                // Admin-configured auto Keybox / PIF before reboot (supports ProfileServer, local keybox, or bundled Assets/pif.json)
                var wantKeybox = _prefs.AutoApplyKeyboxOnChange &&
                    (!string.IsNullOrWhiteSpace(_prefs.KeyboxSource) || !string.IsNullOrWhiteSpace(_prefs.ProfileServerUrl) || IntegrityProvisioner.HasBundledKeybox());
                var wantPif = _prefs.AutoApplyPifOnChange &&
                    (!string.IsNullOrWhiteSpace(_prefs.ProfileServerUrl) ||
                     IntegrityProvisioner.HasBundledPif() ||
                     !string.IsNullOrWhiteSpace(_prefs.KeyboxSource));
                if (wantKeybox || wantPif)
                {
                    try
                    {
                        var provRes = await IntegrityProvisioner.ApplyConfiguredIntegrityDetailedAsync(_services, _prefs, serial, profile);
                        if (provRes.Applied) Log($"Auto Integrity [{serial}]: {provRes.Message}");
                        else if (!string.IsNullOrWhiteSpace(provRes.RejectedKeyboxReason)) Log($"Auto Integrity [{serial}] cảnh báo: {provRes.Message}");

                        // Synchronize INTEGRITY_IDENTITY_MODE in profile.kv with actual eligible keybox + SDK 33 state.
                        var finalMode = (_prefs.UseUnifiedIdentityWithKeybox && profile.Build.Sdk == 33 && provRes.KeyboxActive)
                            ? "unified"
                            : "pif_split";
                        if (!string.Equals(profile.Identifiers.IntegrityIdentityMode, finalMode, StringComparison.Ordinal))
                        {
                            profile = profile with
                            {
                                Identifiers = profile.Identifiers with { IntegrityIdentityMode = finalMode },
                            };
                            LastGeneratedProfile = profile;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"Auto Integrity [{serial}] cảnh báo: {ex.Message}");
                    }
                }

                _fleet.SetRowMessage(serial, IsVi ? "Đang tạo hồ sơ & chuẩn bị đổi danh tính..." : "Generating profile & preparing...", IsVi ? "Đang chuẩn bị" : "Preparing");
                var progress = new Progress<ChangeStepProgress>(p =>
                {
                    _progressLog.Add($"{p.Step}:{p.Message}");
                    var (friendly, connBadge) = FormatChangeStage(p.Step, p.Message);
                    _fleet.SetRowMessage(serial, friendly, connBadge);
                    _fleet.SetStatus($"[{serial}] {friendly}", DarkLorTheme.AccentBlue);
                });

                var wipeSpec = new WipeSpec
                {
                    Mode = wipeMode,
                    WipePackages = _prefs.WipePackages.ToArray(),
                    UninstallPackages = _prefs.UninstallPackages.ToArray(),
                };

                var res = await _services.Backend.ChangeAndVerifyAsync(
                    serial,
                    profile,
                    wipeSpec,
                    proxyAction,
                    proxySpec,
                    BootTimeout,
                    progress,
                    CancellationToken.None);

                lastResult = res;
                var statusText = FormatOutcome(res);
                SetOutcomeStatus(statusText, ColorForOutcome(res.Outcome));
                _fleet.SetRowMessage(serial, statusText, res.Outcome == OperationOutcome.Verified ? "ready" : "check");
                Log($"Hoàn tất [{serial}]: {statusText}");

                if (res.Outcome == OperationOutcome.Verified && !string.IsNullOrWhiteSpace(_prefs.AutoInstallApkFolder) && Directory.Exists(_prefs.AutoInstallApkFolder))
                    await AutoInstallFolderApksAsync(serial, _prefs.AutoInstallApkFolder);
            }

            return lastResult;
        }
        finally
        {
            ExitBusy();
        }
    }

    private async Task AutoInstallFolderApksAsync(string serial, string folder)
    {
        if (_services == null) return;
        var files = Directory.GetFiles(folder, "*.*")
            .Where(f => f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xapk", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        foreach (var file in files)
        {
            Log($"Auto-install [{serial}]: {Path.GetFileName(file)}");
            await _services.Backend.TransportFor(serial).RunAsync(serial, $"install -r \"{file}\"", CancellationToken.None);
        }
    }

    public Task<OperationResult?> SetProxyAsync()
    {
        var serial = SelectedSerial;
        if (string.IsNullOrEmpty(serial)) return Task.FromResult<OperationResult?>(null);
        return SetProxyForSerialAsync(serial, ProxyInput, runAutoGeo: false);
    }

    public async Task<OperationResult?> SetProxyForSerialAsync(string serial, string rawProxy, bool runAutoGeo = true)
    {
        if (_services == null) return null;
        if (string.IsNullOrWhiteSpace(rawProxy))
        {
            SetOutcomeStatus($"Dòng [{serial}] chưa nhập Proxy (host:port[:user:pass]).", DarkLorTheme.AccentAmber);
            return null;
        }

        if (!TryParseProxy(rawProxy, out var type, out var host, out var port, out var user, out var pass))
        {
            SetOutcomeStatus("Proxy sai định dạng — dùng host:port, host:port:user:pass hoặc socks5://...", DarkLorTheme.AccentRed);
            return null;
        }

        _fleet.SetRowMessage(serial, $"Đang bật {type} {host}:{port}...");
        var spec = new ProxySpec { Scheme = type, Host = host, Port = port, User = user, Pass = pass, FailClosed = _chkProxyFailClosed.Checked };
        var res = await _services.Backend.ExecuteWriteAsync(
            serial,
            "set_proxy",
            (client, ct2) => client.SetProxyAsync(spec, ct2),
            CancellationToken.None);

        var ok = res.Outcome is OperationOutcome.Verified or OperationOutcome.Accepted;
        var statusText = FormatOutcome(res);
        SetOutcomeStatus($"Proxy [{serial}]: {statusText}", ColorForOutcome(res.Outcome));
        _fleet.SetRowMessage(serial, ok ? $"Proxy ON ({host}:{port})" : statusText);
        Log($"SET_PROXY [{serial}] {type}://{host}:{port} -> {statusText}");

        if (ok && runAutoGeo && _chkProxyAutoGeo.Checked)
            _ = ProbeProxyGeoAsync(serial, rawProxy, applyGeoToDevice: true);

        return res;
    }

    public Task<OperationResult?> ClearProxyAsync()
    {
        var serial = SelectedSerial;
        if (string.IsNullOrEmpty(serial)) return Task.FromResult<OperationResult?>(null);
        return ClearProxyForSerialAsync(serial);
    }

    public async Task<OperationResult?> ClearProxyForSerialAsync(string serial)
    {
        if (_services == null) return null;
        var res = await _services.Backend.ExecuteWriteAsync(
            serial,
            "clear_proxy",
            (client, ct2) => client.ClearProxyAsync(ct2),
            CancellationToken.None);
        var ok = res.Outcome is OperationOutcome.Verified or OperationOutcome.Accepted;
        var statusText = FormatOutcome(res);
        SetOutcomeStatus($"Clear Proxy [{serial}]: {statusText}", ColorForOutcome(res.Outcome));
        _fleet.SetRowMessage(serial, ok ? "Proxy OFF" : statusText);
        Log($"CLEAR_PROXY [{serial}] -> {statusText}");
        return res;
    }

    public async Task ProbeProxyGeoAsync(string serial, string rawProxy, bool applyGeoToDevice)
    {
        if (!TryParseProxy(rawProxy, out var type, out var host, out var port, out _, out _))
        {
            SetOutcomeStatus("Proxy chưa hợp lệ để kiểm tra IP.", DarkLorTheme.AccentAmber);
            return;
        }
        _fleet.SetRowMessage(serial, "Đang check IP Proxy...");
        try
        {
            var probeSpec = $"{type}://{host}:{port}";
            var geo = await new ProxyGeoService().ProbeAndResolveAsync(probeSpec, TimeSpan.FromSeconds(10), CancellationToken.None);
            if (!geo.Reachable)
            {
                _fleet.SetRowMessage(serial, "Proxy không kết nối được");
                Log($"Check IP [{serial}] thất bại: không kết nối được {probeSpec}");
                return;
            }

            if (geo.Latitude.HasValue) _txtLat.Text = geo.Latitude.Value.ToString("F5", CultureInfo.InvariantCulture);
            if (geo.Longitude.HasValue) _txtLon.Text = geo.Longitude.Value.ToString("F5", CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(geo.Timezone)) _txtTz.Text = geo.Timezone;
            if (!string.IsNullOrWhiteSpace(geo.CountryIso)) SelectedCountryIso = geo.CountryIso;

            var summary = $"IP {geo.ExitIp ?? "OK"} ({geo.CountryIso ?? "?"} · {geo.City ?? "?"} · {geo.Timezone ?? "?"})";
            _fleet.SetRowMessage(serial, summary);
            Log($"Check IP [{serial}]: {summary}");

            if (applyGeoToDevice && _services != null && geo.Latitude.HasValue && geo.Longitude.HasValue)
            {
                var loc = new LocationInfo
                {
                    Enabled = true,
                    Latitude = geo.Latitude.Value,
                    Longitude = geo.Longitude.Value,
                    Timezone = geo.Timezone ?? "America/New_York",
                };
                await _services.Backend.ExecuteWriteAsync(
                    serial,
                    "hot_location",
                    (client, ct2) => client.HotUpdateLocationAsync(loc, ct2),
                    CancellationToken.None);
                Log($"Auto-Geo [{serial}] -> {loc.Latitude:F4}, {loc.Longitude:F4} ({loc.Timezone})");
            }
        }
        catch (Exception ex)
        {
            _fleet.SetRowMessage(serial, $"Check IP lỗi: {ex.Message}");
        }
    }

    public Task<OperationResult?> ChangeSimOnlyAsync()
        => SelectedSerial is { Length: > 0 } s ? ChangeSimForSerialAsync(s) : Task.FromResult<OperationResult?>(null);

    public async Task<OperationResult?> ChangeSimForSerialAsync(string serial)
    {
        if (_services == null) return null;
        if (!TryEnterBusy())
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện lệnh trước đó.");
        try
        {
            var p = new ProfileCoherenceGenerator(_catalog ?? new CatalogRepository()).Generate(BuildCurrentFilter(ignoreModel: true));
            DisplayProfile(p);
            var res = await _services.Backend.ExecuteWriteAsync(
                serial,
                "hot_sim",
                (client, ct2) => client.HotUpdateSimAsync(p.Telephony, ct2),
                CancellationToken.None);
            var text = FormatOutcome(res);
            SetOutcomeStatus($"Đổi SIM [{serial}]: {text}", ColorForOutcome(res.Outcome));
            _fleet.SetRowMessage(serial, $"SIM -> {p.Telephony.SimCountryIso.ToUpperInvariant()} {p.Telephony.SimOperatorName}");
            Log($"HOT_UPDATE_SIM [{serial}] -> {text}");
            return res;
        }
        finally
        {
            ExitBusy();
        }
    }

    public Task<OperationResult?> ChangeLocationOnlyAsync()
        => SelectedSerial is { Length: > 0 } s ? ChangeLocationForSerialAsync(s) : Task.FromResult<OperationResult?>(null);

    public async Task<OperationResult?> ChangeLocationForSerialAsync(string serial)
    {
        if (_services == null) return null;
        if (!TryEnterBusy())
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện lệnh trước đó.");
        try
        {
            var p = new ProfileCoherenceGenerator(_catalog ?? new CatalogRepository()).Generate(BuildCurrentFilter(ignoreModel: true));
            DisplayProfile(p);
            var res = await _services.Backend.ExecuteWriteAsync(
                serial,
                "hot_location",
                (client, ct2) => client.HotUpdateLocationAsync(p.Location, ct2),
                CancellationToken.None);
            var text = FormatOutcome(res);
            SetOutcomeStatus($"Đổi Vị trí [{serial}]: {text}", ColorForOutcome(res.Outcome));
            _fleet.SetRowMessage(serial, $"Geo -> {p.Location.Latitude:F3},{p.Location.Longitude:F3} ({p.Location.Timezone})");
            Log($"HOT_UPDATE_LOCATION [{serial}] -> {text}");
            return res;
        }
        finally
        {
            ExitBusy();
        }
    }

    public Task<OperationResult?> ApplyBatteryAsync()
        => SelectedSerial is { Length: > 0 } s ? ApplyBatteryForSerialAsync(s) : Task.FromResult<OperationResult?>(null);

    public async Task<OperationResult?> ApplyBatteryForSerialAsync(string serial)
    {
        if (_services == null) return null;
        if (!TryEnterBusy())
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện lệnh trước đó.");
        try
        {
            var pct = (int)_numBatteryPct.Value;
            var temp = (int)_numBatteryTemp.Value * 10;
            var bat = new BatteryInfo
            {
                SpoofEnabled = true,
                LevelStart = pct,
                DrainPctPerHour = 4,
                TempDecidegc = temp,
                VoltageMv = 4050,
                HideUsbCharging = _chkHideUsb.Checked,
            };
            var res = await _services.Backend.ExecuteWriteAsync(
                serial,
                "set_battery",
                (client, ct2) => client.SetBatteryAsync(bat, ct2),
                CancellationToken.None);
            var text = FormatOutcome(res);
            SetOutcomeStatus($"Pin [{serial}]: {text}", ColorForOutcome(res.Outcome));
            _fleet.SetRowMessage(serial, $"Pin -> {pct}% · {temp / 10.0:F0}°C");
            Log($"SET_BATTERY [{serial}] -> {text}");
            return res;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task<OperationResult?> WipeOnlyAsync()
    {
        if (_services == null) return null;
        var serial = SelectedSerial;
        if (string.IsNullOrEmpty(serial)) return null;
        if (!TryEnterBusy())
            return OperationResult.Failed("OPERATION_BUSY", "Đang thực hiện lệnh trước đó.");
        try
        {
            var selectedWipe = ReadComboText(_cboWipe);
            var wipeMode = selectedWipe.Length > 0 && selectedWipe != "none" ? selectedWipe : "standard";
            var spec = new WipeSpec
            {
                Mode = wipeMode,
                WipePackages = _prefs.WipePackages.ToArray(),
                UninstallPackages = _prefs.UninstallPackages.ToArray(),
            };
            var res = await _services.Backend.ExecuteWriteAsync(
                serial,
                "wipe_clean",
                (client, ct2) => client.WipeCleanAsync(spec, ct2),
                CancellationToken.None);
            var text = FormatOutcome(res);
            SetOutcomeStatus($"Wipe [{serial}]: {text}", ColorForOutcome(res.Outcome));
            _fleet.SetRowMessage(serial, $"Wipe ({wipeMode}): {text}");
            Log($"WIPE_CLEAN [{serial}] ({wipeMode}) -> {text}");
            return res;
        }
        finally
        {
            ExitBusy();
        }
    }

    private async Task SendQuickTextAsync()
    {
        if (_services == null || SelectedSerial is not { Length: > 0 } serial) return;
        var text = _txtQuickInput.Text;
        if (string.IsNullOrEmpty(text)) return;
        try
        {
            await _services.Backend.InputTextAsync(serial, text, _chkUseAdbKeyboard.Checked, CancellationToken.None);
        }
        catch
        {
            var adb = _services.Backend.TransportFor(serial);
            if (_chkUseAdbKeyboard.Checked)
            {
                var b64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
                await adb.RunAsync(serial, $"shell am broadcast -a ADB_INPUT_B64 --es msg {b64}", CancellationToken.None);
            }
            else
            {
                var escaped = text.Replace(" ", "%s").Replace("\"", "\\\"");
                await adb.RunAsync(serial, $"shell input text \"{escaped}\"", CancellationToken.None);
            }
        }
        Log($"Gửi Text [{serial}] ({text.Length} ký tự).");
    }

    private async Task OpenQuickLinkAsync()
    {
        if (_services == null || SelectedSerial is not { Length: > 0 } serial) return;
        var url = _txtQuickInput.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        try
        {
            await _services.Backend.OpenUrlAsync(serial, url, CancellationToken.None);
        }
        catch
        {
            await _services.Backend.TransportFor(serial).RunAsync(serial, $"shell am start -a android.intent.action.VIEW -d \"{url}\"", CancellationToken.None);
        }
        Log($"Mở Link [{serial}]: {url}");
    }

    public static bool TryParseProxy(string raw, out string type, out string host, out int port, out string? user, out string? pass)
    {
        type = "socks5"; host = string.Empty; port = 0; user = null; pass = null;
        var s = raw.Trim();
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) { type = "http"; s = s[7..]; }
        else if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { type = "http"; s = s[8..]; }
        else if (s.StartsWith("socks5://", StringComparison.OrdinalIgnoreCase)) { type = "socks5"; s = s[9..]; }

        if (s.Contains('@'))
        {
            var at = s.LastIndexOf('@');
            var creds = s[..at].Split(':', 2);
            user = creds[0];
            pass = creds.Length > 1 ? creds[1] : string.Empty;
            s = s[(at + 1)..];
        }

        var parts = s.Split(':');
        if (parts.Length < 2 || !int.TryParse(parts[1], out port) || port <= 0 || port > 65535)
            return false;

        host = parts[0].Trim();
        if (string.IsNullOrEmpty(host)) return false;
        if (parts.Length >= 4 && user == null)
        {
            user = parts[2];
            pass = string.Join(':', parts.Skip(3));
        }
        return true;
    }

    private static Color ColorForOutcome(OperationOutcome outcome) => outcome switch
    {
        OperationOutcome.Verified => DarkLorTheme.AccentGreen,
        OperationOutcome.Accepted => DarkLorTheme.AccentTeal,
        OperationOutcome.Unverified => DarkLorTheme.AccentAmber,
        _ => DarkLorTheme.AccentRed,
    };

    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);

    private static (string Message, string? ConnectionBadge) FormatChangeStage(string step, string detail)
    {
        var vi = IsVi;
        return step switch
        {
            "connect" => (vi ? "Đang kết nối thiết bị..." : "Connecting to device...", vi ? "Đang kết nối" : "Connecting"),
            "apply_reboot" => (vi ? "Đang ghi hồ sơ mới & khởi động lại thiết bị..." : "Writing new profile & rebooting device...", vi ? "Đang gửi" : "Applying"),
            "rebooting" => (vi ? "Thiết bị đang tắt nguồn để khởi động lại..." : "Device shutting down to reboot...", vi ? "Đang reboot" : "Rebooting"),
            "booting" => (
                int.TryParse(detail, out var sec) && sec > 0
                    ? (vi ? $"Thiết bị đang khởi động ({sec}s)..." : $"Device booting ({sec}s)...")
                    : (vi ? "Thiết bị đang khởi động..." : "Device booting..."),
                vi ? "Đang boot" : "Booting"),
            "booted_preparing" => (vi ? "Thiết bị đã lên nguồn, đang chuẩn bị dịch vụ..." : "Device booted, preparing services...", vi ? "Đã lên nguồn" : "Preparing"),
            "verify_status" => (vi ? "Thiết bị đã lên nguồn, đang kiểm tra trạng thái..." : "Device online, checking status...", vi ? "Đang kiểm tra" : "Checking"),
            "verify_early_init" => (vi ? "Đang đồng bộ danh tính phần cứng (kernel)..." : "Syncing hardware identity (kernel)...", vi ? "Đang đồng bộ" : "Syncing"),
            "verify_identity" => (vi ? "Đang đối chiếu danh tính thiết bị mới..." : "Verifying new device identity...", vi ? "Đang xác minh" : "Verifying"),
            "verified" => (vi ? "Sẵn sàng" : "Ready", vi ? "Sẵn sàng" : "Ready"),
            _ => (string.IsNullOrWhiteSpace(detail) ? step : detail, null),
        };
    }

    private static string FormatOutcome(OperationResult r) => r.Outcome switch
    {
        OperationOutcome.Verified => Strings.Get("Outcome_Verified"),
        OperationOutcome.Accepted => Strings.Get("Outcome_Accepted"),
        OperationOutcome.Unverified => $"{Strings.Get("Outcome_Unverified")}: {r.ErrorCode ?? r.Message}",
        _ => $"{Strings.Get("Outcome_Failed")}: {r.ErrorCode ?? r.Message}",
    };

    private void SetOutcomeStatus(string text, Color color)
    {
        LastStatusText = text;
        _fleet.SetStatus(text, color);
    }

    private void Log(string msg) => ActivityLogged?.Invoke(msg);
}
