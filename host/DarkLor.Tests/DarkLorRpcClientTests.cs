using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Rpc;
using DarkLor.Tests.Harness;
using Xunit;

namespace DarkLor.Tests;

public class DarkLorRpcClientTests
{
    [Fact]
    public async Task Authenticate_SucceedsWithValidSecret_AndFailsWithWrongSecret()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret);
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);

        await using var client2 = new DarkLorRpcClient(transport, "SERIAL1");
        var authEx = await Assert.ThrowsAsync<DarkLorRpcException>(() => client2.ConnectAndAuthenticateAsync("ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff", CancellationToken.None));
        Assert.Equal("ERR_AUTH_FAILED", authEx.ErrorCode);
    }

    [Fact]
    public async Task ApplyAndReboot_TearsDownStaleForward_WaitsOnline_AndReauthenticates()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret) { CloseOnApplyAndReboot = true };
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);
        transport.SetOnline(false);
        var task = client.ApplyAndRebootAsync(ProfileV1.CreateSample(), new WipeSpec(), ProxyAction.Keep, null, TimeSpan.FromSeconds(2), CancellationToken.None);
        await Task.Delay(200);
        transport.SetOnline(true);
        await task;
        Assert.True(transport.RemovedForwards > 0);
        Assert.True(transport.ForwardedCount >= 2);
        Assert.True(server.AuthVerifyCount >= 2);
    }

    [Fact]
    public async Task ApplyAndReboot_ThrowsTimeout_WhenDeviceNeverReturnsOnline()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret) { CloseOnApplyAndReboot = true };
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);
        transport.SetOnline(false);
        await Assert.ThrowsAsync<TimeoutException>(() => client.ApplyAndRebootAsync(ProfileV1.CreateSample(), new WipeSpec(), ProxyAction.Keep, null, TimeSpan.FromMilliseconds(300), CancellationToken.None));
        Assert.True(transport.RemovedForwards > 0);
    }

    [Fact]
    public async Task BackupAndRestoreStream_RoundTripsBinaryPayload_ExactBytes()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret);
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);
        var src = RandomNumberGenerator.GetBytes(256 * 1024);
        server.RestoreEchoBytes = src;
        using var dest = new MemoryStream();
        var proof = await client.BackupStreamAsync(new BackupRequest(), dest, CancellationToken.None);
        Assert.Equal(src.Length, proof.BytesWritten);
        Assert.Equal(SHA256.HashData(src), SHA256.HashData(dest.ToArray()));
    }

    [Fact]
    public async Task BackupAndRestoreStream_FailClosed_OnUnavailableAndLegacyStubs()
    {
        const string secret = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff";
        await using var server = new MockDarkLordServer(secret);
        await server.StartAsync();
        var transport = new FakeAdbTransport(server.Port, online: true);
        await using var client = new DarkLorRpcClient(transport, "SERIAL1");
        await client.ConnectAndAuthenticateAsync(secret, CancellationToken.None);

        server.BackupUnavailable = true;
        var ex1 = await Assert.ThrowsAsync<DarkLorRpcException>(() =>
            client.BackupStreamAsync(new BackupRequest(), new MemoryStream(), CancellationToken.None));
        Assert.Equal("BACKUP_UNAVAILABLE", ex1.ErrorCode);

        server.BackupUnavailable = false;
        server.BackupLegacyZeroBytesOk = true;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.BackupStreamAsync(new BackupRequest(), new MemoryStream(), CancellationToken.None));

        server.RestoreUnavailable = true;
        var ex2 = await Assert.ThrowsAsync<DarkLorRpcException>(() =>
            client.RestoreStreamAsync(new MemoryStream(new byte[] { 1, 2, 3 }), CancellationToken.None));
        Assert.Equal("RESTORE_UNAVAILABLE", ex2.ErrorCode);

        server.RestoreUnavailable = false;
        server.RestoreLegacyFlagOnly = true;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.RestoreStreamAsync(new MemoryStream(new byte[] { 1, 2, 3 }), CancellationToken.None));
    }

    private sealed class FakeAdbTransport : IAdbTransport
    {
        private readonly int _port;
        public FakeAdbTransport(int port, bool online) { _port = port; IsOnline = online; }
        public bool IsOnline { get; private set; }
        public int RemovedForwards { get; private set; }
        public int ForwardedCount { get; private set; }
        public void SetOnline(bool online) => IsOnline = online;
        public Task<int> ForwardAsync(string hwSerial, string remoteSpec, CancellationToken ct) { ForwardedCount++; return Task.FromResult(_port); }
        public Task RemoveForwardAsync(string hwSerial, int localPort, CancellationToken ct) { RemovedForwards++; return Task.CompletedTask; }
        public Task<string> WaitForDeviceAsync(string hwSerial, TimeSpan timeout, CancellationToken ct)
        {
            var started = DateTime.UtcNow;
            while (DateTime.UtcNow - started < timeout)
            {
                if (IsOnline) return Task.FromResult("device");
                System.Threading.Thread.Sleep(20);
            }
            return Task.FromResult("offline");
        }
    }
}
