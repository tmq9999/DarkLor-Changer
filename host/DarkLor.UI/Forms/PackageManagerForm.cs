using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Catalog;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Forms;

// Immediate device actions stay separate from the two saved package lists.
public sealed class PackageManagerForm : Form
{
    private static bool IsVi => Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
    private static string WipeTitle => IsVi ? "Xóa dữ liệu khi đổi thông tin" : "Clear data when changing device info";
    private static string UninstallTitle => IsVi ? "Gỡ cài đặt khi đổi thông tin" : "Uninstall when changing device info";
    private static string PackageCount(int count) => IsVi
        ? $"{count:N0} gói"
        : $"{count:N0} {(count == 1 ? "package" : "packages")}";

    private readonly HostServices? _services;
    private readonly string _deviceSerial;
    private readonly UiPreferences _prefs;
    private readonly string? _prefsPath;

    private readonly TextBox _txtSearch = new();
    private readonly CheckBox _chkShowSystem = new();
    private readonly Button _btnLoad = new();
    private readonly Label _lblCount = new();
    private readonly ListBox _lstInstalled = new();
    private readonly Button _btnWipeNow = new();
    private readonly Button _btnUninstallNow = new();

    private readonly ListBox _lstWipe = new();
    private readonly ListBox _lstUninstall = new();
    private readonly SectionBox _wipeBox = new();
    private readonly SectionBox _uninstallBox = new();
    private readonly Label _lblStatus = new();

    private readonly List<string> _allLoadedPackages = new();

    public IReadOnlyList<string> WipePackages => _lstWipe.Items.OfType<string>().ToList();
    public IReadOnlyList<string> UninstallPackages => _lstUninstall.Items.OfType<string>().ToList();
    public IReadOnlyList<string> InstalledPackages => _lstInstalled.Items.OfType<string>().ToList();

    public PackageManagerForm(HostServices? services, string deviceSerial, UiPreferences prefs, string? prefsPath = null)
    {
        _services = services;
        _deviceSerial = deviceSerial ?? string.Empty;
        _prefs = prefs;
        _prefsPath = prefsPath;

        var title = IsVi ? "Quản lý ứng dụng" : "Manage apps";
        Text = string.IsNullOrEmpty(_deviceSerial) ? title : $"{title} — {_deviceSerial}";
        Icon = DarkLorTheme.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1060, 620);
        MinimumSize = new Size(880, 500);
        ShowInTaskbar = false;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        BuildLayout();
        bool hasDevice = _services != null && !string.IsNullOrWhiteSpace(_deviceSerial);
        _btnLoad.Enabled = _chkShowSystem.Enabled = _txtSearch.Enabled = hasDevice;
        _btnWipeNow.Enabled = _btnUninstallNow.Enabled = false;
        _lstInstalled.SelectedIndexChanged += (_, _) =>
            _btnWipeNow.Enabled = _btnUninstallNow.Enabled = hasDevice && _lstInstalled.SelectedIndices.Count > 0;
        SeedFromPreferences();

        Shown += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_deviceSerial))
                await LoadPackagesAsync();
        };
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        Close();
        return true;
    }

    private void BuildLayout()
    {
        var vi = IsVi;
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 3,
            Padding = new Padding(16),
            BackColor = DarkLorTheme.BgApp,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 54f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 46f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

        var installed = new SectionBox
        {
            Text = vi ? "Ứng dụng đã cài" : "Installed apps",
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 6, 0),
        };
        var leftPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 5,
            Margin = Padding.Empty,
        };
        leftPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        leftPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loadRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 12),
        };
        _btnLoad.Text = vi ? "Tải danh sách" : "Load apps";
        DarkLorTheme.StyleButton(_btnLoad, DarkLorTheme.BgElevated, 120, 32);
        _btnLoad.Margin = Padding.Empty;
        _btnLoad.Click += async (_, _) => await LoadPackagesAsync();

        _chkShowSystem.Text = vi ? "Gồm ứng dụng hệ thống" : "Include system apps";
        DarkLorTheme.StyleCheckBox(_chkShowSystem);
        _chkShowSystem.Margin = new Padding(12, 6, 0, 0);
        _chkShowSystem.CheckedChanged += async (_, _) => await LoadPackagesAsync();
        loadRow.Controls.AddRange([_btnLoad, _chkShowSystem]);

        _txtSearch.Dock = DockStyle.Fill;
        _txtSearch.Margin = Padding.Empty;
        _txtSearch.AccessibleName = vi ? "Tìm ứng dụng theo tên gói" : "Find apps by package name";
        _txtSearch.PlaceholderText = vi ? "Tìm theo tên gói" : "Search packages";
        DarkLorTheme.StyleTextBox(_txtSearch);
        _txtSearch.TextChanged += (_, _) => ApplySearchFilter();

        _lblCount.Text = PackageCount(0);
        _lblCount.AutoSize = true;
        _lblCount.Anchor = AnchorStyles.Right;
        _lblCount.ForeColor = DarkLorTheme.TextMuted;
        _lblCount.Margin = new Padding(12, 0, 0, 0);

        StylePackageList(_lstInstalled, installed.Text);
        _lstInstalled.Margin = new Padding(0, 12, 0, 0);
        _lstInstalled.DoubleClick += (_, _) => AddSelectedToWipe();

        var hint = DarkLorTheme.MakeMutedLabel(vi
            ? "Nhấp đúp để thêm vào danh sách xóa dữ liệu."
            : "Double-click to add to the clear data list.");
        hint.Margin = new Padding(0, 8, 0, 12);

        var immediateActions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
        };
        immediateActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        immediateActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _btnWipeNow.Text = vi ? "Xóa dữ liệu ngay" : "Clear data now";
        _btnUninstallNow.Text = vi ? "Gỡ cài đặt ngay" : "Uninstall now";
        foreach (var button in new[] { _btnWipeNow, _btnUninstallNow })
        {
            DarkLorTheme.StyleButton(button, DarkLorTheme.BgElevated, height: 34);
            DarkLorTheme.StyleDestructive(button);
            button.Dock = DockStyle.Fill;
        }
        _btnWipeNow.Margin = new Padding(0, 0, 4, 0);
        _btnUninstallNow.Margin = new Padding(4, 0, 0, 0);
        _btnWipeNow.Click += async (_, _) => await WipeSelectedImmediatelyAsync();
        _btnUninstallNow.Click += async (_, _) => await UninstallSelectedImmediatelyAsync();
        immediateActions.Controls.Add(_btnWipeNow, 0, 0);
        immediateActions.Controls.Add(_btnUninstallNow, 1, 0);

        leftPanel.Controls.Add(loadRow, 0, 0);
        var searchFrame = new InputFrame(_txtSearch) { Height = 28, MinimumSize = new Size(40, 28), Margin = Padding.Empty };
        leftPanel.Controls.Add(searchFrame, 0, 1);
        leftPanel.Controls.Add(_lblCount, 1, 1);
        leftPanel.Controls.Add(_lstInstalled, 0, 2);
        leftPanel.Controls.Add(hint, 0, 3);
        leftPanel.Controls.Add(immediateActions, 0, 4);
        foreach (var row in new Control[] { loadRow, _lstInstalled, hint, immediateActions })
            leftPanel.SetColumnSpan(row, 2);
        installed.Controls.Add(leftPanel);
        root.Controls.Add(installed, 0, 0);
        root.SetRowSpan(installed, 2);

        var presets = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 8),
        };
        var presetLabel = DarkLorTheme.MakeMutedLabel(vi ? "Thêm nhanh" : "Quick add");
        presetLabel.Margin = new Padding(0, 6, 12, 0);
        var btnPresetSocial = new Button { Text = vi ? "Mạng xã hội" : "Social apps", Margin = new Padding(0, 0, 8, 0) };
        DarkLorTheme.StyleButton(btnPresetSocial, DarkLorTheme.BgElevated, 108, 30);
        btnPresetSocial.Click += (_, _) => AddPresets(_lstWipe, ["com.zhiliaoapp.musically", "com.ss.android.ugc.trill", "com.facebook.katana", "com.instagram.android", "org.telegram.messenger"]);
        var btnPresetBrowser = new Button { Text = vi ? "Trình duyệt" : "Browsers", Margin = Padding.Empty };
        DarkLorTheme.StyleButton(btnPresetBrowser, DarkLorTheme.BgElevated, 104, 30);
        btnPresetBrowser.Click += (_, _) => AddPresets(_lstWipe, ["com.android.chrome", "com.sec.android.app.sbrowser"]);
        presets.Controls.AddRange([presetLabel, btnPresetSocial, btnPresetBrowser]);

        _wipeBox.Margin = new Padding(6, 0, 0, 6);
        _uninstallBox.Margin = new Padding(6, 6, 0, 0);
        BuildListSection(_wipeBox, _lstWipe, WipeTitle, AddSelectedToWipe, presets);
        BuildListSection(_uninstallBox, _lstUninstall, UninstallTitle, AddSelectedToUninstall);
        root.Controls.Add(_wipeBox, 1, 0);
        root.Controls.Add(_uninstallBox, 1, 1);

        var footer = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.AutoEllipsis = true;
        _lblStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Text = string.IsNullOrEmpty(_deviceSerial)
            ? (vi ? "Chưa chọn thiết bị. Bạn vẫn có thể chỉnh sửa hai danh sách." : "No device selected. You can still edit both lists.")
            : (vi ? $"Thiết bị {_deviceSerial}  ·  Danh sách tự động lưu" : $"Device {_deviceSerial}  ·  Lists are saved automatically");
        var btnClose = new Button { Text = vi ? "Lưu và đóng" : "Save and close", Dock = DockStyle.Right };
        DarkLorTheme.StyleButton(btnClose, DarkLorTheme.AccentBlue, 136, 36);
        btnClose.Click += (_, _) => { SaveToPreferences(); DialogResult = DialogResult.OK; Close(); };
        footer.Controls.Add(_lblStatus);
        footer.Controls.Add(btnClose);
        root.Controls.Add(footer, 0, 2);
        root.SetColumnSpan(footer, 2);
        Controls.Add(root);
    }

    private static void StylePackageList(ListBox list, string title)
    {
        list.Dock = DockStyle.Fill;
        list.AccessibleName = title;
        list.Margin = Padding.Empty;
        list.SelectionMode = SelectionMode.MultiExtended;
        list.IntegralHeight = false;
        list.HorizontalScrollbar = true;
        DarkLorTheme.StyleListBox(list);
        list.Font = DarkLorTheme.MonoFont;
    }

    private void BuildListSection(SectionBox box, ListBox list, string title, Action addSelected, Control? presets = null)
    {
        box.Dock = DockStyle.Fill;
        StylePackageList(list, title);
        list.DoubleClick += (_, _) => RemoveSelectedFrom(list);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
        };
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        if (presets != null) content.Controls.Add(presets, 0, 0);
        content.Controls.Add(list, 0, 1);

        var actions = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 5,
            RowCount = 1,
            Margin = new Padding(0, 8, 0, 0),
        };
        void AddAction(string label, int weight, Action onClick)
        {
            var column = actions.Controls.Count;
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
            var button = new Button
            {
                Text = label,
                AccessibleName = $"{label} · {title}",
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, column == actions.ColumnCount - 1 ? 0 : 8, 0),
            };
            DarkLorTheme.StyleButton(button, DarkLorTheme.BgElevated, height: 32);
            button.Click += (_, _) => onClick();
            actions.Controls.Add(button, column, 0);
        }

        var vi = IsVi;
        AddAction(vi ? "Thêm gói" : "Add", 21, addSelected);
        AddAction(vi ? "Bỏ gói" : "Remove", 20, () => RemoveSelectedFrom(list));
        AddAction(vi ? "Nhập…" : "Enter…", 19, () => PromptAddCustom(list));
        AddAction(vi ? "Sao chép" : "Copy", 22, () => CopyList(list));
        AddAction(vi ? "Bỏ hết" : "Clear list", 18, () => ClearList(list));
        content.Controls.Add(actions, 0, 2);
        box.Controls.Add(content);
    }

    private void SeedFromPreferences()
    {
        _lstWipe.Items.Clear();
        foreach (var p in _prefs.WipePackages.Distinct(StringComparer.OrdinalIgnoreCase))
            _lstWipe.Items.Add(p);
        _lstUninstall.Items.Clear();
        foreach (var p in _prefs.UninstallPackages.Distinct(StringComparer.OrdinalIgnoreCase))
            _lstUninstall.Items.Add(p);
        UpdateCounts();
    }

    public async Task LoadPackagesAsync()
    {
        if (_services == null || string.IsNullOrEmpty(_deviceSerial))
        {
            _lblStatus.Text = IsVi ? "Chọn thiết bị để tải danh sách ứng dụng." : "Select a device to load its apps.";
            return;
        }
        _btnLoad.Enabled = false;
        _lblStatus.Text = IsVi ? $"Đang tải ứng dụng từ {_deviceSerial}…" : $"Loading apps from {_deviceSerial}…";
        try
        {
            _allLoadedPackages.Clear();
            var ep = _services.Backend.GetEndpoint(_deviceSerial);
            if (ep is { IsDirectTcp: true })
            {
                var pkgs = await _services.Backend.ListPackagesAsync(_deviceSerial, _chkShowSystem.Checked, CancellationToken.None);
                _allLoadedPackages.AddRange(pkgs);
            }
            else
            {
                try
                {
                    var pkgs = await _services.Backend.ListPackagesAsync(_deviceSerial, _chkShowSystem.Checked, CancellationToken.None);
                    _allLoadedPackages.AddRange(pkgs);
                }
                catch
                {
                    var args = _chkShowSystem.Checked ? "shell pm list packages" : "shell pm list packages -3";
                    var raw = await _services.Backend.TransportFor(_deviceSerial).RunAsync(_deviceSerial, args, CancellationToken.None);
                    foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        var pkg = line.Trim();
                        if (pkg.StartsWith("package:", StringComparison.Ordinal))
                            pkg = pkg["package:".Length..].Trim();
                        if (!string.IsNullOrWhiteSpace(pkg))
                            _allLoadedPackages.Add(pkg);
                    }
                }
            }
            _allLoadedPackages.Sort(StringComparer.OrdinalIgnoreCase);
            ApplySearchFilter();
            var count = PackageCount(_allLoadedPackages.Count);
            _lblStatus.Text = IsVi ? $"Đã tải {count} từ {_deviceSerial}." : $"Loaded {count} from {_deviceSerial}.";
        }
        catch (Exception ex)
        {
            _lblStatus.Text = IsVi ? $"Không thể tải danh sách gói. {ex.Message}" : $"Could not load packages. {ex.Message}";
        }
        finally
        {
            _btnLoad.Enabled = true;
        }
    }

    private void ApplySearchFilter()
    {
        var term = _txtSearch.Text.Trim();
        var filtered = string.IsNullOrEmpty(term)
            ? _allLoadedPackages
            : _allLoadedPackages.Where(p => VietnameseTextMatcher.MatchesContains(p, term)).ToList();

        _lstInstalled.BeginUpdate();
        try
        {
            _lstInstalled.Items.Clear();
            foreach (var p in filtered) _lstInstalled.Items.Add(p);
        }
        finally
        {
            _lstInstalled.EndUpdate();
        }
        _lblCount.Text = $"{filtered.Count:N0} / {PackageCount(_allLoadedPackages.Count)}";
    }

    public void AddSelectedToWipe() => MoveSelected(_lstInstalled, _lstWipe);
    public void AddSelectedToUninstall() => MoveSelected(_lstInstalled, _lstUninstall);

    public void AddPackageToWipe(string pkg) => AddPresets(_lstWipe, [pkg]);
    public void AddPackageToUninstall(string pkg) => AddPresets(_lstUninstall, [pkg]);

    private void MoveSelected(ListBox source, ListBox target)
    {
        var items = source.SelectedItems.OfType<string>().ToArray();
        if (items.Length == 0) return;
        AddPresets(target, items);
    }

    private void AddPresets(ListBox target, IEnumerable<string> pkgs)
    {
        bool changed = false;
        foreach (var raw in pkgs)
        {
            var clean = raw.Trim();
            if (string.IsNullOrEmpty(clean)) continue;
            if (!target.Items.OfType<string>().Any(x => x.Equals(clean, StringComparison.OrdinalIgnoreCase)))
            {
                target.Items.Add(clean);
                changed = true;
            }
        }
        if (changed) SaveToPreferences();
        UpdateCounts();
    }

    public void RemoveSelectedFrom(ListBox list)
    {
        var selected = list.SelectedItems.OfType<object>().ToArray();
        if (selected.Length == 0) return;
        foreach (var item in selected) list.Items.Remove(item);
        SaveToPreferences();
        UpdateCounts();
    }

    private void ClearList(ListBox list)
    {
        list.Items.Clear();
        SaveToPreferences();
        UpdateCounts();
    }

    private void CopyList(ListBox list)
    {
        var items = list.Items.OfType<string>().ToArray();
        if (items.Length > 0)
        {
            Clipboard.SetText(string.Join(Environment.NewLine, items));
            _lblStatus.Text = IsVi
                ? $"Đã sao chép {items.Length} tên gói."
                : $"Copied {items.Length} package {(items.Length == 1 ? "name" : "names")}.";
        }
    }

    private void PromptAddCustom(ListBox target)
    {
        var vi = IsVi;
        using var dlg = new Form
        {
            Text = vi ? "Nhập tên gói" : "Enter package names",
            Icon = DarkLorTheme.AppIcon,
            Size = new Size(460, 300),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = DarkLorTheme.BgApp,
            ForeColor = DarkLorTheme.TextPrimary,
            Font = DarkLorTheme.UiFont,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
        };
        var txt = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            AccessibleName = vi ? "Tên gói, mỗi dòng một gói" : "Package names, one per line",
            Margin = new Padding(0, 8, 0, 12),
        };
        DarkLorTheme.StyleTextBox(txt);
        txt.Font = DarkLorTheme.MonoFont;
        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var cancel = new Button { Text = vi ? "Hủy" : "Cancel", DialogResult = DialogResult.Cancel, Margin = new Padding(0, 0, 8, 0) };
        DarkLorTheme.StyleButton(cancel, DarkLorTheme.BgElevated, 88, 36);
        dlg.CancelButton = cancel;
        var btnOk = new Button { Text = vi ? "Thêm vào danh sách" : "Add to list", Margin = Padding.Empty };
        DarkLorTheme.StyleButton(btnOk, DarkLorTheme.AccentBlue, 164, 36);
        btnOk.Click += (_, _) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
        actions.Controls.AddRange([cancel, btnOk]);
        var wrap = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wrap.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var hint = DarkLorTheme.MakeMutedLabel(vi
            ? "Nhập mỗi tên gói trên một dòng, ví dụ com.android.chrome."
            : "Enter one package per line, for example com.android.chrome.");
        hint.Margin = Padding.Empty;
        wrap.Controls.Add(hint, 0, 0);
        wrap.Controls.Add(txt, 0, 1);
        wrap.Controls.Add(actions, 0, 2);
        dlg.Controls.Add(wrap);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            var lines = txt.Text.Split(['\r', '\n', ',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            AddPresets(target, lines);
        }
    }

    private async Task WipeSelectedImmediatelyAsync()
    {
        if (_services == null || string.IsNullOrEmpty(_deviceSerial)) return;
        var pkgs = _lstInstalled.SelectedItems.OfType<string>().ToArray();
        if (pkgs.Length == 0) return;
        var count = PackageCount(pkgs.Length);
        var prompt = IsVi ? $"Xóa dữ liệu ngay cho {count} đã chọn?" : $"Clear app data for {count} now?";
        if (MessageBox.Show(this, $"{prompt}\n{string.Join("\n", pkgs.Take(8))}",
            IsVi ? "Xác nhận xóa dữ liệu" : "Confirm data removal", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try
        {
            await _services.Backend.WipePackagesAsync(_deviceSerial, pkgs, CancellationToken.None);
        }
        catch
        {
            foreach (var p in pkgs)
                await _services.Backend.TransportFor(_deviceSerial).RunAsync(_deviceSerial, $"shell pm clear {p}", CancellationToken.None);
        }
        _lblStatus.Text = IsVi ? $"Đã xóa dữ liệu của {count} trên {_deviceSerial}." : $"Cleared data for {count} on {_deviceSerial}.";
    }

    private async Task UninstallSelectedImmediatelyAsync()
    {
        if (_services == null || string.IsNullOrEmpty(_deviceSerial)) return;
        var pkgs = _lstInstalled.SelectedItems.OfType<string>().ToArray();
        if (pkgs.Length == 0) return;
        var count = PackageCount(pkgs.Length);
        var prompt = IsVi ? $"Gỡ cài đặt và xóa dữ liệu ngay cho {count} đã chọn?" : $"Uninstall {count} and clear their data now?";
        if (MessageBox.Show(this, $"{prompt}\n{string.Join("\n", pkgs.Take(8))}",
            IsVi ? "Xác nhận gỡ cài đặt" : "Confirm uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        try
        {
            await _services.Backend.WipePackagesAsync(_deviceSerial, pkgs, CancellationToken.None);
            await _services.Backend.UninstallPackagesAsync(_deviceSerial, pkgs, CancellationToken.None);
        }
        catch
        {
            foreach (var p in pkgs)
            {
                var adb = _services.Backend.TransportFor(_deviceSerial);
                await adb.RunAsync(_deviceSerial, $"shell pm clear {p}", CancellationToken.None);
                await adb.RunAsync(_deviceSerial, $"uninstall {p}", CancellationToken.None);
            }
        }
        await LoadPackagesAsync();
        _lblStatus.Text = IsVi ? $"Đã gỡ {count} trên {_deviceSerial}." : $"Uninstalled {count} from {_deviceSerial}.";
    }

    private void SaveToPreferences()
    {
        _prefs.WipePackages = _lstWipe.Items.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _prefs.UninstallPackages = _lstUninstall.Items.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _prefs.Save(_prefsPath);
    }

    private void UpdateCounts()
    {
        _wipeBox.Text = $"{WipeTitle} ({_lstWipe.Items.Count})";
        _uninstallBox.Text = $"{UninstallTitle} ({_lstUninstall.Items.Count})";
    }
}
