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
    private static readonly string[] SdkModes = ["strict_match", "upward_safe", "pin_a13"];
    private static readonly string[] WipeModes = ["none", "lite", "standard", "deep", "factory_reset"];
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
    private readonly SectionBox _grpDeviceInfo = new() { Name = "profileDetails" };
    private readonly SectionBox _grpQuickInput = new() { Name = "quickSend", HasHeader = false };
    private readonly Label _sendTarget = MakeRightLabel("");
    private readonly SectionBox _grpPhoneSettings = new() { Name = "deviceSettings", HasHeader = false };
    private readonly SectionBox _grpDeviceFilter = new();
    private readonly SectionBox _grpActions = new() { Name = "actionBar" };
    private readonly ToolTip _tips = new();
    private readonly Label _preservation = new();
    private readonly List<(Label Label, TextBox Field, string Vi, string En)> _infoLabels = [];
    private readonly Label _lblCountry = MakeRightLabel("Quốc gia");
    private readonly Label _lblCarrier = MakeRightLabel("Nhà mạng");
    private readonly Label _lblSdk = MakeRightLabel("SDK Mode");
    private readonly Label _lblWipe = MakeRightLabel("Wipe");
    private readonly Label _lblLat = MakeRightLabel("Vĩ độ");
    private readonly Label _lblLon = MakeRightLabel("Kinh độ");
    private readonly Label _lblTz = MakeRightLabel("Múi giờ");
    private readonly Label _lblBattery = MakeRightLabel("Pin giả lập");
    private readonly Label _lblBrand = MakeRightLabel("Hãng");
    private readonly Label _lblModel = MakeRightLabel("Model");
    private readonly Label _lblOs = MakeRightLabel("Android");

    // Actions (Right bottom-right — clean core actions, hot SIM/Loc/Battery live in right-click menu)
    private readonly Button _btnRandomPreview = new();
    private readonly Button _btnChange = new();
    private readonly Button _btnChangeWipe = new() { Name = "changeWipe" };
    private readonly Button _btnRandomChange = new() { Name = "randomChange" };
    private readonly Button _btnChangeFactory = new() { Name = "changeFactory" };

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
        if ((!cb.IsHandleCreated || cb.DropDownStyle == ComboBoxStyle.DropDownList)
            && cb.SelectedIndex >= 0 && cb.SelectedIndex < cb.Items.Count)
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
        get => SdkModes[Math.Max(0, _cboSdk.SelectedIndex)];
        set => _cboSdk.SelectedIndex = Math.Max(0, Array.IndexOf(SdkModes, value));
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedWipeMode
    {
        get => WipeModes[Math.Max(0, _cboWipe.SelectedIndex)];
        set => _cboWipe.SelectedIndex = Math.Max(0, Array.IndexOf(WipeModes, value));
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedBrand
    {
        get => NormalizeFilter(ReadComboText(_cboBrand));
        set => WriteComboText(_cboBrand, NormalizeFilter(value).Length == 0 ? AllLabel : value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedModel
    {
        get => NormalizeFilter(ReadComboText(_cboModel));
        set => WriteComboText(_cboModel, NormalizeFilter(value).Length == 0 ? AllLabel : value);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedOs
    {
        get => NormalizeFilter(ReadComboText(_cboOs));
        set => WriteComboText(_cboOs, NormalizeFilter(value).Length == 0 ? AllLabel : value);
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
        _fleet.TargetsChanged += RefreshTargetControls;
        Disposed += (_, _) => _fleet.TargetsChanged -= RefreshTargetControls;
        _txtQuickInput.TextChanged += (_, _) => RefreshTargetControls();
        PopulateCatalogDropdowns();
        UpdatePackageBadge();
        UpdateMatchCounter();
        ApplyLocalization();
    }

    private static TableLayoutPanel Grid(int columns, int rows)
    {
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows,
            Margin = Padding.Empty, Padding = Padding.Empty,
            BackColor = DarkLorTheme.BgSurface, Font = DarkLorTheme.UiFont,
        };
        return grid;
    }

    internal const int WorkspaceHeight = 332;

    private void BuildLayout()
    {
        var root = Grid(2, 1);
        root.BackColor = DarkLorTheme.BgApp;
        root.MinimumSize = AutoScrollMinSize = new Size(920, WorkspaceHeight);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 71));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        BuildDeviceInfoGroup();
        _grpDeviceInfo.Margin = new Padding(0, 0, 8, 0);
        root.Controls.Add(_grpDeviceInfo, 0, 0);

        var right = Grid(1, 3);
        right.BackColor = DarkLorTheme.BgApp;
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 144));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        BuildQuickInputGroup();
        BuildPhoneSettingsGroup();
        BuildFilters();
        BuildActionBar();

        foreach (var section in new[] { _grpDeviceInfo, _grpDeviceFilter, _grpActions })
            section.Padding = new Padding(12, 19, 12, 8);
        _grpQuickInput.Margin = _grpPhoneSettings.Margin = new Padding(0, 0, 0, 6);
        _grpQuickInput.Padding = _grpPhoneSettings.Padding = new Padding(12, 6, 12, 6);
        right.Controls.Add(_grpQuickInput, 0, 0);
        right.Controls.Add(_grpPhoneSettings, 0, 1);

        // Filters and direct actions share the same row even at the smallest window size.
        var bottom = Grid(2, 1);
        bottom.BackColor = DarkLorTheme.BgApp;
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _grpDeviceFilter.Margin = new Padding(0, 0, 8, 0);
        bottom.Controls.Add(_grpDeviceFilter, 0, 0);
        bottom.Controls.Add(_grpActions, 1, 0);
        right.Controls.Add(bottom, 0, 2);
        root.Controls.Add(right, 1, 0);
        Controls.Add(root);
        Disposed += (_, _) => _tips.Dispose();
    }

    private void BuildDeviceInfoGroup()
    {
        var table = Grid(2, 13);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void Field(string vi, string en, TextBox text, bool editable = false, TextBox? second = null)
        {
            int row = _infoLabels.Count;
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 13));
            var label = MakeRightLabel(vi);
            _infoLabels.Add((label, text, vi, en));
            table.Controls.Add(label, 0, row);
            InputFrame Prepare(TextBox field)
            {
                field.ReadOnly = !editable;
                DarkLorTheme.StyleTextBox(field);
                if (editable) field.Font = DarkLorTheme.MonoFont;
                var frame = new InputFrame(field) { TabIndex = row, Margin = new Padding(0, 1, 0, 1) };
                return frame;
            }
            if (second == null)
            {
                table.Controls.Add(Prepare(text), 1, row);
                return;
            }
            var pair = Grid(2, 1);
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pair.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pair.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var first = Prepare(text);
            first.Margin = new Padding(0, 1, 3, 1);
            pair.Controls.Add(first, 0, 0);
            pair.Controls.Add(Prepare(second), 1, 0);
            table.Controls.Add(pair, 1, row);
        }

        Field("Hãng", "Brand", _infoBrand);
        Field("Mã máy", "Model", _infoModel);
        Field("Tên máy", "Name", _infoMarket);
        Field("Android", "Android", _infoOs);
        Field("IMEI", "IMEI", _infoImei, true);
        Field("Mã SIM", "SIM code", _infoSimCode);
        Field("ICCID", "ICCID", _infoIccid, true);
        Field("IMSI", "IMSI", _infoImsi, true);
        Field("Số ĐT", "Phone", _infoPhone, true);
        Field("Tọa độ", "Location", _infoLat, true, _infoLon);
        Field("Múi giờ", "Time zone", _infoTz, true);
        Field("MAC Wi-Fi", "Wi-Fi MAC", _infoWifiMac, true);
        Field("Serial", "Serial", _infoSerial, true);
        _grpDeviceInfo.Controls.Add(table);
    }

    private static void ComboField(TableLayoutPanel parent, int column, Label label, ComboBox combo)
    {
        label.Margin = new Padding(0, 0, 4, 2);
        parent.Controls.Add(label, column, 0);
        combo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        combo.Margin = new Padding(0, 0, 8, 0);
        DarkLorTheme.StyleCombo(combo);
        parent.Controls.Add(combo, column, 1);
    }

    private void BuildFilters()
    {
        _grpDeviceFilter.Name = "deviceFilter";
        var table = Grid(2, 3);
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        void AddFilter(int row, Label label, ComboBox combo)
        {
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100f / 3));
            table.Controls.Add(label, 0, row);
            combo.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            combo.Margin = Padding.Empty;
            DarkLorTheme.StyleCombo(combo);
            table.Controls.Add(combo, 1, row);
        }
        AddFilter(0, _lblBrand, _cboBrand);
        AddFilter(1, _lblModel, _cboModel);
        AddFilter(2, _lblOs, _cboOs);
        _cboModel.DropDownWidth = LogicalToDeviceUnits(360);
        _grpDeviceFilter.Controls.Add(table);
        _lblFilterMatch.Font = DarkLorTheme.SmallFont;
        _lblFilterMatch.TextAlign = ContentAlignment.MiddleRight;
        _lblFilterMatch.AutoEllipsis = true;
        _grpDeviceFilter.AddAccessory(_lblFilterMatch, 139);
    }

    private void BuildPhoneSettingsGroup()
    {
        var settings = Grid(4, 5);
        foreach (var width in new[] { 26, 29, 23, 22 })
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, width));
        foreach (var height in new[] { 18, 29, 33 })
            settings.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        _grpPhoneSettings.Controls.Add(settings);

        _cboSdk.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboSdk.SelectedIndexChanged += (_, _) => { if (!_suppressFilterEvents) _stagedPreviewProfile = null; };
        _cboWipe.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboWipe.SelectedIndexChanged += (_, _) => UpdatePreservation();
        ComboField(settings, 0, _lblCountry, _cboCountry);
        ComboField(settings, 1, _lblCarrier, _cboCarrier);
        ComboField(settings, 2, _lblSdk, _cboSdk);
        ComboField(settings, 3, _lblWipe, _cboWipe);
        _cboWipe.Margin = Padding.Empty;
        _cboCountry.DropDownWidth = _cboCarrier.DropDownWidth = LogicalToDeviceUnits(260);

        var details = Grid(11, 1);
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        settings.Controls.Add(details, 0, 2);
        settings.SetColumnSpan(details, 4);
        void AddDetail(Control control, SizeType sizing = SizeType.AutoSize, int width = 0)
        {
            int col = details.ColumnStyles.Count;
            details.ColumnStyles.Add(new ColumnStyle(sizing, width));
            if (control is Label label)
            {
                label.AutoSize = true;
                label.Dock = DockStyle.None;
                label.Anchor = AnchorStyles.Left;
                label.Margin = new Padding(0, 0, 5, 0);
            }
            details.Controls.Add(control, col, 0);
        }
        void Coordinate(Label label, TextBox field, int width)
        {
            AddDetail(label);
            DarkLorTheme.StyleTextBox(field);
            AddDetail(new InputFrame(field, horizontalInset: 4) { Margin = new Padding(0, 4, 8, 4) }, SizeType.Percent, width);
        }
        Coordinate(_lblLat, _txtLat, 26);
        Coordinate(_lblLon, _txtLon, 28);
        Coordinate(_lblTz, _txtTz, 46);
        AddDetail(_lblBattery);
        _numBatteryPct.Minimum = 5; _numBatteryPct.Maximum = 100; _numBatteryPct.Value = 72;
        _numBatteryTemp.Minimum = 20; _numBatteryTemp.Maximum = 45; _numBatteryTemp.Value = 30;
        foreach (var num in new[] { _numBatteryPct, _numBatteryTemp })
        {
            num.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            num.Margin = new Padding(0, 0, 3, 0);
            num.Font = DarkLorTheme.UiFont;
            AddDetail(num, SizeType.Absolute, 55);
            AddDetail(MakeRightLabel(num == _numBatteryPct ? "%" : "°C"));
        }

        void Option(CheckBox box, int column, int row)
        {
            DarkLorTheme.StyleCheckBox(box);
            box.Margin = Padding.Empty;
            box.Anchor = AnchorStyles.Left;
            settings.Controls.Add(box, column, row);
        }
        _chkRandomCarrier.Checked = _chkHideUsb.Checked = true;
        _chkHideDevOptions.Checked = _prefs.HideDeveloperOptions;
        _chkHideDevOptions.CheckedChanged += async (_, _) =>
        {
            _prefs.HideDeveloperOptions = _chkHideDevOptions.Checked;
            _prefs.Save();
            if (_services != null && _fleet.SingleTarget is { Length: > 0 } s && IsHandleCreated)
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
        _chkProxyFailClosed.Checked = _chkProxyAutoGeo.Checked = true;
        Option(_chkRandomCarrier, 0, 3);
        Option(_chkProxyAutoGeo, 0, 4);
        Option(_chkHideUsb, 1, 3);
        Option(_chkHideDevOptions, 1, 4);
        Option(_chkProxyOnChange, 2, 3);
        Option(_chkProxyFailClosed, 2, 4);

        var packages = Grid(1, 2);
        packages.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        packages.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        packages.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        DarkLorTheme.StyleButton(_btnPackageManager, DarkLorTheme.BgSurface, height: 29);
        _btnPackageManager.Name = "btnPackageManager";
        _btnPackageManager.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _btnPackageManager.Margin = Padding.Empty;
        _btnPackageManager.Click += (_, _) => OpenPackageManager(_fleet.SingleTarget);
        packages.Controls.Add(_btnPackageManager, 0, 0);
        _lblPackageCount.Anchor = AnchorStyles.None;
        _lblPackageCount.Margin = Padding.Empty;
        _lblPackageCount.AutoSize = true;
        _lblPackageCount.ForeColor = DarkLorTheme.TextMuted;
        _lblPackageCount.Font = DarkLorTheme.SmallFont;
        packages.Controls.Add(_lblPackageCount, 0, 1);
        settings.Controls.Add(packages, 3, 3);
        settings.SetRowSpan(packages, 2);
    }

    private void BuildQuickInputGroup()
    {
        var line = Grid(5, 1);
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 99));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 99));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        line.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _sendTarget.Font = DarkLorTheme.BoldFont;
        _sendTarget.ForeColor = DarkLorTheme.TextPrimary;
        _sendTarget.Margin = new Padding(0, 0, 8, 0);
        line.Controls.Add(_sendTarget, 0, 0);
        DarkLorTheme.StyleTextBox(_txtQuickInput);
        line.Controls.Add(new InputFrame(_txtQuickInput), 1, 0);
        foreach (var button in new[] { _btnTypeText, _btnOpenLink })
        {
            DarkLorTheme.StyleButton(button, DarkLorTheme.BgSurface, 92, 28);
            button.Anchor = AnchorStyles.Right;
            button.Margin = Padding.Empty;
        }
        line.Controls.Add(_btnTypeText, 2, 0);
        line.Controls.Add(_btnOpenLink, 3, 0);
        _btnOpenLink.Click += async (_, _) => await OpenQuickLinkAsync();
        _btnTypeText.Click += async (_, _) => await SendQuickTextAsync();
        _chkUseAdbKeyboard.Checked = true;
        DarkLorTheme.StyleCheckBox(_chkUseAdbKeyboard);
        _chkUseAdbKeyboard.Font = DarkLorTheme.SmallFont;
        _chkUseAdbKeyboard.Anchor = AnchorStyles.Left;
        _chkUseAdbKeyboard.Margin = new Padding(10, 0, 0, 0);
        line.Controls.Add(_chkUseAdbKeyboard, 4, 0);
        _grpQuickInput.Controls.Add(line);
    }

    private void BuildActionBar()
    {
        var buttons = Grid(3, 2);
        for (int column = 0; column < 3; column++)
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        buttons.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        void Add(Button button, int column, int row)
        {
            DarkLorTheme.StyleButton(button, button == _btnChange ? DarkLorTheme.AccentBlue : DarkLorTheme.BgSurface);
            if (button == _btnChangeFactory || button == _btnChangeWipe) DarkLorTheme.StyleDestructive(button);
            button.Dock = DockStyle.Fill;
            button.Margin = new Padding(column == 0 ? 0 : 4, 4, column == 2 ? 0 : 4, 4);
            button.TabIndex = row * 3 + column;
            buttons.Controls.Add(button, column, row);
        }
        _btnOpenCatalog.Name = "openCatalog";
        _btnRandomPreview.Name = "previewProfile";
        _btnChange.Name = "applyProfile";
        Add(_btnOpenCatalog, 0, 0);
        Add(_btnRandomPreview, 1, 0);
        Add(_btnChange, 2, 0);
        Add(_btnRandomChange, 0, 1);
        Add(_btnChangeWipe, 1, 1);
        Add(_btnChangeFactory, 2, 1);
        _grpActions.Controls.Add(buttons);
        _preservation.TextAlign = ContentAlignment.MiddleRight;
        _preservation.AutoEllipsis = true;
        _preservation.Font = DarkLorTheme.SmallFont;
        _grpActions.AddAccessory(_preservation, 258);
        _btnOpenCatalog.Click += (_, _) => OpenCatalogBrowser();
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

        _btnChange.Click += async (_, _) => await RequestChangeAsync();
        _btnRandomChange.Click += async (_, _) => await RequestChangeAsync(randomFresh: true);
        _btnChangeWipe.Click += async (_, _) => await RequestChangeAsync(wipeOverride: "standard");
        _btnChangeFactory.Click += async (_, _) => await RequestChangeAsync(wipeOverride: "factory_reset");
    }

    internal async Task RequestChangeAsync(string? rowSerial = null, bool randomFresh = false, string? wipeOverride = null)
    {
        IReadOnlyList<string> selected = rowSerial == null ? _fleet.CheckedSerials : [rowSerial];
        if (IsBusy || selected.Count == 0 || _services == null) return;
        var mode = wipeOverride ?? SelectedWipeMode;
        var wipe = _prefs.WipePackages.Count;
        var remove = _prefs.UninstallPackages.Count;
        if (mode != "none" || wipe + remove > 0)
        {
            var prompt = IsVi
                ? $"Đổi thông tin trên {selected.Count} thiết bị?\nChế độ xóa dữ liệu: {ChoiceLabel(mode)}."
                : $"Change info on {selected.Count} device(s)?\nData wipe: {ChoiceLabel(mode)}.";
            if (mode == "factory_reset")
                prompt += IsVi
                    ? "\nCẢNH BÁO: Factory sẽ GỠ SẠCH ứng dụng cài thêm, XÓA TOÀN BỘ /sdcard, tài khoản Google & GMS."
                    : "\nWARNING: Factory reset UNINSTALLS all 3rd-party apps and WIPES /sdcard, accounts & GMS.";
            if (wipe + remove > 0)
                prompt += IsVi ? $"\nXóa dữ liệu của {wipe} ứng dụng và gỡ {remove} ứng dụng."
                               : $"\nClear data for {wipe} apps and uninstall {remove} apps.";
            prompt += "\n\n" + string.Join(Environment.NewLine, selected.Take(8));
            if (selected.Count > 8) prompt += IsVi ? $"\nVà {selected.Count - 8} thiết bị khác." : $"\nAnd {selected.Count - 8} more.";
            if (MessageBox.Show(FindForm(), prompt, IsVi ? "Xác nhận xóa dữ liệu" : "Confirm data wipe",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
        }
        if (IsDisposed || IsBusy) return;
        bool sameTargets = rowSerial == null
            ? selected.SequenceEqual(_fleet.CheckedSerials, StringComparer.OrdinalIgnoreCase)
            : _fleet.DeviceRows.Contains(rowSerial, StringComparer.OrdinalIgnoreCase);
        if (sameTargets) await ChangeBatchAsync(selected, randomFresh, deepWipe: false, wipeModeOverride: mode);
    }

    // Native list items remain readable to screen readers. Only stable keys reach the device.
    private static string ChoiceLabel(string value) => value switch
    {
        "none" => IsVi ? "Không xóa" : "Keep data",
        "lite" => IsVi ? "Xóa nhẹ" : "Light wipe",
        "standard" => IsVi ? "Tiêu chuẩn" : "Standard",
        "deep" => IsVi ? "Xóa sâu" : "Deep wipe",
        "factory_reset" => IsVi ? "Factory (gỡ toàn bộ app + /sdcard)" : "Factory reset (clean)",
        "strict_match" => IsVi ? "Khớp chính xác" : "Exact match",
        "upward_safe" => IsVi ? "Tương thích" : "Compatible",
        "pin_a13" => IsVi ? "Cố định Android 13" : "Pin Android 13",
        _ => value,
    };

    private void LocalizeModes()
    {
        static void SetOptions(ComboBox box, string[] modes)
        {
            int index = Math.Max(0, box.SelectedIndex);
            box.Items.Clear();
            box.Items.AddRange(modes.Select(ChoiceLabel).ToArray());
            box.SelectedIndex = index;
        }
        static void SetDefaultLabel(ComboBox box, string label, bool isDefault)
        {
            // Native combo boxes can match “All” to the first brand starting with it.
            // Change the actual option before selecting it, including when the page is hidden.
            if (box.Items.Count > 0 && box.Items[0] is string first &&
                (NormalizeFilter(first).Length == 0 || IsRandomCarrier(first)))
                box.Items[0] = label;
            if (!isDefault) return;
            var exact = box.Items.IndexOf(label);
            if (exact >= 0) box.SelectedIndex = exact;
            else WriteComboText(box, label);
        }
        bool previous = _suppressFilterEvents;
        _suppressFilterEvents = true;
        try
        {
            SetOptions(_cboSdk, SdkModes);
            SetOptions(_cboWipe, WipeModes);
            foreach (var box in new[] { _cboBrand, _cboModel, _cboOs })
                SetDefaultLabel(box, AllLabel, NormalizeFilter(box.Text).Length == 0);
            SetDefaultLabel(_cboCarrier, RandomLabel, IsRandomCarrier(_cboCarrier.Text));
        }
        finally { _suppressFilterEvents = previous; }
    }

    private void UpdatePreservation()
    {
        var keep = SelectedWipeMode == "none";
        _preservation.Text = keep ? (IsVi ? "Không xóa dữ liệu" : "Keep data")
            : (IsVi ? $"Đang chọn · {ChoiceLabel(SelectedWipeMode)}" : $"Selected · {ChoiceLabel(SelectedWipeMode)}");
        if (keep && _fleet.CheckedSerials.Count == 0)
            _preservation.Text = IsVi ? "Chọn máy để bắt đầu" : "Select a device to start";
        if (keep && (_prefs.WipePackages.Count > 0 || _prefs.UninstallPackages.Count > 0))
            _preservation.Text = IsVi ? "Kiểm tra danh sách ứng dụng" : "Review the app list";
        _preservation.ForeColor = keep ? DarkLorTheme.TextMuted : DarkLorTheme.Danger;
    }

    public void ApplyLocalization()
    {
        bool vi = IsVi;
        _grpDeviceInfo.Text = vi ? "Thông tin hồ sơ" : "Profile details";
        foreach (var (label, field, vietnamese, english) in _infoLabels)
            field.AccessibleName = label.Text = vi ? vietnamese : english;
        _infoLat.AccessibleName = _txtLat.AccessibleName = vi ? "Vĩ độ" : "Latitude";
        _infoLon.AccessibleName = _txtLon.AccessibleName = vi ? "Kinh độ" : "Longitude";
        _txtTz.AccessibleName = vi ? "Múi giờ" : "Time zone";
        _grpDeviceFilter.Text = vi ? "Bộ lọc" : "Filters";
        _lblBrand.Text = _cboBrand.AccessibleName = vi ? "Hãng" : "Brand";
        _lblModel.Text = _cboModel.AccessibleName = vi ? "Dòng máy" : "Model";
        _lblOs.Text = _cboOs.AccessibleName = "Android";
        _btnOpenCatalog.Text = vi ? "Danh mục" : "Catalog";
        _tips.SetToolTip(_cboBrand, vi ? "Phân tách nhiều hãng bằng dấu phẩy" : "Separate multiple brands with commas");
        _lblCountry.Text = _cboCountry.AccessibleName = vi ? "Quốc gia" : "Country";
        _lblCarrier.Text = _cboCarrier.AccessibleName = vi ? "Nhà mạng" : "Carrier";
        _lblSdk.Text = _cboSdk.AccessibleName = vi ? "Chế độ SDK" : "SDK mode";
        _lblWipe.Text = _cboWipe.AccessibleName = vi ? "Xóa dữ liệu" : "Wipe mode";
        _grpPhoneSettings.AccessibleName = vi ? "Cài đặt thiết bị" : "Device settings";
        _lblLat.Text = vi ? "Vĩ độ" : "Lat.";
        _lblLon.Text = vi ? "Kinh độ" : "Lon.";
        _lblTz.Text = _txtTz.AccessibleName;
        foreach (var field in new[] { _txtLat, _txtLon, _txtTz })
        {
            field.PlaceholderText = vi ? "Tự động" : "Auto";
            _tips.SetToolTip(field, vi ? "Dùng khi tạo hồ sơ mới. Để trống để chọn tự động."
                : "Used for new profiles. Leave empty for automatic selection.");
        }
        _lblBattery.Text = vi ? "Pin" : "Battery";
        _numBatteryPct.AccessibleName = vi ? "Mức pin (%)" : "Battery level (%)";
        _numBatteryTemp.AccessibleName = vi ? "Nhiệt độ (°C)" : "Temperature (°C)";
        _chkHideUsb.Text = vi ? "Ẩn sạc USB" : "Hide USB";
        _chkHideDevOptions.Text = vi ? "Ẩn tùy chọn nhà phát triển" : "Hide developer options";
        _chkRandomCarrier.Text = vi ? "Nhà mạng ngẫu nhiên" : "Random carrier";
        _chkProxyFailClosed.Text = vi ? "Chặn khi mất proxy" : "Block if proxy fails";
        _chkProxyAutoGeo.Text = vi ? "Vị trí theo IP" : "Location from IP";
        _chkProxyOnChange.Text = vi ? "Bật proxy khi đổi" : "Proxy on change";
        _btnPackageManager.Text = vi ? "Quản lý ứng dụng" : "Package Manager";
        _grpQuickInput.AccessibleName = vi ? "Gửi đến điện thoại" : "Send to phone";
        _txtQuickInput.AccessibleName = vi ? "Nội dung gửi" : "Content to send";
        _txtQuickInput.PlaceholderText = vi ? "Nhập văn bản hoặc dán đường dẫn…" : "Enter text or paste a link…";
        _chkUseAdbKeyboard.Text = vi ? "Bàn phím ADB" : "ADB keyboard";
        _tips.SetToolTip(_chkUseAdbKeyboard, vi ? "Hỗ trợ nhập tiếng Việt và Unicode" : "Supports Unicode input");
        _btnTypeText.Text = vi ? "Gõ văn bản" : "Type text";
        _btnOpenLink.Text = vi ? "Mở liên kết" : "Open link";
        _btnRandomPreview.Text = vi ? "Xem trước" : "Preview";
        _tips.SetToolTip(_btnRandomPreview, vi ? "Tạo một mẫu ngẫu nhiên theo bộ lọc" : "Preview a random profile matching the filters");
        _grpActions.Text = vi ? "Thao tác" : "Actions";
        _btnChange.Text = vi ? "Đổi thông tin" : "Change info";
        _btnRandomChange.Text = vi ? "Đổi ngẫu nhiên" : "Random + Change";
        _btnChangeWipe.Text = vi ? "Đổi + Wipe" : "Change + Wipe";
        _btnChangeFactory.Text = vi ? "Đổi + Factory" : "Change + Factory";
        _tips.SetToolTip(_btnRandomChange, vi ? "Tạo hồ sơ mới và áp dụng ngay theo chế độ xóa đã chọn."
            : "Generate a new profile and apply it using the selected wipe mode.");
        _tips.SetToolTip(_btnChangeWipe, vi ? "Đổi thông tin và xóa dữ liệu tiêu chuẩn (giữ app đã cài)." : "Change info with a standard wipe (keeps installed apps).");
        _tips.SetToolTip(_btnChangeFactory, vi ? "Đổi thông tin và reset như máy mới: gỡ app cài thêm, xóa /sdcard, GMS & tài khoản." : "Change info with factory reset: uninstall 3rd-party apps, wipe /sdcard, GMS & accounts.");
        LocalizeModes();
        UpdatePreservation();
        UpdatePackageBadge();
        UpdateMatchCounter();
        RefreshTargetControls();
    }

    internal void ClearUnfocusedSelections()
    {
        foreach (var combo in new[] { _cboBrand, _cboModel, _cboOs, _cboCountry, _cboCarrier })
            if (combo.IsHandleCreated && !combo.Focused) combo.Select(0, 0);
    }

    private void RefreshTargetControls()
    {
        if (IsDisposed) return;
        var targets = _fleet.CheckedSerials;
        bool available = _services != null && targets.Count > 0 && !IsBusy;
        _btnChange.Enabled = _btnRandomChange.Enabled = _btnChangeWipe.Enabled = _btnChangeFactory.Enabled = available;
        _btnTypeText.Enabled = _btnOpenLink.Enabled = available && targets.Count == 1
            && !string.IsNullOrWhiteSpace(_txtQuickInput.Text);
        _btnChange.Text = targets.Count > 1
            ? (IsVi ? $"Đổi {targets.Count} thiết bị" : $"Change {targets.Count} devices")
            : (IsVi ? "Đổi thông tin" : "Change info");
        _sendTarget.Text = targets.Count switch
        {
            0 => IsVi ? "Gửi nhanh" : "Quick send",
            1 => (IsVi ? "Gửi · " : "To · ") + targets[0],
            _ => IsVi ? "Chọn một máy" : "Select one device",
        };
        _tips.SetToolTip(_sendTarget, _sendTarget.Text);
        UpdatePreservation();
    }

    private static Label MakeRightLabel(string text) => new()
    {
        Text = text, Dock = DockStyle.Fill, AutoEllipsis = true, UseMnemonic = false,
        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty,
        ForeColor = DarkLorTheme.TextMuted, Font = DarkLorTheme.SmallFont,
    };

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
            .ToArray();

        var allOses = _catalog.Devices
            .Select(d => d.Release)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(r => int.TryParse(r, out var n) ? n : 0)
            .ToArray();

        // Editable live-search + multi-token Brand/Model/OS ComboBoxes (MiChanger parity!)
        _cboBrand.Text = AllLabel;
        ComboSearchHelper.Attach(_cboBrand, () => allBrands.Prepend(AllLabel), multiToken: true, maxSuggestions: 100);

        _cboOs.Text = AllLabel;
        ComboSearchHelper.Attach(_cboOs, () => allOses.Prepend(AllLabel), multiToken: true, maxSuggestions: 20);

        _cboModel.Text = AllLabel;
        ComboSearchHelper.Attach(_cboModel, () =>
        {
            var scoped = _catalog.FilterDevices(NormalizeFilter(_cboBrand.Text), null, NormalizeFilter(_cboOs.Text));
            return scoped
                .Select(d => string.IsNullOrWhiteSpace(d.MarketName) || d.MarketName.Equals(d.Model, StringComparison.OrdinalIgnoreCase)
                    ? d.Model
                    : $"{d.Model} — {d.MarketName}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Prepend(AllLabel);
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

        _cboCarrier.Text = RandomLabel;
        ComboSearchHelper.Attach(_cboCarrier, () =>
        {
            var iso = ResolveCountryIso(_cboCountry.Text);
            return _catalog.Carriers
                .Where(c => c.CountryIso.Equals(iso, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.CarrierName)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Prepend(RandomLabel);
        }, multiToken: false, maxSuggestions: 150);

        _cboCountry.TextChanged += (_, _) =>
        {
            if (!_suppressFilterEvents) _stagedPreviewProfile = null;
            if (_chkRandomCarrier.Checked) _cboCarrier.Text = RandomLabel;
        };
        _cboCarrier.TextChanged += (_, _) =>
        {
            if (_suppressFilterEvents) return;
            _stagedPreviewProfile = null;
            if (!string.IsNullOrWhiteSpace(_cboCarrier.Text))
                _chkRandomCarrier.Checked = IsRandomCarrier(_cboCarrier.Text);
        };
        _chkRandomCarrier.CheckedChanged += (_, _) =>
        {
            if (_suppressFilterEvents) return;
            _stagedPreviewProfile = null;
            if (_chkRandomCarrier.Checked) _cboCarrier.Text = RandomLabel;
            else if (IsRandomCarrier(_cboCarrier.Text)) _cboCarrier.Text = "";
        };
    }

    public void OpenPackageManager() => OpenPackageManager(_fleet.SingleTarget);

    internal void OpenPackageManager(string? target)
    {
        using var dlg = new PackageManagerForm(_services, target ?? string.Empty, _prefs);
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
        UpdatePreservation();
        var wipe = _prefs.WipePackages.Count;
        var remove = _prefs.UninstallPackages.Count;
        _lblPackageCount.Visible = wipe + remove > 0;
        _lblPackageCount.Text = IsVi ? $"Xóa {wipe} · Gỡ {remove}" : $"Clear {wipe} · Uninstall {remove}";
    }

    private void UpdateMatchCounter()
    {
        _tips.SetToolTip(_cboModel, NormalizeFilter(_cboModel.Text));
        if (_catalog == null)
        {
            _lblFilterMatch.Text = IsVi ? "Thiếu danh mục" : "No catalog";
            return;
        }
        var matches = _catalog.FilterDevices(NormalizeFilter(ReadComboText(_cboBrand)), NormalizeFilter(ReadComboText(_cboModel)), NormalizeFilter(ReadComboText(_cboOs)));
        var brandCount = matches.Select(d => d.Brand).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _lblFilterMatch.Text = matches.Count > 0
            ? (IsVi ? $"{matches.Count:N0} mẫu · {brandCount} hãng" : $"{matches.Count:N0} {(matches.Count == 1 ? "model" : "models")}")
            : (IsVi ? "Không khớp" : "No matches");
        _lblFilterMatch.ForeColor = matches.Count > 0 ? DarkLorTheme.TextMuted : DarkLorTheme.Danger;
    }

    private static string AllLabel => IsVi ? "Tất cả" : "All";
    private static string RandomLabel => IsVi ? "Ngẫu nhiên" : "Random";
    private static bool IsRandomCarrier(string value) => value.Equals("Random", StringComparison.OrdinalIgnoreCase)
        || value.Equals("Ngẫu nhiên", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeFilter(string? raw)
    {
        var t = (raw ?? string.Empty).Trim();
        if (t.Length == 0 || t.Equals("All", StringComparison.OrdinalIgnoreCase)
            || t.Equals("Tất cả", StringComparison.OrdinalIgnoreCase) || t == "*")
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
        var carrier = (_chkRandomCarrier.Checked || string.IsNullOrEmpty(carrierRaw) || IsRandomCarrier(carrierRaw))
            ? null
            : carrierRaw;

        ProfileCoherenceGenerator.TryParseSdkSpoofMode(SelectedSdkMode, out var sdkMode);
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
            _btnRandomPreview, _grpPhoneSettings, _btnOpenCatalog, _btnTypeText, _btnOpenLink,
            _cboBrand, _cboModel, _cboOs,
        ];
        foreach (var c in controls)
            c.Enabled = !busy;
        _fleet.SetOperationLocked(busy);
        RefreshTargetControls();
    }

    private void DisplayProfile(ProfileV1 p)
    {
        _infoBrand.Text = p.Build.Brand;
        _infoModel.Text = p.Build.Model;
        _infoMarket.Text = string.IsNullOrWhiteSpace(p.Build.MarketName) ? p.Build.Device : $"{p.Build.MarketName} ({p.Build.Device})";
        _infoOs.Text = $"Android {p.Build.Release} (SDK {p.Build.Sdk})";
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

    public Task<OperationResult?> ChangeWithOverrideAsync(bool randomFresh, bool deepWipe, string? wipeModeOverride = null)
        => ChangeBatchAsync(_fleet.CheckedSerials, randomFresh, deepWipe, wipeModeOverride);

    public async Task<OperationResult?> ChangeBatchAsync(IReadOnlyList<string> serials, bool randomFresh, bool deepWipe, string? wipeModeOverride = null)
    {
        if (_services == null)
        {
            SetOutcomeStatus(IsVi ? "Chế độ chỉ xem. Chưa có cấu hình kết nối." : "View only. Connection settings unavailable.", DarkLorTheme.Warning);
            return null;
        }
        if (serials.Count == 0)
        {
            SetOutcomeStatus(IsVi ? "Hãy chọn thiết bị trước." : "Select a device first.", DarkLorTheme.AccentAmber);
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
            var selectedWipe = SelectedWipeMode;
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
                if (_chkProxyOnChange.Checked && !string.IsNullOrWhiteSpace(rowProxy))
                {
                    var resolvedRowProxy = ProxyGeoService.IsDynamicProxyFeedUrl(rowProxy)
                        ? await new ProxyGeoService().ResolveProxyInputAsync(rowProxy!, CancellationToken.None)
                        : rowProxy;
                    if (!string.IsNullOrWhiteSpace(resolvedRowProxy) &&
                        TryParseProxy(resolvedRowProxy, out var pt, out var ph, out var pp, out var pu, out var pw))
                    {
                        proxyAction = ProxyAction.Replace;
                        proxySpec = new ProxySpec { Scheme = pt, Host = ph, Port = pp, User = pu, Pass = pw, FailClosed = _chkProxyFailClosed.Checked };
                        try
                        {
                            var probeFn = ProxyProbeOverride ?? ((spec, timeout, token) => new ProxyGeoService().ProbeAndResolveAsync(spec, timeout, token));
                            var probe = await probeFn(resolvedRowProxy, TimeSpan.FromSeconds(4), CancellationToken.None);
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

                // Host-driven auto Keybox / PIF before reboot (keybox pulled strictly in-memory from DarkLor.ProfileServer; never stored locally)
                var (resolvedServerUrl, _) = IntegrityProvisioner.ResolveProfileServer(_services, _prefs);
                var wantKeybox = _prefs.AutoApplyKeyboxOnChange &&
                    (!string.IsNullOrWhiteSpace(_prefs.KeyboxSource) || !string.IsNullOrWhiteSpace(resolvedServerUrl));
                var wantPif = _prefs.AutoApplyPifOnChange &&
                    (!string.IsNullOrWhiteSpace(resolvedServerUrl) ||
                     IntegrityProvisioner.HasBundledPif() ||
                     !string.IsNullOrWhiteSpace(_prefs.KeyboxSource));
                if (wantKeybox || wantPif)
                {
                    try
                    {
                        var provRes = await IntegrityProvisioner.ApplyConfiguredIntegrityDetailedAsync(_services, _prefs, serial, profile);
                        if (provRes.Applied) Log($"Auto Integrity [{serial}]: {provRes.Message}");
                        else if (!string.IsNullOrWhiteSpace(provRes.RejectedKeyboxReason)) Log($"Auto Integrity [{serial}] cảnh báo: {provRes.Message}");

                        // Synchronize INTEGRITY_IDENTITY_MODE and BUILD_SECURITY_PATCH in profile.kv with the
                        // active Keybox + PIF decision so com.google.android.gms matches keystore2 osPatchLevel.
                        var finalMode = (_prefs.UseUnifiedIdentityWithKeybox &&
                                         profile.Build.Sdk == 33 &&
                                         provRes.KeyboxActive &&
                                         (provRes.UsedUnifiedPif || !_prefs.AutoApplyPifOnChange))
                            ? "unified"
                            : "pif_split";
                        var syncedPatch = (provRes.KeyboxActive &&
                                           !provRes.UsedUnifiedPif &&
                                           !string.IsNullOrWhiteSpace(provRes.AppliedPifSecurityPatch))
                            ? provRes.AppliedPifSecurityPatch!.Trim()
                            : profile.Build.SecurityPatch;
                        if (!string.Equals(profile.Identifiers.IntegrityIdentityMode, finalMode, StringComparison.Ordinal) ||
                            !string.Equals(profile.Build.SecurityPatch, syncedPatch, StringComparison.Ordinal))
                        {
                            profile = profile with
                            {
                                Build = profile.Build with { SecurityPatch = syncedPatch },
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

        if (ProxyGeoService.IsDynamicProxyFeedUrl(rawProxy))
        {
            rawProxy = await new ProxyGeoService().ResolveProxyInputAsync(rawProxy, CancellationToken.None) ?? "";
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
        if (ProxyGeoService.IsDynamicProxyFeedUrl(rawProxy))
        {
            rawProxy = await new ProxyGeoService().ResolveProxyInputAsync(rawProxy, CancellationToken.None) ?? "";
        }
        if (!TryParseProxy(rawProxy, out var type, out var host, out var port, out _, out _))
        {
            SetOutcomeStatus("Proxy chưa hợp lệ để kiểm tra IP.", DarkLorTheme.AccentAmber);
            return;
        }
        _fleet.SetRowMessage(serial, "Đang check IP Proxy...");
        try
        {
            var geo = await new ProxyGeoService().ProbeAndResolveAsync(rawProxy, TimeSpan.FromSeconds(10), CancellationToken.None);
            if (!geo.Reachable)
            {
                _fleet.SetRowMessage(serial, "Proxy không kết nối được");
                Log($"Check IP [{serial}] thất bại: không kết nối được {type}://{host}:{port}");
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
            var selectedWipe = SelectedWipeMode;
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
        if (_services == null || _fleet.SingleTarget is not { Length: > 0 } serial) return;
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
        if (_services == null || _fleet.SingleTarget is not { Length: > 0 } serial) return;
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
        if (!ProxyGeoService.TryParseProxy(raw, "socks5", out var spec) || spec == null) return false;
        type = spec.Scheme;
        host = spec.Host;
        port = spec.Port;
        user = spec.User;
        pass = spec.Pass;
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
