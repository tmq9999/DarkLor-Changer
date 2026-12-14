using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;

namespace DarkLor.Core.Rpc;

public sealed class DarkLorRpcException : InvalidOperationException
{
    public string Command { get; }
    public string ErrorCode { get; }

    public DarkLorRpcException(string command, string errorCode, string? message = null)
        : base(message ?? $"{command} failed: {errorCode}")
    {
        Command = command;
        ErrorCode = errorCode;
    }
}

public sealed record BackupStreamProof(long BytesWritten, string Sha256Hex, string Format);

public sealed record RestoreStreamProof(long BytesSent, string Sha256Hex);

public sealed class DarkLorRpcClient : IAsyncDisposable
{
    private readonly IAdbTransport? _transport;
    private string? _directHost;
    private int _directPort;
    private readonly Func<CancellationToken, Task<(string Host, int Port)?>>? _reconnectResolver;
    private readonly string _hwSerial;
    private TcpClient? _client;
    private NetworkStream? _stream;
    private int _forwardPort;
    private bool _authenticated;
    private int _requestSeq;

    public DarkLorRpcClient(IAdbTransport transport, string hwSerial)
    {
        _transport = transport;
        _hwSerial = hwSerial;
    }

    public DarkLorRpcClient(
        string directHost,
        int directPort,
        string hwSerial,
        Func<CancellationToken, Task<(string Host, int Port)?>>? reconnectResolver = null)
    {
        _directHost = directHost;
        _directPort = directPort;
        _hwSerial = hwSerial;
        _reconnectResolver = reconnectResolver;
    }

    public bool IsDirectTcp => !string.IsNullOrWhiteSpace(_directHost);
    public string? DirectHost => _directHost;
    public int DirectPort => _directPort;

    public string? CurrentSecret { get; private set; }
    public TimeSpan? RpcTimeout { get; set; }

    public async Task ConnectAndAuthenticateAsync(string secretHex, CancellationToken ct)
    {
        await ConnectAsync(ct);
        CurrentSecret = secretHex;
        var challenge = await SendAsync("AUTH_CHALLENGE", new Dictionary<string, string>(), null, null, ct);
        if (!challenge.Ok)
            throw new DarkLorRpcException("AUTH_CHALLENGE", challenge.ErrorCode ?? "ERR_AUTH_FAILED", $"AUTH_CHALLENGE failed: {challenge.ErrorCode}");
        var nonce = challenge.Data("nonce") ?? throw new InvalidOperationException("daemon returned no nonce");
        var hmac = Convert.ToHexString(new HMACSHA256(Convert.FromHexString(secretHex)).ComputeHash(Encoding.ASCII.GetBytes(nonce))).ToLowerInvariant();
        var verify = await SendAsync("AUTH_VERIFY", new Dictionary<string, string> { ["hmac"] = hmac }, null, null, ct);
        if (!verify.Ok)
            throw new DarkLorRpcException("AUTH_VERIFY", verify.ErrorCode ?? "ERR_AUTH_FAILED", $"AUTH failed: {verify.ErrorCode}");
        _authenticated = true;
    }

    public async Task ApplyAndRebootAsync(ProfileV1 profile, WipeSpec wipe, ProxyAction proxyAction, ProxySpec? proxySpec, TimeSpan bootTimeout, CancellationToken ct, Action<string, string>? onStage = null)
    {
        EnsureAuth();
        RequireValid(profile);

        var payload = new Dictionary<string, string>
        {
            ["profile_kv"] = ProfileKvEncoder.Encode(profile),
            ["profile_json"] = ProfileJson.Serialize(profile),
            ["mode"] = wipe.Mode ?? "standard",
        };
        if (wipe.WipePackages is { Count: > 0 }) payload["wipe_packages"] = string.Join(',', wipe.WipePackages);
        if (wipe.UninstallPackages is { Count: > 0 }) payload["uninstall_packages"] = string.Join(',', wipe.UninstallPackages);
        if (proxyAction == ProxyAction.Clear) payload["proxy_action"] = "clear";
        else if (proxyAction == ProxyAction.Replace) payload["proxy_action"] = "replace";
        if (proxySpec != null)
        {
            payload["scheme"] = proxySpec.Scheme;
            payload["host"] = proxySpec.Host;
            payload["port"] = proxySpec.Port.ToString();
            if (proxySpec.User != null) payload["user"] = proxySpec.User;
            if (proxySpec.Pass != null) payload["pass"] = proxySpec.Pass;
            payload["fail_closed"] = proxySpec.FailClosed ? "1" : "0";
        }

        // Capture pre-reboot kernel boot_id (best-effort) so WaitForRebootAsync cannot
        // return prematurely from the shutting-down OS before USB actually drops.
        var preRebootBootId = await TryReadBootIdAsync(ct);

        // Send APPLY_AND_REBOOT strictly once (never auto-retry on timeout/disconnect).
        // The daemon may legitimately close the socket mid-reboot; only in-flight
        // transport drop errors are tolerated — a daemon ERR_* response or timeout is never swallowed.
        RpcResponse? response = null;
        try
        {
            response = await SendAsync("APPLY_AND_REBOOT", payload, null, null, ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException)
        {
            // device may close during reboot
        }
        if (response != null && !response.Ok)
        {
            // Graceful fallback when talking to an older daemon build that predates mode="none":
            // apply profile + optional proxy + explicit package wipe/uninstall + clean reboot without touching GMS/accounts.
            if (string.Equals(response.ErrorCode, "ERR_BAD_PAYLOAD", StringComparison.Ordinal) &&
                string.Equals(wipe.Mode, "none", StringComparison.OrdinalIgnoreCase))
            {
                await SetProfileAsync(profile, ct);
                if (proxyAction == ProxyAction.Clear)
                    await ClearProxyAsync(ct);
                else if (proxyAction == ProxyAction.Replace && proxySpec != null)
                    await SetProxyAsync(proxySpec, ct);

                if (wipe.WipePackages is { Count: > 0 })
                    await WipePackagesAsync(wipe.WipePackages, ct);
                if (wipe.UninstallPackages is { Count: > 0 })
                    await UninstallPackagesAsync(wipe.UninstallPackages, ct);

                try
                {
                    await RebootAsync(null, ct);
                }
                catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException)
                {
                    // device may close socket during reboot
                }
            }
            else
            {
                throw new DarkLorRpcException("APPLY_AND_REBOOT", response.ErrorCode ?? "ERR_APPLY_FAILED", $"APPLY_AND_REBOOT rejected: {response.ErrorCode}");
            }
        }
        else if (response != null && string.Equals(response.Data("rebooting"), "false", StringComparison.OrdinalIgnoreCase))
        {
            throw new DarkLorRpcException("APPLY_AND_REBOOT", "ERR_REBOOT_FAILED", "APPLY_AND_REBOOT reported rebooting=false");
        }

        await CloseConnectionAsync(ct);
        _authenticated = false;
        var secret = CurrentSecret ?? throw new InvalidOperationException("secret unavailable");
        onStage?.Invoke("rebooting", "0");
        if (IsDirectTcp)
        {
            await WaitForDirectRebootAndReconnectAsync(secret, bootTimeout, ct, onStage);
        }
        else
        {
            onStage?.Invoke("booting", "0");
            var state = await _transport!.WaitForRebootAsync(_hwSerial, preRebootBootId, bootTimeout, ct);
            if (state != "device") throw new TimeoutException("Device did not return online");
            onStage?.Invoke("booted_preparing", "0");
            await ConnectAndAuthenticateAsync(secret, ct);
        }
    }

    private async Task WaitForDirectRebootAndReconnectAsync(string secretHex, TimeSpan bootTimeout, CancellationToken ct, Action<string, string>? onStage = null)
    {
        var started = DateTimeOffset.UtcNow;
        var deadline = started + bootTimeout;
        // Wait briefly so we don't accidentally reconnect before the kernel tears down TCP during shutdown.
        await Task.Delay(TimeSpan.FromSeconds(5), ct);
        Exception? lastErr = null;
        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            var elapsed = Math.Max(1, (int)(DateTimeOffset.UtcNow - started).TotalSeconds);
            onStage?.Invoke("booting", elapsed.ToString());
            try
            {
                if (_reconnectResolver != null)
                {
                    var resolved = await _reconnectResolver(ct);
                    if (resolved.HasValue)
                    {
                        _directHost = resolved.Value.Host;
                        _directPort = resolved.Value.Port;
                    }
                }
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(TimeSpan.FromSeconds(3));
                await ConnectAndAuthenticateAsync(secretHex, attemptCts.Token);
                onStage?.Invoke("booted_preparing", elapsed.ToString());
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                lastErr = ex;
                await CloseConnectionAsync(CancellationToken.None);
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        throw new TimeoutException($"Device {_hwSerial} did not return online over USB/LAN within {bootTimeout.TotalSeconds:F0}s: {lastErr?.Message}");
    }

    private async Task<string?> TryReadBootIdAsync(CancellationToken ct)
    {
        if (_transport == null) return null;
        try
        {
            var raw = await _transport.ShellAsync(_hwSerial, "cat /proc/sys/kernel/random/boot_id", ct);
            return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or TimeoutException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetStatusAsync(CancellationToken ct)
    {
        var r = await SendAuthed("STATUS", new(), ct);
        EnsureOk(r, "STATUS");
        return r.DataAll();
    }

    public async Task<IReadOnlyDictionary<string, string>> EarlyInitAsync(CancellationToken ct)
    {
        var r = await SendAuthed("EARLY_INIT", new(), ct);
        EnsureOk(r, "EARLY_INIT");
        return r.DataAll();
    }

    public async Task SetProfileAsync(ProfileV1 profile, CancellationToken ct)
    {
        RequireValid(profile);
        var r = await SendAuthed("SET_PROFILE", new()
        {
            ["profile_kv"] = ProfileKvEncoder.Encode(profile),
            ["profile_json"] = ProfileJson.Serialize(profile),
        }, ct);
        EnsureOk(r, "SET_PROFILE");
    }

    public async Task WipeCleanAsync(WipeSpec wipe, CancellationToken ct)
    {
        var payload = new Dictionary<string, string> { ["mode"] = wipe.Mode ?? "standard" };
        if (wipe.WipePackages is { Count: > 0 }) payload["wipe_packages"] = string.Join(',', wipe.WipePackages);
        if (wipe.UninstallPackages is { Count: > 0 }) payload["uninstall_packages"] = string.Join(',', wipe.UninstallPackages);
        var r = await SendAuthed("WIPE_CLEAN", payload, ct);
        EnsureOk(r, "WIPE_CLEAN");
    }

    public async Task HotUpdateSimAsync(TelephonyInfo sim, CancellationToken ct)
    {
        var r = await SendAuthed("HOT_UPDATE_SIM", new()
        {
            ["imsi"] = sim.Imsi,
            ["iccid"] = sim.Iccid,
            ["imei"] = sim.Imei0,
            ["phone_number"] = sim.PhoneNumber,
            ["carrier"] = sim.SimOperatorName,
            ["mccmnc"] = sim.SimOperatorNumeric,
        }, ct);
        EnsureOk(r, "HOT_UPDATE_SIM");
    }

    public async Task HotUpdateLocationAsync(LocationInfo loc, CancellationToken ct)
    {
        var r = await SendAuthed("HOT_UPDATE_LOCATION", new()
        {
            ["lat"] = loc.Latitude.ToString("F6", System.Globalization.CultureInfo.InvariantCulture),
            ["lon"] = loc.Longitude.ToString("F6", System.Globalization.CultureInfo.InvariantCulture),
            ["timezone"] = loc.Timezone,
        }, ct);
        EnsureOk(r, "HOT_UPDATE_LOCATION");
    }

    public async Task SetProxyAsync(ProxySpec spec, CancellationToken ct)
    {
        var payload = new Dictionary<string, string>
        {
            ["scheme"] = spec.Scheme, ["host"] = spec.Host, ["port"] = spec.Port.ToString(),
            ["fail_closed"] = spec.FailClosed ? "1" : "0",
        };
        if (spec.User != null) payload["user"] = spec.User;
        if (spec.Pass != null) payload["pass"] = spec.Pass;
        var r = await SendAuthed("SET_PROXY", payload, ct);
        EnsureOk(r, "SET_PROXY");
    }

    public async Task ClearProxyAsync(CancellationToken ct)
    {
        var r = await SendAuthed("CLEAR_PROXY", new(), ct);
        EnsureOk(r, "CLEAR_PROXY");
    }

    public async Task SetKeyboxAsync(Stream keyboxXml, CancellationToken ct)
    {
        var r = await SendAuthed("SET_KEYBOX", new(), ct, streamBody: keyboxXml);
        EnsureOk(r, "SET_KEYBOX");
    }

    public async Task ClearKeyboxAsync(CancellationToken ct)
    {
        var r = await SendAuthed("CLEAR_KEYBOX", new(), ct);
        EnsureOk(r, "CLEAR_KEYBOX");
    }

    public async Task SetPifAsync(string pifJson, CancellationToken ct)
    {
        var r = await SendAuthed("SET_PIF", new() { ["pif_json"] = pifJson }, ct);
        EnsureOk(r, "SET_PIF");
    }

    public async Task SetBatteryAsync(BatteryInfo battery, CancellationToken ct)
    {
        var r = await SendAuthed("SET_BATTERY", new()
        {
            ["level"] = battery.LevelStart.ToString(),
            ["drain_pct_per_hour"] = battery.DrainPctPerHour.ToString(),
            ["temp_decidegc"] = battery.TempDecidegc.ToString(),
            ["voltage_mv"] = battery.VoltageMv.ToString(),
            ["hide_usb_charging"] = battery.HideUsbCharging ? "1" : "0",
        }, ct);
        EnsureOk(r, "SET_BATTERY");
    }

    // Fail-closed BACKUP_STREAM: rejects explicit daemon BACKUP_UNAVAILABLE,
    // 0-byte streams, truncated streams, missing format/sha256 proof, or SHA-256 mismatch.
    public async Task<BackupStreamProof> BackupStreamAsync(BackupRequest request, Stream dest, CancellationToken ct)
    {
        var payload = new Dictionary<string, string>();
        if (request.Packages is { Count: > 0 }) payload["packages"] = string.Join(',', request.Packages);

        using var hashingDest = new HashingWriteStream(dest);
        var r = await SendAuthed("BACKUP_STREAM", payload, ct, bodyDest: hashingDest);
        EnsureOk(r, "BACKUP_STREAM");

        if (r.StreamBytes <= 0 || hashingDest.BytesWritten <= 0)
            throw new InvalidDataException("BACKUP_EMPTY_STREAM");
        if (hashingDest.BytesWritten != r.StreamBytes)
            throw new EndOfStreamException("BACKUP_TRUNCATED_STREAM");

        var format = r.Data("format");
        var expectedSha = r.Data("sha256");
        if (!string.Equals(format, "darklor-v1", StringComparison.Ordinal) || !IsSha256Hex(expectedSha))
            throw new InvalidDataException("BACKUP_MISSING_INTEGRITY_PROOF");

        var actualSha = hashingDest.GetHashHex();
        if (!FixedTimeHexEquals(actualSha, expectedSha!))
            throw new InvalidDataException("BACKUP_INTEGRITY_MISMATCH");

        return new BackupStreamProof(hashingDest.BytesWritten, actualSha, format!);
    }

    // Fail-closed RESTORE_STREAM: rejects empty archives, daemon RESTORE_UNAVAILABLE,
    // and legacy flag-only OK responses lacking verified=true + matching SHA-256 proof.
    public async Task<RestoreStreamProof> RestoreStreamAsync(Stream archive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (!archive.CanSeek)
            throw new ArgumentException("RESTORE_STREAM requires a seekable archive stream.", nameof(archive));

        var startPos = archive.Position;
        var length = archive.Length - startPos;
        if (length <= 0)
            throw new InvalidDataException("RESTORE_EMPTY_ARCHIVE");

        string sentSha;
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buf = new byte[64 * 1024];
            int n;
            while ((n = await archive.ReadAsync(buf, ct)) > 0)
            {
                hasher.AppendData(buf, 0, n);
            }
            sentSha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        archive.Position = startPos;

        var r = await SendAuthed("RESTORE_STREAM", new(), ct, streamBody: archive);
        EnsureOk(r, "RESTORE_STREAM");

        var restored = r.Data("restored");
        var verified = r.Data("verified");
        var remoteSha = r.Data("sha256");
        if (!string.Equals(restored, "true", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(verified, "true", StringComparison.OrdinalIgnoreCase) ||
            !IsSha256Hex(remoteSha) ||
            !FixedTimeHexEquals(sentSha, remoteSha!))
        {
            throw new InvalidDataException("RESTORE_UNVERIFIED");
        }

        return new RestoreStreamProof(length, sentSha);
    }

    public async Task<string?> RunSelfAuditAsync(CancellationToken ct)
    {
        var r = await SendAuthed("RUN_SELF_AUDIT", new(), ct);
        EnsureOk(r, "RUN_SELF_AUDIT");
        return r.Data("audit");
    }

    public async Task<IReadOnlyDictionary<string, string>> RunSelfAuditDataAsync(CancellationToken ct)
    {
        var r = await SendAuthed("RUN_SELF_AUDIT", new(), ct);
        EnsureOk(r, "RUN_SELF_AUDIT");
        return r.DataAll();
    }

    public async Task<IReadOnlyList<string>> ListPackagesAsync(bool includeSystem, CancellationToken ct)
    {
        var r = await SendAuthed("LIST_PACKAGES", new()
        {
            ["scope"] = includeSystem ? "all" : "third_party",
        }, ct);
        EnsureOk(r, "LIST_PACKAGES");
        var raw = r.Data("packages") ?? string.Empty;
        return raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<string> InstallApkAsync(Stream apkStream, CancellationToken ct)
    {
        var r = await SendAuthed("INSTALL_APK", new(), ct, streamBody: apkStream);
        EnsureOk(r, "INSTALL_APK");
        return r.Data("output") ?? "Success";
    }

    public async Task<IReadOnlyDictionary<string, string>> UninstallPackagesAsync(IReadOnlyList<string> packages, CancellationToken ct)
    {
        var r = await SendAuthed("UNINSTALL_PACKAGE", new()
        {
            ["packages"] = string.Join(',', packages),
        }, ct);
        EnsureOk(r, "UNINSTALL_PACKAGE");
        return r.DataAll();
    }

    public async Task<IReadOnlyDictionary<string, string>> WipePackagesAsync(IReadOnlyList<string> packages, CancellationToken ct)
    {
        var r = await SendAuthed("WIPE_PACKAGE", new()
        {
            ["packages"] = string.Join(',', packages),
        }, ct);
        EnsureOk(r, "WIPE_PACKAGE");
        return r.DataAll();
    }

    public async Task<string> PushFileAsync(string filename, Stream content, string? destDir, CancellationToken ct)
    {
        var payload = new Dictionary<string, string> { ["filename"] = filename };
        if (!string.IsNullOrWhiteSpace(destDir)) payload["dest_dir"] = destDir;
        var r = await SendAuthed("PUSH_FILE", payload, ct, streamBody: content);
        EnsureOk(r, "PUSH_FILE");
        return r.Data("path") ?? filename;
    }

    public async Task InputTextAsync(string text, bool useBase64, CancellationToken ct)
    {
        var payload = useBase64
            ? new Dictionary<string, string> { ["text_b64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) }
            : new Dictionary<string, string> { ["text"] = text };
        var r = await SendAuthed("INPUT_TEXT", payload, ct);
        EnsureOk(r, "INPUT_TEXT");
    }

    public async Task OpenUrlAsync(string url, CancellationToken ct)
    {
        var r = await SendAuthed("OPEN_URL", new() { ["url"] = url }, ct);
        EnsureOk(r, "OPEN_URL");
    }

    public async Task RebootAsync(string? target, CancellationToken ct)
    {
        var payload = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(target)) payload["target"] = target;
        var r = await SendAuthed("REBOOT", payload, ct);
        EnsureOk(r, "REBOOT");
    }

    public async Task<IReadOnlyDictionary<string, string>> SetAdbModeAsync(string mode, CancellationToken ct)
    {
        var r = await SendAuthed("SET_ADB_MODE", new() { ["mode"] = mode }, ct);
        EnsureOk(r, "SET_ADB_MODE");
        return r.DataAll();
    }

    public async Task SetHideDevOptionsAsync(bool hide, CancellationToken ct)
    {
        var r = await SendAuthed("SET_HIDE_DEV_OPTIONS", new() { ["enabled"] = hide ? "1" : "0" }, ct);
        EnsureOk(r, "SET_HIDE_DEV_OPTIONS");
    }

    public async Task StartScreenStreamAsync(
        uint scid,
        int maxSize = 720,
        int maxFps = 30,
        int videoBitRate = 4_000_000,
        bool control = true,
        bool stayAwake = true,
        bool powerOn = true,
        CancellationToken ct = default)
    {
        var r = await SendAuthed("START_SCREEN_STREAM", new()
        {
            ["scid"] = $"{scid:x8}",
            ["max_size"] = maxSize.ToString(),
            ["max_fps"] = maxFps.ToString(),
            ["video_bit_rate"] = videoBitRate.ToString(),
            ["control"] = control ? "1" : "0",
            ["stay_awake"] = stayAwake ? "1" : "0",
            ["power_on"] = powerOn ? "1" : "0",
        }, ct);
        EnsureOk(r, "START_SCREEN_STREAM");
    }

    public async Task StopScreenStreamAsync(CancellationToken ct = default)
    {
        var r = await SendAuthed("STOP_SCREEN_STREAM", new(), ct);
        EnsureOk(r, "STOP_SCREEN_STREAM");
    }

    // Attaches this authenticated TCP connection to scrcpy_<scid> in raw byte-splice mode
    // and transfers ownership of the underlying TcpClient to the caller.
    public async Task<TcpClient> AttachScreenStreamAsync(uint scid, CancellationToken ct = default)
    {
        var r = await SendAuthed("ATTACH_SCREEN_STREAM", new() { ["scid"] = $"{scid:x8}" }, ct);
        EnsureOk(r, "ATTACH_SCREEN_STREAM");
        var rawClient = _client ?? throw new InvalidOperationException("No active TCP connection to attach");
        _client = null;
        _stream = null;
        _authenticated = false;
        return rawClient;
    }

    private Task<RpcResponse> SendAuthed(string cmd, Dictionary<string, string> payload, CancellationToken ct, Stream? streamBody = null, Stream? bodyDest = null)
    {
        EnsureAuth();
        return SendAsync(cmd, payload, streamBody, bodyDest, ct);
    }

    private static void RequireValid(ProfileV1 profile)
    {
        var validation = ProfileValidator.Validate(profile);
        if (!validation.IsValid)
            throw new ArgumentException($"Profile failed validation: {string.Join("; ", validation.Errors)}");
    }

    private static void EnsureOk(RpcResponse r, string cmd)
    {
        if (!r.Ok)
        {
            var code = string.IsNullOrWhiteSpace(r.ErrorCode) ? $"{cmd}_FAILED" : r.ErrorCode!;
            throw new DarkLorRpcException(cmd, code);
        }
    }

    private static bool IsSha256Hex(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != 64) return false;
        foreach (var c in value)
        {
            var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    private static bool FixedTimeHexEquals(string a, string b)
    {
        if (a.Length != b.Length) return false;
        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(a.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(b.ToLowerInvariant()));
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        _client = new TcpClient { NoDelay = true };
        if (IsDirectTcp)
        {
            await _client.ConnectAsync(_directHost!, _directPort, ct);
        }
        else
        {
            _forwardPort = await _transport!.ForwardAsync(_hwSerial, "localfilesystem:/dev/socket/darklord", ct);
            await _client.ConnectAsync("127.0.0.1", _forwardPort, ct);
        }
        _stream = _client.GetStream();
    }

    private async Task CloseConnectionAsync(CancellationToken ct)
    {
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
        if (_forwardPort != 0 && _transport != null)
        {
            try { await _transport.RemoveForwardAsync(_hwSerial, _forwardPort, ct); } catch { }
            _forwardPort = 0;
        }
    }

    private async Task<RpcResponse> SendAsync(string cmd, Dictionary<string, string> payload, Stream? streamBody, Stream? bodyDest, CancellationToken ct)
    {
        var id = $"h{Interlocked.Increment(ref _requestSeq):x8}";
        // stream_bytes is mandatory on the daemon wire contract — DecodeRequest
        // rejects frames missing it. Always send it, even zero.
        long streamLen = streamBody == null ? 0L : (streamBody.Length - streamBody.Position);
        object header = new { id, cmd, payload, stream_bytes = streamLen };

        using var timeoutCts = RpcTimeout.HasValue
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        if (timeoutCts != null) timeoutCts.CancelAfter(RpcTimeout!.Value);
        var effectiveCt = timeoutCts?.Token ?? ct;

        try
        {
            await RpcFraming.WriteAsync(_stream!, header, streamBody, effectiveCt);
            return await RpcFraming.ReadAsync(_stream!, bodyDest, effectiveCt);
        }
        catch (OperationCanceledException) when (timeoutCts != null && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"{cmd} timed out after {RpcTimeout!.Value.TotalMilliseconds:F0}ms");
        }
    }

    private void EnsureAuth()
    {
        if (!_authenticated) throw new InvalidOperationException("Not authenticated");
    }

    public async ValueTask DisposeAsync()
    {
        try { await CloseConnectionAsync(CancellationToken.None); } catch { }
    }

    private sealed class HashingWriteStream : Stream
    {
        private readonly Stream _inner;
        private readonly IncrementalHash _hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public long BytesWritten { get; private set; }

        public HashingWriteStream(Stream inner) => _inner = inner;

        public string GetHashHex() => Convert.ToHexString(_hasher.GetHashAndReset()).ToLowerInvariant();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => BytesWritten;
        public override long Position { get => BytesWritten; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => _inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _hasher.AppendData(buffer, offset, count);
            _inner.Write(buffer, offset, count);
            BytesWritten += count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hasher.AppendData(buffer.Span);
            await _inner.WriteAsync(buffer, cancellationToken);
            BytesWritten += buffer.Length;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            _hasher.AppendData(buffer, offset, count);
            BytesWritten += count;
            return _inner.WriteAsync(buffer, offset, count, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _hasher.Dispose();
            base.Dispose(disposing);
        }
    }
}

public sealed record BackupRequest
{
    public IReadOnlyList<string>? Packages { get; init; }
}
