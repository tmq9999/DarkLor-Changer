using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Rpc;

namespace DarkLor.Tests.Harness;

public sealed class MockDarkLordServer : IAsyncDisposable
{
    private readonly string _secretHex;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly ConcurrentQueue<string> _commandHistory = new();
    private readonly Dictionary<string, string> _loadedProfileKv = new(StringComparer.Ordinal);

    public int Port { get; private set; }
    public bool CloseOnApplyAndReboot { get; set; }
    public byte[]? RestoreEchoBytes { get; set; }
    public int AuthVerifyCount { get; private set; }
    public Exception? LastError { get; private set; }
    public string? LastCommand { get; private set; }
    public string? LastProfileKv { get; private set; }
    public string? LastWipeMode { get; private set; }
    public string? LastPifJson { get; private set; }
    public bool StatusKeyboxPresent { get; set; }
    public string? FailNextCommandWith { get; set; }
    public string? FailSpecificCommand { get; set; }
    public string? FailSpecificCommandWith { get; set; }
    public byte[]? LastRequestStream { get; private set; }
    public IReadOnlyList<string> CommandHistory => _commandHistory.ToArray();

    // Post-reboot STATUS / EARLY_INIT behavior toggles
    public bool? StatusProfileLoadedOverride { get; set; }
    public bool StatusIncludeIdentity { get; set; } = true;
    public string? StatusOverrideModel { get; set; }
    public string? StatusOverrideProfileId { get; set; }
    public bool EarlyInitPushed { get; set; } = true;
    public string EarlyInitStage { get; set; } = "ok";
    public bool ApplyRebootingFalse { get; set; }

    // Transport / timeout simulation toggles
    public string? DelayCommand { get; set; }
    public TimeSpan DelayDuration { get; set; } = TimeSpan.Zero;
    public string? DropSocketOnCommand { get; set; }

    // Audit simulation toggles
    public string AuditResponseValue { get; set; } = "pending";
    public string? AuditErrorCode { get; set; }
    public bool AuditStatusError { get; set; }

    // Backup / Restore simulation toggles (T1)
    public bool BackupUnavailable { get; set; }
    public bool BackupLegacyZeroBytesOk { get; set; }
    public bool BackupOmitIntegrityProof { get; set; }
    public bool BackupCorruptSha256 { get; set; }
    public int? BackupTruncateAfterBytes { get; set; }
    public bool RestoreUnavailable { get; set; }
    public bool RestoreLegacyFlagOnly { get; set; }
    public bool RestoreCorruptSha256 { get; set; }

    public int CountCommands(string cmd) => _commandHistory.Count(c => string.Equals(c, cmd, StringComparison.Ordinal));

    public MockDarkLordServer(string secretHex) => _secretHex = secretHex;

    public Task StartAsync()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            await using var stream = client.GetStream();
            string? nonce = null;
            var authenticated = false;
            while (true)
            {
                var (header, body) = await RpcFraming.ReadRequestAsync(stream, ct);
                var cmd = header.RootElement.GetProperty("cmd").GetString();
                var id = header.RootElement.GetProperty("id").GetString();
                if (cmd != "AUTH_CHALLENGE" && cmd != "AUTH_VERIFY" && cmd != null)
                {
                    LastCommand = cmd;
                    _commandHistory.Enqueue(cmd);
                }
                if (body.Length > 0) LastRequestStream = body;
                if (cmd is "SET_PROFILE" or "APPLY_AND_REBOOT" && header.RootElement.TryGetProperty("payload", out var p))
                {
                    if (p.TryGetProperty("profile_kv", out var kv))
                    {
                        LastProfileKv = kv.GetString();
                        ParseProfileKv(LastProfileKv);
                    }
                    if (p.TryGetProperty("mode", out var modeProp))
                    {
                        LastWipeMode = modeProp.GetString();
                    }
                }
                if (cmd == "SET_PIF" && header.RootElement.TryGetProperty("payload", out var pifPayload) &&
                    pifPayload.TryGetProperty("pif_json", out var pifProp))
                {
                    LastPifJson = pifProp.GetString();
                }

                if (DelayCommand != null && cmd == DelayCommand && DelayDuration > TimeSpan.Zero)
                {
                    await Task.Delay(DelayDuration, ct);
                }
                if (DropSocketOnCommand != null && cmd == DropSocketOnCommand)
                {
                    return;
                }

                if (FailNextCommandWith != null && cmd is not ("AUTH_CHALLENGE" or "AUTH_VERIFY"))
                {
                    var failCode = FailNextCommandWith;
                    FailNextCommandWith = null;
                    await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = failCode, data = new { }, stream_bytes = 0 }, null, ct);
                    continue;
                }
                if (FailSpecificCommand != null && cmd == FailSpecificCommand && FailSpecificCommandWith != null)
                {
                    await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = FailSpecificCommandWith, data = new { }, stream_bytes = 0 }, null, ct);
                    continue;
                }

                if (cmd == "AUTH_CHALLENGE")
                {
                    nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { nonce }, stream_bytes = 0 }, null, ct);
                }
                else if (cmd == "AUTH_VERIFY")
                {
                    var hmac = header.RootElement.GetProperty("payload").GetProperty("hmac").GetString();
                    var expected = Convert.ToHexString(new HMACSHA256(Convert.FromHexString(_secretHex)).ComputeHash(Encoding.ASCII.GetBytes(nonce!))).ToLowerInvariant();
                    AuthVerifyCount++;
                    if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hmac!), Encoding.ASCII.GetBytes(expected)))
                    {
                        authenticated = true;
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { authenticated = "true" }, stream_bytes = 0 }, null, ct);
                    }
                    else
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "ERR_AUTH_FAILED", data = new { }, stream_bytes = 0 }, null, ct);
                    }
                }
                else if (!authenticated)
                {
                    await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "ERR_UNAUTHORIZED", data = new { }, stream_bytes = 0 }, null, ct);
                }
                else if (cmd == "APPLY_AND_REBOOT")
                {
                    var rebooting = ApplyRebootingFalse ? "false" : "true";
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { rebooting }, stream_bytes = 0 }, null, ct);
                    if (CloseOnApplyAndReboot) return;
                }
                else if (cmd == "STATUS")
                {
                    Dictionary<string, string> data;
                    lock (_loadedProfileKv)
                    {
                        var loaded = StatusProfileLoadedOverride ?? (_loadedProfileKv.Count > 0);
                        data = new Dictionary<string, string>
                        {
                            ["daemon"] = "darklord",
                            ["version"] = "1",
                            ["authenticated"] = "true",
                            ["profile_loaded"] = loaded ? "true" : "false",
                            ["keybox_present"] = StatusKeyboxPresent ? "true" : "false",
                        };
                        if (loaded && StatusIncludeIdentity)
                        {
                            var pid = StatusOverrideProfileId ?? (_loadedProfileKv.TryGetValue("META_PROFILE_ID", out var idv) ? idv : null);
                            var model = StatusOverrideModel ?? (_loadedProfileKv.TryGetValue("BUILD_MODEL", out var mv) ? mv : null);
                            if (!string.IsNullOrEmpty(pid)) data["profile_id"] = pid;
                            if (!string.IsNullOrEmpty(model)) data["model"] = model;
                            if (_loadedProfileKv.TryGetValue("BUILD_BRAND", out var bv) && !string.IsNullOrEmpty(bv)) data["brand"] = bv;
                            if (_loadedProfileKv.TryGetValue("BUILD_FINGERPRINT", out var fpv) && !string.IsNullOrEmpty(fpv)) data["fingerprint"] = fpv;
                        }
                    }
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data, stream_bytes = 0 }, null, ct);
                }
                else if (cmd == "EARLY_INIT")
                {
                    bool kvExists;
                    lock (_loadedProfileKv) kvExists = _loadedProfileKv.Count > 0;
                    var data = new Dictionary<string, string>
                    {
                        ["stage"] = EarlyInitStage,
                        ["pushed"] = EarlyInitPushed ? "true" : "false",
                        ["kv_exists"] = kvExists ? "true" : "false",
                    };
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data, stream_bytes = 0 }, null, ct);
                }
                else if (cmd == "RUN_SELF_AUDIT")
                {
                    if (!string.IsNullOrEmpty(AuditErrorCode))
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = AuditErrorCode, data = new { status = "error", error = AuditErrorCode }, stream_bytes = 0 }, null, ct);
                    }
                    else if (AuditStatusError)
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { status = "error", error = "audit_failed" }, stream_bytes = 0 }, null, ct);
                    }
                    else
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { status = "ok", audit = AuditResponseValue }, stream_bytes = 0 }, null, ct);
                    }
                }
                else if (cmd == "BACKUP_STREAM")
                {
                    if (BackupUnavailable)
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "BACKUP_UNAVAILABLE", data = new { status = "unavailable", reason = "not_verified" }, stream_bytes = 0 }, null, ct);
                        continue;
                    }
                    if (BackupLegacyZeroBytesOk)
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { streaming = "tar+zstd", format = "darklor-v1" }, stream_bytes = 0 }, null, ct);
                        continue;
                    }
                    var payload = RestoreEchoBytes ?? [];
                    var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
                    if (BackupCorruptSha256) sha = new string('0', 64);

                    object data = BackupOmitIntegrityProof
                        ? new { streaming = "tar+zstd" }
                        : new { streaming = "tar+zstd", format = "darklor-v1", sha256 = sha, bytes = payload.Length.ToString() };

                    if (BackupTruncateAfterBytes.HasValue)
                    {
                        var partialLen = Math.Min(BackupTruncateAfterBytes.Value, payload.Length);
                        var partial = payload[..partialLen];
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data, stream_bytes = payload.Length }, new MemoryStream(partial), ct);
                        return; // drop socket mid-stream!
                    }

                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data, stream_bytes = payload.Length }, new MemoryStream(payload), ct);
                }
                else if (cmd == "RESTORE_STREAM")
                {
                    if (RestoreUnavailable)
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = false, error_code = "RESTORE_UNAVAILABLE", data = new { status = "unavailable", reason = "not_verified" }, stream_bytes = 0 }, null, ct);
                        continue;
                    }
                    if (RestoreLegacyFlagOnly)
                    {
                        await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { restored = body.Length > 0 ? "true" : "false", rebooting = "true" }, stream_bytes = 0 }, null, ct);
                        continue;
                    }
                    var sha = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
                    if (RestoreCorruptSha256) sha = new string('f', 64);
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { restored = "true", verified = "true", sha256 = sha, rebooting = "true" }, stream_bytes = 0 }, null, ct);
                }
                else
                {
                    await RpcFraming.WriteAsync(stream, new { id, ok = true, error_code = "", data = new { }, stream_bytes = 0 }, null, ct);
                }
            }
        }
        catch (Exception ex)
        {
            LastError = ex;
        }
        finally
        {
            client.Dispose();
        }
    }

    private void ParseProfileKv(string? raw)
    {
        lock (_loadedProfileKv)
        {
            _loadedProfileKv.Clear();
            if (string.IsNullOrEmpty(raw)) return;
            foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var key = line[..idx];
                if (key == "SHA256") continue;
                _loadedProfileKv[key] = line[(idx + 1)..];
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        if (_loop != null)
        {
            try { await _loop; } catch (OperationCanceledException) { }
        }
    }
}
