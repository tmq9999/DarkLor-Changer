namespace DarkLor.ProfileServer;

public sealed record ProfileServerOptions
{
    public string BindUrl { get; init; } = "http://127.0.0.1:8910";
    public string BearerToken { get; init; } = string.Empty;
    public string AdminToken { get; init; } = string.Empty;
    public string CatalogPath { get; init; } = string.Empty;
    public string PifPath { get; init; } = string.Empty;
    public string PifPoolPath { get; init; } = string.Empty;
    public string? DataDir { get; init; }
    public string? ActiveKeyboxPath { get; init; }
    public bool EnableLivePifRefresh { get; init; } = true;
    public bool CheckKeyboxOnlineCrl { get; init; } = true;
}
