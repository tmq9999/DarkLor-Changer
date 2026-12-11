using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;

namespace DarkLor.Core.Rpc;

public sealed class DarkLorRpcClient : IAsyncDisposable
{
    private readonly IAdbTransport _transport;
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

    public string? CurrentSecret { get; private set; }

    public async Task ConnectAndAuthenticateAsync(string secretHex, CancellationToken ct)
    {
        await ConnectAsync(ct);
        CurrentSecret = secretHex;
        var challenge = await SendAsync("AUTH_CHALLENGE", new Dictionary<string, string>(), null, null, ct);
        var nonce = challenge.Data("nonce") ?? throw new InvalidOperationException("daemon returned no nonce");
        var hmac = Convert.ToHexString(new HMACSHA256(Convert.FromHexString(secretHex)).ComputeHash(Encoding.ASCII.GetBytes(nonce))).ToLowerInvariant();
        var verify = await SendAsync("AUTH_VERIFY", new Dictionary<string, string> { ["hmac"] = hmac }, null, null, ct);
        if (!verify.Ok) throw new InvalidOperationException($"AUTH failed: {verify.ErrorCode}");
        _authenticated = true;
    }

    public async Task ApplyAndRebootAsync(ProfileV1 profile, WipeSpec wipe, ProxyAction proxyAction, ProxySpec? proxySpec, TimeSpan bootTimeout, CancellationToken ct)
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

        // The daemon may legitimately close the socket mid-reboot; only in-flight
        // transport errors are tolerated — a daemon ERR_* response is never swallowed.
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
            throw new InvalidOperationException($"APPLY_AND_REBOOT rejected: {response.ErrorCode}");

        await CloseConnectionAsync(ct);
        var state = await _transport.WaitForDeviceAsync(_hwSerial, bootTimeout, ct);
        if (state != "device") throw new TimeoutException("Device did not return online");
        _authenticated = false;
        await ConnectAndAuthenticateAsync(CurrentSecret ?? throw new InvalidOperationException("secret unavailable"), ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetStatusAsync(CancellationToken ct)
    {
        var r = await SendAuthed("STATUS", new(), ct);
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

    public async Task BackupStreamAsync(BackupRequest request, Stream dest, CancellationToken ct)
    {
        var payload = new Dictionary<string, string>();
        if (request.Packages is { Count: > 0 }) payload["packages"] = string.Join(',', request.Packages);
        var r = await SendAuthed("BACKUP_STREAM", payload, ct, bodyDest: dest);
        EnsureOk(r, "BACKUP_STREAM");
    }

    public async Task RestoreStreamAsync(Stream archive, CancellationToken ct)
    {
        var r = await SendAuthed("RESTORE_STREAM", new(), ct, streamBody: archive);
        EnsureOk(r, "RESTORE_STREAM");
    }

    public async Task<string?> RunSelfAuditAsync(CancellationToken ct)
    {
        var r = await SendAuthed("RUN_SELF_AUDIT", new(), ct);
        EnsureOk(r, "RUN_SELF_AUDIT");
        return r.Data("audit");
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
        if (!r.Ok) throw new InvalidOperationException($"{cmd} failed: {r.ErrorCode}");
    }

    private async Task ConnectAsync(CancellationToken ct)
    {
        _forwardPort = await _transport.ForwardAsync(_hwSerial, "localfilesystem:/dev/socket/darklord", ct);
        _client = new TcpClient();
        await _client.ConnectAsync("127.0.0.1", _forwardPort, ct);
        _stream = _client.GetStream();
    }

    private async Task CloseConnectionAsync(CancellationToken ct)
    {
        try { _stream?.Dispose(); } catch { }
        try { _client?.Dispose(); } catch { }
        _stream = null;
        _client = null;
        if (_forwardPort != 0)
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
        object header = streamBody == null
            ? new { id, cmd, payload, stream_bytes = 0L }
            : new { id, cmd, payload, stream_bytes = streamBody.Length };
        await RpcFraming.WriteAsync(_stream!, header, streamBody, ct);
        return await RpcFraming.ReadAsync(_stream!, bodyDest, ct);
    }

    private void EnsureAuth()
    {
        if (!_authenticated) throw new InvalidOperationException("Not authenticated");
    }

    public async ValueTask DisposeAsync()
    {
        try { await CloseConnectionAsync(CancellationToken.None); } catch { }
    }
}

public sealed record BackupRequest
{
    public IReadOnlyList<string>? Packages { get; init; }
}
