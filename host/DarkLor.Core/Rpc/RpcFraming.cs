using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace DarkLor.Core.Rpc;

public sealed record RpcEnvelope(string Id, string Cmd, JsonElement? Payload, long? StreamBytes);

public static class RpcFraming
{
    public static async Task WriteAsync(Stream stream, object header, Stream? body, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header);
        var prefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)json.Length);
        await stream.WriteAsync(prefix, ct);
        await stream.WriteAsync(json, ct);
        if (body != null) await body.CopyToAsync(stream, ct);
    }

    public static async Task<(JsonDocument Header, byte[] Body)> ReadAsync(Stream stream, CancellationToken ct)
    {
        var prefix = await ReadExactAsync(stream, 4, ct);
        var len = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (len > 1024 * 1024) throw new InvalidDataException("ERR_BAD_FRAME");
        var headerBytes = await ReadExactAsync(stream, (int)len, ct);
        var doc = JsonDocument.Parse(headerBytes);
        var streamBytes = doc.RootElement.TryGetProperty("stream_bytes", out var sb) ? sb.GetInt64() : 0;
        var body = streamBytes > 0 ? await ReadExactAsync(stream, (int)streamBytes, ct) : [];
        return (doc, body);
    }

    private static async Task<byte[]> ReadExactAsync(Stream stream, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        var offset = 0;
        while (offset < count)
        {
            var n = await stream.ReadAsync(buf.AsMemory(offset), ct);
            if (n == 0) throw new EndOfStreamException();
            offset += n;
        }
        return buf;
    }
}
