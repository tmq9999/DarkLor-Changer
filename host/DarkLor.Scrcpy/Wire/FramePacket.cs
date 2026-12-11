using System.Buffers.Binary;

namespace DarkLor.Scrcpy.Wire;

public readonly struct FramePacket
{
    public long PtsMicros { get; }
    public bool IsConfig { get; }
    public bool IsKeyFrame { get; }
    public byte[] Payload { get; }

    public FramePacket(long ptsMicros, bool isConfig, bool isKeyFrame, byte[] payload)
    {
        PtsMicros = ptsMicros;
        IsConfig = isConfig;
        IsKeyFrame = isKeyFrame;
        Payload = payload;
    }

    public static (long pts, bool isConfig, bool isKey, int len) ParseHeader(ReadOnlySpan<byte> header12)
    {
        if (header12.Length < 12) throw new ArgumentException("Frame header must be 12 bytes", nameof(header12));
        ulong rawPts = BinaryPrimitives.ReadUInt64BigEndian(header12.Slice(0, 8));
        bool isConfig = (rawPts & (1UL << 63)) != 0;
        bool isKey = (rawPts & (1UL << 62)) != 0;
        long pts = (long)(rawPts & 0x3FFFFFFFFFFFFFFFUL);
        int len = BinaryPrimitives.ReadInt32BigEndian(header12.Slice(8, 4));
        return (pts, isConfig, isKey, len);
    }
}
