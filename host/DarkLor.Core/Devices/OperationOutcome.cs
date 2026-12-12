namespace DarkLor.Core.Devices;

public enum OperationOutcome
{
    Accepted,
    Unverified,
    Verified,
    Failed
}

public sealed record ChangeStepProgress(string Step, string Message);

public sealed record OperationResult(
    OperationOutcome Outcome,
    string? ErrorCode,
    string Message,
    IReadOnlyDictionary<string, string>? Evidence = null)
{
    public bool IsVerified => Outcome == OperationOutcome.Verified;
    public bool IsFailed => Outcome == OperationOutcome.Failed;
    public bool IsAcceptedOrVerified => Outcome is OperationOutcome.Accepted or OperationOutcome.Verified;

    public string OutcomeWireName => Outcome switch
    {
        OperationOutcome.Accepted => "accepted",
        OperationOutcome.Unverified => "unverified",
        OperationOutcome.Verified => "verified",
        OperationOutcome.Failed => "failed",
        _ => "failed",
    };

    public static OperationResult Verified(string message = "VERIFIED", IReadOnlyDictionary<string, string>? evidence = null)
        => new(OperationOutcome.Verified, null, message, evidence);

    public static OperationResult Accepted(string message = "ACCEPTED", IReadOnlyDictionary<string, string>? evidence = null)
        => new(OperationOutcome.Accepted, null, message, evidence);

    public static OperationResult Unverified(string errorCode, string message, IReadOnlyDictionary<string, string>? evidence = null)
        => new(OperationOutcome.Unverified, errorCode, message, evidence);

    public static OperationResult Failed(string errorCode, string message, IReadOnlyDictionary<string, string>? evidence = null)
        => new(OperationOutcome.Failed, errorCode, message, evidence);
}
