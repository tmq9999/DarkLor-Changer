using System.Drawing;
using System.Windows.Forms;
using DarkLor.Scrcpy;
using DarkLor.UI.Localization;

namespace DarkLor.UI.Dialogs;

/// <summary>
/// Embedded Scrcpy remote viewer window with real-time FFmpeg H.264 decoding,
/// touch/scroll/key control, clipboard sync, status overlay, and Android navigation bar.
/// </summary>
public class RemoteScreenForm : Form
{
    private const int KeyBack = 4;
    private const int KeyHome = 3;
    private const int KeyAppSwitch = 187;
    private const int KeyPower = 26;

    private ScrcpyDeviceSession _session;
    private readonly Func<CancellationToken, Task<ScrcpyDeviceSession>>? _sessionFactory;
    private readonly ScrcpyVideoControl _video;
    private readonly Label _statusOverlay;
    private readonly CancellationTokenSource _decodeCts = new();
    private Task? _decodeTask;
    private int _firstFrameSeen;

    public RemoteScreenForm(
        ScrcpyDeviceSession session,
        string? titleLabel = null,
        Func<CancellationToken, Task<ScrcpyDeviceSession>>? sessionFactory = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _sessionFactory = sessionFactory;
        var displayTitle = !string.IsNullOrWhiteSpace(titleLabel)
            ? $"{titleLabel} [{session.Serial}]"
            : $"{session.DeviceName} [{session.Serial}]";
        Text = displayTitle;
        Icon = DarkLorTheme.AppIcon;
        Width = 420;
        Height = 880;
        MinimumSize = new Size(320, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = DarkLorTheme.BgWindow;
        ForeColor = DarkLorTheme.TextPrimary;
        Font = DarkLorTheme.UiFont;
        KeyPreview = true;

        var videoHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Black,
        };

        _video = new ScrcpyVideoControl { Dock = DockStyle.Fill };
        _video.AttachSession(session);

        _statusOverlay = new Label
        {
            Text = "Đang khởi tạo luồng hình ảnh H.264...",
            Dock = DockStyle.Top,
            Height = 32,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Color.FromArgb(30, 41, 59),
            ForeColor = Color.White,
            Font = DarkLorTheme.SmallFont,
        };

        videoHost.Controls.Add(_video);
        videoHost.Controls.Add(_statusOverlay);

        var navBar = BuildNavigationBar();

        Controls.Add(videoHost);
        Controls.Add(navBar);

        AttachClipboardHandler(_session);
        Shown += (_, _) =>
        {
            _video.Focus();
            StartDecodeLoop();
        };
    }

    private void AttachClipboardHandler(ScrcpyDeviceSession session)
    {
        session.DeviceClipboardReceived = text =>
        {
            if (string.IsNullOrEmpty(text) || IsDisposed) return;
            try
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() => { try { Clipboard.SetText(text); } catch { } }));
            }
            catch { }
        };
    }

    public ScrcpyVideoControl Video => _video;

    private Panel BuildNavigationBar()
    {
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 40,
            ColumnCount = 4,
            RowCount = 1,
            BackColor = DarkLorTheme.BgSurface,
            Padding = new Padding(4, 4, 4, 4),
        };
        for (int i = 0; i < 4; i++)
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        Button MakeNavButton(string label, int keyCode)
        {
            var btn = new Button
            {
                Text = label,
                Dock = DockStyle.Fill,
                Margin = new Padding(2, 0, 2, 0),
                TabStop = false,
            };
            DarkLorTheme.StyleButton(btn, DarkLorTheme.BgElevated, 0, 30);
            btn.Click += async (_, _) =>
            {
                await _video.SendKeyTapAsync(keyCode);
                _video.Focus();
            };
            return btn;
        }

        var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
        bar.Controls.Add(MakeNavButton("◁ Back", KeyBack), 0, 0);
        bar.Controls.Add(MakeNavButton("○ Home", KeyHome), 1, 0);
        bar.Controls.Add(MakeNavButton(isVi ? "▢ Đa nhiệm" : "▢ Recents", KeyAppSwitch), 2, 0);
        bar.Controls.Add(MakeNavButton(isVi ? "⏻ Nguồn" : "⏻ Power", KeyPower), 3, 0);
        return bar;
    }

    private void StartDecodeLoop()
    {
        if (_decodeTask != null) return;
        var ct = _decodeCts.Token;
        _decodeTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var current = _session;
                try
                {
                    using var decoder = new H264Decoder();
                    decoder.Open();
                    await foreach (var packet in current.StreamFramesAsync(ct))
                    {
                        if (ct.IsCancellationRequested) break;
                        decoder.DecodeAndDrain(packet.Payload, packet.PtsMicros, frame =>
                        {
                            _video.PushFrame(frame);
                            if (Interlocked.Exchange(ref _firstFrameSeen, 1) == 0 && !IsDisposed && IsHandleCreated)
                            {
                                try
                                {
                                    BeginInvoke(new Action(() =>
                                    {
                                        if (!IsDisposed) _statusOverlay.Visible = false;
                                    }));
                                }
                                catch { }
                            }
                        });
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Stream dropped (reboot/change/USB reset) — fall through to auto-reconnect below.
                }

                if (ct.IsCancellationRequested) break;

                if (_sessionFactory == null)
                {
                    var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
                    ShowOverlayMessage(
                        isVi ? "Luồng Scrcpy đã đóng." : "Scrcpy stream closed.",
                        isError: true);
                    break;
                }

                // Auto-reconnect loop: keep window alive while device reboots and reconnect automatically!
                _video.DetachSession();
                try { await current.DisposeAsync(); } catch { }
                Interlocked.Exchange(ref _firstFrameSeen, 0);

                var waitStart = DateTimeOffset.UtcNow;
                ScrcpyDeviceSession? reconnected = null;
                while (!ct.IsCancellationRequested && reconnected == null)
                {
                    var sec = Math.Max(1, (int)(DateTimeOffset.UtcNow - waitStart).TotalSeconds);
                    var isVi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
                    ShowOverlayMessage(
                        isVi
                            ? $"Thiết bị đang khởi động lại — chờ kết nối lại ({sec}s)..."
                            : $"Device rebooting — waiting to reconnect ({sec}s)...",
                        isError: false);
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(2), ct);
                        var next = await _sessionFactory(ct);
                        reconnected = next;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    catch
                    {
                        // Still booting — keep waiting cleanly until device comes back online.
                    }
                }

                if (reconnected == null || ct.IsCancellationRequested) break;

                _session = reconnected;
                AttachClipboardHandler(reconnected);
                _video.AttachSession(reconnected);
                var vi = Strings.CurrentCulture.StartsWith("vi", StringComparison.OrdinalIgnoreCase);
                ShowOverlayMessage(
                    vi ? "Thiết bị đã lên nguồn — đang khôi phục màn hình..." : "Device back online — restoring display...",
                    isError: false);
            }
        }, ct);
    }

    private void ShowOverlayMessage(string message, bool isError)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                _statusOverlay.Text = message;
                _statusOverlay.BackColor = isError ? DarkLorTheme.AccentRed : Color.FromArgb(30, 41, 59);
                _statusOverlay.ForeColor = Color.White;
                _statusOverlay.Visible = true;
            }));
        }
        catch { }
    }

    private const int MetaCtrlOn = 0x1000;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var keyCode = keyData & Keys.KeyCode;
        var ctrl = (keyData & Keys.Control) == Keys.Control;

        if (ctrl)
        {
            switch (keyCode)
            {
                case Keys.V:
                    _ = PasteClipboardAsync();
                    return true;
                case Keys.C:
                    _ = _video.SendKeyTapWithMetaAsync(31, MetaCtrlOn); // KEYCODE_C
                    return true;
                case Keys.X:
                    _ = _video.SendKeyTapWithMetaAsync(52, MetaCtrlOn); // KEYCODE_X
                    return true;
                case Keys.A:
                    _ = _video.SendKeyTapWithMetaAsync(29, MetaCtrlOn); // KEYCODE_A
                    return true;
                case Keys.Z:
                    _ = _video.SendKeyTapWithMetaAsync(54, MetaCtrlOn); // KEYCODE_Z
                    return true;
            }
        }

        int? androidKey = keyCode switch
        {
            Keys.Enter => 66,      // KEYCODE_ENTER
            Keys.Back => 67,       // KEYCODE_DEL
            Keys.Delete => 112,    // KEYCODE_FORWARD_DEL
            Keys.Escape => 4,      // KEYCODE_BACK
            Keys.Tab => 61,        // KEYCODE_TAB
            Keys.Up => 19,         // KEYCODE_DPAD_UP
            Keys.Down => 20,       // KEYCODE_DPAD_DOWN
            Keys.Left => 21,       // KEYCODE_DPAD_LEFT
            Keys.Right => 22,      // KEYCODE_DPAD_RIGHT
            Keys.Home => 122,      // KEYCODE_MOVE_HOME
            Keys.End => 123,       // KEYCODE_MOVE_END
            Keys.PageUp => 92,     // KEYCODE_PAGE_UP
            Keys.PageDown => 93,   // KEYCODE_PAGE_DOWN
            _ => null,
        };

        if (androidKey.HasValue)
        {
            _ = _video.SendKeyTapAsync(androidKey.Value);
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override async void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (char.IsControl(e.KeyChar)) return;
        try
        {
            await _video.SendTextAsync(e.KeyChar.ToString());
            e.Handled = true;
        }
        catch { }
    }

    private async Task PasteClipboardAsync()
    {
        try
        {
            if (Clipboard.ContainsText())
                await _video.SendClipboardAsync(Clipboard.GetText(), paste: true);
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _decodeCts.Cancel(); } catch { }
        _video.DetachSession();
        try { _ = _session.DisposeAsync(); } catch { }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _decodeCts.Cancel(); } catch { }
            try { _decodeCts.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
