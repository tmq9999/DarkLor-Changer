using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;

namespace DarkLor.Scrcpy.Wire;

public sealed class VideoStreamReader : IDisposable
{
    private readonly NetworkStream _stream;
    private readonly bool _isFirstSocket;
    private readonly bool _expectDummyByte;

    public string DeviceName { get; private set; } = "Android";
    public uint CodecId { get; private set; }
    public int Width { get; private set; } = 1080;
    public int Height { get; private set; } = 2400;

    public VideoStreamReader(NetworkStream stream, bool isFirstSocket, bool expectDummyByte)
    {
        _stream = stream;
        _isFirstSocket = isFirstSocket;
        _expectDummyByte = expectDummyByte;
    }

    public async Task ReadStreamHeaderAsync(CancellationToken ct)
    {
        if (_isFirstSocket)
        {
            if (_expectDummyByte)
            {
                byte[] dummy = new byte[1];
                await _stream.ReadExactlyAsync(dummy, ct);
            }
            byte[] nameBuf = new byte[64];
            await _stream.ReadExactlyAsync(nameBuf, ct);
            int nullIdx = Array.IndexOf(nameBuf, (byte)0);
            DeviceName = Encoding.UTF8.GetString(nameBuf, 0, nullIdx >= 0 ? nullIdx : 64);
        }
        byte[] hdr = new byte[12];
        await _stream.ReadExactlyAsync(hdr, ct);
        CodecId = BinaryPrimitives.ReadUInt32BigEndian(hdr.AsSpan(0, 4));
        Width = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(4, 4));
        Height = BinaryPrimitives.ReadInt32BigEndian(hdr.AsSpan(8, 4));
    }

    public async IAsyncEnumerable<FramePacket> ReadFramesAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        byte[] hdrBuf = new byte[12];
        while (!ct.IsCancellationRequested)
        {
            await _stream.ReadExactlyAsync(hdrBuf, ct);
            var (pts, isConfig, isKey, len) = FramePacket.ParseHeader(hdrBuf);
            if (len <= 0 || len > 32 * 1024 * 1024) yield break;
            byte[] payload = new byte[len];
            await _stream.ReadExactlyAsync(payload, ct);
            yield return new FramePacket(pts, isConfig, isKey, payload);
        }
    }

    public void Dispose()
    {
        try { _stream?.Dispose(); } catch { }
    }
}
