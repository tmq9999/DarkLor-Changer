using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DarkLor.Core.Catalog;
using DarkLor.Core.Profiles;

namespace DarkLor.ProfileServer;

public static class ProfileServerApp
{
    private static readonly JsonSerializerOptions SnakeJson = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    public static WebApplication Build(ProfileServerOptions options, string[]? args = null)
    {
        var builder = WebApplication.CreateBuilder(args ?? []);
        builder.WebHost.UseUrls(options.BindUrl);
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        var store = new ProfileStoreService(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(options);

        var app = builder.Build();

        // Constant-time Bearer token authentication on all /v1/* endpoints except /v1/health.
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.Equals("/v1/health", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }
            if (!string.IsNullOrEmpty(options.BearerToken))
            {
                var auth = ctx.Request.Headers.Authorization.ToString();
                const string prefix = "Bearer ";
                if (!auth.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "missing bearer token" });
                    return;
                }
                var supplied = Encoding.UTF8.GetBytes(auth[prefix.Length..].Trim());
                var expected = Encoding.UTF8.GetBytes(options.BearerToken.Trim());
                if (supplied.Length != expected.Length || !CryptographicOperations.FixedTimeEquals(supplied, expected))
                {
                    ctx.Response.StatusCode = 401;
                    await ctx.Response.WriteAsJsonAsync(new { ok = false, error = "invalid bearer token" });
                    return;
                }
            }
            await next();
        });

        app.MapGet("/v1/health", (ProfileStoreService svc) =>
        {
            var m = svc.GetCatalogManifest();
            return Results.Json(new
            {
                ok = true,
                service = "DarkLor.ProfileServer",
                audited_profiles = m.Count,
                manifest_sha256 = m.Sha256,
            }, SnakeJson);
        });

        app.MapGet("/v1/catalog/profiles", (HttpResponse resp, ProfileStoreService svc) =>
        {
            var manifest = svc.GetCatalogManifest();
            resp.Headers["X-DarkLor-Manifest-Sha256"] = manifest.Sha256;
            return Results.Json(manifest, SnakeJson);
        });

        app.MapGet("/v1/pif/latest", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            bool force = req.Query.TryGetValue("refresh", out var r) && (r == "1" || r.ToString().Equals("true", StringComparison.OrdinalIgnoreCase));
            var (ok, pifJson, sha256, err) = await svc.GetLatestPifAsync(force, ct);
            if (!ok)
                return Results.Json(new { ok = false, error = err }, SnakeJson, statusCode: 503);
            resp.Headers["X-DarkLor-Manifest-Sha256"] = sha256;
            return Results.Content(pifJson, "application/json", Encoding.UTF8);
        });

        app.MapGet("/v1/keybox/active", async (HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            var kb = await svc.GetActiveKeyboxAsync(ct);
            if (kb == null)
                return Results.Json(new { present = false, error = "no active keybox configured" }, SnakeJson, statusCode: 404);
            resp.Headers["X-DarkLor-Manifest-Sha256"] = kb.Sha256;
            return Results.Json(kb, SnakeJson);
        });

        app.MapPost("/v1/ingest/dump", async (HttpRequest req, HttpResponse resp, ProfileStoreService svc, CancellationToken ct) =>
        {
            DeviceCatalogEntry? entry;
            try
            {
                entry = await JsonSerializer.DeserializeAsync<DeviceCatalogEntry>(req.Body, SnakeJson, ct);
            }
            catch (JsonException ex)
            {
                return Results.Json(new { ok = false, errors = new[] { $"invalid JSON: {ex.Message}" } }, SnakeJson, statusCode: 400);
            }
            if (entry == null)
                return Results.Json(new { ok = false, errors = new[] { "empty body" } }, SnakeJson, statusCode: 400);

            var (accepted, statusCode, message, errors, sha256) = svc.IngestDump(entry);
            if (!string.IsNullOrEmpty(sha256))
                resp.Headers["X-DarkLor-Manifest-Sha256"] = sha256;
            return Results.Json(new { ok = accepted, message, errors, manifest_sha256 = sha256 }, SnakeJson, statusCode: statusCode);
        });

        app.MapPost("/v1/validate", async (HttpRequest req, CancellationToken ct) =>
        {
            using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: ct);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                var list = JsonSerializer.Deserialize<List<DeviceCatalogEntry>>(doc.RootElement.GetRawText(), SnakeJson) ?? [];
                var report = ProfileAuditGate.AuditCatalog(list);
                return Results.Json(report, SnakeJson, statusCode: report.Passed ? 200 : 422);
            }
            var single = JsonSerializer.Deserialize<DeviceCatalogEntry>(doc.RootElement.GetRawText(), SnakeJson);
            if (single == null)
                return Results.Json(new { passed = false, errors = new[] { "empty object" } }, SnakeJson, statusCode: 400);
            var errs = ProfileAuditGate.AuditEntry(single);
            return Results.Json(new { passed = errs.Count == 0, errors = errs }, SnakeJson, statusCode: errs.Count == 0 ? 200 : 422);
        });

        return app;
    }
}
