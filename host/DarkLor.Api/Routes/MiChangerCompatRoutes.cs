using Microsoft.AspNetCore.Builder;

namespace DarkLor.Api.Routes;

// MiChanger-compatible endpoints (Resources/api_doc_en.txt):
//   #13 /redirectofferlink?serial=&open=  -> Message = https://one.google.com/offer/{TOKEN}
public static class MiChangerCompatRoutes
{
    public static WebApplication MapMiChangerCompatRoutes(this WebApplication app, DarkLorApiServer server)
    {
        app.MapGet("/redirectofferlink", server.RedirectOfferLinkEndpoint);
        return app;
    }
}
