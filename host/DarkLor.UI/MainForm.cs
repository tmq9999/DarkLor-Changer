using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using DarkLor.Core;
using DarkLor.Core.Models;
using DarkLor.UI.Controls;
using DarkLor.UI.Localization;
using DarkLor.UI.Tabs;

namespace DarkLor.UI;

public sealed class MainForm : Form
{
    private readonly HostServices? _services;
    private readonly UiPreferences _prefs;

    private readonly Label _lblUsbBadge = new();
    private readonly Button _btnQuickApi = new();
    private readonly ComboBox _cboLang = new();

    private readonly DeviceFleetPanel _fleet;
    private readonly TabControl _tabs = new();
    private readonly DevicesChangeTab _devicesTab;
    private readonly BackupRestoreTab _backupTab;
    private readonly ApiSettingsTab _apiTab;

    public int TabCount => _tabs.TabCount;

    public MainForm(HostServices? services = null, string? configPath = null)
    {
        Text = "DarkLor Changer — Rootless Android Fleet Controller";
        Size = new Size(1380, 880);
        MinimumSize = new Size(1160, 740);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkLorTheme.BgApp;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;

        _prefs = UiPreferences.Load();
        if (services != null)
        {
            _services = services;
        }
        else if (configPath != null && File.Exists(configPath))
        {
            var cfg = HostConfig.Load(configPath, requireSecretForLiveDevice: true);
            _services = new HostServices(cfg);
        }

        // Top compact MiChanger-style Menu + Header strip
        var header = BuildHeader();

        // Top ALWAYS-VISIBLE Connected Devices Fleet Grid (shared across all 3 tabs!)
        _fleet = new DeviceFleetPanel(_services, _prefs);

        // Only 3 clean, purposeful tabs — all small device utilities live in right-click Context Menu!
        _devicesTab = new DevicesChangeTab(_services, _fleet, _prefs);
        _backupTab = new BackupRestoreTab(_services);
        _apiTab = new ApiSettingsTab(_services, _prefs);

        _tabs.Dock = DockStyle.Fill;
        _tabs.Font = DarkLorTheme.BoldFont;
        _tabs.Padding = new Point(14, 6);
        _tabs.TabPages.Add(MakeTabPage("Đổi danh tính", _devicesTab));
        _tabs.TabPages.Add(MakeTabPage("Sao lưu & Khôi phục", _backupTab));
        _tabs.TabPages.Add(MakeTabPage("Cài đặt & API", _apiTab));

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            Panel1MinSize = 25,
            Panel2MinSize = 25,
            SplitterWidth = 5,
            BackColor = DarkLorTheme.Border,
        };
        split.Panel1.BackColor = DarkLorTheme.BgApp;
        split.Panel2.BackColor = DarkLorTheme.BgApp;
        split.Panel1.Padding = new Padding(8, 6, 8, 2);
        split.Panel2.Padding = new Padding(8, 2, 8, 8);
        split.Panel1.Controls.Add(_fleet);
        split.Panel2.Controls.Add(_tabs);

        Controls.Add(split);
        Controls.Add(header);

        WireEvents();

        Load += (_, _) =>
        {
            split.Panel1MinSize = 180;
            split.Panel2MinSize = 440;
            split.SplitterDistance = Math.Clamp(250, split.Panel1MinSize, Math.Max(split.Panel1MinSize, split.Height - split.Panel2MinSize));
        };

        Shown += async (_, _) =>
        {
            if (_services != null)
            {
                await _fleet.RefreshDevicesAsync();
                _devicesTab.PreviewRandomProfile();
            }
        };
    }

    private Panel BuildHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 42,
            BackColor = DarkLorTheme.BgHeader,
            Padding = new Padding(12, 0, 12, 0),
        };

        var leftFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Left,
            Width = 920,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0),
        };

        var brand = new Label
        {
            Text = "DARKLOR CHANGER",
            AutoSize = true,
            Font = DarkLorTheme.TitleFont,
            ForeColor = DarkLorTheme.AccentBlue,
            Margin = new Padding(0, 4, 14, 0),
        };

        var btnAllMenu = new Button { Text = "Tác vụ hàng loạt ▾", Margin = new Padding(2, 0, 6, 0) };
        DarkLorTheme.StyleButton(btnAllMenu, DarkLorTheme.BgElevated, 138, 28);
        var batchMenu = BuildBatchContextMenu();
        btnAllMenu.Click += (_, _) => batchMenu.Show(btnAllMenu, new Point(0, btnAllMenu.Height));

        var btnCatalog = new Button { Text = "Danh mục 4,091", Margin = new Padding(2, 0, 6, 0) };
        DarkLorTheme.StyleButton(btnCatalog, DarkLorTheme.BgElevated, 122, 28);
        btnCatalog.Click += (_, _) => _devicesTab.OpenCatalogBrowser();

        var sub = new Label
        {
            Text = "Rootless LineageOS 20.0 · 5-Layer Spoofing · Kernel TPROXY",
            AutoSize = true,
            ForeColor = DarkLorTheme.TextMuted,
            Font = DarkLorTheme.SmallFont,
            Margin = new Padding(10, 7, 0, 0),
        };
        leftFlow.Controls.AddRange(new Control[] { brand, btnAllMenu, btnCatalog, sub });

        var rightFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            Width = 340,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Padding = new Padding(0, 6, 0, 0),
        };

        _cboLang.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboLang.Width = 64;
        _cboLang.Margin = new Padding(6, 2, 0, 0);
        DarkLorTheme.StyleCombo(_cboLang);
        _cboLang.Items.AddRange(new object[] { "VI", "EN" });
        _cboLang.SelectedIndex = 0;
        _cboLang.SelectedIndexChanged += (_, _) =>
        {
            Strings.CurrentCulture = _cboLang.SelectedIndex == 0 ? "vi-VN" : "en-US";
            RefreshLocalizedLabels();
        };

        _btnQuickApi.Text = "API: OFF";
        DarkLorTheme.StyleButton(_btnQuickApi, DarkLorTheme.BgElevated, 108, 28);
        _btnQuickApi.Click += async (_, _) =>
        {
            if (_services == null) return;
            if (_services.ApiRunning) await _apiTab.StopApiAsync();
            else await _apiTab.StartApiAsync();
        };

        _lblUsbBadge.Text = "USB: 0 online";
        _lblUsbBadge.AutoSize = false;
        _lblUsbBadge.Size = new Size(108, 26);
        _lblUsbBadge.TextAlign = ContentAlignment.MiddleCenter;
        _lblUsbBadge.BackColor = DarkLorTheme.BgElevated;
        _lblUsbBadge.ForeColor = DarkLorTheme.TextMuted;
        _lblUsbBadge.Font = DarkLorTheme.BoldFont;
        _lblUsbBadge.Margin = new Padding(6, 1, 6, 0);

        rightFlow.Controls.AddRange(new Control[] { _cboLang, _btnQuickApi, _lblUsbBadge });
        header.Controls.Add(leftFlow);
        header.Controls.Add(rightFlow);
        return header;
    }

    private ContextMenuStrip BuildBatchContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            BackColor = DarkLorTheme.BgElevated,
            ForeColor = DarkLorTheme.TextPrimary,
            ShowImageMargin = false,
        };
        void Add(string text, Func<Task> action)
        {
            var item = new ToolStripMenuItem(text) { ForeColor = DarkLorTheme.TextPrimary };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }

        Add("Chọn tất cả thiết bị", () => { _fleet.SelectAllRows(true); return Task.CompletedTask; });
        Add("Bỏ chọn tất cả", () => { _fleet.SelectAllRows(false); return Task.CompletedTask; });
        menu.Items.Add(new ToolStripSeparator());
        Add("Remote Scrcpy TẤT CẢ máy đã chọn", () =>
        {
            foreach (var s in _fleet.CheckedSerials) LaunchScrcpy(s);
            return Task.CompletedTask;
        });
        Add("Cài APK/XAPK lên TẤT CẢ máy đã chọn...", async () => await InstallApkOnDevicesAsync(_fleet.CheckedSerials));
        Add("Update Integrity (Auto Keybox/PIF) TẤT CẢ máy đã chọn", async () =>
        {
            foreach (var s in _fleet.CheckedSerials) await UpdateIntegrityForDeviceAsync(s);
        });
        Add("Xóa Proxy TẤT CẢ máy đã chọn", async () =>
        {
            foreach (var s in _fleet.CheckedSerials) await _devicesTab.ClearProxyForSerialAsync(s);
        });
        Add("Copy tất cả Serial", () =>
        {
            if (_fleet.DeviceRows.Count > 0)
                Clipboard.SetText(string.Join(Environment.NewLine, _fleet.DeviceRows));
            return Task.CompletedTask;
        });
        return menu;
    }

    private void WireEvents()
    {
        _fleet.OnlineCountChanged += count =>
        {
            _lblUsbBadge.Text = $"USB: {count} online";
            _lblUsbBadge.BackColor = count > 0 ? DarkLorTheme.AccentGreen : DarkLorTheme.BgElevated;
            _lblUsbBadge.ForeColor = count > 0 ? Color.White : DarkLorTheme.TextMuted;
        };

        _fleet.SelectedDeviceChanged += serial => _backupTab.SetTargetDevice(serial);
        _apiTab.CatalogSynced += profiles => _devicesTab.ReplaceCatalog(profiles);
        _fleet.BatchChangeRequested += async (serials, randomFresh, deepWipe) =>
            await _devicesTab.ChangeBatchAsync(serials, randomFresh, deepWipe);
        _fleet.SingleChangeRequested += async s => await _devicesTab.ChangeSingleAsync(s, false, false);
        _fleet.SingleRandomChangeRequested += async s => await _devicesTab.ChangeSingleAsync(s, true, false);
        _fleet.SingleDeepWipeChangeRequested += async s => await _devicesTab.ChangeSingleAsync(s, false, true);
        _fleet.SingleSimRequested += async s => await _devicesTab.ChangeSimForSerialAsync(s);
        _fleet.SingleLocationRequested += async s => await _devicesTab.ChangeLocationForSerialAsync(s);
        _fleet.SingleBatteryRequested += async s => await _devicesTab.ApplyBatteryForSerialAsync(s);
        _fleet.RowSetProxyRequested += async (s, proxy) => await _devicesTab.SetProxyForSerialAsync(s, proxy);
        _fleet.RowClearProxyRequested += async s => await _devicesTab.ClearProxyForSerialAsync(s);
        _fleet.RowCheckIpRequested += async (s, proxy) => await _devicesTab.ProbeProxyGeoAsync(s, proxy, applyGeoToDevice: false);
        _fleet.ScrcpyRequested += LaunchScrcpy;
        _fleet.PackageManagerRequested += _ => _devicesTab.OpenPackageManager();
        _fleet.InstallApkRequested += async s => await InstallApkOnDevicesAsync([s]);
        _fleet.PushFileRequested += PushFileToDeviceAsync;
        _fleet.InstallAdbKeyboardRequested += InstallAdbKeyboardAsync;
        _fleet.UpdateIntegrityRequested += UpdateIntegrityForDeviceAsync;
        _fleet.SelfAuditRequested += RunSelfAuditPopupAsync;
        _fleet.RebootRequested += RebootDeviceAsync;
        _fleet.SetAdbModeRequested += SetAdbModeAsync;

        _devicesTab.ActivityLogged += line => _apiTab.AppendLog(line);

        _apiTab.ApiStateChanged += (running, port) =>
        {
            _btnQuickApi.Text = running ? $"API: {port}" : "API: OFF";
            _btnQuickApi.BackColor = running ? DarkLorTheme.AccentGreen : DarkLorTheme.BgElevated;
        };
    }

    private async void LaunchScrcpy(string serial)
    {
        // Zero-ADB Direct TCP Scrcpy when device is on USB-Direct or LAN.
        var ep = _services?.Backend.GetEndpoint(serial);
        if (_services != null && ep is { IsDirectTcp: true })
        {
            try
            {
                _fleet.SetRowMessage(serial, $"Đang kết nối Scrcpy ({ep.TransportLabel})...");
                var jarPath = DarkLorTheme.ResolveAssetPath("scrcpy-server.jar");
                var session = new DarkLor.Scrcpy.ScrcpyDeviceSession(
                    ct => _services.Backend.ConnectAsync(serial, ct),
                    serial,
                    new DarkLor.Scrcpy.ScrcpyServerOptions { TunnelForward = true, MaxSize = 720, MaxFps = 30 },
                    jarPath);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await session.ConnectAsync(cts.Token);
                var form = new DarkLor.UI.Dialogs.RemoteScreenForm(session);
                form.FormClosed += async (_, _) => await session.DisposeAsync();
                form.Show(this);
                _fleet.SetRowMessage(serial, $"Scrcpy ({ep.TransportLabel}) đang chạy");
                _apiTab.AppendLog($"Mở Scrcpy Zero-ADB [{serial}] qua {ep.TransportLabel} ({ep.Host})");
                return;
            }
            catch (Exception ex)
            {
                _apiTab.AppendLog($"Scrcpy Zero-ADB [{serial}] lỗi: {ex.Message}");
                MessageBox.Show(this, $"Không thể mở Scrcpy Zero-ADB cho {serial}:\n{ex.Message}", "Scrcpy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        var scrcpyPath = DarkLorTheme.ResolveAssetPath("scrcpy.exe");
        if (scrcpyPath == null)
        {
            MessageBox.Show(this, "Không tìm thấy Assets/scrcpy.exe.", "Scrcpy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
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
            Process.Start(psi);
            _apiTab.AppendLog($"Mở Scrcpy [{serial}]");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Không thể mở Scrcpy cho {serial}:\n{ex.Message}", "Scrcpy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task InstallApkOnDevicesAsync(IReadOnlyList<string> serials)
    {
        if (_services == null || serials.Count == 0) return;
        using var dlg = new OpenFileDialog
        {
            Title = "Chọn file APK / XAPK để cài đặt",
            Filter = "Android Package (*.apk;*.xapk)|*.apk;*.xapk|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        foreach (var serial in serials)
        {
            foreach (var file in dlg.FileNames)
            {
                var name = Path.GetFileName(file);
                _fleet.SetRowMessage(serial, $"Đang cài {name}...");
                try
                {
                    var output = await _services.Backend.InstallApkFileAsync(serial, file, CancellationToken.None);
                    _fleet.SetRowMessage(serial, $"Cài OK: {name}");
                    _apiTab.AppendLog($"Install Zero-ADB [{serial}] {name} -> {output.Trim()}");
                }
                catch (Exception ex)
                {
                    if (_services.Backend.GetEndpoint(serial) is { IsDirectTcp: true })
                    {
                        _fleet.SetRowMessage(serial, $"Cài lỗi: {ex.Message}");
                        _apiTab.AppendLog($"Install [{serial}] {name} lỗi: {ex.Message}");
                        continue;
                    }
                    var adb = _services.Backend.TransportFor(serial);
                    var output = await adb.RunAsync(serial, $"install -r \"{file}\"", CancellationToken.None);
                    var ok = output.Contains("Success", StringComparison.OrdinalIgnoreCase);
                    _fleet.SetRowMessage(serial, ok ? $"Cài OK: {name}" : $"Cài lỗi: {output.Trim()}");
                    _apiTab.AppendLog($"Install [{serial}] {name} -> {(ok ? "OK" : output.Trim())}");
                }
            }
        }
    }

    private async Task PushFileToDeviceAsync(string serial)
    {
        if (_services == null) return;
        using var dlg = new OpenFileDialog
        {
            Title = $"Truyền file vào /sdcard/Download/ trên {serial}",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        foreach (var file in dlg.FileNames)
        {
            var name = Path.GetFileName(file);
            _fleet.SetRowMessage(serial, $"Đang truyền {name}...");
            try
            {
                var remote = await _services.Backend.PushFileAsync(serial, file, name, "/sdcard/Download", CancellationToken.None);
                _apiTab.AppendLog($"Push Zero-ADB [{serial}] -> {remote}");
            }
            catch
            {
                var adb = _services.Backend.TransportFor(serial);
                await adb.RunAsync(serial, $"push \"{file}\" \"/sdcard/Download/{name}\"", CancellationToken.None);
                _apiTab.AppendLog($"Push [{serial}] -> /sdcard/Download/{name}");
            }
        }
        _fleet.SetRowMessage(serial, $"Đã truyền {dlg.FileNames.Length} file vào /sdcard/Download/");
    }

    private async Task InstallAdbKeyboardAsync(string serial)
    {
        if (_services == null) return;
        var apk = DarkLorTheme.ResolveAssetPath("ADBKeyboard.apk");
        if (apk == null)
        {
            MessageBox.Show(this, "Không tìm thấy Assets/ADBKeyboard.apk.", "ADB Keyboard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _fleet.SetRowMessage(serial, "Đang cài ADBKeyboard...");
        try
        {
            await _services.Backend.InstallApkFileAsync(serial, apk, CancellationToken.None);
        }
        catch
        {
            var adb = _services.Backend.TransportFor(serial);
            await adb.RunAsync(serial, $"install -r \"{apk}\"", CancellationToken.None);
            await adb.RunAsync(serial, "shell ime enable com.android.adbkeyboard/.AdbIME", CancellationToken.None);
            await adb.RunAsync(serial, "shell ime set com.android.adbkeyboard/.AdbIME", CancellationToken.None);
        }
        _fleet.SetRowMessage(serial, "ADBKeyboard sẵn sàng");
        _apiTab.AppendLog($"ADBKeyboard đã cài trên [{serial}].");
    }

    private async Task UpdateIntegrityForDeviceAsync(string serial)
    {
        if (_services == null) return;
        _fleet.SetRowMessage(serial, "Đang Update Integrity (Keybox / PIF)...");
        try
        {
            var (applied, msg) = await IntegrityProvisioner.ApplyConfiguredIntegrityAsync(_services, _prefs, serial);
            _fleet.SetRowMessage(serial, msg);
            _apiTab.AppendLog($"Update Integrity [{serial}]: {msg}");
            if (!applied)
                MessageBox.Show(this, msg, "Update Integrity", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _fleet.SetRowMessage(serial, $"Integrity lỗi: {ex.Message}");
            _apiTab.AppendLog($"Update Integrity [{serial}] lỗi: {ex.Message}");
        }
    }

    private async Task RunSelfAuditPopupAsync(string serial)
    {
        if (_services == null) return;
        _fleet.SetRowMessage(serial, "Đang chạy Self-Audit 5 lớp...");
        var res = await _services.Backend.RunSelfAuditAsync(serial, CancellationToken.None);
        var raw = (res.Evidence != null && res.Evidence.TryGetValue("audit", out var auditJson)) ? auditJson : res.Message;
        var summary = res.Outcome.ToString();
        _fleet.SetRowMessage(serial, $"Self-Audit: {summary}");
        _apiTab.AppendLog($"Self-Audit [{serial}]: {summary}");
        IntegrityProvisioner.ShowAuditDialog(this, serial, summary, raw);
    }

    private async Task RebootDeviceAsync(string serial)
    {
        if (_services == null) return;
        try
        {
            await _services.Backend.RebootAsync(serial, null, CancellationToken.None);
        }
        catch
        {
            await _services.Backend.TransportFor(serial).RunAsync(serial, "reboot", CancellationToken.None);
        }
        _fleet.SetRowMessage(serial, "Đang khởi động lại...");
        _apiTab.AppendLog($"Reboot [{serial}]");
    }

    private async Task SetAdbModeAsync(string serial, string mode)
    {
        if (_services == null) return;
        try
        {
            var res = await _services.Backend.SetAdbModeAsync(serial, mode, CancellationToken.None);
            var usbMode = res.TryGetValue("usb_mode", out var um) ? um : mode;
            var adbOn = res.TryGetValue("adb_enabled", out var ae) && ae == "true";
            var msg = adbOn ? $"Đã bật ADB bảo trì ({usbMode})" : $"Đã bật Zero-ADB ({usbMode}, adbd stopped)";
            _fleet.SetRowMessage(serial, msg);
            _apiTab.AppendLog($"SET_ADB_MODE [{serial}] -> {msg}");
            await Task.Delay(1500);
            await _fleet.RefreshDevicesAsync();
        }
        catch (Exception ex)
        {
            _fleet.SetRowMessage(serial, $"Lỗi chuyển chế độ USB: {ex.Message}");
            _apiTab.AppendLog($"SET_ADB_MODE [{serial}] lỗi: {ex.Message}");
        }
    }

    private static TabPage MakeTabPage(string title, Control child)
    {
        var page = new TabPage(title) { BackColor = DarkLorTheme.BgApp, ForeColor = DarkLorTheme.TextPrimary, Padding = new Padding(0) };
        page.Controls.Add(child);
        return page;
    }

    private void RefreshLocalizedLabels()
    {
        if (_cboLang.SelectedIndex == 0)
        {
            _tabs.TabPages[0].Text = "Đổi danh tính";
            _tabs.TabPages[1].Text = "Sao lưu & Khôi phục";
            _tabs.TabPages[2].Text = "Cài đặt & API";
        }
        else
        {
            _tabs.TabPages[0].Text = "Change Info";
            _tabs.TabPages[1].Text = "Backup & Restore";
            _tabs.TabPages[2].Text = "Settings & API";
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _apiTab.StopApiAsync().GetAwaiter().GetResult(); } catch { }
        base.OnFormClosing(e);
    }
}
