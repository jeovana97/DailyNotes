namespace DailyNotes.Application.DTOs;

public sealed record LoginOptionDto(long Id, string Username, string FullName, string Role);

public sealed record SavedCredentialsDto(bool RememberEnabled, string Username, string Password);

public enum PasswordRecoveryRequirement
{
    Invalid = 0,
    Locked = 1,
    AdminResetRequired = 2,
    RequireCpf = 3
}

public sealed record PasswordRecoveryCheckResult(
    PasswordRecoveryRequirement Requirement,
    string Message,
    int RemainingLockSeconds = 0);

public sealed record PasswordRecoveryVerificationResult(
    bool Success,
    string? Token,
    string Message,
    bool RequiresCpfRegistration = false,
    int RemainingLockSeconds = 0);
