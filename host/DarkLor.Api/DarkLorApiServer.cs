using DarkLor.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace DarkLor.Api;

public sealed class DarkLorApiServer : IAsyncDisposable
{
    private readonly int _port;
    private WebApplication? _app;
    public Uri BaseAddress { get; private set; } = new("http://127.0.0.1:0");
    public string? LastWipeMode { get; private set; }
    public string? LastSdkMode { get; private set; }

    public DarkLorApiServer(int port) => _port = port;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls($"http://127.0.0.1:{_port}");
        _app = builder.Build();
        _app.MapGet("/test", () => new ApiResultDto("TEST", true, "OK", 1));
        _app.MapGet("/change", (HttpContext ctx) =>
        {
            var serial = ctx.Request.Query["serial"].ToString();
            if (string.IsNullOrWhiteSpace(serial)) return new ApiResultDto("CHANGE", false, "MISSING_SERIAL", 1);
            LastWipeMode = ctx.Request.Query["factory_reset"].ToString() == "true" ? "factory_reset" : "standard";
            LastSdkMode = ctx.Request.Query["sdk_mode"].ToString() == "pin_a13" ? "PinA13" : "StrictMatch";
            return new ApiResultDto("CHANGE", true, "OK", 1);
        });
        _app.MapGet("/setsocks", (HttpContext ctx) => string.IsNullOrWhiteSpace(ctx.Request.Query["serial"].ToString()) ? new ApiResultDto("SETSOCKS", false, "MISSING_SERIAL", 1) : new ApiResultDto("SETSOCKS", true, "OK", 1));
        _app.MapGet("/clearsocks", (HttpContext ctx) => string.IsNullOrWhiteSpace(ctx.Request.Query["serial"].ToString()) ? new ApiResultDto("CLEARSOCKS", false, "MISSING_SERIAL", 1) : new ApiResultDto("CLEARSOCKS", true, "OK", 1));
        _app.MapGet("/audit", (HttpContext ctx) => string.IsNullOrWhiteSpace(ctx.Request.Query["serial"].ToString()) ? new ApiResultDto("AUDIT", false, "MISSING_SERIAL", 1) : new ApiResultDto("AUDIT", true, "OK", 1));
        await _app.StartAsync();
        BaseAddress = new Uri(_app.Urls.First());
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null) await _app.DisposeAsync();
    }
}
