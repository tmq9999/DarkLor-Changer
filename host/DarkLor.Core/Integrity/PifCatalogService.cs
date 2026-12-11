using System.Text.Json;

namespace DarkLor.Core.Integrity;

public static class PifCatalogService
{
    public static bool ParseAndValidatePifJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var patch = doc.RootElement.GetProperty("security_patch").GetString();
        return DateOnly.TryParse(patch, out var d) && d >= DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-1));
    }
}
