using DarkLor.Core;
using DarkLor.Core.Automation;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Tabs;

/// <summary>
/// MiChanger-grade Package Manager + Quick Text/URL/Hardware-Key controls + Automation Script Runner.
/// </summary>
public class AppsScriptsTab : UserControl
{
    private readonly HostServices? _services;
    private readonly ListBox _pkgList;
    private readonly TextBox _pkgSearchBox;
    private readonly TextBox _quickInputBox;
    private readonly TextBox _scriptBox;
    private readonly TextBox _logBox;
    private readonly ComboBox _presetCombo;
    private readonly List<string> _allPackages = new();
    private string? _selectedSerial;

    public AppsScriptsTab() : this(null) { }

    public AppsScriptsTab(HostServices? services)
    {
        _services = services;
        DarkLorTheme.StyleControl(this);

        // === LEFT: Package Manager ===
        var pkgGrp = DarkLorTheme.CreateGroup("Quản lý Ứng dụng (Package Manager)");
        pkgGrp.Dock = DockStyle.Fill;

        var pkgTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, BackColor = Color.Transparent };
        var loadPkgsBtn = DarkLorTheme.CreateButton("Tải DS App (-3)", DarkLorTheme.AccentBlue, height: 28);
        loadPkgsBtn.Click += async (_, _) => await LoadPackagesAsync();
        _pkgSearchBox = DarkLorTheme.CreateTextBox("Tìm package...", 180);
        _pkgSearchBox.TextChanged += (_, _) => FilterPackages();
        pkgTop.Controls.AddRange(new Control[] { loadPkgsBtn, _pkgSearchBox });

        _pkgList = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended };
        DarkLorTheme.StyleListBox(_pkgList);

        var pkgActions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 76, WrapContents = true, BackColor = Color.Transparent };
        var installBtn = DarkLorTheme.CreateButton(Strings.Get("Btn_Install"), DarkLorTheme.Success, height: 30);
        installBtn.Click += async (_, _) => await InstallDialogAsync();
        var openAppBtn = DarkLorTheme.CreateButton("Mở App", height: 30);
        openAppBtn.Click += async (_, _) => await RunOnSelectedPackagesAsync("open", (t, s, pkg) => t.ShellAsync(s, $"monkey -p {pkg} -c android.intent.category.LAUNCHER 1", CancellationToken.None));
        var clearDataBtn = DarkLorTheme.CreateButton("Xóa Data", DarkLorTheme.Warning, height: 30);
        clearDataBtn.Click += async (_, _) => await RunOnSelectedPackagesAsync("pm clear", (t, s, pkg) => t.ShellAsync(s, $"pm clear {pkg}", CancellationToken.None));
        var forceStopBtn = DarkLorTheme.CreateButton("Force Stop", height: 30);
        forceStopBtn.Click += async (_, _) => await RunOnSelectedPackagesAsync("force-stop", (t, s, pkg) => t.ShellAsync(s, $"am force-stop {pkg}", CancellationToken.None));
        var uninstallBtn = DarkLorTheme.CreateButton("Gỡ cài đặt", DarkLorTheme.Danger, height: 30);
        uninstallBtn.Click += async (_, _) => await UninstallSelectedAsync();
        var installKbBtn = DarkLorTheme.CreateButton("Cài ADBKeyboard", height: 30);
        installKbBtn.Click += async (_, _) => await InstallBundledAdbKeyboardAsync();
        pkgActions.Controls.AddRange(new Control[] { installBtn, openAppBtn, clearDataBtn, forceStopBtn, uninstallBtn, installKbBtn });

        pkgGrp.Controls.Add(_pkgList);
        pkgGrp.Controls.Add(pkgActions);
        pkgGrp.Controls.Add(pkgTop);

        // === RIGHT TOP: Quick Text / Open URL / Hardware Keys ===
        var quickGrp = DarkLorTheme.CreateGroup("Thao tác nhanh (Text · URL · Phím cứng)");
        quickGrp.Dock = DockStyle.Top;
        quickGrp.Height = 114;

        var qRow1 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, BackColor = Color.Transparent };
        _quickInputBox = DarkLorTheme.CreateTextBox("Nhập văn bản hoặc https://...", 280);
        var typeBtn = DarkLorTheme.CreateButton("Gõ chữ", DarkLorTheme.AccentBlue, height: 28);
        typeBtn.Click += async (_, _) => await SendQuickTextAsync();
        var urlBtn = DarkLorTheme.CreateButton("Mở Link", DarkLorTheme.AccentTeal, height: 28);
        urlBtn.Click += async (_, _) => await OpenQuickUrlAsync();
        qRow1.Controls.AddRange(new Control[] { _quickInputBox, typeBtn, urlBtn });

        var qRow2 = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, BackColor = Color.Transparent };
        foreach (var (label, keyCode) in new[] { ("HOME", "3"), ("BACK", "4"), ("RECENT", "187"), ("POWER", "26"), ("VOL+", "24"), ("VOL-", "25") })
        {
            var k = keyCode;
            var b = DarkLorTheme.CreateButton(label, height: 28);
            b.Click += async (_, _) => await SendShellQuickAsync($"input keyevent {k}", $"KEY {label}");
            qRow2.Controls.Add(b);
        }
        var screenshotBtn = DarkLorTheme.CreateButton("Chụp màn hình", DarkLorTheme.Success, height: 28);
        screenshotBtn.Click += async (_, _) => await CaptureScreenshotAsync();
        qRow2.Controls.Add(screenshotBtn);

        quickGrp.Controls.Add(qRow2);
        quickGrp.Controls.Add(qRow1);

        // === RIGHT BOTTOM: Script Runner ===
        var scriptGrp = DarkLorTheme.CreateGroup("Kịch bản tự động (Script Runner: tap / swipe / text / key / open / sleep / shell)");
        scriptGrp.Dock = DockStyle.Fill;

        var scriptTop = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, WrapContents = false, BackColor = Color.Transparent };
        _presetCombo = DarkLorTheme.CreateCombo(210);
        _presetCombo.Items.AddRange(new object[]
        {
            "Mẫu: Mở Play Integrity Checker",
            "Mẫu: Mở CH Play",
            "Mẫu: Vuốt màn hình & Sleep",
        });
        _presetCombo.SelectedIndexChanged += (_, _) => ApplyScriptPreset();
        var loadScriptBtn = DarkLorTheme.CreateButton("Mở file", height: 28);
        loadScriptBtn.Click += (_, _) => LoadScriptFile();
        var saveScriptBtn = DarkLorTheme.CreateButton("Lưu file", height: 28);
        saveScriptBtn.Click += (_, _) => SaveScriptFile();
        var runBtn = DarkLorTheme.CreateButton($"▶ {Strings.Get("Btn_RunScript")}", DarkLorTheme.AccentBlue, height: 28);
        runBtn.Click += async (_, _) => await RunScriptAsync();
        scriptTop.Controls.AddRange(new Control[] { _presetCombo, loadScriptBtn, saveScriptBtn, runBtn });

        _scriptBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkLorTheme.BgInput,
            ForeColor = DarkLorTheme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkLorTheme.FontMono,
            Text = "# Ví dụ kịch bản DarkLor:\r\nopen com.android.vending\r\nsleep 2\r\nkey HOME\r\n",
        };
        _logBox = new TextBox
        {
            Dock = DockStyle.Bottom,
            Height = 90,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = DarkLorTheme.BgSurface,
            ForeColor = DarkLorTheme.TextMuted,
            BorderStyle = BorderStyle.FixedSingle,
            Font = DarkLorTheme.FontMono,
        };
        scriptGrp.Controls.Add(_scriptBox);
        scriptGrp.Controls.Add(_logBox);
        scriptGrp.Controls.Add(scriptTop);

        var rightPanel = new Panel { Dock = DockStyle.Fill, BackColor = DarkLorTheme.BgWindow };
        rightPanel.Controls.Add(scriptGrp);
        rightPanel.Controls.Add(quickGrp);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 5,
            BackColor = DarkLorTheme.Border,
        };
        split.Panel1.Controls.Add(pkgGrp);
        split.Panel2.Controls.Add(rightPanel);
        Load += (_, _) => { if (Width > 500) split.SplitterDistance = (int)(Width * 0.42); };

        Controls.Add(split);
    }

    public void SetSelectedSerial(string? serial) => _selectedSerial = serial;

    private async Task<string?> ResolveSerialAsync()
    {
        if (!string.IsNullOrWhiteSpace(_selectedSerial)) return _selectedSerial;
        if (_services == null) return null;
        return (await _services.DeviceManager.ScanDevicesAsync()).FirstOrDefault();
    }

    private void Log(string msg)
    {
        if (IsDisposed || !IsHandleCreated) return;
        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}");
    }

    private async Task LoadPackagesAsync()
    {
        if (_services == null) return;
        var serial = await ResolveSerialAsync();
        if (serial == null) { Log("Không tìm thấy thiết bị USB."); return; }
        try
        {
            var raw = await _services.Backend.TransportFor(serial).ShellAsync(serial, "pm list packages -3", CancellationToken.None);
            _allPackages.Clear();
            foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.StartsWith("package:", StringComparison.Ordinal)) t = t[8..];
                if (!string.IsNullOrWhiteSpace(t)) _allPackages.Add(t);
            }
            _allPackages.Sort(StringComparer.OrdinalIgnoreCase);
            FilterPackages();
            Log($"[{serial}] Đã tải {_allPackages.Count} ứng dụng 3rd-party.");
        }
        catch (Exception ex) { Log($"Lỗi tải packages: {ex.Message}"); }
    }

    private void FilterPackages()
    {
        var q = _pkgSearchBox.Text.Trim();
        _pkgList.BeginUpdate();
        try
        {
            _pkgList.Items.Clear();
            foreach (var p in _allPackages)
            {
                if (string.IsNullOrEmpty(q) || p.Contains(q, StringComparison.OrdinalIgnoreCase))
                    _pkgList.Items.Add(p);
            }
        }
        finally { _pkgList.EndUpdate(); }
    }

    private async Task RunOnSelectedPackagesAsync(string label, Func<DarkLor.Core.Adb.IAdbTransport, string, string, Task<string>> action)
    {
        if (_services == null) return;
        var serial = await ResolveSerialAsync();
        if (serial == null) return;
        var selected = _pkgList.SelectedItems.Cast<string>().ToList();
        if (selected.Count == 0) { Log("Chọn ít nhất 1 package trong danh sách."); return; }
        var transport = _services.Backend.TransportFor(serial);
        foreach (var pkg in selected)
        {
            try
            {
                var outTxt = await action(transport, serial, pkg);
                Log($"[{serial}] {label} {pkg}: {outTxt.Trim()}");
            }
            catch (Exception ex) { Log($"[{serial}] {label} {pkg} lỗi: {ex.Message}"); }
        }
    }

    private async Task UninstallSelectedAsync()
    {
        await RunOnSelectedPackagesAsync("uninstall", (t, s, pkg) => t.RunAsync(s, $"uninstall {pkg}", CancellationToken.None));
        await LoadPackagesAsync();
    }

    private async Task InstallBundledAdbKeyboardAsync()
    {
        var apk = DarkLorTheme.ResolveAssetPath("ADBKeyboard.apk");
        if (apk == null) { Log("Không tìm thấy Assets/ADBKeyboard.apk."); return; }
        var serial = await ResolveSerialAsync();
        if (serial == null) return;
        var ok = await InstallAsync(apk, serial);
        Log($"[{serial}] Cài ADBKeyboard.apk: {(ok ? "OK" : "FAILED")}");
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
        var serial = await ResolveSerialAsync();
        if (serial == null) { Log("Không có thiết bị để cài."); return; }
        Log($"[{serial}] Đang cài {Path.GetFileName(dlg.FileName)}...");
        var ok = await InstallAsync(dlg.FileName, serial);
        Log($"[{serial}] Cài {Path.GetFileName(dlg.FileName)}: {(ok ? "THÀNH CÔNG" : "THẤT BẠI")}");
    }

    private async Task SendQuickTextAsync()
    {
        var txt = _quickInputBox.Text;
        if (string.IsNullOrEmpty(txt)) return;
        var escaped = txt.Replace(" ", "%s").Replace("\"", "\\\"");
        await SendShellQuickAsync($"input text \"{escaped}\"", "Type Text");
    }

    private async Task OpenQuickUrlAsync()
    {
        var url = _quickInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        await SendShellQuickAsync($"am start -a android.intent.action.VIEW -d \"{url}\"", $"Open URL {url}");
    }

    private async Task SendShellQuickAsync(string shellCmd, string label)
    {
        if (_services == null) return;
        var serial = await ResolveSerialAsync();
        if (serial == null) { Log("Không có thiết bị USB."); return; }
        try
        {
            await _services.Backend.TransportFor(serial).ShellAsync(serial, shellCmd, CancellationToken.None);
            Log($"[{serial}] {label}: OK");
        }
        catch (Exception ex) { Log($"[{serial}] {label} lỗi: {ex.Message}"); }
    }

    private async Task CaptureScreenshotAsync()
    {
        if (_services == null) return;
        var serial = await ResolveSerialAsync();
        if (serial == null) return;
        var outFile = Path.Combine(Path.GetTempPath(), $"darklor_{serial}_{DateTime.Now:yyyyMMdd_HHmmss}.png");
        try
        {
            var t = _services.Backend.TransportFor(serial);
            await t.ShellAsync(serial, "screencap -p /sdcard/darklor_screen.png", CancellationToken.None);
            await t.RunAsync(serial, $"pull /sdcard/darklor_screen.png \"{outFile}\"", CancellationToken.None);
            await t.ShellAsync(serial, "rm -f /sdcard/darklor_screen.png", CancellationToken.None);
            Log($"[{serial}] Đã lưu ảnh màn hình: {outFile}");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(outFile) { UseShellExecute = true });
        }
        catch (Exception ex) { Log($"[{serial}] Chụp màn hình lỗi: {ex.Message}"); }
    }

    private void ApplyScriptPreset()
    {
        _scriptBox.Text = _presetCombo.SelectedIndex switch
        {
            0 => "# Mở Play Integrity API Checker\r\nopen gr.nikolasspyr.integritycheck\r\nsleep 2\r\n",
            1 => "# Mở CH Play\r\nopen com.android.vending\r\nsleep 3\r\n",
            2 => "# Vuốt cuộn feed\r\nswipe 540 1600 540 500 350\r\nsleep 1.5\r\nswipe 540 1600 540 500 350\r\n",
            _ => _scriptBox.Text,
        };
    }

    private void LoadScriptFile()
    {
        using var dlg = new OpenFileDialog { Filter = "Script|*.txt;*.dlscript|All|*.*" };
        if (dlg.ShowDialog() == DialogResult.OK) _scriptBox.Text = File.ReadAllText(dlg.FileName);
    }

    private void SaveScriptFile()
    {
        using var dlg = new SaveFileDialog { Filter = "Script|*.txt;*.dlscript", FileName = "script.txt" };
        if (dlg.ShowDialog() == DialogResult.OK) File.WriteAllText(dlg.FileName, _scriptBox.Text);
    }

    private async Task RunScriptAsync()
    {
        if (_services == null) return;
        var serial = await ResolveSerialAsync();
        if (serial == null) { Log("Không có thiết bị để chạy kịch bản."); return; }
        try
        {
            Log($"[{serial}] Bắt đầu chạy kịch bản...");
            var runner = new ScriptRunnerService(_services.Backend.TransportFor(serial));
            await runner.ExecuteAsync(serial, _scriptBox.Text, CancellationToken.None);
            Log($"[{serial}] Hoàn tất kịch bản.");
        }
        catch (Exception ex) { Log($"[{serial}] Lỗi kịch bản: {ex.Message}"); }
    }
}
