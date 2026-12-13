namespace DarkLor.Api.Models;

public sealed record ApiResultDto(
    string Name,
    bool Success,
    string Message,
    long ProcessTime,
    string? Outcome = null);
