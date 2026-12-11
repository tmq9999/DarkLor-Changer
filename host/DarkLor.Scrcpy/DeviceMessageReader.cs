using System.Buffers.Binary;
using System.Text;

namespace DarkLor.Scrcpy;

public static class DeviceMessageReader
{
    public const int MaxClipboardBytes = 262144;

    public static async Task<bool> ReadOneAsync(Stream stream, Action<string> onClipboard, CancellationToken ct)
    {
        byte[] hdr = new byte[1];
        await stream.ReadExactlyAsync(hdr, ct);
        if (hdr[0] == 0)
        {
            byte[] lenBuf = new byte[4];
            await stream.ReadExactlyAsync(lenBuf, ct);
            int len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
            if (len > 0 && len <= MaxClipboardBytes)
            {
                byte[] data = new byte[len];
                await stream.ReadExactlyAsync(data, ct);
                onClipboard?.Invoke(Encoding.UTF8.GetString(data));
            }
        }
        return true;
    }
}
