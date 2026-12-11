namespace DarkLor.Core.Models;

public sealed record AuditReportV1
{
    public LayerAudit Kernel { get; init; } = new();
    public LayerAudit Properties { get; init; } = new();
    public LayerAudit NativeGfxDrm { get; init; } = new();
    public LayerAudit Framework { get; init; } = new();
    public LayerAudit StealthIntegrity { get; init; } = new();
    public AuditObserved Observed { get; init; } = new();
}

public sealed record LayerAudit
{
    public bool Passed { get; init; }
    public IReadOnlyList<string> Findings { get; init; } = [];
}

public sealed record AuditObserved
{
    public string CpuInfo { get; init; } = string.Empty;
    public bool TransportVpn { get; init; }
    public string AdbEnabledVisible { get; init; } = "0";
    public bool WidevineUidChanged { get; init; }
    public bool KeyboxLoaded { get; init; }
    public int Sdk { get; init; }
    public string Release { get; init; } = string.Empty;
}
