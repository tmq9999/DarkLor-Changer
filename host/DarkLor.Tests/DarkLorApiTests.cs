using System.Net.Http.Json;
using DarkLor.Api;
using Xunit;

namespace DarkLor.Tests;

public class DarkLorApiTests
{
    [Fact]
    public async Task TestEndpoint_ReturnsMiChangerResultSchema()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/test");
        Assert.NotNull(dto);
        Assert.Equal("TEST", dto!.Name);
        Assert.True(dto.Success);
        Assert.True(dto.ProcessTime >= 0);
    }

    [Fact]
    public async Task Change_DecodesSpecialChars_CustomCarrier_AndRejectsMissingSerial()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/change?filter_model=Pixel%208&filter_carrier=AT%26T%20Wireless%20Inc.-680&custom_carrier=T-Mobile|310160&filter_country=us");
        Assert.NotNull(dto);
        Assert.False(dto!.Success);
        Assert.Equal("MISSING_SERIAL", dto.Message);
    }

    [Fact]
    public async Task Change_HonorsFactoryResetAndAllSdkModeParameters()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        foreach (var (wire, expected) in new[]
        {
            ("strict_match", "StrictMatch"),
            ("downward_full", "DownwardFull"),
            ("upward_safe", "UpwardSafe"),
            ("pin_a13", "PinA13"),
        })
        {
            var dto = await http.GetFromJsonAsync<ApiResultDto>($"/change?serial=ABC&factory_reset=true&sdk_mode={wire}");
            Assert.NotNull(dto);
            Assert.Equal("factory_reset", server.LastWipeMode);
            Assert.Equal(expected, server.LastSdkMode);
            Assert.False(dto!.Success);
            Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", dto.Message);
            Assert.Equal("failed", dto.Outcome);
        }

        var invalid = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=ABC&sdk_mode=bogus");
        Assert.NotNull(invalid);
        Assert.False(invalid!.Success);
        Assert.Equal("INVALID_SDK_MODE", invalid.Message);
    }

    [Fact]
    public async Task Endpoints_WithoutBackend_ReportUnavailable_NotCanned()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var socks = await http.GetFromJsonAsync<ApiResultDto>("/setsocks?serial=ABC&proxy=socks5://127.0.0.1:1080");
        var clear = await http.GetFromJsonAsync<ApiResultDto>("/clearsocks?serial=ABC");
        var audit = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=ABC");
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", socks!.Message);
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", clear!.Message);
        Assert.Equal("DEVICE_BACKEND_UNAVAILABLE", audit!.Message);
        Assert.Equal("AUDIT", audit.Name);
    }
}

public sealed record ApiResultDto(string Name, bool Success, string Message, long ProcessTime, string? Outcome = null);
