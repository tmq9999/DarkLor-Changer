namespace DarkLor.Core.Models;

public sealed record AuditReportV1
{
    public LayerAudit Kernel { get; init; } = new();
    public LayerAudit Properties { get; init; } = new();
    public LayerAudit NativeGfxDrm { get; init; } = new();
    public LayerAudit Framework { get; init; } = new();
    public LayerAudit StealthIntegrity { get; init; } = new();
}

public sealed record LayerAudit
{
    public bool Passed { get; init; }
    public IReadOnlyList<string> Findings { get; init; } = [];
}
