using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Services;

public interface IAuthenticationService
{
    Task<int> CountUsersAsync(CancellationToken ct = default);
    Task<User?> GetUserByIdAsync(long userId, CancellationToken ct = default);
    Task<IReadOnlyList<User>> ListUsersAsync(User requester, CancellationToken ct = default);
    Task<IReadOnlyList<LoginOptionDto>> ListActiveLoginOptionsAsync(CancellationToken ct = default);

    Task<OperationResult<User>> CreateInitialAdminAsync(
        string username,
        string fullName,
        string password,
        string? cpf = null,
        bool requireCpf = false,
        CancellationToken ct = default);

    Task<OperationResult<User>> AuthenticateAsync(
        string username,
        string password,
        CancellationToken ct = default);

    Task<OperationResult<User>> CreateUserAsync(
        User requester,
        string username,
        string fullName,
        string password,
        string role = "user",
        bool canViewAllDiaries = false,
        string? cpf = null,
        bool requireCpfForAdmin = true,
        CancellationToken ct = default);

    Task<OperationResult<User>> RegisterUserAsync(
        string username,
        string fullName,
        string password,
        string? cpf = null,
        CancellationToken ct = default);

    Task<OperationResult> SetUserCpfAsync(
        long userId,
        string cpf,
        CancellationToken ct = default);

    Task<PasswordRecoveryCheckResult> CheckPasswordRecoveryRequirementAsync(
        string username,
        CancellationToken ct = default);

    Task<PasswordRecoveryVerificationResult> VerifyPasswordRecoveryIdentityAsync(
        string username,
        string cpf,
        CancellationToken ct = default);

    bool RecoveryTokenRequiresCpf(string token);

    Task<OperationResult> BindCpfInPasswordRecoveryAsync(
        string token,
        string newCpf,
        CancellationToken ct = default);

    Task<OperationResult> CompletePasswordRecoveryAsync(
        string token,
        string newPassword,
        string confirmPassword,
        CancellationToken ct = default);

    Task<OperationResult> UpdatePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken ct = default);

    Task<OperationResult> AdminResetPasswordAsync(
        User requester,
        long targetUserId,
        string newPassword,
        CancellationToken ct = default);

    Task<OperationResult> UpdateUserPermissionsAsync(
        User requester,
        long targetUserId,
        string fullName,
        string role,
        bool canViewAllDiaries,
        bool isActive,
        string? cpf = null,
        bool requireCpfForAdmin = false,
        CancellationToken ct = default);

    Task<OperationResult> DeleteUserAsync(
        User requester,
        long targetUserId,
        CancellationToken ct = default);

    Task<OperationResult> SaveLoginCredentialsAsync(
        string username,
        string password,
        CancellationToken ct = default);

    Task ClearSavedLoginCredentialsAsync(CancellationToken ct = default);

    Task<SavedCredentialsDto> GetSavedLoginCredentialsAsync(CancellationToken ct = default);

    Task UpdateThemePreferenceAsync(long userId, string themePreference, CancellationToken ct = default);
    Task<string> GetLastThemePreferenceAsync(CancellationToken ct = default);
}
