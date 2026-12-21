using Microsoft.AspNetCore.Builder;

namespace DarkLor.Api.Routes;

// DarkLor-native offer extensions (no MiChanger equivalent):
//   /offerstatus?serial=            -> full scan JSON (tokens + f1/f5 + model gate)
//   /offerflow?serial=&trigger=&open=&wait=  -> redeem loop in one call
public static class DarkLorExtensionRoutes
{
    public static WebApplication MapDarkLorExtensionRoutes(this WebApplication app, DarkLorApiServer server)
    {
        app.MapGet("/offerstatus", server.OfferStatusEndpoint);
        app.MapGet("/offerflow", server.OfferFlowEndpoint);
        return app;
    }
}
