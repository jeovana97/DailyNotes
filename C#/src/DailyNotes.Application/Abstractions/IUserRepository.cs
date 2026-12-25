using DailyNotes.Domain.Entities;

namespace DailyNotes.Application.Abstractions;

public interface IUserRepository
{
    Task<int> CountUsersAsync(CancellationToken ct = default);
    Task<int> CountActiveAdminsAsync(CancellationToken ct = default);
    Task<User?> GetByIdAsync(long id, CancellationToken ct = default);
    Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default);
    Task<User?> GetByCpfLookupDigestAsync(string digest, CancellationToken ct = default);
    Task<IReadOnlyList<User>> ListAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<User>> ListActiveAsync(CancellationToken ct = default);

    Task<long> InsertAsync(User user, CancellationToken ct = default);
    Task UpdatePasswordAsync(long userId, string passwordHash, string updatedAt, CancellationToken ct = default);
    Task UpdateCpfAsync(long userId, string cpfHash, string cpfLookupDigest, string cpfLast2, string updatedAt, CancellationToken ct = default);
    Task UpdatePasswordAndCpfAsync(long userId, string passwordHash, string cpfHash, string cpfLookupDigest, string cpfLast2, string updatedAt, CancellationToken ct = default);
    Task UpdatePermissionsAsync(long userId, string fullName, string role, bool canViewAllDiaries, bool isActive, string? cpfHash, string? cpfLookupDigest, string? cpfLast2, bool updateCpf, string updatedAt, CancellationToken ct = default);
    Task UpdateThemePreferenceAsync(long userId, string themePreference, string updatedAt, CancellationToken ct = default);
    Task<string?> GetLastThemePreferenceAsync(CancellationToken ct = default);
    Task<bool> DeleteAsync(long userId, CancellationToken ct = default);

    // Credenciais memorizadas (tabela singleton login_credentials)
    Task<LoginCredentials?> GetSavedCredentialsAsync(CancellationToken ct = default);
    Task SaveCredentialsAsync(string username, string passwordProtected, string updatedAt, CancellationToken ct = default);
    Task ClearSavedCredentialsAsync(string updatedAt, CancellationToken ct = default);

    // Controle anti-força bruta de recuperação de senha (password_recovery_attempts)
    Task<PasswordRecoveryAttempt?> GetRecoveryAttemptAsync(string attemptKey, CancellationToken ct = default);
    Task UpsertRecoveryAttemptAsync(PasswordRecoveryAttempt attempt, CancellationToken ct = default);
    Task DeleteRecoveryAttemptAsync(string attemptKey, CancellationToken ct = default);
}
