using System.Diagnostics;
using DarkLor.Api.Models;
using DarkLor.Api.Routes;
using DarkLor.Core.Automation;
using DarkLor.Core.Backup;
using DarkLor.Core.Catalog;
using DarkLor.Core.Devices;
using DarkLor.Core.Integrity;
using DarkLor.Core.Models;
using DarkLor.Core.Offer;
using DarkLor.Core.Profiles;
using DarkLor.Core.Proxy;
using DarkLor.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DarkLor.Api;

public sealed class DarkLorApiServer : IAsyncDisposable
{
    private readonly int _port;
    private readonly DeviceBackend? _backend;
    private readonly BackupManager? _backupManager;
    private readonly ProfileCoherenceGenerator _generator;
    private readonly CatalogRepository _catalog;
    private readonly ProxyGeoService _geoService = new();
    private readonly KeyboxInspector _keyboxInspector;
    private readonly OfferLinkService? _offerLinks;
    private readonly bool _ownsKeyboxInspector;
    private WebApplication? _app;
    public Uri BaseAddress { get; private set; } = new("http://127.0.0.1:0");
    public string? LastWipeMode { get; private set; }
    public string? LastSdkMode { get; private set; }
    public ProfileV1? LastGeneratedProfile { get; private set; }
    public OperationOutcome? LastOutcome { get; private set; }
    public TimeSpan BootTimeout { get; set; } = TimeSpan.FromMinutes(3);

    public DarkLorApiServer(int port, DeviceBackend? backend = null, CatalogRepository? catalog = null, BackupManager? backupManager = null, KeyboxInspector? keyboxInspector = null)
    {
        _port = port;
        _backend = backend;
        _backupManager = backupManager;
        _catalog = catalog ?? new CatalogRepository();
        _generator = new ProfileCoherenceGenerator(_catalog);
        _keyboxInspector = keyboxInspector ?? new KeyboxInspector();
        _ownsKeyboxInspector = keyboxInspector == null;
        _offerLinks = backend != null ? new OfferLinkService(backend) : null;
    }

    private static string Serial(HttpRequest req) => req.Query["serial"].ToString();

    private static ApiResultDto Ok(string name, string msg, Stopwatch sw, string outcome = "verified")
        => new(name, true, msg, sw.ElapsedMilliseconds, outcome);

    private static ApiResultDto Fail(string name, string msg, Stopwatch sw, string outcome = "failed")
        => new(name, false, msg, sw.ElapsedMilliseconds, outcome);

    private ApiResultDto FromOutcome(string name, OperationResult result, Stopwatch sw, string? verifiedMessageOverride = null)
    {
        LastOutcome = result.Outcome;
        return result.Outcome switch
        {
            OperationOutcome.Verified => new ApiResultDto(name, true, verifiedMessageOverride ?? "VERIFIED", sw.ElapsedMilliseconds, "verified"),
            OperationOutcome.Accepted => new ApiResultDto(name, true, "ACCEPTED", sw.ElapsedMilliseconds, "accepted"),
            OperationOutcome.Unverified => new ApiResultDto(name, false, $"UNVERIFIED:{result.ErrorCode ?? "NO_PROOF"}", sw.ElapsedMilliseconds, "unverified"),
            _ => new ApiResultDto(name, false, result.ErrorCode ?? result.Message, sw.ElapsedMilliseconds, "failed"),
        };
    }

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{_port}");
        _app = builder.Build();
        MapRoutes(_app);
        await _app.StartAsync();
        BaseAddress = new Uri(_app.Urls.First());
    }

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/test", () => new ApiResultDto("TEST", true, "OK", 1, "verified"));
        app.MapGet("/status", StatusEndpoint);
        app.MapGet("/change", ChangeEndpoint);
        app.MapGet("/changesimonly", ChangeSimOnlyEndpoint);
        app.MapGet("/changelocationonly", ChangeLocationOnlyEndpoint);
        app.MapGet("/setproxy", SetProxyEndpoint);
        app.MapGet("/clearproxy", (HttpRequest req) => WriteOp(req, "CLEARPROXY", (client, ct) => client.ClearProxyAsync(ct)));
        app.MapGet("/setsocks", SetSocksEndpoint);
        app.MapGet("/clearsocks", (HttpRequest req) => WriteOp(req, "CLEARSOCKS", (client, ct) => client.ClearProxyAsync(ct)));
        app.MapGet("/audit", AuditEndpoint);
        app.MapGet("/setpif", (HttpRequest req) => WriteOp(req, "SETPIF", (client, ct) =>
            client.SetPifAsync(req.Query["json"].ToString(), ct)));
        app.MapGet("/setkeybox", (HttpRequest req) => WriteOp(req, "SETKEYBOX", async (client, ct) =>
        {
            var path = req.Query["file"].ToString();
            if (!File.Exists(path)) throw new FileNotFoundException("KEYBOX_FILE_NOT_FOUND", path);
            await using var fs = File.OpenRead(path);
            await client.SetKeyboxAsync(fs, ct);
        }));
        app.MapGet("/clearkeybox", (HttpRequest req) => WriteOp(req, "CLEARKEYBOX", (client, ct) => client.ClearKeyboxAsync(ct)));
        app.MapGet("/inspectkeybox", InspectKeyboxEndpoint);
        app.MapGet("/setbattery", (HttpRequest req) => WriteOp(req, "SETBATTERY", async (client, ct) =>
        {
            var q = req.Query;
            var b = new BatteryInfo
            {
                SpoofEnabled = true,
                LevelStart = ParseInt(q["level"], 65),
                DrainPctPerHour = ParseInt(q["drain"], 4),
                TempDecidegc = ParseInt(q["temp"], 300),
                VoltageMv = ParseInt(q["voltage"], 4050),
                HideUsbCharging = q["hide_usb"] == "1" || q["hide_usb"] == "true",
            };
            await client.SetBatteryAsync(b, ct);
        }));
        app.MapGet("/wipe", (HttpRequest req) => WriteOp(req, "WIPE", async (client, ct) =>
        {
            var spec = new WipeSpec
            {
                Mode = req.Query["mode"] == "factory_reset" ? "factory_reset" : "standard",
                WipePackages = SplitCsv(req.Query["packages"]),
                UninstallPackages = SplitCsv(req.Query["uninstall"]),
            };
            await client.WipeCleanAsync(spec, ct);
        }));
        app.MapGet("/getcarrier", GetCarrierEndpoint);
        app.MapGet("/backuponly", BackupOnlyEndpoint);
        app.MapGet("/backup", BackupEndpoint);
        app.MapGet("/restore", RestoreEndpoint);
        app.MapGet("/getlist", GetListEndpoint);
        app.MapGet("/installapp", InstallAppEndpoint);
        app.MapGet("/updateintegrityfix", (HttpRequest req) => WriteOp(req, "UPDATEINTEGRITYFIX", (client, ct) =>
            client.SetPifAsync(req.Query["json"].ToString(), ct)));

        app.MapMiChangerCompatRoutes(this);
        app.MapDarkLorExtensionRoutes(this);
    }

    private async Task StatusEndpoint(HttpRequest req, HttpResponse res)
    {
        var sw = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(Serial(req))) { await res.WriteAsJsonAsync(Fail("STATUS", "MISSING_SERIAL", sw)); return; }
        if (_backend == null) { await res.WriteAsJsonAsync(Fail("STATUS", "DEVICE_BACKEND_UNAVAILABLE", sw)); return; }
        try
        {
            var status = await _backend.StatusAsync(Serial(req), req.HttpContext.RequestAborted);
            if (req.Query["raw"] == "true")
                await res.WriteAsJsonAsync(status);
            else
                await res.WriteAsJsonAsync(Ok("STATUS", string.Join(",", status.Select(p => $"{p.Key}={p.Value}")), sw));
        }
        catch (DarkLorRpcException ex)
        {
            await res.WriteAsJsonAsync(Fail("STATUS", ex.ErrorCode, sw));
        }
        catch (Exception ex)
        {
            await res.WriteAsJsonAsync(Fail("STATUS", ex.Message, sw));
        }
    }

    private async Task<ApiResultDto> AuditEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("AUDIT", "MISSING_SERIAL", sw);
        if (_backend == null) return Fail("AUDIT", "DEVICE_BACKEND_UNAVAILABLE", sw);
        var result = await _backend.RunSelfAuditAsync(serial, req.HttpContext.RequestAborted);
        return FromOutcome("AUDIT", result, sw);
    }

    private async Task<IResult> InspectKeyboxEndpoint(HttpRequest req)
    {
        var path = req.Query["file"].ToString();
        var offline = string.Equals(req.Query["offline"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        var refresh = string.Equals(req.Query["refresh"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        var report = await _keyboxInspector.InspectFileAsync(
            path,
            checkOnlineCrl: !offline,
            forceRefreshCrl: refresh,
            ct: req.HttpContext.RequestAborted);
        return Results.Json(report);
    }

    private async Task<ApiResultDto> ChangeEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("CHANGE", "MISSING_SERIAL", sw);

        var requestedWipe = NullIfEmpty(req.Query["wipe_mode"]);
        LastWipeMode = req.Query["factory_reset"] == "true"
            ? "factory_reset"
            : (requestedWipe is "lite" or "standard" or "deep" or "factory_reset" ? requestedWipe : "standard");

        var sdkModeRaw = NullIfEmpty(req.Query["sdk_mode"]);
        SdkSpoofMode? parsedSdkMode = null;
        if (sdkModeRaw != null)
        {
            if (!ProfileCoherenceGenerator.TryParseSdkSpoofMode(sdkModeRaw, out var parsed))
                return Fail("CHANGE", "INVALID_SDK_MODE", sw);
            parsedSdkMode = parsed;
            LastSdkMode = parsed.ToString();
        }
        else
        {
            LastSdkMode = "StrictMatch";
        }

        if (_backend == null) return Fail("CHANGE", "DEVICE_BACKEND_UNAVAILABLE", sw);

        var filter = new ProfileFilter
        {
            Brand = NullIfEmpty(req.Query["filter_brand"]),
            Model = NullIfEmpty(req.Query["filter_model"]),
            Os = NullIfEmpty(req.Query["filter_os"]),
            SdkSpoofMode = parsedSdkMode,
            CountryIso = FirstNonEmpty(req.Query["filter_country"], "us")!,
            CarrierFilter = ParseCarrierFilter(req.Query["filter_carrier"]),
            CustomCarrier = NullIfEmpty(req.Query["custom_carrier"]),
            Lat = ParseDouble(req.Query["lat"]),
            Lon = ParseDouble(req.Query["long"]),
        };
        var profile = _generator.Generate(filter);
        LastGeneratedProfile = profile;
        LastSdkMode = profile.Build.SdkSpoofMode.ToString();

        // Optional inline proxy: probe it, enrich location to match exit geo, apply in same reboot.
        var proxyRaw = FirstNonEmpty(req.Query["proxy"], req.Query["socks"]);
        ProxySpec? proxySpec = null;
        var action = ProxyAction.Keep;
        if (!string.IsNullOrWhiteSpace(proxyRaw))
        {
            var resolvedProxy = ProxyGeoService.IsDynamicProxyFeedUrl(proxyRaw)
                ? await _geoService.ResolveProxyInputAsync(proxyRaw!, req.HttpContext.RequestAborted)
                : proxyRaw;
            if (!string.IsNullOrWhiteSpace(resolvedProxy))
            {
                var probe = await _geoService.ProbeAndResolveAsync(resolvedProxy!, TimeSpan.FromSeconds(4), req.HttpContext.RequestAborted);
                profile = ProxyGeoService.EnrichFromProbe(profile, probe);
                LastGeneratedProfile = profile;
                proxySpec = ParseProxy(resolvedProxy, "socks5");
                if (proxySpec != null) action = ProxyAction.Replace;
            }
        }
        var wipe = new WipeSpec { Mode = LastWipeMode };
        return await ChangeAsync(serial, profile, wipe, sw, req.HttpContext.RequestAborted, action, proxySpec);
    }

    private Task<ApiResultDto> ChangeSimOnlyEndpoint(HttpRequest req) => WriteOp(req, "CHANGESIMONLY", async (client, ct) =>
    {
        var profile = _generator.Generate(new ProfileFilter
        {
            CountryIso = FirstNonEmpty(req.Query["filter_country"], "us")!,
            CarrierFilter = ParseCarrierFilter(req.Query["filter_carrier"]),
            CustomCarrier = NullIfEmpty(req.Query["custom_carrier"]),
        });
        await client.HotUpdateSimAsync(profile.Telephony, ct);
        if (req.Query["wipe"] == "true")
            await client.WipeCleanAsync(new WipeSpec(), ct);
    });

    private Task<ApiResultDto> ChangeLocationOnlyEndpoint(HttpRequest req) => WriteOp(req, "CHANGELOCATIONONLY", async (client, ct) =>
    {
        var loc = new LocationInfo
        {
            Enabled = true,
            Latitude = ParseDouble(req.Query["lat"]) ?? 0,
            Longitude = ParseDouble(req.Query["long"]) ?? 0,
            AccuracyM = 5,
            GnssSatellites = 10,
            Timezone = "",
        };
        await client.HotUpdateLocationAsync(loc, ct);
        if (req.Query["wipe"] == "true")
            await client.WipeCleanAsync(new WipeSpec(), ct);
    });

    private async Task<ApiResultDto> SetProxyEndpoint(HttpRequest req)
    {
        var raw = req.Query["proxy"].ToString();
        if (ProxyGeoService.IsDynamicProxyFeedUrl(raw))
            raw = await _geoService.ResolveProxyInputAsync(raw, req.HttpContext.RequestAborted) ?? "";
        var spec = ParseProxy(raw, "http");
        if (spec == null) return Fail("SETPROXY", "BAD_PROXY", Stopwatch.StartNew());
        return await WriteOp(req, "SETPROXY", (client, ct) => client.SetProxyAsync(spec, ct));
    }

    private async Task<ApiResultDto> SetSocksEndpoint(HttpRequest req)
    {
        var raw = FirstNonEmpty(req.Query["socks"], req.Query["proxy"]) ?? "";
        if (ProxyGeoService.IsDynamicProxyFeedUrl(raw))
            raw = await _geoService.ResolveProxyInputAsync(raw, req.HttpContext.RequestAborted) ?? "";
        var spec = ParseProxy(raw, "socks5");
        if (spec == null) return Fail("SETSOCKS", "BAD_SOCKS", Stopwatch.StartNew());
        return await WriteOp(req, "SETSOCKS", (client, ct) => client.SetProxyAsync(spec, ct));
    }

    private async Task<ApiResultDto> BackupOnlyEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("BACKUPONLY", "MISSING_SERIAL", sw);
        if (_backupManager == null) return Fail("BACKUPONLY", "BACKUP_UNAVAILABLE", sw);
        try
        {
            var name = NullIfEmpty(req.Query["filename"]);
            var packages = SplitCsv(req.Query["packages"]);
            var result = await _backupManager.BackupFromDeviceOutcomeAsync(
                serial,
                new DeviceBackupRequest(name, packages.Count > 0 ? packages : null),
                req.HttpContext.RequestAborted);
            var fileName = result.Evidence != null && result.Evidence.TryGetValue("file", out var f) ? f : Path.GetFileName(result.Message);
            return FromOutcome("BACKUPONLY", result, sw, verifiedMessageOverride: fileName);
        }
        catch (Exception ex) { return Fail("BACKUPONLY", ex.Message, sw); }
    }

    private async Task<ApiResultDto> BackupEndpoint(HttpRequest req)
    {
        // MiChanger /backup = backup only then (optionally) change.
        // Fail closed: then_change MUST abort with 0 change commands sent unless backup is Verified.
        var result = await BackupOnlyEndpoint(req);
        if (!result.Success || !string.Equals(result.Outcome, "verified", StringComparison.OrdinalIgnoreCase))
            return result with { Name = "BACKUP" };
        if (req.Query["then_change"] == "true")
            return await ChangeEndpoint(req) with { Name = "BACKUP" };
        return result with { Name = "BACKUP" };
    }

    private async Task<ApiResultDto> RestoreEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("RESTORE", "MISSING_SERIAL", sw);
        if (_backupManager == null) return Fail("RESTORE", "RESTORE_UNAVAILABLE", sw);
        try
        {
            var path = req.Query["filename"].ToString();
            if (string.IsNullOrWhiteSpace(path)) return Fail("RESTORE", "MISSING_FILENAME", sw);
            if (!Path.IsPathRooted(path))
                path = Path.Combine(_backupManager.RootDir, path);
            if (!File.Exists(path) && !Directory.Exists(path)) return Fail("RESTORE", "FILE_NOT_FOUND", sw);
            var result = await _backupManager.RestoreToDeviceOutcomeAsync(serial, path, req.HttpContext.RequestAborted);
            return FromOutcome("RESTORE", result, sw);
        }
        catch (Exception ex) { return Fail("RESTORE", ex.Message, sw); }
    }

    private IResult GetListEndpoint(HttpRequest req)
    {
        if (_backupManager == null) return Results.Json(Array.Empty<string>());
        var dir = NullIfEmpty(req.Query["path"]) ?? _backupManager.RootDir;
        if (!Directory.Exists(dir)) return Results.Json(Array.Empty<string>());
        var files = Directory.GetFiles(dir, "*.tar.zst").Select(Path.GetFileName).OrderBy(f => f).ToArray();
        return Results.Json(files);
    }

    private async Task<ApiResultDto> InstallAppEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("INSTALLAPP", "MISSING_SERIAL", sw);
        var file = req.Query["file"].ToString();
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return Fail("INSTALLAPP", "FILE_NOT_FOUND", sw);
        if (_backend == null) return Fail("INSTALLAPP", "DEVICE_BACKEND_UNAVAILABLE", sw);
        try
        {
            var installer = new AppInstallerService(_backend.TransportFor(serial));
            var ok = await installer.InstallAsync(serial, file, req.HttpContext.RequestAborted);
            return ok ? Ok("INSTALLAPP", "OK", sw) : Fail("INSTALLAPP", "INSTALL_FAILED", sw);
        }
        catch (Exception ex) { return Fail("INSTALLAPP", ex.Message, sw); }
    }

    private IResult GetCarrierEndpoint(HttpRequest req)
    {
        var country = req.Query["country"].ToString();
        var rows = _catalog.Carriers
            .Where(c => string.IsNullOrEmpty(country) || country == "all" || c.CountryIso.Equals(country, StringComparison.OrdinalIgnoreCase))
            .Select(c => new
            {
                c.CountryName,
                c.CountryIso,
                CarrierName = c.CarrierName,
                c.Mcc,
                c.Mnc,
                filter_carrier = $"{c.CarrierName}-{c.Mnc}",
            })
            .ToList();
        return Results.Json(rows);
    }

    // MiChanger #13 /redirectofferlink — sweep the G1 BACKUP_STREAM for the
    // EFT token, then open https://one.google.com/offer/{TOKEN}.
    // MiChanger contract: on success the Message field contains the URL.
    internal async Task<ApiResultDto> RedirectOfferLinkEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail("REDIRECTOFFERLINK", "MISSING_SERIAL", sw);
        if (_offerLinks == null) return Fail("REDIRECTOFFERLINK", "DEVICE_BACKEND_UNAVAILABLE", sw);
        var open = !string.Equals(req.Query["open"].ToString(), "false", StringComparison.OrdinalIgnoreCase);
        try
        {
            var scan = await _offerLinks.ScanAsync(serial, req.HttpContext.RequestAborted);
            if (scan.OfferUrl == null)
            {
                var f1 = scan.Eligibility?.F1?.ToString() ?? "?";
                return Fail("REDIRECTOFFERLINK",
                    $"NO_TOKEN (f1={f1}, model={scan.Model ?? "?"}, in_offer_list={scan.ModelInOfferList})", sw);
            }
            if (open)
            {
                try
                {
                    await _offerLinks.OpenOfferUrlAsync(serial, scan.OfferUrl, req.HttpContext.RequestAborted);
                }
                catch (Exception ex)
                {
                    return Ok("REDIRECTOFFERLINK", $"{scan.OfferUrl} (open_failed: {ex.Message})", sw);
                }
            }
            return Ok("REDIRECTOFFERLINK", scan.OfferUrl, sw);
        }
        catch (DarkLorRpcException ex) { return Fail("REDIRECTOFFERLINK", ex.ErrorCode, sw); }
        catch (Exception ex) { return Fail("REDIRECTOFFERLINK", ex.Message, sw); }
    }

    // /offerstatus — full scan JSON: tokens, hits, f1/f5 eligibility, model gate.
    internal async Task<IResult> OfferStatusEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Results.Json(Fail("OFFERSTATUS", "MISSING_SERIAL", sw));
        if (_offerLinks == null) return Results.Json(Fail("OFFERSTATUS", "DEVICE_BACKEND_UNAVAILABLE", sw));
        try
        {
            return Results.Json(await _offerLinks.ScanAsync(serial, req.HttpContext.RequestAborted));
        }
        catch (DarkLorRpcException ex) { return Results.Json(Fail("OFFERSTATUS", ex.ErrorCode, sw)); }
        catch (Exception ex) { return Results.Json(Fail("OFFERSTATUS", ex.Message, sw)); }
    }

    // /offerflow — trigger eligibility (OPEN_URL /redeemoffer) -> wait -> scan -> open token.
    internal async Task<IResult> OfferFlowEndpoint(HttpRequest req)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Results.Json(Fail("OFFERFLOW", "MISSING_SERIAL", sw));
        if (_offerLinks == null) return Results.Json(Fail("OFFERFLOW", "DEVICE_BACKEND_UNAVAILABLE", sw));
        var triggerRaw = req.Query["trigger"].ToString();
        var trigger = triggerRaw is "" or "true" or "1";
        var open = !string.Equals(req.Query["open"].ToString(), "false", StringComparison.OrdinalIgnoreCase);
        var wait = ParseInt(req.Query["wait"], 20);
        var flow = FirstNonEmpty(req.Query["flow"], req.Query["url"]);
        try
        {
            return Results.Json(await _offerLinks.RunFlowAsync(serial, trigger, open, wait, flow, req.HttpContext.RequestAborted));
        }
        catch (DarkLorRpcException ex) { return Results.Json(Fail("OFFERFLOW", ex.ErrorCode, sw)); }
        catch (Exception ex) { return Results.Json(Fail("OFFERFLOW", ex.Message, sw)); }
    }

    private async Task<ApiResultDto> ChangeAsync(string serial, ProfileV1 profile, WipeSpec wipe, Stopwatch sw, CancellationToken ct, ProxyAction action = ProxyAction.Keep, ProxySpec? proxySpec = null)
    {
        try
        {
            var result = await _backend!.ChangeAndVerifyAsync(serial, profile, wipe, action, proxySpec, BootTimeout, null, ct);
            return FromOutcome("CHANGE", result, sw);
        }
        catch (Exception ex)
        {
            LastOutcome = OperationOutcome.Failed;
            return Fail("CHANGE", ex.Message, sw);
        }
    }

    private async Task<ApiResultDto> WriteOp(HttpRequest req, string name, Func<DarkLorRpcClient, CancellationToken, Task> work)
    {
        var sw = Stopwatch.StartNew();
        var serial = Serial(req);
        if (string.IsNullOrWhiteSpace(serial)) return Fail(name, "MISSING_SERIAL", sw);
        if (_backend == null) return Fail(name, "DEVICE_BACKEND_UNAVAILABLE", sw);
        try
        {
            var result = await _backend.ExecuteWriteAsync(serial, name, work, req.HttpContext.RequestAborted);
            return FromOutcome(name, result, sw);
        }
        catch (Exception ex)
        {
            LastOutcome = OperationOutcome.Failed;
            return Fail(name, ex.Message, sw);
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    private static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    private static double? ParseDouble(string? s) => double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    private static int ParseInt(string? s, int fallback) => int.TryParse(s, out var i) ? i : fallback;
    private static IReadOnlyList<string> SplitCsv(string? s) => string.IsNullOrWhiteSpace(s) ? [] : s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // MiChanger filter_carrier format: "CarrierName-MNC" (e.g. "Viettel-04")
    private static string? ParseCarrierFilter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var dash = raw.LastIndexOf('-');
        return dash > 0 ? raw[..dash] : raw;
    }

    private static ProxySpec? ParseProxy(string? raw, string defaultScheme)
        => ProxyGeoService.TryParseProxy(raw, defaultScheme, out var spec) ? spec : null;

    public async ValueTask DisposeAsync()
    {
        if (_app != null) await _app.DisposeAsync();
        if (_ownsKeyboxInspector) _keyboxInspector.Dispose();
    }
}
