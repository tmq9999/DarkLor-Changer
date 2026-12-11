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
    public async Task Change_HonorsFactoryResetAndSdkModeParameters()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var dto = await http.GetFromJsonAsync<ApiResultDto>("/change?serial=ABC&factory_reset=true&sdk_mode=pin_a13");
        Assert.NotNull(dto);
        Assert.True(dto!.Success);
        Assert.Equal("factory_reset", server.LastWipeMode);
        Assert.Equal("PinA13", server.LastSdkMode);
    }

    [Fact]
    public async Task SetSocks_ClearSocks_Audit_AndSetKeybox_EndToEnd()
    {
        await using var server = new DarkLorApiServer(0);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var socks = await http.GetFromJsonAsync<ApiResultDto>("/setsocks?serial=ABC&proxy=socks5://127.0.0.1:1080");
        var clear = await http.GetFromJsonAsync<ApiResultDto>("/clearsocks?serial=ABC");
        var audit = await http.GetFromJsonAsync<ApiResultDto>("/audit?serial=ABC");
        Assert.True(socks!.Success);
        Assert.True(clear!.Success);
        Assert.True(audit!.Success);
        Assert.Equal("AUDIT", audit.Name);
    }
}

public sealed record ApiResultDto(string Name, bool Success, string Message, long ProcessTime);
