namespace DarkLor.Core.Models;

public enum ProxyAction
{
    Keep,
    Clear,
    Replace
}

public sealed record WipeSpec
{
    public string Mode { get; init; } = "standard";
    public IReadOnlyList<string> WipePackages { get; init; } = [];
    public IReadOnlyList<string> UninstallPackages { get; init; } = [];
    public IReadOnlyList<string> ExemptPackages { get; init; } = [];
    public bool WipeSdcardDotfiles { get; init; }
    public bool WipeSdcardAll { get; init; }
}

public sealed record ProxySpec
{
    public string Scheme { get; init; } = "socks5";
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; }
    public string? User { get; init; }
    public string? Pass { get; init; }
    public bool FailClosed { get; init; } = true;
}

public sealed record BackupManifestV1
{
    public string Format { get; init; } = "darklor-v1";
}
