using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using DarkLor.Api;
using DarkLor.Api.Models;
using DarkLor.Core;
using DarkLor.Core.Adb;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.Core.Models;
using DarkLor.Tests.Harness;
using DarkLor.UI.Tabs;
using Xunit;

namespace DarkLor.Tests;

public class KeyboxInspectorTests
{
    private const string SampleVbh = "cf71e086bc06b289bd7e6a3e6da6b2b3f1677afbbf842f1a4743940a08ee7e3b";

    [Fact]
    public async Task InspectXml_DecodesRkpCbor_StrongBox_AndVerifiesKeyAndChain()
    {
        var xml = BuildSyntheticRkpKeybox(
            leafSubject: "CN=test-rkp-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh, entity: "STRONG_BOX", manufacturer: "Google",
                fingerprint: "google/mustang/mustang:16/DP11.261109.008.A1/12345:user/release-keys"),
            notBefore: DateTimeOffset.UtcNow.AddDays(-2),
            notAfter: DateTimeOffset.UtcNow.AddDays(10),
            corruptPrivateKey: false);

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: false);

        Assert.True(report.Ok);
        Assert.True(report.IsRkp);
        Assert.Equal("StrongBox", report.SecurityLevel);
        Assert.Equal(SampleVbh, report.VerifiedBootHash);
        Assert.Equal("google/mustang/mustang:16/DP11.261109.008.A1/12345:user/release-keys", report.BuildFingerprint);
        Assert.False(report.RevocationChecked);
        Assert.Single(report.Keys);
        var k = report.Keys[0];
        Assert.True(k.PrivateKeyPresent);
        Assert.Equal("SEC1", k.PrivateKeyEncoding);
        Assert.True(k.PrivateKeyMatchesLeaf);
        Assert.True(k.ChainLinkageValid);
        Assert.True(k.ChainSignaturesValid);
        Assert.Equal("Google", k.Provisioning?.Manufacturer);
        Assert.Equal("STRONG_BOX", k.Provisioning?.ValidatedEntity);
        Assert.Equal("google", k.Provisioning?.Brand);
        Assert.Equal("mustang", k.Provisioning?.Product);
        Assert.Equal("mustang", k.Provisioning?.Device);
        Assert.Equal("PHONE", k.Provisioning?.FormFactor);
        Assert.Equal(1, k.Provisioning?.CertsIssuedLast30Days);

        // Private key PEM must never appear in serialized report output.
        var json = JsonSerializer.Serialize(report);
        Assert.DoesNotContain("PRIVATE KEY", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InspectXml_DetectsPrivateKeyMismatch()
    {
        var xml = BuildSyntheticRkpKeybox(
            leafSubject: "CN=mismatch-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh),
            notBefore: DateTimeOffset.UtcNow.AddDays(-1),
            notAfter: DateTimeOffset.UtcNow.AddDays(5),
            corruptPrivateKey: true);

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: false);

        Assert.True(report.Ok);
        Assert.Equal(KeyboxVerdict.KeyMismatch, report.Verdict);
        Assert.False(report.Keys[0].PrivateKeyMatchesLeaf);
    }

    [Fact]
    public async Task InspectXml_DetectsExpiredCert()
    {
        var xml = BuildSyntheticRkpKeybox(
            leafSubject: "CN=expired-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh),
            notBefore: DateTimeOffset.UtcNow.AddDays(-20),
            notAfter: DateTimeOffset.UtcNow.AddDays(-2),
            corruptPrivateKey: false);

        using var inspector = new KeyboxInspector();
        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: false);

        Assert.True(report.Ok);
        Assert.Equal(KeyboxVerdict.Expired, report.Verdict);
        Assert.True(report.Keys[0].AnyExpired);
    }

    [Fact]
    public async Task InspectXml_ChecksLiveCrlWithCacheBuster_AndFlagsRevokedSerial()
    {
        var xml = BuildSyntheticRkpKeybox(
            leafSubject: "CN=revoked-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh),
            notBefore: DateTimeOffset.UtcNow.AddDays(-1),
            notAfter: DateTimeOffset.UtcNow.AddDays(10),
            corruptPrivateKey: false,
            out var leafSerialHex);

        Uri? requestedUri = null;
        var handler = new StubHttpHandler(req =>
        {
            requestedUri = req.RequestUri;
            var payload = $"{{\"entries\":{{\"{leafSerialHex}\":{{\"status\":\"REVOKED\",\"reason\":\"KEY_COMPROMISE\"}}}}}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        using var inspector = new KeyboxInspector(http);

        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: true);

        Assert.NotNull(requestedUri);
        Assert.Contains("?ts=", requestedUri!.Query);
        Assert.True(report.RevocationChecked);
        Assert.True(report.AnyRevoked);
        Assert.Equal(KeyboxVerdict.Revoked, report.Verdict);
        Assert.Equal("KEY_COMPROMISE", report.Keys[0].Certs[0].RevocationReason);
    }

    [Fact]
    public async Task InspectXml_HandlesOfflineCrlGracefully()
    {
        var xml = BuildSyntheticRkpKeybox(
            leafSubject: "CN=offline-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh),
            notBefore: DateTimeOffset.UtcNow.AddDays(-1),
            notAfter: DateTimeOffset.UtcNow.AddDays(10),
            corruptPrivateKey: false);

        var handler = new StubHttpHandler(_ => throw new HttpRequestException("offline"));
        using var http = new HttpClient(handler);
        using var inspector = new KeyboxInspector(http);

        var report = await inspector.InspectXmlAsync(xml, checkOnlineCrl: true);

        Assert.True(report.Ok);
        Assert.False(report.RevocationChecked);
        Assert.Contains("CRL=OFFLINE", report.Summary);
    }

    [Fact]
    public async Task ApiAndUi_WireInspectKeyboxAndClearKeybox()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"darklor-kb-{Guid.NewGuid():N}.xml");
        await File.WriteAllTextAsync(tmpFile, BuildSyntheticRkpKeybox(
            leafSubject: "CN=api-leaf, O=TEE",
            cborPayload: BuildSampleRkpCbor(SampleVbh),
            notBefore: DateTimeOffset.UtcNow.AddDays(-1),
            notAfter: DateTimeOffset.UtcNow.AddDays(10),
            corruptPrivateKey: false));

        var secret = new string('b', 64);
        await using var server = new MockDarkLordServer(secret);
        await server.StartAsync();
        var transport = new LoopbackTransport(server.Port);
        var backend = new DeviceBackend(_ => transport, secret);
        await using var api = new DarkLorApiServer(0, backend);
        await api.StartAsync();

        try
        {
            using var http = new HttpClient { BaseAddress = api.BaseAddress };

            var inspectResp = await http.GetFromJsonAsync<KeyboxInspectionReport>(
                $"/inspectkeybox?file={Uri.EscapeDataString(tmpFile)}&offline=true");
            Assert.NotNull(inspectResp);
            Assert.True(inspectResp!.Ok);
            Assert.Equal(SampleVbh, inspectResp.VerifiedBootHash);

            var clearResp = await http.GetFromJsonAsync<ApiResultDto>("/clearkeybox?serial=DEVKB1");
            Assert.NotNull(clearResp);
            Assert.True(clearResp!.Success);
            Assert.Equal("CLEAR_KEYBOX", server.LastCommand);

            var prevAuto = WindowsFormsSynchronizationContext.AutoInstall;
            WindowsFormsSynchronizationContext.AutoInstall = false;
            try
            {
                var services = new HostServices(new HostConfig { DarklorAuthSecret = secret }, _ => transport);
                using var tab = new IntegrityAuditTab(services);
                var uiReport = await tab.InspectKeyboxFileAsync(tmpFile, checkOnlineCrl: false);
                Assert.Equal(SampleVbh, uiReport.VerifiedBootHash);
                Assert.Contains("VBH=cf71e086bc06..", tab.StatusText);

                var clearOutcome = await tab.ClearKeyboxAsync("DEVKB1");
                Assert.NotNull(clearOutcome);
                Assert.Equal(OperationOutcome.Accepted, clearOutcome!.Outcome);
                Assert.Equal(2, server.CountCommands("CLEAR_KEYBOX"));
            }
            finally
            {
                WindowsFormsSynchronizationContext.AutoInstall = prevAuto;
            }
        }
        finally
        {
            try { File.Delete(tmpFile); } catch { }
        }
    }

    private static string BuildSyntheticRkpKeybox(
        string leafSubject,
        byte[] cborPayload,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool corruptPrivateKey)
        => BuildSyntheticRkpKeybox(leafSubject, cborPayload, notBefore, notAfter, corruptPrivateKey, out _);

    private static string BuildSyntheticRkpKeybox(
        string leafSubject,
        byte[] cborPayload,
        DateTimeOffset notBefore,
        DateTimeOffset notAfter,
        bool corruptPrivateKey,
        out string leafSerialHex)
    {
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootReq = new CertificateRequest("CN=Droid CA3, O=Google LLC", rootKey, HashAlgorithmName.SHA256);
        rootReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var rootCert = rootReq.CreateSelfSigned(notBefore.AddDays(-5), notAfter.AddDays(30));

        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var leafReq = new CertificateRequest(leafSubject, leafKey, HashAlgorithmName.SHA256);
        leafReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        leafReq.CertificateExtensions.Add(new X509Extension(new Oid(KeyboxInspector.RkpProvisioningOid), cborPayload, false));
        byte[] serial = [0x66, 0x8f, 0xd6, 0xd7, 0x10, 0x07, 0x0f, 0x1a];
        using var leafCert = leafReq.Create(rootCert, notBefore, notAfter, serial);
        leafSerialHex = leafCert.SerialNumber.ToLowerInvariant();

        using var wrongKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privPem = (corruptPrivateKey ? wrongKey : leafKey).ExportECPrivateKeyPem();
        var leafPem = leafCert.ExportCertificatePem();
        var rootPem = rootCert.ExportCertificatePem();

        return $"""
            <?xml version="1.0"?>
            <AndroidAttestation>
              <NumberOfKeyboxes>1</NumberOfKeyboxes>
              <Keybox DeviceID="test-rkp">
                <Key algorithm="ecdsa">
                  <PrivateKey format="pem">{privPem}</PrivateKey>
                  <CertificateChain>
                    <NumberOfCertificates>2</NumberOfCertificates>
                    <Certificate format="pem">{leafPem}</Certificate>
                    <Certificate format="pem">{rootPem}</Certificate>
                  </CertificateChain>
                </Key>
              </Keybox>
            </AndroidAttestation>
            """;
    }

    private static byte[] BuildSampleRkpCbor(
        string vbhHex,
        string? entity = null,
        string? manufacturer = null,
        string? fingerprint = null)
    {
        var topEntries = 2 + (manufacturer != null ? 1 : 0) + (entity != null ? 1 : 0);
        using var ms = new MemoryStream();
        WriteCborHead(ms, 5, (ulong)topEntries);

        WriteCborHead(ms, 0, 1); WriteCborHead(ms, 0, 1); // 1: 1 (certs issued 30d)
        if (manufacturer != null) { WriteCborHead(ms, 0, 3); WriteCborText(ms, manufacturer); }
        if (entity != null) { WriteCborHead(ms, 0, 4); WriteCborText(ms, entity); }

        WriteCborHead(ms, 0, 5);
        var subEntries = 3 + (fingerprint != null ? 2 : 0);
        WriteCborHead(ms, 5, (ulong)subEntries);
        WriteCborHead(ms, 0, 1); WriteCborText(ms, "APPROVED");
        WriteCborHead(ms, 0, 2); WriteCborText(ms, vbhHex);
        if (fingerprint != null)
        {
            WriteCborHead(ms, 0, 3); WriteCborText(ms, "APPROVED");
            WriteCborHead(ms, 0, 4); WriteCborText(ms, fingerprint);
        }
        WriteCborHead(ms, 0, 6); WriteCborText(ms, "PHONE");
        return ms.ToArray();
    }

    private static void WriteCborHead(Stream s, byte major, ulong val)
    {
        if (val < 24) { s.WriteByte((byte)((major << 5) | (byte)val)); return; }
        if (val <= 0xff) { s.WriteByte((byte)((major << 5) | 24)); s.WriteByte((byte)val); return; }
        s.WriteByte((byte)((major << 5) | 25));
        s.WriteByte((byte)(val >> 8));
        s.WriteByte((byte)(val & 0xff));
    }

    private static void WriteCborText(Stream s, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        WriteCborHead(s, 3, (ulong)bytes.Length);
        s.Write(bytes);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class LoopbackTransport(int port) : IAdbTransport
    {
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) => Task.FromResult(port);
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) => Task.CompletedTask;
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct) => Task.FromResult("device");
        public Task<string> ShellAsync(string hwSerial, string command, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RunAsync(string hwSerial, string args, CancellationToken ct) => Task.FromResult("List of devices attached\nDEVKB1\tdevice\n");
    }
}
