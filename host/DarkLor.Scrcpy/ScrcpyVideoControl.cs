using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DarkLor.Scrcpy.Protocol;

namespace DarkLor.Scrcpy;

public class ScrcpyVideoControl : PictureBox
{
    private ScrcpyDeviceSession? _session;
    private int _devW = 1080;
    private int _devH = 2400;
    private bool _mouseDown;
    private long _frameCount;
    private Bitmap? _pendingFrame;
    private int _renderQueued;

    public int DeviceWidth => _devW;
    public int DeviceHeight => _devH;
    public long FrameCount => _frameCount;

    public ScrcpyVideoControl()
    {
        SizeMode = PictureBoxSizeMode.Zoom;
        BackColor = Color.Black;
    }

    public void AttachSession(ScrcpyDeviceSession session)
    {
        _session = session;
        _devW = Math.Max(1, session.Width);
        _devH = Math.Max(1, session.Height);
    }

    public void DetachSession() => _session = null;

    public void PushFrame(H264Decoder.DecodedFrame f)
    {
        if (f.Width > 0 && f.Height > 0)
        {
            _devW = f.Width;
            _devH = f.Height;
        }
        var bmp = BuildBitmap(f);
        if (bmp == null) return;
        Interlocked.Increment(ref _frameCount);
        var prev = Interlocked.Exchange(ref _pendingFrame, bmp);
        prev?.Dispose();

        if (IsHandleCreated && Interlocked.CompareExchange(ref _renderQueued, 1, 0) == 0)
        {
            try
            {
                BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _renderQueued, 0);
                    var next = Interlocked.Exchange(ref _pendingFrame, null);
                    if (next != null)
                    {
                        var old = Image;
                        Image = next;
                        old?.Dispose();
                    }
                }));
            }
            catch
            {
                Interlocked.Exchange(ref _renderQueued, 0);
            }
        }
    }

    public static Bitmap? BuildBitmap(H264Decoder.DecodedFrame f)
    {
        if (f.Bgra == null || f.Width <= 0 || f.Height <= 0) return null;
        var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        int rowBytes = f.Width * 4;
        int srcStride = f.Stride > 0 ? f.Stride : rowBytes;
        for (int y = 0; y < f.Height; y++)
        {
            int srcOffset = y * srcStride;
            if (srcOffset + rowBytes > f.Bgra.Length) break;
            Marshal.Copy(f.Bgra, srcOffset, data.Scan0 + y * data.Stride, rowBytes);
        }
        bmp.UnlockBits(data);
        return bmp;
    }

    public (int, int)? ClientToDevice(int mx, int my)
    {
        int cw = ClientSize.Width;
        int ch = ClientSize.Height;
        if (cw <= 0 || ch <= 0 || _devW <= 0 || _devH <= 0) return null;

        double scale = Math.Min((double)cw / _devW, (double)ch / _devH);
        double offX = (cw - _devW * scale) * 0.5;
        double offY = (ch - _devH * scale) * 0.5;
        double dx = (mx - offX) / scale;
        double dy = (my - offY) / scale;
        if (dx < 0 || dy < 0 || dx >= _devW || dy >= _devH) return null;
        return ((int)dx, (int)dy);
    }

    protected override async void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left || _session == null) return;
        var pt = ClientToDevice(e.X, e.Y);
        if (pt == null) return;
        _mouseDown = true;
        var msg = ControlMessageSerializer.InjectTouchEvent(0, -1L, pt.Value.Item1, pt.Value.Item2, _devW, _devH, 1f, 1, 1);
        await _session.SendControlAsync(msg, CancellationToken.None);
    }

    protected override async void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_mouseDown || _session == null) return;
        var pt = ClientToDevice(e.X, e.Y);
        if (pt == null) return;
        var msg = ControlMessageSerializer.InjectTouchEvent(2, -1L, pt.Value.Item1, pt.Value.Item2, _devW, _devH, 1f, 0, 1);
        await _session.SendControlAsync(msg, CancellationToken.None);
    }

    protected override async void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_mouseDown || _session == null) return;
        _mouseDown = false;
        var pt = ClientToDevice(e.X, e.Y) ?? (_devW / 2, _devH / 2);
        var msg = ControlMessageSerializer.InjectTouchEvent(1, -1L, pt.Item1, pt.Item2, _devW, _devH, 0f, 1, 0);
        await _session.SendControlAsync(msg, CancellationToken.None);
    }

    protected override async void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_session == null) return;
        var pt = ClientToDevice(e.X, e.Y);
        if (pt == null) return;
        float vScroll = Math.Clamp(e.Delta / 120f * 0.25f, -1f, 1f);
        var msg = ControlMessageSerializer.InjectScrollEvent(pt.Value.Item1, pt.Value.Item2, _devW, _devH, 0f, vScroll, 0);
        await _session.SendControlAsync(msg, CancellationToken.None);
    }

    public async Task CancelInFlightTouchAsync()
    {
        if (!_mouseDown || _session == null) return;
        _mouseDown = false;
        var msg = ControlMessageSerializer.InjectTouchEvent(1, -1L, 0, 0, _devW, _devH, 0f, 1, 0);
        await _session.SendControlAsync(msg, CancellationToken.None);
    }

    protected override async void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        await CancelInFlightTouchAsync();
    }

    protected override async void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        await CancelInFlightTouchAsync();
    }

    public Task SendKeyTapAsync(int androidKeyCode) => SendKeyTapWithMetaAsync(androidKeyCode, 0);

    public Task SendKeyTapWithMetaAsync(int androidKeyCode, int metaState) =>
        SendKeyTapAsync(_session, androidKeyCode, metaState);

    private static async Task SendKeyTapAsync(ScrcpyDeviceSession? session, int androidKeyCode, int metaState)
    {
        if (session == null) return;
        await session.SendControlAsync(ControlMessageSerializer.InjectKeycode(0, androidKeyCode, 0, metaState), CancellationToken.None);
        await session.SendControlAsync(ControlMessageSerializer.InjectKeycode(1, androidKeyCode, 0, metaState), CancellationToken.None);
    }

    public Task SendTextAsync(string text)
    {
        if (_session != null && !string.IsNullOrEmpty(text))
            return _session.SendControlAsync(ControlMessageSerializer.InjectText(text), CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task SendClipboardAsync(string text, bool paste)
    {
        if (_session != null)
            return _session.SendControlAsync(ControlMessageSerializer.SetClipboard(text, 1, paste), CancellationToken.None);
        return Task.CompletedTask;
    }
}
