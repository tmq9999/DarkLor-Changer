using System.Drawing;
using System.Windows.Forms;
using DarkLor.Scrcpy;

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

    private readonly ScrcpyDeviceSession _session;
    private readonly ScrcpyVideoControl _video;
    private readonly Label _statusOverlay;
    private readonly CancellationTokenSource _decodeCts = new();
    private Task? _decodeTask;
    private int _firstFrameSeen;

    public RemoteScreenForm(ScrcpyDeviceSession session, string? titleLabel = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        var displayTitle = !string.IsNullOrWhiteSpace(titleLabel)
            ? $"{titleLabel} [{session.Serial}]"
            : $"{session.DeviceName} [{session.Serial}]";
        Text = displayTitle;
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

        _session.DeviceClipboardReceived = text =>
        {
            if (string.IsNullOrEmpty(text) || IsDisposed) return;
            try
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() => { try { Clipboard.SetText(text); } catch { } }));
            }
            catch { }
        };

        Shown += (_, _) => StartDecodeLoop();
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
            };
            DarkLorTheme.StyleButton(btn, DarkLorTheme.BgElevated, 0, 30);
            btn.Click += async (_, _) => await _video.SendKeyTapAsync(keyCode);
            return btn;
        }

        bar.Controls.Add(MakeNavButton("◁ Back", KeyBack), 0, 0);
        bar.Controls.Add(MakeNavButton("○ Home", KeyHome), 1, 0);
        bar.Controls.Add(MakeNavButton("▢ Đa nhiệm", KeyAppSwitch), 2, 0);
        bar.Controls.Add(MakeNavButton("⏻ Nguồn", KeyPower), 3, 0);
        return bar;
    }

    private void StartDecodeLoop()
    {
        if (_decodeTask != null) return;
        var ct = _decodeCts.Token;
        _decodeTask = Task.Run(async () =>
        {
            using var decoder = new H264Decoder();
            try
            {
                decoder.Open();
                await foreach (var packet in _session.StreamFramesAsync(ct))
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

                if (!ct.IsCancellationRequested && Volatile.Read(ref _firstFrameSeen) == 0)
                {
                    ShowOverlayMessage("Luồng Scrcpy đã đóng mà chưa nhận được khung hình.", isError: true);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Normal window shutdown
            }
            catch (Exception ex)
            {
                ShowOverlayMessage($"Lỗi giải mã Scrcpy: {ex.Message}", isError: true);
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

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Control && e.KeyCode == Keys.V)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    await _video.SendClipboardAsync(Clipboard.GetText(), paste: true);
                    e.Handled = true;
                }
            }
            catch { }
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { _decodeCts.Cancel(); } catch { }
        _video.DetachSession();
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
