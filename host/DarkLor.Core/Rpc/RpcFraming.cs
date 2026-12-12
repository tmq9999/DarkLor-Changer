using System.Buffers.Binary;
using System.Text.Json;

namespace DarkLor.Core.Rpc;

public sealed record RpcResponse(JsonDocument Header)
{
    public bool Ok => Header.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
    public string? ErrorCode => Header.RootElement.TryGetProperty("error_code", out var e) ? e.GetString() : null;
    public string? Data(string key)
    {
        if (!Header.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object) return null;
        if (!data.TryGetProperty(key, out var v)) return null;
        return ElementToString(v);
    }

    public IReadOnlyDictionary<string, string> DataAll()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Header.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            foreach (var prop in data.EnumerateObject())
            {
                var s = ElementToString(prop.Value);
                if (s != null) map[prop.Name] = s;
            }
        return map;
    }

    private static string? ElementToString(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };

    public long StreamBytes => Header.RootElement.TryGetProperty("stream_bytes", out var sb) ? sb.GetInt64() : 0;
}

public static class RpcFraming
{
    // The daemon's flat parser treats \uXXXX escapes as a literal '?' — default
    // System.Text.Json escaping (+, non-ASCII, HTML chars) would corrupt profile.kv
    // values and break its SHA256 checksum. Relaxed escaping keeps them raw.
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static async Task WriteAsync(Stream stream, object header, Stream? body, CancellationToken ct)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(header, WriteOptions);
        var prefix = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(prefix, (uint)json.Length);
        await stream.WriteAsync(prefix, ct);
        await stream.WriteAsync(json, ct);
        if (body != null) await body.CopyToAsync(stream, ct);
    }

    // Reads the response header, then copies exactly stream_bytes bytes to bodyDest (if any)
    // in bounded chunks — never buffers the stream payload in memory.
    public static async Task<RpcResponse> ReadAsync(Stream stream, Stream? bodyDest, CancellationToken ct)
    {
        var prefix = await ReadExactAsync(stream, 4, ct);
        var len = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (len == 0 || len > 1024 * 1024) throw new InvalidDataException("ERR_BAD_FRAME");
        var headerBytes = await ReadExactAsync(stream, (int)len, ct);
        var response = new RpcResponse(JsonDocument.Parse(headerBytes));
        var remaining = response.StreamBytes;
        if (remaining > 0)
        {
            var buf = new byte[128 * 1024];
            while (remaining > 0)
            {
                var n = await stream.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, remaining)), ct);
                if (n == 0) throw new EndOfStreamException("stream body truncated");
                if (bodyDest != null) await bodyDest.WriteAsync(buf.AsMemory(0, n), ct);
                remaining -= n;
            }
        }
        return response;
    }

    // Reads a full request frame (header + declared stream body) into memory.
    // Used by the test harness server; the device client never calls this.
    public static async Task<(JsonDocument Header, byte[] Body)> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var prefix = await ReadExactAsync(stream, 4, ct);
        var len = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (len == 0 || len > 1024 * 1024) throw new InvalidDataException("ERR_BAD_FRAME");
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
