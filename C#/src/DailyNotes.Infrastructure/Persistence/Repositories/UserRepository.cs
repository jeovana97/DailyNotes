using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Entities;
using Dapper;

namespace DailyNotes.Infrastructure.Persistence.Repositories;

public sealed class UserRepository : IUserRepository
{
    private const string UserSelectColumns = """
        id AS Id,
        username AS Username,
        full_name AS FullName,
        password_hash AS PasswordHash,
        cpf_hash AS CpfHash,
        cpf_lookup_digest AS CpfLookupDigest,
        cpf_last2 AS CpfLast2,
        role AS Role,
        can_view_all_diaries AS CanViewAllDiaries,
        is_active AS IsActive,
        theme_preference AS ThemePreference,
        created_at AS CreatedAt,
        updated_at AS UpdatedAt
        """;

    private readonly ISqliteConnectionFactory _connectionFactory;

    public UserRepository(ISqliteConnectionFactory connectionFactory)
    {
        _connectionFactory = connectionFactory;
    }

    public async Task<int> CountUsersAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT COUNT(*) FROM users", cancellationToken: ct));
    }

    public async Task<int> CountActiveAdminsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM users WHERE role = 'admin' AND is_active = 1",
            cancellationToken: ct));
    }

    public async Task<User?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<User>(new CommandDefinition(
            $"SELECT {UserSelectColumns} FROM users WHERE id = @Id",
            new { Id = id },
            cancellationToken: ct));
    }

    public async Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<User>(new CommandDefinition(
            $"SELECT {UserSelectColumns} FROM users WHERE username = @Username COLLATE NOCASE",
            new { Username = username },
            cancellationToken: ct));
    }

    public async Task<User?> GetByCpfLookupDigestAsync(string digest, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<User>(new CommandDefinition(
            $"SELECT {UserSelectColumns} FROM users WHERE cpf_lookup_digest = @Digest",
            new { Digest = digest },
            cancellationToken: ct));
    }

    public async Task<IReadOnlyList<User>> ListAllAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<User>(new CommandDefinition(
            $"SELECT {UserSelectColumns} FROM users ORDER BY CASE WHEN role = 'admin' THEN 0 ELSE 1 END, full_name COLLATE NOCASE ASC",
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<IReadOnlyList<User>> ListActiveAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<User>(new CommandDefinition(
            $"SELECT {UserSelectColumns} FROM users WHERE is_active = 1 ORDER BY full_name COLLATE NOCASE ASC",
            cancellationToken: ct));
        return rows.ToList();
    }

    public async Task<long> InsertAsync(User user, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            """
            INSERT INTO users (
                username, full_name, password_hash,
                cpf_hash, cpf_lookup_digest, cpf_last2,
                role, can_view_all_diaries, is_active, theme_preference,
                created_at, updated_at
            )
            VALUES (
                @Username, @FullName, @PasswordHash,
                @CpfHash, @CpfLookupDigest, @CpfLast2,
                @Role, @CanViewAllDiaries, @IsActive, @ThemePreference,
                @CreatedAt, @UpdatedAt
            );
            SELECT last_insert_rowid();
            """,
            new
            {
                user.Username,
                user.FullName,
                user.PasswordHash,
                user.CpfHash,
                user.CpfLookupDigest,
                user.CpfLast2,
                user.Role,
                CanViewAllDiaries = user.CanViewAllDiaries ? 1 : 0,
                IsActive = user.IsActive ? 1 : 0,
                user.ThemePreference,
                user.CreatedAt,
                user.UpdatedAt
            },
            cancellationToken: ct));
    }

    public async Task UpdatePasswordAsync(long userId, string passwordHash, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE users SET password_hash = @PasswordHash, updated_at = @UpdatedAt WHERE id = @UserId",
            new { UserId = userId, PasswordHash = passwordHash, UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task UpdateCpfAsync(long userId, string cpfHash, string cpfLookupDigest, string cpfLast2, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE users
            SET cpf_hash = @CpfHash, cpf_lookup_digest = @CpfLookupDigest, cpf_last2 = @CpfLast2, updated_at = @UpdatedAt
            WHERE id = @UserId
            """,
            new { UserId = userId, CpfHash = cpfHash, CpfLookupDigest = cpfLookupDigest, CpfLast2 = cpfLast2, UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task UpdatePasswordAndCpfAsync(long userId, string passwordHash, string cpfHash, string cpfLookupDigest, string cpfLast2, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            UPDATE users
            SET password_hash = @PasswordHash,
                cpf_hash = @CpfHash,
                cpf_lookup_digest = @CpfLookupDigest,
                cpf_last2 = @CpfLast2,
                updated_at = @UpdatedAt
            WHERE id = @UserId
            """,
            new
            {
                UserId = userId,
                PasswordHash = passwordHash,
                CpfHash = cpfHash,
                CpfLookupDigest = cpfLookupDigest,
                CpfLast2 = cpfLast2,
                UpdatedAt = updatedAt
            },
            cancellationToken: ct));
    }

    public async Task UpdatePermissionsAsync(
        long userId,
        string fullName,
        string role,
        bool canViewAllDiaries,
        bool isActive,
        string? cpfHash,
        string? cpfLookupDigest,
        string? cpfLast2,
        bool updateCpf,
        string updatedAt,
        CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        if (updateCpf)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE users
                SET full_name = @FullName,
                    role = @Role,
                    can_view_all_diaries = @CanViewAllDiaries,
                    is_active = @IsActive,
                    cpf_hash = @CpfHash,
                    cpf_lookup_digest = @CpfLookupDigest,
                    cpf_last2 = @CpfLast2,
                    updated_at = @UpdatedAt
                WHERE id = @UserId
                """,
                new
                {
                    UserId = userId,
                    FullName = fullName,
                    Role = role,
                    CanViewAllDiaries = canViewAllDiaries ? 1 : 0,
                    IsActive = isActive ? 1 : 0,
                    CpfHash = cpfHash,
                    CpfLookupDigest = cpfLookupDigest,
                    CpfLast2 = cpfLast2 ?? string.Empty,
                    UpdatedAt = updatedAt
                },
                cancellationToken: ct));
        }
        else
        {
            await conn.ExecuteAsync(new CommandDefinition(
                """
                UPDATE users
                SET full_name = @FullName,
                    role = @Role,
                    can_view_all_diaries = @CanViewAllDiaries,
                    is_active = @IsActive,
                    updated_at = @UpdatedAt
                WHERE id = @UserId
                """,
                new
                {
                    UserId = userId,
                    FullName = fullName,
                    Role = role,
                    CanViewAllDiaries = canViewAllDiaries ? 1 : 0,
                    IsActive = isActive ? 1 : 0,
                    UpdatedAt = updatedAt
                },
                cancellationToken: ct));
        }
    }

    public async Task UpdateThemePreferenceAsync(long userId, string themePreference, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE users SET theme_preference = @ThemePreference, updated_at = @UpdatedAt WHERE id = @UserId",
            new { UserId = userId, ThemePreference = themePreference, UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task<string?> GetLastThemePreferenceAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT theme_preference FROM users ORDER BY updated_at DESC, id DESC LIMIT 1",
            cancellationToken: ct));
    }

    public async Task<bool> DeleteAsync(long userId, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        var affected = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM users WHERE id = @UserId",
            new { UserId = userId },
            cancellationToken: ct));
        return affected > 0;
    }

    public async Task<LoginCredentials?> GetSavedCredentialsAsync(CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<LoginCredentials>(new CommandDefinition(
            """
            SELECT id AS Id,
                   remember_enabled AS RememberEnabled,
                   username AS Username,
                   password_protected AS PasswordProtected,
                   updated_at AS UpdatedAt
            FROM login_credentials
            WHERE id = 1
            """,
            cancellationToken: ct));
    }

    public async Task SaveCredentialsAsync(string username, string passwordProtected, string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO login_credentials (id, remember_enabled, username, password_protected, updated_at)
            VALUES (1, 1, @Username, @PasswordProtected, @UpdatedAt)
            ON CONFLICT(id) DO UPDATE SET
                remember_enabled = 1,
                username = excluded.username,
                password_protected = excluded.password_protected,
                updated_at = excluded.updated_at
            """,
            new { Username = username, PasswordProtected = passwordProtected, UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task ClearSavedCredentialsAsync(string updatedAt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO login_credentials (id, remember_enabled, username, password_protected, updated_at)
            VALUES (1, 0, '', '', @UpdatedAt)
            ON CONFLICT(id) DO UPDATE SET
                remember_enabled = 0,
                username = '',
                password_protected = '',
                updated_at = excluded.updated_at
            """,
            new { UpdatedAt = updatedAt },
            cancellationToken: ct));
    }

    public async Task<PasswordRecoveryAttempt?> GetRecoveryAttemptAsync(string attemptKey, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        return await conn.QueryFirstOrDefaultAsync<PasswordRecoveryAttempt>(new CommandDefinition(
            """
            SELECT attempt_key AS AttemptKey,
                   failed_count AS FailedCount,
                   first_failed_at AS FirstFailedAt,
                   locked_until AS LockedUntil,
                   updated_at AS UpdatedAt
            FROM password_recovery_attempts
            WHERE attempt_key = @AttemptKey
            """,
            new { AttemptKey = attemptKey },
            cancellationToken: ct));
    }

    public async Task UpsertRecoveryAttemptAsync(PasswordRecoveryAttempt attempt, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO password_recovery_attempts (attempt_key, failed_count, first_failed_at, locked_until, updated_at)
            VALUES (@AttemptKey, @FailedCount, @FirstFailedAt, @LockedUntil, @UpdatedAt)
            ON CONFLICT(attempt_key) DO UPDATE SET
                failed_count = excluded.failed_count,
                first_failed_at = excluded.first_failed_at,
                locked_until = excluded.locked_until,
                updated_at = excluded.updated_at
            """,
            attempt,
            cancellationToken: ct));
    }

    public async Task DeleteRecoveryAttemptAsync(string attemptKey, CancellationToken ct = default)
    {
        await using var conn = await _connectionFactory.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM password_recovery_attempts WHERE attempt_key = @AttemptKey",
            new { AttemptKey = attemptKey },
            cancellationToken: ct));
    }
}
