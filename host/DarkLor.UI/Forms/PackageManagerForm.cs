using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Catalog;

namespace DarkLor.UI.Forms;

// 3-column Package Manager dialog modeled directly on MiChangerPro's PackageManagerForm:
// Left: live installed packages from device (searchable, multi-select, Wipe/Uninstall now)
// Middle: >> / << / + / Copy / Clear controls
// Right: persisted Wipe-on-Change list (top) + Uninstall-on-Change list (bottom)
public sealed class PackageManagerForm : Form
{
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
    private readonly Label _lblWipeTitle = new();
    private readonly Label _lblUninstallTitle = new();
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

        Text = string.IsNullOrEmpty(_deviceSerial)
            ? "Package Manager — Chọn gói Wipe / Uninstall khi Change"
            : $"Package Manager — {_deviceSerial}";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(1060, 620);
        MinimumSize = new Size(880, 500);
        ShowInTaskbar = false;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        BuildLayout();
        SeedFromPreferences();

        Shown += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_deviceSerial))
                await LoadPackagesAsync();
        };
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            Padding = new Padding(12),
            BackColor = DarkLorTheme.BgApp,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38f));

        // LEFT: Installed packages on device
        var leftPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(8),
        };
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        leftPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));

        var leftTop = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0),
        };
        _btnLoad.Text = "Tải danh sách app";
        DarkLorTheme.StyleButton(_btnLoad, DarkLorTheme.BgElevated, 130, 28);
        _btnLoad.Click += async (_, _) => await LoadPackagesAsync();

        _chkShowSystem.Text = "Gồm app hệ thống";
        DarkLorTheme.StyleCheckBox(_chkShowSystem);
        _chkShowSystem.Margin = new Padding(8, 5, 6, 0);
        _chkShowSystem.CheckedChanged += async (_, _) => await LoadPackagesAsync();

        _lblCount.Text = "0 gói";
        _lblCount.AutoSize = true;
        _lblCount.ForeColor = DarkLorTheme.TextMuted;
        _lblCount.Margin = new Padding(8, 7, 0, 0);
        leftTop.Controls.AddRange(new Control[] { _btnLoad, _chkShowSystem, _lblCount });

        _txtSearch.Dock = DockStyle.Fill;
        _txtSearch.PlaceholderText = "Tìm tên gói cài trên máy (vd: tiktok, facebook, google)...";
        DarkLorTheme.StyleTextBox(_txtSearch);
        _txtSearch.TextChanged += (_, _) => ApplySearchFilter();

        _lstInstalled.Dock = DockStyle.Fill;
        _lstInstalled.SelectionMode = SelectionMode.MultiExtended;
        _lstInstalled.IntegralHeight = false;
        DarkLorTheme.StyleListBox(_lstInstalled);
        _lstInstalled.Font = DarkLorTheme.MonoFont;
        _lstInstalled.DoubleClick += (_, _) => AddSelectedToWipe();

        var leftBottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 4, 0, 0),
        };
        _btnWipeNow.Text = "Wipe dữ liệu ngay";
        DarkLorTheme.StyleButton(_btnWipeNow, DarkLorTheme.BgElevated, 140, 30);
        _btnWipeNow.Click += async (_, _) => await WipeSelectedImmediatelyAsync();

        _btnUninstallNow.Text = "Gỡ cài đặt ngay";
        DarkLorTheme.StyleButton(_btnUninstallNow, DarkLorTheme.AccentRed, 130, 30);
        _btnUninstallNow.Click += async (_, _) => await UninstallSelectedImmediatelyAsync();

        var lblHint = new Label
        {
            Text = "Double-click -> thêm Wipe",
            AutoSize = true,
            ForeColor = DarkLorTheme.TextMuted,
            Font = DarkLorTheme.SmallFont,
            Margin = new Padding(8, 8, 0, 0),
        };
        leftBottom.Controls.AddRange(new Control[] { _btnWipeNow, _btnUninstallNow, lblHint });

        leftPanel.Controls.Add(leftTop, 0, 0);
        leftPanel.Controls.Add(_txtSearch, 0, 1);
        leftPanel.Controls.Add(_lstInstalled, 0, 2);
        leftPanel.Controls.Add(leftBottom, 0, 3);
        root.Controls.Add(leftPanel, 0, 0);

        // MIDDLE: Action buttons split for top (Wipe) and bottom (Uninstall)
        var midPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = DarkLorTheme.BgApp,
            Padding = new Padding(4, 24, 4, 4),
        };
        midPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        midPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        var midWipe = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        midWipe.Controls.Add(MakeMidBtn(">>", DarkLorTheme.BgElevated, (_, _) => AddSelectedToWipe()));
        midWipe.Controls.Add(MakeMidBtn("<<", DarkLorTheme.BgElevated, (_, _) => RemoveSelectedFrom(_lstWipe)));
        midWipe.Controls.Add(MakeMidBtn("+ Nhập", DarkLorTheme.BgElevated, (_, _) => PromptAddCustom(_lstWipe)));
        midWipe.Controls.Add(MakeMidBtn("Copy", DarkLorTheme.BgElevated, (_, _) => CopyList(_lstWipe)));
        midWipe.Controls.Add(MakeMidBtn("Xóa hết", DarkLorTheme.BgElevated, (_, _) => ClearList(_lstWipe)));

        var midUninst = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 16, 0, 0) };
        midUninst.Controls.Add(MakeMidBtn(">>", DarkLorTheme.BgElevated, (_, _) => AddSelectedToUninstall()));
        midUninst.Controls.Add(MakeMidBtn("<<", DarkLorTheme.BgElevated, (_, _) => RemoveSelectedFrom(_lstUninstall)));
        midUninst.Controls.Add(MakeMidBtn("+ Nhập", DarkLorTheme.BgElevated, (_, _) => PromptAddCustom(_lstUninstall)));
        midUninst.Controls.Add(MakeMidBtn("Copy", DarkLorTheme.BgElevated, (_, _) => CopyList(_lstUninstall)));
        midUninst.Controls.Add(MakeMidBtn("Xóa hết", DarkLorTheme.BgElevated, (_, _) => ClearList(_lstUninstall)));

        midPanel.Controls.Add(midWipe, 0, 0);
        midPanel.Controls.Add(midUninst, 0, 1);
        root.Controls.Add(midPanel, 1, 0);

        // RIGHT: Wipe list (top) + Uninstall list (bottom)
        var rightPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = DarkLorTheme.BgApp,
        };
        rightPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
        rightPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

        var wipeBox = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = DarkLorTheme.BgSurface, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 6) };
        wipeBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        wipeBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var wipeHdr = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0) };
        _lblWipeTitle.Text = "Danh sách gói WIPE khi Change (0)";
        _lblWipeTitle.AutoSize = true;
        _lblWipeTitle.Font = DarkLorTheme.BoldFont;
        _lblWipeTitle.ForeColor = DarkLorTheme.AccentBlue;
        _lblWipeTitle.Margin = new Padding(0, 4, 10, 0);
        var btnPresetSocial = new Button { Text = "+ Social" };
        DarkLorTheme.StyleButton(btnPresetSocial, DarkLorTheme.BgElevated, 72, 24);
        btnPresetSocial.Click += (_, _) => AddPresets(_lstWipe, ["com.zhiliaoapp.musically", "com.ss.android.ugc.trill", "com.facebook.katana", "com.instagram.android", "org.telegram.messenger"]);
        var btnPresetBrowser = new Button { Text = "+ Chrome" };
        DarkLorTheme.StyleButton(btnPresetBrowser, DarkLorTheme.BgElevated, 78, 24);
        btnPresetBrowser.Click += (_, _) => AddPresets(_lstWipe, ["com.android.chrome", "com.sec.android.app.sbrowser"]);
        wipeHdr.Controls.AddRange(new Control[] { _lblWipeTitle, btnPresetSocial, btnPresetBrowser });

        _lstWipe.Dock = DockStyle.Fill;
        _lstWipe.SelectionMode = SelectionMode.MultiExtended;
        _lstWipe.IntegralHeight = false;
        DarkLorTheme.StyleListBox(_lstWipe);
        _lstWipe.Font = DarkLorTheme.MonoFont;
        _lstWipe.DoubleClick += (_, _) => RemoveSelectedFrom(_lstWipe);
        wipeBox.Controls.Add(wipeHdr, 0, 0);
        wipeBox.Controls.Add(_lstWipe, 0, 1);

        var uninstBox = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = DarkLorTheme.BgSurface, Padding = new Padding(8), Margin = new Padding(0, 4, 0, 0) };
        uninstBox.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        uninstBox.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _lblUninstallTitle.Text = "Danh sách gói UNINSTALL khi Change (0)";
        _lblUninstallTitle.AutoSize = true;
        _lblUninstallTitle.Font = DarkLorTheme.BoldFont;
        _lblUninstallTitle.ForeColor = DarkLorTheme.AccentRed;
        _lblUninstallTitle.Margin = new Padding(0, 4, 0, 0);

        _lstUninstall.Dock = DockStyle.Fill;
        _lstUninstall.SelectionMode = SelectionMode.MultiExtended;
        _lstUninstall.IntegralHeight = false;
        DarkLorTheme.StyleListBox(_lstUninstall);
        _lstUninstall.Font = DarkLorTheme.MonoFont;
        _lstUninstall.DoubleClick += (_, _) => RemoveSelectedFrom(_lstUninstall);
        uninstBox.Controls.Add(_lblUninstallTitle, 0, 0);
        uninstBox.Controls.Add(_lstUninstall, 0, 1);

        rightPanel.Controls.Add(wipeBox, 0, 0);
        rightPanel.Controls.Add(uninstBox, 0, 1);
        root.Controls.Add(rightPanel, 2, 0);

        // BOTTOM STATUS + CLOSE
        var footer = new Panel { Dock = DockStyle.Fill, BackColor = DarkLorTheme.BgApp, Padding = new Padding(0, 6, 0, 0) };
        _lblStatus.Dock = DockStyle.Fill;
        _lblStatus.ForeColor = DarkLorTheme.TextMuted;
        _lblStatus.TextAlign = ContentAlignment.MiddleLeft;
        _lblStatus.Text = string.IsNullOrEmpty(_deviceSerial)
            ? "Chưa chọn máy — vẫn có thể chỉnh sửa danh sách sẵn."
            : $"Đang gắn máy {_deviceSerial}. Mọi thay đổi tự động lưu.";
        var btnClose = new Button { Text = "Lưu & Đóng", Dock = DockStyle.Right };
        DarkLorTheme.StyleButton(btnClose, DarkLorTheme.AccentBlue, 118, 30);
        btnClose.Click += (_, _) => { SaveToPreferences(); DialogResult = DialogResult.OK; Close(); };
        footer.Controls.Add(_lblStatus);
        footer.Controls.Add(btnClose);
        root.Controls.Add(footer, 0, 1);
        root.SetColumnSpan(footer, 3);

        Controls.Add(root);
    }

    private static Button MakeMidBtn(string text, Color bg, EventHandler onClick)
    {
        var b = new Button { Text = text, Margin = new Padding(2, 3, 2, 3) };
        DarkLorTheme.StyleButton(b, bg, 72, 30);
        b.Click += onClick;
        return b;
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
            _lblStatus.Text = "Chưa có thiết bị USB đang chọn để tải gói.";
            return;
        }
        _btnLoad.Enabled = false;
        _lblStatus.Text = $"Đang đọc danh sách app từ {_deviceSerial}...";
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
            _lblStatus.Text = $"Đã tải {_allLoadedPackages.Count} gói từ {_deviceSerial}.";
        }
        catch (Exception ex)
        {
            _lblStatus.Text = $"Lỗi đọc danh sách gói: {ex.Message}";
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
        _lblCount.Text = $"{filtered.Count}/{_allLoadedPackages.Count} gói";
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
            _lblStatus.Text = $"Đã copy {items.Length} package vào Clipboard.";
        }
    }

    private void PromptAddCustom(ListBox target)
    {
        using var dlg = new Form
        {
            Text = "Thêm danh sách Package ID (mỗi dòng 1 gói)",
            Size = new Size(460, 300),
            StartPosition = FormStartPosition.CenterParent,
            BackColor = DarkLorTheme.BgApp,
            ForeColor = DarkLorTheme.TextPrimary,
            Font = DarkLorTheme.UiFont,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
        };
        var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = DarkLorTheme.MonoFont };
        DarkLorTheme.StyleTextBox(txt);
        var btnOk = new Button { Text = "Thêm vào danh sách", Dock = DockStyle.Bottom };
        DarkLorTheme.StyleButton(btnOk, DarkLorTheme.AccentBlue, 140, 34);
        btnOk.Click += (_, _) => { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
        var wrap = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        wrap.Controls.Add(txt);
        wrap.Controls.Add(btnOk);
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
        if (MessageBox.Show(this, $"Xóa dữ liệu ngay cho {pkgs.Length} gói đã chọn?\n{string.Join("\n", pkgs.Take(8))}", "Xác nhận Wipe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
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
        _lblStatus.Text = $"Đã wipe dữ liệu {pkgs.Length} gói trên {_deviceSerial}.";
    }

    private async Task UninstallSelectedImmediatelyAsync()
    {
        if (_services == null || string.IsNullOrEmpty(_deviceSerial)) return;
        var pkgs = _lstInstalled.SelectedItems.OfType<string>().ToArray();
        if (pkgs.Length == 0) return;
        if (MessageBox.Show(this, $"Gỡ cài đặt ngay {pkgs.Length} gói đã chọn?\n{string.Join("\n", pkgs.Take(8))}", "Xác nhận Gỡ cài đặt", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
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
        _lblStatus.Text = $"Đã gỡ {pkgs.Length} gói trên {_deviceSerial}.";
    }

    private void SaveToPreferences()
    {
        _prefs.WipePackages = _lstWipe.Items.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _prefs.UninstallPackages = _lstUninstall.Items.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _prefs.Save(_prefsPath);
    }

    private void UpdateCounts()
    {
        _lblWipeTitle.Text = $"Danh sách gói WIPE khi Change ({_lstWipe.Items.Count})";
        _lblUninstallTitle.Text = $"Danh sách gói UNINSTALL khi Change ({_lstUninstall.Items.Count})";
    }
}
