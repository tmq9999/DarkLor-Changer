using System.Net.Sockets;
using System.Text.Json;
using DarkLor.Core.Adb;
using DarkLor.Core.Models;
using DarkLor.Core.Profiles;
using DarkLor.Core.Rpc;
using DarkLor.Core.Transport;

namespace DarkLor.Core.Devices;

// Resolves a device serial to an authenticated DarkLorRpcClient and runs
// daemon RPC operations through it. Prefers Zero-ADB USB-Direct -> LAN fallback,
// falling back to legacy ADB transport when no direct endpoint is registered.
public sealed class DeviceBackend
{
    private readonly Func<string, IAdbTransport> _transportFactory;
    private readonly string _secretHex;
    private readonly DeviceEndpointRegistry _registry;
    private readonly IDirectDeviceScanner? _directScanner;
    private readonly DeviceJobCoordinator _coordinator = new();

    public TimeSpan? RpcTimeout { get; set; }

    public DeviceBackend(
        Func<string, IAdbTransport> transportFactory,
        string secretHex,
        DeviceEndpointRegistry? registry = null,
        IDirectDeviceScanner? directScanner = null)
    {
        _transportFactory = transportFactory;
        _secretHex = secretHex;
        _registry = registry ?? new DeviceEndpointRegistry();
        _directScanner = directScanner;
    }

    public DeviceEndpointRegistry Registry => _registry;

    public DeviceEndpoint? GetEndpoint(string serial) =>
        _registry.TryGet(serial, out var ep) ? ep : null;

    public async Task<DarkLorRpcClient> ConnectAsync(string serial, CancellationToken ct)
    {
        // Try USB-Direct first, then automatic LAN failover if USB was unplugged.
        if (_registry.TryGet(serial, out var ep) && ep is { IsDirectTcp: true })
        {
            try
            {
                return await ConnectDirectAsync(ep.Host!, ep.Port, serial, ct);
            }
            catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
            {
                // Automatic failover: USB-Direct -> known LAN IP -> fresh UDP LAN discovery.
                if (ep.Transport == DeviceTransportKind.UsbDirect &&
                    !string.IsNullOrWhiteSpace(ep.LanIp) &&
                    !string.Equals(ep.LanIp, ep.Host, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var lanClient = await ConnectDirectAsync(ep.LanIp, ep.Port, serial, ct);
                        _registry.ForceSet(ep with { Transport = DeviceTransportKind.Lan, Host = ep.LanIp });
                        return lanClient;
                    }
                    catch
                    {
                        // Continue to fresh discovery fallback.
                    }
                }

                var refreshed = await TryRediscoverDirectAsync(serial, ct);
                if (refreshed is { IsDirectTcp: true })
                {
                    var client = await ConnectDirectAsync(refreshed.Host!, refreshed.Port, serial, ct);
                    _registry.ForceSet(refreshed);
                    return client;
                }
                throw;
            }
        }

        // Legacy ADB transport fallback
        var adbClient = new DarkLorRpcClient(_transportFactory(serial), serial)
        {
            RpcTimeout = RpcTimeout,
        };
        await adbClient.ConnectAndAuthenticateAsync(_secretHex, ct);
        return adbClient;
    }

    private async Task<DarkLorRpcClient> ConnectDirectAsync(string host, int port, string serial, CancellationToken ct)
    {
        var client = new DarkLorRpcClient(host, port, serial, async ct2 =>
        {
            var ep = await TryRediscoverDirectAsync(serial, ct2);
            return ep is { IsDirectTcp: true } ? (ep.Host!, ep.Port) : ((string, int)?)null;
        })
        {
            RpcTimeout = RpcTimeout,
        };
        await client.ConnectAndAuthenticateAsync(_secretHex, ct);
        return client;
    }

    private async Task<DeviceEndpoint?> TryRediscoverDirectAsync(string serial, CancellationToken ct)
    {
        if (_directScanner == null || string.IsNullOrWhiteSpace(_secretHex)) return null;
        try
        {
            var found = await _directScanner.DiscoverAsync(_secretHex, TimeSpan.FromMilliseconds(450), ct);
            return found.FirstOrDefault(e => string.Equals(e.Serial, serial, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    public Task<JobResult> WriteAsync(string serial, string opName, Func<DarkLorRpcClient, CancellationToken, Task> work, CancellationToken ct)
        => _coordinator.TryRunWriteAsync(serial, opName, async ct2 =>
        {
            await using var client = await ConnectAsync(serial, ct2);
            await work(client, ct2);
        }, ct);

    // Executes a single-flight write operation with honest outcome classification:
    // - Daemon ACK without independent readback -> Accepted
    // - In-flight transport drop or timeout -> Unverified (NEVER auto-retried)
    // - Pre-flight or explicit daemon RPC rejection -> Failed
    public Task<OperationResult> ExecuteWriteAsync(string serial, string opName, Func<DarkLorRpcClient, CancellationToken, Task> work, CancellationToken ct)
        => ExecuteOutcomeAsync(serial, opName, async (client, ct2) =>
        {
            await work(client, ct2);
            return OperationResult.Accepted("ACCEPTED");
        }, ct);

    public Task<OperationResult> ExecuteOutcomeAsync(string serial, string opName, Func<DarkLorRpcClient, CancellationToken, Task<OperationResult>> work, CancellationToken ct)
        => _coordinator.TryRunWriteAsync(serial, opName, async ct2 =>
        {
            DarkLorRpcClient client;
            try
            {
                client = await ConnectAsync(serial, ct2);
            }
            catch (DarkLorRpcException ex)
            {
                return OperationResult.Failed(ex.ErrorCode, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException or TimeoutException)
            {
                return OperationResult.Failed("CONNECTION_FAILED", ex.Message);
            }

            await using (client)
            {
                try
                {
                    return await work(client, ct2);
                }
                catch (DarkLorRpcException ex)
                {
                    return OperationResult.Failed(ex.ErrorCode, ex.Message);
                }
                catch (InvalidDataException ex)
                {
                    return OperationResult.Failed(ex.Message, ex.Message);
                }
                catch (ArgumentException ex)
                {
                    return OperationResult.Failed("ERR_BAD_PAYLOAD", ex.Message);
                }
                catch (FileNotFoundException ex)
                {
                    return OperationResult.Failed("FILE_NOT_FOUND", ex.Message);
                }
                catch (TimeoutException ex)
                {
                    return OperationResult.Unverified("WRITE_TIMEOUT", ex.Message);
                }
                catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException)
                {
                    return OperationResult.Unverified("TRANSPORT_DISCONNECTED", ex.Message);
                }
            }
        }, ct);

    // Applies profile + wipe + proxy once, waits for reboot/re-auth, and requires
    // post-reboot proof (STATUS profile_loaded=true + EARLY_INIT pushed=true +
    // expected identity match) before reporting Verified. Never auto-retries writes.
    public Task<OperationResult> ChangeAndVerifyAsync(
        string serial,
        ProfileV1 profile,
        WipeSpec wipe,
        ProxyAction proxyAction,
        ProxySpec? proxySpec,
        TimeSpan bootTimeout,
        IProgress<ChangeStepProgress>? progress = null,
        CancellationToken ct = default)
    {
        var validation = ProfileValidator.Validate(profile);
        if (!validation.IsValid)
        {
            return Task.FromResult(OperationResult.Failed("ERR_BAD_PROFILE", string.Join("; ", validation.Errors)));
        }

        return _coordinator.TryRunWriteAsync(serial, "change", async ct2 =>
        {
            progress?.Report(new ChangeStepProgress("connect", "Connecting to daemon..."));
            DarkLorRpcClient client;
            try
            {
                client = await ConnectAsync(serial, ct2);
            }
            catch (DarkLorRpcException ex)
            {
                return OperationResult.Failed(ex.ErrorCode, ex.Message);
            }
            catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException or TimeoutException)
            {
                return OperationResult.Failed("CONNECTION_FAILED", ex.Message);
            }

            await using (client)
            {
                progress?.Report(new ChangeStepProgress("apply_reboot", "Applying profile and rebooting..."));
                try
                {
                    await client.ApplyAndRebootAsync(
                        profile,
                        wipe,
                        proxyAction,
                        proxySpec,
                        bootTimeout,
                        ct2,
                        (stage, detail) => progress?.Report(new ChangeStepProgress(stage, detail)));
                }
                catch (DarkLorRpcException ex)
                {
                    return OperationResult.Failed(ex.ErrorCode, ex.Message);
                }
                catch (TimeoutException ex)
                {
                    return OperationResult.Unverified("REBOOT_TIMEOUT", ex.Message);
                }
                catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException)
                {
                    return OperationResult.Unverified("DEVICE_DISCONNECTED", ex.Message);
                }

                // Step 1: Post-reboot STATUS readback
                progress?.Report(new ChangeStepProgress("verify_status", "Reading post-reboot STATUS..."));
                IReadOnlyDictionary<string, string> status;
                try
                {
                    status = await client.GetStatusAsync(ct2);
                }
                catch (DarkLorRpcException ex)
                {
                    return OperationResult.Failed(ex.ErrorCode, ex.Message);
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or SocketException or EndOfStreamException)
                {
                    return OperationResult.Unverified("READBACK_DISCONNECTED", ex.Message);
                }

                if (!status.TryGetValue("profile_loaded", out var loaded) ||
                    !string.Equals(loaded, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return OperationResult.Unverified("PROFILE_NOT_LOADED", "Post-reboot STATUS reported profile_loaded!=true", status);
                }

                // Step 2: Post-reboot EARLY_INIT readback
                progress?.Report(new ChangeStepProgress("verify_early_init", "Verifying post-reboot EARLY_INIT..."));
                IReadOnlyDictionary<string, string> earlyInit;
                try
                {
                    earlyInit = await client.EarlyInitAsync(ct2);
                }
                catch (DarkLorRpcException ex)
                {
                    return OperationResult.Failed(ex.ErrorCode, ex.Message);
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or SocketException or EndOfStreamException)
                {
                    return OperationResult.Unverified("EARLY_INIT_DISCONNECTED", ex.Message, status);
                }

                var evidence = MergeEvidence(status, earlyInit);
                if (!earlyInit.TryGetValue("pushed", out var pushed) ||
                    !string.Equals(pushed, "true", StringComparison.OrdinalIgnoreCase))
                {
                    var stage = earlyInit.TryGetValue("stage", out var st) ? st : "unknown";
                    return OperationResult.Unverified("EARLY_INIT_NOT_PUSHED", $"Post-reboot EARLY_INIT pushed!=true (stage={stage})", evidence);
                }

                // Step 3: Expected identity match proof (from STATUS fields or adb shell getprop fallback)
                progress?.Report(new ChangeStepProgress("verify_identity", "Verifying post-reboot identity..."));
                var identityCheck = await VerifyIdentityAsync(serial, profile, status, evidence, ct2);
                if (identityCheck != null)
                {
                    return identityCheck;
                }

                progress?.Report(new ChangeStepProgress("verified", "Verified"));
                return OperationResult.Verified("VERIFIED", evidence);
            }
        }, ct);
    }

    public Task<OperationResult> RunSelfAuditAsync(string serial, CancellationToken ct = default)
        => ExecuteOutcomeAsync(serial, "audit", async (client, ct2) =>
        {
            var data = await client.RunSelfAuditDataAsync(ct2);
            if (data.TryGetValue("status", out var status) &&
                string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            {
                var err = data.TryGetValue("error", out var reason) && !string.IsNullOrWhiteSpace(reason)
                    ? reason
                    : "ERR_AUDIT_FAILED";
                return OperationResult.Failed("ERR_AUDIT_FAILED", err, data);
            }

            if (!data.TryGetValue("audit", out var audit) ||
                string.IsNullOrWhiteSpace(audit) ||
                string.Equals(audit.Trim(), "pending", StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Unverified("AUDIT_PENDING", "Self-audit is pending or missing report", data);
            }

            try
            {
                using var doc = JsonDocument.Parse(audit);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return OperationResult.Unverified("AUDIT_INVALID_PAYLOAD", "Self-audit did not return a JSON object", data);
                }
                if (doc.RootElement.TryGetProperty("error", out var errProp) &&
                    errProp.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(errProp.GetString()))
                {
                    return OperationResult.Failed("ERR_AUDIT_FAILED", errProp.GetString()!, data);
                }
            }
            catch (JsonException)
            {
                return OperationResult.Unverified("AUDIT_UNPARSEABLE", "Self-audit returned non-JSON report", data);
            }

            return OperationResult.Verified("VERIFIED", data);
        }, ct);

    public async Task<IReadOnlyDictionary<string, string>> StatusAsync(string serial, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.GetStatusAsync(ct);
    }

    public async Task<IReadOnlyList<string>> ListPackagesAsync(string serial, bool includeSystem, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.ListPackagesAsync(includeSystem, ct);
    }

    public async Task<string> InstallApkFileAsync(string serial, string localApkPath, CancellationToken ct)
    {
        await using var fs = File.OpenRead(localApkPath);
        await using var client = await ConnectAsync(serial, ct);
        return await client.InstallApkAsync(fs, ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> UninstallPackagesAsync(string serial, IReadOnlyList<string> packages, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.UninstallPackagesAsync(packages, ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> WipePackagesAsync(string serial, IReadOnlyList<string> packages, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.WipePackagesAsync(packages, ct);
    }

    public async Task<string> PushFileAsync(string serial, string localPath, string? remoteFileName = null, string? destDir = null, CancellationToken ct = default)
    {
        var name = string.IsNullOrWhiteSpace(remoteFileName) ? Path.GetFileName(localPath) : remoteFileName;
        await using var fs = File.OpenRead(localPath);
        await using var client = await ConnectAsync(serial, ct);
        return await client.PushFileAsync(name, fs, destDir, ct);
    }

    public async Task InputTextAsync(string serial, string text, bool useBase64, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        await client.InputTextAsync(text, useBase64, ct);
    }

    public async Task OpenUrlAsync(string serial, string url, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        await client.OpenUrlAsync(url, ct);
    }

    public async Task RebootAsync(string serial, string? target = null, CancellationToken ct = default)
    {
        await using var client = await ConnectAsync(serial, ct);
        await client.RebootAsync(target, ct);
    }

    public async Task<IReadOnlyDictionary<string, string>> SetAdbModeAsync(string serial, string mode, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        return await client.SetAdbModeAsync(mode, ct);
    }

    public async Task SetHideDevOptionsAsync(string serial, bool hide, CancellationToken ct)
    {
        await using var client = await ConnectAsync(serial, ct);
        await client.SetHideDevOptionsAsync(hide, ct);
    }

    // Legacy adb transport fallback for older ROM builds.
    public IAdbTransport TransportFor(string serial) => _transportFactory(serial);

    private async Task<OperationResult?> VerifyIdentityAsync(
        string serial,
        ProfileV1 profile,
        IReadOnlyDictionary<string, string> status,
        Dictionary<string, string> evidence,
        CancellationToken ct)
    {
        var hasIdentityField = false;

        if (status.TryGetValue("profile_id", out var observedProfileId) && !string.IsNullOrWhiteSpace(observedProfileId))
        {
            hasIdentityField = true;
            if (!string.Equals(observedProfileId, profile.Meta.ProfileId, StringComparison.Ordinal))
            {
                return OperationResult.Unverified(
                    "IDENTITY_MISMATCH",
                    $"Expected profile_id '{profile.Meta.ProfileId}', observed '{observedProfileId}'",
                    evidence);
            }
        }

        string? observedModel = null;
        if (status.TryGetValue("model", out var m) && !string.IsNullOrWhiteSpace(m)) observedModel = m;
        else if (status.TryGetValue("build_model", out var bm) && !string.IsNullOrWhiteSpace(bm)) observedModel = bm;

        if (observedModel != null)
        {
            hasIdentityField = true;
            if (!string.Equals(observedModel, profile.Build.Model, StringComparison.Ordinal))
            {
                return OperationResult.Unverified(
                    "IDENTITY_MISMATCH",
                    $"Expected model '{profile.Build.Model}', observed '{observedModel}'",
                    evidence);
            }
        }

        if (status.TryGetValue("brand", out var observedBrand) && !string.IsNullOrWhiteSpace(observedBrand))
        {
            if (!string.Equals(observedBrand, profile.Build.Brand, StringComparison.OrdinalIgnoreCase))
            {
                return OperationResult.Unverified(
                    "IDENTITY_MISMATCH",
                    $"Expected brand '{profile.Build.Brand}', observed '{observedBrand}'",
                    evidence);
            }
        }

        if (status.TryGetValue("fingerprint", out var observedFp) && !string.IsNullOrWhiteSpace(observedFp))
        {
            hasIdentityField = true;
            if (!string.Equals(observedFp, profile.Build.Fingerprint, StringComparison.Ordinal))
            {
                return OperationResult.Unverified(
                    "IDENTITY_MISMATCH",
                    $"Expected fingerprint '{profile.Build.Fingerprint}', observed '{observedFp}'",
                    evidence);
            }
        }

        if (hasIdentityField)
        {
            return null;
        }

        // Fallback when talking to an older daemon that omits identity keys in STATUS:
        // attempt adb shell getprop ro.product.model readback. If unsupported/empty, fail closed to Unverified.
        try
        {
            var shellModel = (await _transportFactory(serial).ShellAsync(serial, "getprop ro.product.model", ct)).Trim();
            if (!string.IsNullOrWhiteSpace(shellModel))
            {
                evidence["observed_shell_model"] = shellModel;
                if (string.Equals(shellModel, profile.Build.Model, StringComparison.Ordinal))
                {
                    return null;
                }
                return OperationResult.Unverified(
                    "IDENTITY_MISMATCH",
                    $"Expected model '{profile.Build.Model}', observed shell prop '{shellModel}'",
                    evidence);
            }
        }
        catch (NotSupportedException)
        {
            // Transport has no shell readback; fall through to Unverified.
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or InvalidOperationException)
        {
            return OperationResult.Unverified("IDENTITY_READBACK_FAILED", ex.Message, evidence);
        }

        return OperationResult.Unverified("IDENTITY_PROOF_MISSING", "Reconnected without expected identity readback proof", evidence);
    }

    private static Dictionary<string, string> MergeEvidence(
        IReadOnlyDictionary<string, string> status,
        IReadOnlyDictionary<string, string> earlyInit)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in status) merged[$"status.{k}"] = v;
        foreach (var (k, v) in earlyInit) merged[$"early_init.{k}"] = v;
        return merged;
    }
}
