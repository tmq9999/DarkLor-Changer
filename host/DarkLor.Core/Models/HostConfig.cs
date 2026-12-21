using System.Text.Json;

namespace DarkLor.Core.Models;

public sealed record HostConfig
{
    public string? DarklorAuthSecret { get; init; }
    public string BackupRoot { get; init; } = "backups";
    public ApiConfig Api { get; init; } = new();
    public ProfileServerConfig ProfileServer { get; init; } = new();

    public static HostConfig Load(string path, bool requireSecretForLiveDevice = false)
    {
        var json = File.ReadAllText(path);
        var config = JsonSerializer.Deserialize<HostConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new HostConfig();
        if (string.IsNullOrWhiteSpace(config.DarklorAuthSecret))
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if ((prop.Name.Equals("DARKLOR_AUTH_SECRET", StringComparison.OrdinalIgnoreCase) ||
                         prop.Name.Equals("DarklorAuthSecret", StringComparison.OrdinalIgnoreCase)) &&
                        prop.Value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    {
                        config = config with { DarklorAuthSecret = prop.Value.GetString() };
                        break;
                    }
                }
            }
        }
        if (requireSecretForLiveDevice && string.IsNullOrWhiteSpace(config.DarklorAuthSecret))
        {
            throw new InvalidOperationException("DARKLOR_AUTH_SECRET is missing. Configure host/appsettings.local.json before connecting to a live phone.");
        }
        return config;
    }
}

public sealed record ApiConfig
{
    public bool Enabled { get; init; }
    public int Port { get; init; } = 8899;
}

public sealed record ProfileServerConfig
{
    public string Url { get; init; } = string.Empty;
    public string Token { get; init; } = string.Empty;
}
