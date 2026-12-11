using System.Runtime.InteropServices;
using FFmpeg.AutoGen.Abstractions;

namespace DarkLor.Scrcpy;

public unsafe sealed class H264Decoder : IDisposable
{
    public const int SWS_BILINEAR = 2;
    private AVCodecContext* _ctx;
    private AVPacket* _packet;
    private AVFrame* _swFrame;
    private AVFrame* _bgraFrame;
    private SwsContext* _sws;
    private byte[] _bgraBuf = Array.Empty<byte>();
    private bool _disposed;
    private readonly object _nativeLock = new();

    public string Backend { get; private set; } = "(uninitialized)";

    public void Open()
    {
        FFmpegInit.Initialize();
        AVCodec* codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_H264);
        if (codec == null)
            throw new InvalidOperationException("H.264 decoder not registered in libavcodec");

        _ctx = ffmpeg.avcodec_alloc_context3(codec);
        if (_ctx == null) throw new OutOfMemoryException("avcodec_alloc_context3");
        _ctx->thread_count = 4;
        _ctx->thread_type = 2;
        _ctx->flags |= ffmpeg.AV_CODEC_FLAG_LOW_DELAY;
        // scrcpy sends SPS/PPS in their own packet before the key frame.
        _ctx->flags2 |= ffmpeg.AV_CODEC_FLAG2_FAST | ffmpeg.AV_CODEC_FLAG2_CHUNKS;
        Backend = "sw:libavcodec";

        int rc = ffmpeg.avcodec_open2(_ctx, codec, null);
        if (rc < 0)
            throw new InvalidOperationException($"avcodec_open2 failed: {rc}");

        _packet = ffmpeg.av_packet_alloc();
        _swFrame = ffmpeg.av_frame_alloc();
        _bgraFrame = ffmpeg.av_frame_alloc();
        if (_packet == null || _swFrame == null || _bgraFrame == null)
            throw new OutOfMemoryException("av_packet/frame_alloc");
    }

    public void DecodeAndDrain(ReadOnlySpan<byte> nal, long ptsMicros, Action<DecodedFrame> onFrame)
    {
        lock (_nativeLock)
        {
            if (nal.IsEmpty || _disposed || _packet == null || _ctx == null)
                return;

            // FFmpeg bitstream readers require zero padding past the end of the data.
            ThrowOnNativeError(ffmpeg.av_new_packet(_packet, nal.Length), "av_new_packet");
            try
            {
                nal.CopyTo(new Span<byte>(_packet->data, nal.Length));
                _packet->pts = ptsMicros;
                _packet->dts = ptsMicros;
                ThrowOnNativeError(ffmpeg.avcodec_send_packet(_ctx, _packet), "avcodec_send_packet");
            }
            finally
            {
                ffmpeg.av_packet_unref(_packet);
            }

            while (!_disposed && _ctx != null && _swFrame != null)
            {
                int recvRc = ffmpeg.avcodec_receive_frame(_ctx, _swFrame);
                if (recvRc == ffmpeg.AVERROR(ffmpeg.EAGAIN) || recvRc == ffmpeg.AVERROR_EOF)
                    break;
                ThrowOnNativeError(recvRc, "avcodec_receive_frame");
                try
                {
                    long framePts = _swFrame->pts;
                    ConvertToBgraAndEmit(_swFrame, framePts == ffmpeg.AV_NOPTS_VALUE ? ptsMicros : framePts, onFrame);
                }
                finally
                {
                    ffmpeg.av_frame_unref(_swFrame);
                }
            }
        }
    }

    private static void ThrowOnNativeError(int code, string operation)
    {
        if (code >= 0) return;
        byte* text = stackalloc byte[ffmpeg.AV_ERROR_MAX_STRING_SIZE];
        string? detail = ffmpeg.av_strerror(code, text, (ulong)ffmpeg.AV_ERROR_MAX_STRING_SIZE) == 0
            ? Marshal.PtrToStringUTF8((nint)text) : null;
        throw new InvalidOperationException($"{operation} failed ({code}): {detail}");
    }

    private void ConvertToBgraAndEmit(AVFrame* src, long pts, Action<DecodedFrame> onFrame)
    {
        int w = src->width;
        int h = src->height;
        if (w <= 0 || h <= 0) return;

        AVPixelFormat fmt = (AVPixelFormat)src->format;
        _sws = ffmpeg.sws_getCachedContext(_sws, w, h, fmt, w, h, AVPixelFormat.AV_PIX_FMT_BGRA, SWS_BILINEAR, null, null, null);
        if (_sws == null)
            throw new InvalidOperationException($"Cannot convert FFmpeg pixel format {fmt} to BGRA.");

        if (_bgraFrame->width != w || _bgraFrame->height != h)
        {
            ffmpeg.av_frame_unref(_bgraFrame);
            _bgraFrame->format = (int)AVPixelFormat.AV_PIX_FMT_BGRA;
            _bgraFrame->width = w;
            _bgraFrame->height = h;
            ThrowOnNativeError(ffmpeg.av_frame_get_buffer(_bgraFrame, 32), "av_frame_get_buffer");
        }

        byte*[] srcData = new byte*[8];
        int[] srcLinesize = new int[8];
        byte*[] dstData = new byte*[8];
        int[] dstLinesize = new int[8];
        for (uint i = 0; i < 4; i++)
        {
            srcData[i] = src->data[i];
            srcLinesize[i] = src->linesize[i];
            dstData[i] = _bgraFrame->data[i];
            dstLinesize[i] = _bgraFrame->linesize[i];
        }

        int outputRows = ffmpeg.sws_scale(_sws, srcData, srcLinesize, 0, h, dstData, dstLinesize);
        ThrowOnNativeError(outputRows, "sws_scale");
        if (outputRows != h)
            throw new InvalidOperationException($"sws_scale produced {outputRows} of {h} rows.");

        int stride = _bgraFrame->linesize[0];
        int totalBytes = stride * h;
        if (_bgraBuf.Length < totalBytes)
            _bgraBuf = new byte[totalBytes];

        if (_bgraFrame->data[0] != null && totalBytes > 0)
        {
            Marshal.Copy((nint)_bgraFrame->data[0], _bgraBuf, 0, totalBytes);
            onFrame?.Invoke(new DecodedFrame(w, h, stride, _bgraBuf, pts));
        }
    }

    public void Dispose()
    {
        lock (_nativeLock)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                if (_sws != null) { ffmpeg.sws_freeContext(_sws); _sws = null; }
                if (_bgraFrame != null) { fixed (AVFrame** f = &_bgraFrame) ffmpeg.av_frame_free(f); }
                if (_swFrame != null) { fixed (AVFrame** f = &_swFrame) ffmpeg.av_frame_free(f); }
                if (_packet != null) { fixed (AVPacket** p = &_packet) ffmpeg.av_packet_free(p); }
                if (_ctx != null) { fixed (AVCodecContext** c = &_ctx) ffmpeg.avcodec_free_context(c); }
            }
            catch { }
        }
    }

    public readonly struct DecodedFrame
    {
        public readonly int Width;
        public readonly int Height;
        public readonly int Stride;
        public readonly byte[] Bgra;
        public readonly long PtsMicros;

        public DecodedFrame(int w, int h, int s, byte[] data, long pts)
        {
            Width = w;
            Height = h;
            Stride = s;
            Bgra = data;
            PtsMicros = pts;
        }
    }
}
