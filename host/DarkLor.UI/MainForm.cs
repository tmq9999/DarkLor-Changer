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

    private readonly Label _mode = new();
    private readonly Button _btnQuickApi = new();
    private readonly ComboBox _cboLang = new();

    private readonly DeviceFleetPanel _fleet;
    private readonly Panel _pages = new() { Dock = DockStyle.Fill };
    private readonly NavigationButton[] _navigation = [new("\uE8EA"), new("\uE896"), new("\uE713")];
    private int _activePage;
    private readonly ToolTip _hints = new();
    private readonly DevicesChangeTab _devicesTab;
    private readonly BackupRestoreTab _backupTab;
    private readonly ApiSettingsTab _apiTab;
    private readonly Dictionary<string, Dialogs.RemoteScreenForm> _openViewers = new(StringComparer.OrdinalIgnoreCase);

    public int TabCount => _navigation.Length;

    public MainForm(HostServices? services = null, string? configPath = null)
    {
        Text = "DarkLor Changer  ·  Galaxy S9+";
        Icon = DarkLorTheme.AppIcon;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(1000, DevicesChangeTab.WorkspaceHeight + 260);
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1140, area.Width), MinimumSize.Height);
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

        _fleet = new DeviceFleetPanel(_services, _prefs);
        _devicesTab = new DevicesChangeTab(_services, _fleet, _prefs);
        _backupTab = new BackupRestoreTab(_services, enableVerifiedBackupRestore: true);
        _apiTab = new ApiSettingsTab(_services, _prefs);
        _pages.Controls.AddRange([_devicesTab, _backupTab, _apiTab]);
        var header = BuildHeader();
        var split = new SplitContainer
        {
            Name = "workspace",
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            FixedPanel = FixedPanel.Panel1,
            SplitterWidth = 8,
            BackColor = DarkLorTheme.BgApp,
            TabStop = false,
        };
        split.Panel1.BackColor = DarkLorTheme.BgSurface;
        split.Panel2.BackColor = DarkLorTheme.BgApp;
        split.Panel1.Padding = new Padding(1);
        split.Panel1.Paint += (_, e) =>
        {
            using var pen = new Pen(DarkLorTheme.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, split.Panel1.Width - 1, split.Panel1.Height - 1);
        };
        split.Panel1.Controls.Add(_fleet);
        split.Panel2.Controls.Add(_pages);
        var canvas = new Panel
        {
            Dock = DockStyle.Fill, Padding = new Padding(10, 8, 10, 10),
            BackColor = DarkLorTheme.BgApp,
        };
        canvas.Controls.Add(split);
        Controls.Add(canvas);
        Controls.Add(header);
        WireEvents();
        _backupTab.SetTargetDevice(_fleet.SingleTarget);
        RefreshLocalizedLabels();
        // Follow available height until the operator adjusts the splitter.
        bool manuallySized = false, adjusting = false;
        int preferredHeight = 0;
        void FitWorkspace()
        {
            if (adjusting || !IsHandleCreated || WindowState == FormWindowState.Minimized) return;
            adjusting = true;
            try
            {
                int Unit(int value) => split.LogicalToDeviceUnits(value);
                header.Height = Unit(48);
                canvas.Padding = new Padding(Unit(10), Unit(8), Unit(10), Unit(10));
                split.SplitterWidth = Unit(8);
                int available = split.ClientSize.Height - split.SplitterWidth;
                int minFleet = Unit(128);
                if (available < minFleet + Unit(240)) return;
                split.Panel1MinSize = minFleet;
                split.Panel2MinSize = Math.Min(Unit(DevicesChangeTab.WorkspaceHeight), available - minFleet);
                // Additional height belongs to the device list, not to gaps between controls.
                int target = manuallySized ? preferredHeight : available - Unit(DevicesChangeTab.WorkspaceHeight);
                int maxFleet = available - split.Panel2MinSize;
                split.SplitterDistance = Math.Clamp(target, minFleet, maxFleet);
            }
            finally { adjusting = false; }
        }
        split.SplitterMoving += (_, _) => { if (!adjusting) manuallySized = true; };
        split.SplitterMoved += (_, _) =>
        {
            if (!adjusting && manuallySized && split.Capture) preferredHeight = split.SplitterDistance;
        };
        split.MouseUp += (_, _) => { if (manuallySized) preferredHeight = split.SplitterDistance; };
        Load += (_, _) => FitWorkspace();
        ClientSizeChanged += (_, _) => FitWorkspace();
        Disposed += (_, _) => _hints.Dispose();

        Shown += async (_, _) =>
        {
            if (_services != null)
            {
                var initialBounds = Bounds;
                await _fleet.RefreshDevicesAsync();
                if (IsDisposed) return;
                // Fit additional rows on first launch without undoing a user's resize or move.
                if (WindowState == FormWindowState.Normal && Bounds == initialBounds &&
                    Height == MinimumSize.Height && !manuallySized)
                {
                    var work = Screen.FromControl(this).WorkingArea;
                    var extra = Math.Max(0, _fleet.DeviceRows.Count - 2) * _fleet.DeviceRowHeight;
                    int grow = Math.Min(extra, Math.Max(0, work.Height - Height));
                    if (grow > 0)
                        SetBounds(Left, Math.Max(work.Top, Top - grow / 2), Width, Height + grow);
                }
                _devicesTab.PreviewRandomProfile();
            }
        };
    }

    private Panel BuildHeader()
    {
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = 48, ColumnCount = 7, RowCount = 1,
            BackColor = DarkLorTheme.BgHeader, Padding = new Padding(12, 0, 12, 1),
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 224));
        foreach (var width in new[] { 128, 141, 134 })
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(DarkLorTheme.Border);
            e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
        };
        var brand = new Label
        {
            Text = "DarkLor Changer", Font = DarkLorTheme.TitleFont, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(42, 0, 0, 0),
            Margin = Padding.Empty, ForeColor = DarkLorTheme.TextPrimary,
        };
        brand.Paint += (_, e) =>
        {
            var g = e.Graphics;
            var s = brand.DeviceDpi / 96f;
            g.TranslateTransform(0, (brand.Height - 34 * s) / 2f);
            g.ScaleTransform(s, s);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            if (DarkLorTheme.AppLogo is { } logo)
            {
                g.DrawImage(logo, new RectangleF(0, 0, 34, 34));
            }
            else
            {
                using var tile = new SolidBrush(DarkLorTheme.AccentBlue);
                using var icon = new Pen(Color.White, 1.75f);
                g.FillRoundedRectangle(tile, new RectangleF(0, 1, 32, 32), new SizeF(8, 8));
                g.DrawRoundedRectangle(icon, new RectangleF(9.5f, 6.5f, 13, 21), new SizeF(2.6f, 2.6f));
                g.DrawLine(icon, 14, 24.5f, 18, 24.5f);
            }
        };
        header.Controls.Add(brand, 0, 0);
        for (int i = 0; i < _navigation.Length; i++)
        {
            int page = i;
            var button = _navigation[i];
            button.Name = "nav" + i;
            button.Click += (_, _) => SelectPage(page);
            header.Controls.Add(button, i + 1, 0);
        }

        _mode.ForeColor = DarkLorTheme.TextMuted;
        _mode.Font = DarkLorTheme.SmallFont;
        _mode.Dock = DockStyle.Fill;
        _mode.AutoEllipsis = true;
        _mode.TextAlign = ContentAlignment.MiddleRight;
        _mode.Margin = new Padding(4, 0, 14, 0);
        header.Controls.Add(_mode, 4, 0);

        DarkLorTheme.StyleButton(_btnQuickApi, DarkLorTheme.BgSurface, 104, 31);
        _btnQuickApi.Anchor = AnchorStyles.Right;
        _btnQuickApi.Margin = Padding.Empty;
        _btnQuickApi.Enabled = _services != null;
        _btnQuickApi.Click += async (_, _) =>
        {
            if (_services == null) return;
            if (_services.ApiRunning) await _apiTab.StopApiAsync();
            else await _apiTab.StartApiAsync();
        };
        header.Controls.Add(_btnQuickApi, 5, 0);
        _cboLang.DropDownStyle = ComboBoxStyle.DropDownList;
        _cboLang.Width = 62;
        _cboLang.Anchor = AnchorStyles.Right;
        _cboLang.Margin = Padding.Empty;
        DarkLorTheme.StyleCombo(_cboLang);
        _cboLang.Items.AddRange(["VI", "EN"]);
        _cboLang.SelectedIndex = Strings.CurrentCulture.StartsWith("vi") ? 0 : 1;
        _cboLang.SelectedIndexChanged += (_, _) =>
        {
            Strings.CurrentCulture = _cboLang.SelectedIndex == 0 ? "vi-VN" : "en-US";
            RefreshLocalizedLabels();
        };
        header.Controls.Add(_cboLang, 6, 0);
        return header;
    }

    private void WireEvents()
    {
        _fleet.TargetsChanged += () => _backupTab.SetTargetDevice(_fleet.SingleTarget);
        _apiTab.CatalogSynced += profiles => _devicesTab.ReplaceCatalog(profiles);
        _fleet.SingleChangeRequested += s => _devicesTab.RequestChangeAsync(s);
        _fleet.SingleRandomChangeRequested += s => _devicesTab.RequestChangeAsync(s, randomFresh: true);
        _fleet.SingleDeepWipeChangeRequested += s => _devicesTab.RequestChangeAsync(s, wipeOverride: "factory_reset");
        _fleet.SingleSimRequested += async s => await _devicesTab.ChangeSimForSerialAsync(s);
        _fleet.SingleLocationRequested += async s => await _devicesTab.ChangeLocationForSerialAsync(s);
        _fleet.SingleBatteryRequested += async s => await _devicesTab.ApplyBatteryForSerialAsync(s);
        _fleet.RowSetProxyRequested += async (s, proxy) => await _devicesTab.SetProxyForSerialAsync(s, proxy);
        _fleet.RowClearProxyRequested += async s => await _devicesTab.ClearProxyForSerialAsync(s);
        _fleet.RowCheckIpRequested += async (s, proxy) => await _devicesTab.ProbeProxyGeoAsync(s, proxy, applyGeoToDevice: false);
        _fleet.ScrcpyRequested += LaunchScrcpy;
        _fleet.PackageManagerRequested += serial => _devicesTab.OpenPackageManager(serial);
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
            _runningPort = running ? port : null;
            RefreshApiButton();
        };
    }

    private int? _runningPort;

    private void RefreshApiButton()
    {
        var vi = _cboLang.SelectedIndex == 0;
        _btnQuickApi.Text = _runningPort is int port ? $"API · {port}" : vi ? "API · Tắt" : "API · Off";
        _btnQuickApi.BackColor = _runningPort.HasValue ? DarkLorTheme.GridSelection : DarkLorTheme.BgSurface;
        var hint = _runningPort.HasValue ? (vi ? "Dừng API" : "Stop API") : (vi ? "Khởi động API" : "Start API");
        _btnQuickApi.AccessibleName = hint;
        _hints.SetToolTip(_btnQuickApi, hint);
    }

    private async void LaunchScrcpy(string serial)
    {
        if (_openViewers.TryGetValue(serial, out var existing) && !existing.IsDisposed)
        {
            if (existing.WindowState == FormWindowState.Minimized)
                existing.WindowState = FormWindowState.Normal;
            existing.BringToFront();
            existing.Activate();
            return;
        }

        // Zero-ADB Direct TCP Scrcpy when device is on USB-Direct or LAN.
        var ep = _services?.Backend.GetEndpoint(serial);
        if (_services != null && ep is { IsDirectTcp: true })
        {
            try
            {
                _fleet.SetRowMessage(serial, $"Đang kết nối Scrcpy ({ep.TransportLabel})...");
                var jarPath = DarkLorTheme.ResolveAssetPath("scrcpy-server.jar");
                async Task<DarkLor.Scrcpy.ScrcpyDeviceSession> ConnectScrcpySessionAsync(CancellationToken token)
                {
                    // Re-discover USB-Direct / LAN endpoints on reconnect so IP changes after reboot are picked up seamlessly.
                    try { await _services.DeviceManager.ScanDevicesAsync(token); } catch { }
                    var s = new DarkLor.Scrcpy.ScrcpyDeviceSession(
                        ct => _services.Backend.ConnectAsync(serial, ct),
                        serial,
                        new DarkLor.Scrcpy.ScrcpyServerOptions
                        {
                            TunnelForward = true,
                            MaxSize = 960,
                            MaxFps = 60,
                            VideoBitRate = 6_000_000,
                        },
                        jarPath);
                    using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    attemptCts.CancelAfter(TimeSpan.FromSeconds(15));
                    await s.ConnectAsync(attemptCts.Token);
                    return s;
                }

                var session = await ConnectScrcpySessionAsync(CancellationToken.None);
                var form = new DarkLor.UI.Dialogs.RemoteScreenForm(session, sessionFactory: ConnectScrcpySessionAsync);
                _openViewers[serial] = form;
                form.FormClosed += (_, _) =>
                {
                    _openViewers.Remove(serial);
                    if (!IsDisposed) _fleet.SetRowMessage(serial, $"Scrcpy ({ep.TransportLabel}) đã đóng");
                };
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
        bool vi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        if (MessageBox.Show(this, vi ? $"Khởi động lại thiết bị {serial}?" : $"Restart device {serial}?",
                vi ? "Xác nhận khởi động lại" : "Confirm restart", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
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

    private void SelectPage(int page)
    {
        _activePage = page;
        Control[] pages = [_devicesTab, _backupTab, _apiTab];
        _pages.SuspendLayout();
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].Visible = i == page;
            _navigation[i].MarkSelected(i == page);
        }
        _pages.ResumeLayout(true);
        if (page == 0) _devicesTab.ClearUnfocusedSelections();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData is (Keys.Control | Keys.Tab) or (Keys.Control | Keys.Shift | Keys.Tab))
        {
            var next = (_activePage + (keyData.HasFlag(Keys.Shift) ? TabCount - 1 : 1)) % TabCount;
            SelectPage(next);
            _navigation[next].Focus();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RefreshLocalizedLabels()
    {
        var vi = _cboLang.SelectedIndex == 0;
        _navigation[0].Text = vi ? "Đổi thông tin" : "Change info";
        _navigation[1].Text = vi ? "Sao lưu" : "Backups";
        _navigation[2].Text = vi ? "Cài đặt" : "Settings";
        _hints.SetToolTip(_navigation[1], vi ? "Sao lưu và khôi phục" : "Backup and restore");
        _hints.SetToolTip(_navigation[2], vi ? "Cài đặt, API và nhật ký" : "Settings, API and activity");
        _cboLang.AccessibleName = vi ? "Ngôn ngữ" : "Language";
        _mode.Text = _services == null ? (vi ? "Chỉ xem" : "View only") : "Galaxy S9+";
        _hints.SetToolTip(_mode, _services == null ? (vi ? "Chưa có cấu hình kết nối" : "Connection settings unavailable") : "SM-G965N");
        RefreshApiButton();
        SelectPage(_activePage);
        _fleet.ApplyLocalization();
        _devicesTab.ApplyLocalization();
        _backupTab.ApplyLocalization();
        _apiTab.ApplyLocalization();
    }

    private bool _stoppingApi;
    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel || _services?.ApiRunning != true) return;
        // Server disposal may resume on the UI thread. Keep its message pump running.
        e.Cancel = true;
        if (_stoppingApi) return;
        _stoppingApi = true;
        Enabled = false;
        try
        {
            await _apiTab.StopApiAsync();
            if (!IsDisposed) BeginInvoke(Close);
        }
        catch (Exception ex)
        {
            _stoppingApi = false;
            Enabled = true;
            _fleet.SetStatus(ex.Message, DarkLorTheme.Danger);
        }
    }
}
