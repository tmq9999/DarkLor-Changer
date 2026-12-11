using System.Buffers.Binary;
using System.Text;

namespace DarkLor.Scrcpy.Protocol;

// scrcpy v2+ control message wire format (matching scrcpy-server 3.1).
public static class ControlMessageSerializer
{
    public static byte[] InjectKeycode(int action, int androidKeyCode, int repeat = 0, int metaState = 0)
    {
        byte[] buf = new byte[14];
        buf[0] = 0;
        buf[1] = (byte)action;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(2, 4), androidKeyCode);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(6, 4), repeat);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(10, 4), metaState);
        return buf;
    }

    public static byte[] InjectText(string text)
    {
        byte[] utf = Encoding.UTF8.GetBytes(text ?? string.Empty);
        byte[] buf = new byte[5 + utf.Length];
        buf[0] = 1;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(1, 4), utf.Length);
        Buffer.BlockCopy(utf, 0, buf, 5, utf.Length);
        return buf;
    }

    public static byte[] InjectTouchEvent(int action, long pointerId, int x, int y, int screenWidth, int screenHeight, float pressure, int actionButton, int buttons)
    {
        byte[] buf = new byte[32];
        buf[0] = 2;
        buf[1] = (byte)action;
        BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(2, 8), pointerId);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(10, 4), x);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(14, 4), y);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(18, 2), (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(20, 2), (ushort)screenHeight);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(22, 2), Encode16BitFloat(pressure));
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(24, 4), actionButton);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(28, 4), buttons);
        return buf;
    }

    public static byte[] InjectScrollEvent(int x, int y, int screenWidth, int screenHeight, float hScroll, float vScroll, int buttons)
    {
        byte[] buf = new byte[21];
        buf[0] = 3;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(1, 4), x);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(5, 4), y);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(9, 2), (ushort)screenWidth);
        BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(11, 2), (ushort)screenHeight);
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(13, 2), EncodeSigned16BitFloat(hScroll));
        BinaryPrimitives.WriteInt16BigEndian(buf.AsSpan(15, 2), EncodeSigned16BitFloat(vScroll));
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(17, 4), buttons);
        return buf;
    }

    public static byte[] BackOrScreenOn(int action) => new byte[] { 4, (byte)action };

    public static byte[] GetClipboard(byte copyKey) => new byte[] { 8, copyKey };

    public static byte[] SetClipboard(string text, ulong sequence, bool paste)
    {
        byte[] utf = Encoding.UTF8.GetBytes(text ?? string.Empty);
        byte[] buf = new byte[14 + utf.Length];
        buf[0] = 9;
        BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(1, 8), sequence);
        buf[9] = paste ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(10, 4), utf.Length);
        Buffer.BlockCopy(utf, 0, buf, 14, utf.Length);
        return buf;
    }

    public static ushort Encode16BitFloat(float v) => (ushort)Math.Round(Math.Clamp(v, 0f, 1f) * 65535f);
    public static short EncodeSigned16BitFloat(float v) => (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f);
}
