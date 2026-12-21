using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DarkLor.Api;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Offer;
using DarkLor.Tests.Harness;
using Microsoft.Data.Sqlite;
using Xunit;

namespace DarkLor.Tests;

// OfferLinkService + /redirectofferlink + /offerstatus + /offerflow.
// Synthetic BACKUP_STREAM blobs: DLBKV1 -> appdata.tar.gz -> members.
public class OfferLinkServiceTests
{
    private const string Secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
    private const string Token = "Tok3n_ABC-123xyz";

    private static async Task<(DarkLorApiServer server, MockDarkLordServer daemon, HttpClient http)> StartWithBackupAsync(byte[] backupBlob)
    {
        var daemon = new MockDarkLordServer(Secret);
        await daemon.StartAsync();
        daemon.RestoreEchoBytes = backupBlob;
        var transport = new FakeTransport(daemon.Port);
        var backend = new DeviceBackend(_ => transport, Secret);
        var server = new DarkLorApiServer(0, backend);
        await server.StartAsync();
        return (server, daemon, new HttpClient { BaseAddress = server.BaseAddress });
    }

    private static byte[] BuildBlob(bool withToken, int? f1, int? f5 = null)
    {
        var members = new List<(string, byte[])>();
        if (withToken)
        {
            members.Add((
                "data/data/com.google.android.apps.subscriptions.red/shared_prefs/g1_state.xml",
                Encoding.UTF8.GetBytes($"<map><string name=\"offer\">https://one.google.com/partner-eft-onboard/{Token}</string></map>")));
        }
        members.Add((
            "data/data/com.google.android.apps.subscriptions.red/databases/PartnerOfferEligibilityCache.db",
            MakeEligibilityDb(EligibilityProto(f1, f5))));
        var tarGz = MakeAppTarGz(members.ToArray());
        return PackDlbkv1(("appdata.tar.gz", tarGz));
    }

    // ---- builders ----

    private static void WriteU16Be(Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, v);
        s.Write(b);
    }

    private static void WriteU32Be(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        s.Write(b);
    }

    private static byte[] PackDlbkv1(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        ms.Write(Encoding.ASCII.GetBytes("DLBKV1\x00\n"));
        WriteU32Be(ms, (uint)entries.Length);
        foreach (var (name, data) in entries)
        {
            var nameBytes = Encoding.UTF8.GetBytes(name);
            WriteU16Be(ms, (ushort)nameBytes.Length);
            ms.Write(nameBytes);
            WriteU32Be(ms, 0x1A4);
            WriteU32Be(ms, (uint)data.Length);
            ms.Write(data);
        }
        return ms.ToArray();
    }

    private static byte[] MakeAppTarGz(params (string Name, byte[] Data)[] members)
    {
        var dir = Path.Combine(Path.GetTempPath(), "offer-tar-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var tarMs = new MemoryStream();
            using (var tar = new TarWriter(tarMs, TarEntryFormat.Gnu, leaveOpen: true))
            {
                for (var i = 0; i < members.Length; i++)
                {
                    var fileName = Path.Combine(dir, $"member-{i}");
                    File.WriteAllBytes(fileName, members[i].Data);
                    tar.WriteEntry(fileName, members[i].Name);
                }
            }
            using var gzMs = new MemoryStream();
            using (var gz = new GZipStream(gzMs, CompressionMode.Compress, leaveOpen: true))
                gz.Write(tarMs.ToArray());
            return gzMs.ToArray();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void WriteVarint(Stream s, uint v)
    {
        while (v >= 0x80) { s.WriteByte((byte)(v | 0x80)); v >>= 7; }
        s.WriteByte((byte)v);
    }

    // response_data envelope: f1 = msg { 08 <f1> [28 <f5>] [32 <len> <f6>] }
    private static byte[] EligibilityProto(int? f1, int? f5 = null, int f6Len = 0)
    {
        using var inner = new MemoryStream();
        if (f1 is not null) { inner.WriteByte(0x08); inner.WriteByte((byte)f1.Value); }
        if (f5 is not null) { inner.WriteByte(0x28); inner.WriteByte((byte)f5.Value); }
        if (f6Len > 0)
        {
            inner.WriteByte(0x32);
            WriteVarint(inner, (uint)f6Len);
            for (var i = 0; i < f6Len; i++) inner.WriteByte((byte)(i & 0xFF));
        }
        var innerBytes = inner.ToArray();
        using var outer = new MemoryStream();
        outer.WriteByte(0x0a);
        WriteVarint(outer, (uint)innerBytes.Length);
        outer.Write(innerBytes);
        return outer.ToArray();
    }

    private static byte[] MakeEligibilityDb(byte[] proto)
    {
        var path = Path.Combine(Path.GetTempPath(), $"offer-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var con = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                con.Open();
                using var cmd = con.CreateCommand();
                cmd.CommandText = "CREATE TABLE cache_table (key TEXT PRIMARY KEY, value BLOB)";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "INSERT INTO cache_table (key, value) VALUES ('response_data', $v)";
                cmd.Parameters.AddWithValue("$v", proto);
                cmd.ExecuteNonQuery();
            }
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
            var wal = path + "-wal";
            if (File.Exists(wal)) File.Delete(wal);
        }
    }

    // ---- unit tests ----

    [Fact]
    public void Dlbkv1Reader_RoundTripsBigEndianStream()
    {
        var blob = PackDlbkv1(("appdata.tar.gz", new byte[] { 1, 2, 3 }), ("meta.json", Encoding.UTF8.GetBytes("{}")));
        var entries = Dlbkv1Reader.Read(blob);
        Assert.Equal(2, entries.Count);
        Assert.Equal("appdata.tar.gz", entries[0].Name);
        Assert.Equal(new byte[] { 1, 2, 3 }, entries[0].Data);
        Assert.Equal("{}", Encoding.UTF8.GetString(entries[1].Data));
    }

    [Fact]
    public void Dlbkv1Reader_RejectsBadMagic()
    {
        Assert.Throws<InvalidDataException>(() => Dlbkv1Reader.Read(new byte[16]));
    }

    [Fact]
    public void EligibilityDecode_ReadsF1F5F6()
    {
        var proto = EligibilityProto(13, 3, f6Len: 385);
        var decoded = EligibilityDecode.FromResponseData(proto);
        Assert.NotNull(decoded);
        Assert.Equal(13, decoded!.F1);
        Assert.Equal(3, decoded.F5);
        Assert.Equal(385, decoded.F6Length);
        Assert.Contains("gate FAILED", decoded.F1Meaning);
    }

    [Fact]
    public void ScanBackup_ExtractsTokenAndDecodesF13()
    {
        var blob = BuildBlob(withToken: true, f1: 13, f5: 3);
        var payload = OfferLinkService.ScanBackup(blob);
        Assert.Equal([Token], payload.Tokens);
        Assert.NotNull(payload.Eligibility);
        Assert.Equal(13, payload.Eligibility!.F1);
        Assert.Equal(3, payload.Eligibility.F5);
        Assert.Contains(payload.Hits, h => h.Kind == "partner_eft_onboard" && h.Value.Contains(Token, StringComparison.Ordinal));
        Assert.Equal(
            "https://one.google.com/offer/" + Token,
            OfferLinkService.BuildOfferUrl(payload.Tokens[0]));
    }

    [Fact]
    public void ScanBackup_F19_NoToken_PassesGateWithoutOffer()
    {
        var blob = BuildBlob(withToken: false, f1: 9);
        var payload = OfferLinkService.ScanBackup(blob);
        Assert.Empty(payload.Tokens);
        Assert.Equal(9, payload.Eligibility?.F1);
        Assert.Contains("gate PASSED", payload.Eligibility!.F1Meaning);
    }

    [Fact]
    public void OfferModelList_CoversOfficialXiaomiOfferModels()
    {
        Assert.Equal(22, OfferModelList.Models.Count);
        Assert.True(OfferModelList.IsOfferModel("2602DPT53G"));  // Xiaomi 17T
        Assert.True(OfferModelList.IsOfferModel("25113PN0EG"));  // Xiaomi 17
        Assert.True(OfferModelList.IsOfferModel("24129PN74G"));  // Xiaomi 15
        Assert.False(OfferModelList.IsOfferModel("2211133G"));   // Xiaomi 13
        Assert.False(OfferModelList.IsOfferModel("23127PN0CG")); // Xiaomi 14
        Assert.False(OfferModelList.IsOfferModel(null));
    }

    // ---- API wiring ----

    [Fact]
    public async Task RedirectOfferLink_ReturnsUrlInMessage_MiChangerContract()
    {
        var blob = BuildBlob(withToken: true, f1: 13, f5: 3);
        var (server, daemon, http) = await StartWithBackupAsync(blob);
        try
        {
            var dto = await http.GetFromJsonAsync<ApiResultDto>("/redirectofferlink?serial=DEV1&open=false");
            Assert.NotNull(dto);
            Assert.Equal("REDIRECTOFFERLINK", dto!.Name);
            Assert.True(dto.Success);
            Assert.Equal("https://one.google.com/offer/" + Token, dto.Message);
            Assert.Contains("BACKUP_STREAM", daemon.CommandHistory);
        }
        finally
        {
            await server.DisposeAsync();
            await daemon.DisposeAsync();
        }
    }

    [Fact]
    public async Task RedirectOfferLink_NoToken_ReportsF1Verdict()
    {
        var blob = BuildBlob(withToken: false, f1: 9);
        var (server, _, http) = await StartWithBackupAsync(blob);
        try
        {
            var dto = await http.GetFromJsonAsync<ApiResultDto>("/redirectofferlink?serial=DEV1&open=false");
            Assert.NotNull(dto);
            Assert.False(dto!.Success);
            Assert.Contains("NO_TOKEN", dto.Message, StringComparison.Ordinal);
            Assert.Contains("f1=9", dto.Message, StringComparison.Ordinal);
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task OfferStatus_ReturnsScanJson()
    {
        var blob = BuildBlob(withToken: true, f1: 13, f5: 3);
        var (server, _, http) = await StartWithBackupAsync(blob);
        try
        {
            var json = await http.GetFromJsonAsync<JsonElement>("/offerstatus?serial=DEV1");
            Assert.Equal(JsonValueKind.Object, json.ValueKind);
            var tokens = json.GetProperty("tokens");
            Assert.Equal(1, tokens.GetArrayLength());
            Assert.Equal(Token, tokens[0].GetString());
            Assert.Equal(13, json.GetProperty("eligibility").GetProperty("f1").GetInt32());
        }
        finally
        {
            await server.DisposeAsync();
        }
    }

    [Fact]
    public async Task OfferFlow_TriggersRedeemOffer_ThenScans()
    {
        var blob = BuildBlob(withToken: true, f1: 13, f5: 3);
        var (server, daemon, http) = await StartWithBackupAsync(blob);
        try
        {
            var json = await http.GetFromJsonAsync<JsonElement>("/offerflow?serial=DEV1&trigger=true&open=true&wait=0");
            Assert.True(json.GetProperty("triggered").GetBoolean());
            Assert.Equal("https://one.google.com/redeemoffer", json.GetProperty("triggerUrl").GetString());
            Assert.True(json.GetProperty("opened").GetBoolean());
            Assert.Contains("OPEN_URL", daemon.CommandHistory);
            Assert.Contains("BACKUP_STREAM", daemon.CommandHistory);
        }
        finally
        {
            await server.DisposeAsync();
            await daemon.DisposeAsync();
        }
    }

    [Fact]
    public async Task OfferRoutes_WithoutBackend_ReportUnavailable()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        var dto = await http.GetFromJsonAsync<ApiResultDto>("/redirectofferlink?serial=ABC");
        Assert.Equal("REDIRECTOFFERLINK", dto!.Name);
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", dto.Message);

        var status = await http.GetFromJsonAsync<ApiResultDto>("/offerstatus?serial=ABC");
        Assert.Equal("OFFERSTATUS", status!.Name);
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", status.Message);

        var flow = await http.GetFromJsonAsync<ApiResultDto>("/offerflow?serial=ABC");
        Assert.Equal("OFFERFLOW", flow!.Name);
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", flow.Message);
    }

    private sealed class FakeTransport : IAdbTransport
    {
        private readonly int _port;
        public FakeTransport(int port) => _port = port;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(_port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) => Task.FromResult("Success");
    }
}