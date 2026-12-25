using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Common;
using DailyNotes.Application.DTOs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace DailyNotes.Application.Services;

/// <summary>
/// Serviço completo de autenticação, gestão de usuários, CPF seguro, credenciais DPAPI e recuperação de senha.
/// Preserva integralmente todas as regras de segurança da versão Python (<c>services/authentication_service.py</c>).
/// </summary>
public sealed class AuthenticationService : IAuthenticationService
{
    private const int RecoveryMaxAttemptsPerUser = 5;
    private const int RecoveryMaxAttemptsGlobal = 8;
    private const double RecoveryWindowSeconds = 900.0;       // 15 minutos
    private const double RecoveryBaseLockoutSeconds = 300.0;  // 5 minutos
    private const double RecoveryMaxLockoutSeconds = 1800.0;  // 30 minutos
    private const double RecoveryTokenTtlSeconds = 300.0;     // 5 minutos

    private const string GlobalAttemptKey = "__global__";
    private const string GenericRecoveryError =
        "Não foi possível validar os dados informados. Verifique o usuário e o CPF e tente novamente.";

    private readonly IUserRepository _users;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICpfCryptoService _cpfCrypto;
    private readonly ICredentialProtector _credentialProtector;
    private readonly ILogger<AuthenticationService> _logger;

    private readonly ConcurrentDictionary<string, RecoveryTokenState> _recoveryTokens = new();
    private readonly Lazy<string> _dummyPasswordHash;
    private readonly Lazy<string> _dummyCpfHash;

    private sealed class RecoveryTokenState
    {
        public long UserId { get; init; }
        public string Username { get; init; } = string.Empty;
        public bool RequiresCpfRegistration { get; set; }
        public string? PendingCpfDigits { get; set; }
        public long ExpiresAtTicks { get; set; }
    }

    public AuthenticationService(
        IUserRepository users,
        IPasswordHasher passwordHasher,
        ICpfCryptoService cpfCrypto,
        ICredentialProtector credentialProtector,
        ILogger<AuthenticationService> logger)
    {
        _users = users;
        _passwordHasher = passwordHasher;
        _cpfCrypto = cpfCrypto;
        _credentialProtector = credentialProtector;
        _logger = logger;

        _dummyPasswordHash = new Lazy<string>(() => _passwordHasher.HashPassword("DailyNotes::Dummy::Password::v1"));
        _dummyCpfHash = new Lazy<string>(() => _cpfCrypto.HashCpf("00000000000"));
    }

    public Task<int> CountUsersAsync(CancellationToken ct = default) => _users.CountUsersAsync(ct);

    public Task<User?> GetUserByIdAsync(long userId, CancellationToken ct = default) => _users.GetByIdAsync(userId, ct);

    public async Task<IReadOnlyList<User>> ListUsersAsync(User requester, CancellationToken ct = default)
    {
        if (!requester.IsAdmin)
        {
            return [];
        }

        return await _users.ListAllAsync(ct);
    }

    public async Task<IReadOnlyList<LoginOptionDto>> ListActiveLoginOptionsAsync(CancellationToken ct = default)
    {
        var active = await _users.ListActiveAsync(ct);
        return active.Select(u => new LoginOptionDto(u.Id, u.Username, u.FullName, u.Role)).ToList();
    }

    public async Task<OperationResult<User>> CreateInitialAdminAsync(
        string username,
        string fullName,
        string password,
        string? cpf = null,
        bool requireCpf = false,
        CancellationToken ct = default)
    {
        if (await _users.CountUsersAsync(ct) > 0)
        {
            return OperationResult<User>.Fail("Já existem usuários cadastrados no sistema.");
        }

        var (okUser, errUser) = UserValidator.ValidateUsername(username);
        if (!okUser) return OperationResult<User>.Fail(errUser);

        var (okName, errName) = UserValidator.ValidateFullName(fullName);
        if (!okName) return OperationResult<User>.Fail(errName);

        var (okPass, errPass) = UserValidator.ValidatePassword(password);
        if (!okPass) return OperationResult<User>.Fail(errPass);

        string? cpfHash = null;
        string? cpfDigest = null;
        var cpfLast2 = string.Empty;

        var rawCpf = (cpf ?? string.Empty).Trim();
        if (requireCpf || !string.IsNullOrEmpty(rawCpf))
        {
            var (okCpf, errCpf) = CpfValidator.Validate(rawCpf);
            if (!okCpf) return OperationResult<User>.Fail(errCpf);

            var digits = CpfValidator.NormalizeDigits(rawCpf);
            cpfHash = _cpfCrypto.HashCpf(digits);
            cpfDigest = _cpfCrypto.ComputeLookupDigest(digits);
            cpfLast2 = digits[^2..];
        }

        var now = DateFormatterBr.CurrentTimestamp();
        var admin = new User
        {
            Username = username.Trim(),
            FullName = fullName.Trim(),
            PasswordHash = _passwordHasher.HashPassword(password),
            CpfHash = cpfHash,
            CpfLookupDigest = cpfDigest,
            CpfLast2 = cpfLast2,
            Role = "admin",
            CanViewAllDiaries = true,
            IsActive = true,
            ThemePreference = "light",
            CreatedAt = now,
            UpdatedAt = now
        };

        admin.Id = await _users.InsertAsync(admin, ct);
        _logger.LogInformation("Administrador inicial criado: {Username} (Id={UserId})", admin.Username, admin.Id);
        return OperationResult<User>.Ok(admin, "Administrador inicial criado com sucesso!");
    }

    public async Task<OperationResult<User>> AuthenticateAsync(
        string username,
        string password,
        CancellationToken ct = default)
    {
        var cleanUser = (username ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanUser) || string.IsNullOrEmpty(password))
        {
            return OperationResult<User>.Fail("Informe usuário e senha.");
        }

        var user = await _users.GetByUsernameAsync(cleanUser, ct);
        if (user is null)
        {
            // Equaliza tempo de verificação (anti-timing)
            _passwordHasher.VerifyPassword(password, _dummyPasswordHash.Value);
            return OperationResult<User>.Fail("Usuário ou senha inválidos.");
        }

        if (!user.IsActive)
        {
            _passwordHasher.VerifyPassword(password, _dummyPasswordHash.Value);
            return OperationResult<User>.Fail("Este usuário está desativado. Contate o administrador.");
        }

        if (!_passwordHasher.VerifyPassword(password, user.PasswordHash))
        {
            return OperationResult<User>.Fail("Usuário ou senha inválidos.");
        }

        _logger.LogInformation("Login efetuado com sucesso para o usuário {Username} (Id={UserId})", user.Username, user.Id);
        return OperationResult<User>.Ok(user, "Autenticação realizada com sucesso.");
    }

    public async Task<OperationResult<User>> CreateUserAsync(
        User requester,
        string username,
        string fullName,
        string password,
        string role = "user",
        bool canViewAllDiaries = false,
        string? cpf = null,
        bool requireCpfForAdmin = true,
        CancellationToken ct = default)
    {
        if (!requester.IsAdmin)
        {
            return OperationResult<User>.Fail("Apenas administradores podem cadastrar usuários.");
        }

        var (okUser, errUser) = UserValidator.ValidateUsername(username);
        if (!okUser) return OperationResult<User>.Fail(errUser);

        var (okName, errName) = UserValidator.ValidateFullName(fullName);
        if (!okName) return OperationResult<User>.Fail(errName);

        var (okPass, errPass) = UserValidator.ValidatePassword(password);
        if (!okPass) return OperationResult<User>.Fail(errPass);

        var cleanRole = string.Equals(role?.Trim(), "admin", StringComparison.OrdinalIgnoreCase) ? "admin" : "user";
        var effectiveViewAll = cleanRole == "admin" && canViewAllDiaries;

        var existingUser = await _users.GetByUsernameAsync(username.Trim(), ct);
        if (existingUser is not null)
        {
            return OperationResult<User>.Fail("Este nome de usuário já está em uso.");
        }

        string? cpfHash = null;
        string? cpfDigest = null;
        var cpfLast2 = string.Empty;

        var rawCpf = (cpf ?? string.Empty).Trim();
        var cpfIsRequired = cleanRole == "admin" && requireCpfForAdmin;
        if (cpfIsRequired || !string.IsNullOrEmpty(rawCpf))
        {
            var (okCpf, errCpf) = CpfValidator.Validate(rawCpf);
            if (!okCpf) return OperationResult<User>.Fail(errCpf);

            var digits = CpfValidator.NormalizeDigits(rawCpf);
            cpfDigest = _cpfCrypto.ComputeLookupDigest(digits);
            var existingCpf = await _users.GetByCpfLookupDigestAsync(cpfDigest, ct);
            if (existingCpf is not null)
            {
                return OperationResult<User>.Fail("Este CPF já está cadastrado para outro usuário.");
            }

            cpfHash = _cpfCrypto.HashCpf(digits);
            cpfLast2 = digits[^2..];
        }

        var now = DateFormatterBr.CurrentTimestamp();
        var created = new User
        {
            Username = username.Trim(),
            FullName = fullName.Trim(),
            PasswordHash = _passwordHasher.HashPassword(password),
            CpfHash = cpfHash,
            CpfLookupDigest = cpfDigest,
            CpfLast2 = cpfLast2,
            Role = cleanRole,
            CanViewAllDiaries = effectiveViewAll,
            IsActive = true,
            ThemePreference = "light",
            CreatedAt = now,
            UpdatedAt = now
        };

        created.Id = await _users.InsertAsync(created, ct);
        _logger.LogInformation("Usuário criado por {Admin}: {Username} (Role={Role})", requester.Username, created.Username, created.Role);
        return OperationResult<User>.Ok(created, $"Usuário '{created.Username}' cadastrado com sucesso!");
    }

    public async Task<OperationResult<User>> RegisterUserAsync(
        string username,
        string fullName,
        string password,
        string? cpf = null,
        CancellationToken ct = default)
    {
        var (okUser, errUser) = UserValidator.ValidateUsername(username);
        if (!okUser) return OperationResult<User>.Fail(errUser);

        var (okName, errName) = UserValidator.ValidateFullName(fullName);
        if (!okName) return OperationResult<User>.Fail(errName);

        var (okPass, errPass) = UserValidator.ValidatePassword(password);
        if (!okPass) return OperationResult<User>.Fail(errPass);

        var existingUser = await _users.GetByUsernameAsync(username.Trim(), ct);
        if (existingUser is not null)
        {
            return OperationResult<User>.Fail("Este nome de usuário já está em uso.");
        }

        string? cpfHash = null;
        string? cpfDigest = null;
        var cpfLast2 = string.Empty;

        var rawCpf = (cpf ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(rawCpf))
        {
            var (okCpf, errCpf) = CpfValidator.Validate(rawCpf);
            if (!okCpf) return OperationResult<User>.Fail(errCpf);

            var digits = CpfValidator.NormalizeDigits(rawCpf);
            cpfDigest = _cpfCrypto.ComputeLookupDigest(digits);
            var existingCpf = await _users.GetByCpfLookupDigestAsync(cpfDigest, ct);
            if (existingCpf is not null)
            {
                return OperationResult<User>.Fail("Este CPF já está cadastrado para outro usuário.");
            }

            cpfHash = _cpfCrypto.HashCpf(digits);
            cpfLast2 = digits[^2..];
        }

        var now = DateFormatterBr.CurrentTimestamp();
        var user = new User
        {
            Username = username.Trim(),
            FullName = fullName.Trim(),
            PasswordHash = _passwordHasher.HashPassword(password),
            CpfHash = cpfHash,
            CpfLookupDigest = cpfDigest,
            CpfLast2 = cpfLast2,
            Role = "user",
            CanViewAllDiaries = false,
            IsActive = true,
            ThemePreference = "light",
            CreatedAt = now,
            UpdatedAt = now
        };

        user.Id = await _users.InsertAsync(user, ct);
        _logger.LogInformation("Autocadastro realizado: {Username} (Id={UserId})", user.Username, user.Id);
        return OperationResult<User>.Ok(user, "Cadastro realizado com sucesso! Você já pode fazer login.");
    }

    public async Task<OperationResult> SetUserCpfAsync(long userId, string cpf, CancellationToken ct = default)
    {
        var (okCpf, errCpf) = CpfValidator.Validate(cpf);
        if (!okCpf) return OperationResult.Fail(errCpf);

        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null)
        {
            return OperationResult.Fail("Usuário não encontrado.");
        }

        var digits = CpfValidator.NormalizeDigits(cpf);
        var digest = _cpfCrypto.ComputeLookupDigest(digits);
        var conflict = await _users.GetByCpfLookupDigestAsync(digest, ct);
        if (conflict is not null && conflict.Id != userId)
        {
            return OperationResult.Fail("Este CPF já está vinculado a outro usuário.");
        }

        var hash = _cpfCrypto.HashCpf(digits);
        var last2 = digits[^2..];
        await _users.UpdateCpfAsync(userId, hash, digest, last2, DateFormatterBr.CurrentTimestamp(), ct);
        _logger.LogInformation("CPF atualizado de forma segura para usuário Id={UserId}", userId);
        return OperationResult.Ok("CPF cadastrado e protegido com sucesso!");
    }

    public async Task<PasswordRecoveryCheckResult> CheckPasswordRecoveryRequirementAsync(
        string username,
        CancellationToken ct = default)
    {
        var cleanUser = (username ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanUser))
        {
            return new PasswordRecoveryCheckResult(
                PasswordRecoveryRequirement.Invalid,
                "Informe o nome de usuário para iniciar a recuperação de senha.");
        }

        var lockSec = await GetLockoutRemainingSecondsAsync(cleanUser, ct);
        if (lockSec > 0)
        {
            return new PasswordRecoveryCheckResult(
                PasswordRecoveryRequirement.Locked,
                FormatLockoutMessage(lockSec),
                lockSec);
        }

        var user = await _users.GetByUsernameAsync(cleanUser, ct);
        if (user is not null && user.IsActive && !user.IsAdmin && !user.HasCpf)
        {
            return new PasswordRecoveryCheckResult(
                PasswordRecoveryRequirement.AdminResetRequired,
                "Este usuário não possui CPF cadastrado para autorrecuperação. Solicite ao administrador a redefinição de senha.");
        }

        // Anti-enumeração: usuários com CPF, admins legados sem CPF, inexistentes ou inativos seguem para etapa de CPF
        return new PasswordRecoveryCheckResult(
            PasswordRecoveryRequirement.RequireCpf,
            "Informe o CPF cadastrado para confirmar sua identidade.");
    }

    public async Task<PasswordRecoveryVerificationResult> VerifyPasswordRecoveryIdentityAsync(
        string username,
        string cpf,
        CancellationToken ct = default)
    {
        var cleanUser = (username ?? string.Empty).Trim();
        var rawCpf = (cpf ?? string.Empty).Trim();

        if (string.IsNullOrEmpty(cleanUser) || string.IsNullOrEmpty(rawCpf))
        {
            return new PasswordRecoveryVerificationResult(false, null, "Informe o usuário e o CPF.");
        }

        var lockSec = await GetLockoutRemainingSecondsAsync(cleanUser, ct);
        if (lockSec > 0)
        {
            return new PasswordRecoveryVerificationResult(false, null, FormatLockoutMessage(lockSec), false, lockSec);
        }

        var digits = CpfValidator.NormalizeDigits(rawCpf);
        var isLegacyKey = string.Equals(digits, CpfValidator.LegacyNoCpfRecoveryKey, StringComparison.Ordinal);

        var user = await _users.GetByUsernameAsync(cleanUser, ct);

        // Caminho legado: Admin ativo sem CPF usando chave 111.111.111-11
        if (isLegacyKey && user is not null && user.IsActive && user.IsAdmin && !user.HasCpf)
        {
            await ClearRecoveryFailuresAsync(cleanUser, ct);
            var token = IssueRecoveryToken(user, requiresCpfRegistration: true);
            return new PasswordRecoveryVerificationResult(
                true,
                token,
                "Identidade de administrador legado reconhecida. Cadastre um CPF válido para continuar.",
                RequiresCpfRegistration: true);
        }

        var (okCpf, _) = CpfValidator.Validate(rawCpf);
        if (!okCpf || user is null || !user.IsActive || !user.HasCpf || string.IsNullOrWhiteSpace(user.CpfLookupDigest))
        {
            // Equaliza tempo (anti-timing)
            _cpfCrypto.VerifyCpf(digits.Length == 11 ? digits : "00000000000", _dummyCpfHash.Value);
            var newLock = await RecordRecoveryFailureAsync(cleanUser, ct);
            var msg = newLock > 0 ? FormatLockoutMessage(newLock) : GenericRecoveryError;
            return new PasswordRecoveryVerificationResult(false, null, msg, false, newLock);
        }

        var expectedDigest = _cpfCrypto.ComputeLookupDigest(digits);
        var digestMatches = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expectedDigest),
            Encoding.ASCII.GetBytes(user.CpfLookupDigest));
        var hashMatches = _cpfCrypto.VerifyCpf(digits, user.CpfHash!);

        if (!digestMatches || !hashMatches)
        {
            var newLock = await RecordRecoveryFailureAsync(cleanUser, ct);
            var msg = newLock > 0 ? FormatLockoutMessage(newLock) : GenericRecoveryError;
            return new PasswordRecoveryVerificationResult(false, null, msg, false, newLock);
        }

        await ClearRecoveryFailuresAsync(cleanUser, ct);
        var validToken = IssueRecoveryToken(user, requiresCpfRegistration: false);
        return new PasswordRecoveryVerificationResult(
            true,
            validToken,
            "Identidade confirmada! Defina sua nova senha.",
            RequiresCpfRegistration: false);
    }

    public bool RecoveryTokenRequiresCpf(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        PruneExpiredTokens();
        return _recoveryTokens.TryGetValue(token, out var state)
            && state.ExpiresAtTicks > Stopwatch.GetTimestamp()
            && state.RequiresCpfRegistration
            && string.IsNullOrEmpty(state.PendingCpfDigits);
    }

    public async Task<OperationResult> BindCpfInPasswordRecoveryAsync(
        string token,
        string newCpf,
        CancellationToken ct = default)
    {
        PruneExpiredTokens();
        if (string.IsNullOrWhiteSpace(token) || !_recoveryTokens.TryGetValue(token, out var state) || state.ExpiresAtTicks <= Stopwatch.GetTimestamp())
        {
            return OperationResult.Fail("Sessão de recuperação expirada. Inicie o processo novamente.");
        }

        var digits = CpfValidator.NormalizeDigits(newCpf);
        if (string.Equals(digits, CpfValidator.LegacyNoCpfRecoveryKey, StringComparison.Ordinal))
        {
            return OperationResult.Fail("Informe um CPF real e válido (não é permitido usar 111.111.111-11).");
        }

        var (okCpf, errCpf) = CpfValidator.Validate(newCpf);
        if (!okCpf) return OperationResult.Fail(errCpf);

        var digest = _cpfCrypto.ComputeLookupDigest(digits);
        var conflict = await _users.GetByCpfLookupDigestAsync(digest, ct);
        if (conflict is not null && conflict.Id != state.UserId)
        {
            return OperationResult.Fail("Este CPF já está cadastrado para outro usuário.");
        }

        state.PendingCpfDigits = digits;
        state.RequiresCpfRegistration = false;
        state.ExpiresAtTicks = Stopwatch.GetTimestamp() + (long)(RecoveryTokenTtlSeconds * Stopwatch.Frequency);
        return OperationResult.Ok("CPF validado! Agora informe sua nova senha.");
    }

    public async Task<OperationResult> CompletePasswordRecoveryAsync(
        string token,
        string newPassword,
        string confirmPassword,
        CancellationToken ct = default)
    {
        PruneExpiredTokens();
        if (string.IsNullOrWhiteSpace(token) || !_recoveryTokens.TryGetValue(token, out var state) || state.ExpiresAtTicks <= Stopwatch.GetTimestamp())
        {
            return OperationResult.Fail("Sessão de recuperação expirada ou inválida. Reinicie o processo.");
        }

        if (state.RequiresCpfRegistration && string.IsNullOrEmpty(state.PendingCpfDigits))
        {
            return OperationResult.Fail("É obrigatório vincular um CPF válido antes de redefinir a senha.");
        }

        var (okPass, errPass) = UserValidator.ValidatePassword(newPassword);
        if (!okPass) return OperationResult.Fail(errPass);

        if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        {
            return OperationResult.Fail("A confirmação de senha não confere.");
        }

        if (!_recoveryTokens.TryRemove(token, out var consumed))
        {
            return OperationResult.Fail("Token de recuperação já utilizado.");
        }

        var now = DateFormatterBr.CurrentTimestamp();
        var newHash = _passwordHasher.HashPassword(newPassword);

        if (!string.IsNullOrEmpty(consumed.PendingCpfDigits))
        {
            var cpfDigits = consumed.PendingCpfDigits;
            var cpfDigest = _cpfCrypto.ComputeLookupDigest(cpfDigits);
            var conflict = await _users.GetByCpfLookupDigestAsync(cpfDigest, ct);
            if (conflict is not null && conflict.Id != consumed.UserId)
            {
                return OperationResult.Fail("Este CPF já foi vinculado a outro usuário.");
            }

            await _users.UpdatePasswordAndCpfAsync(
                consumed.UserId,
                newHash,
                _cpfCrypto.HashCpf(cpfDigits),
                cpfDigest,
                cpfDigits[^2..],
                now,
                ct);
        }
        else
        {
            await _users.UpdatePasswordAsync(consumed.UserId, newHash, now, ct);
        }

        await ClearSavedCredentialsIfMatchingUsernameAsync(consumed.Username, ct);
        _logger.LogInformation("Senha redefinida via recuperação por CPF para usuário Id={UserId}", consumed.UserId);
        return OperationResult.Ok("Senha redefinida com sucesso! Faça login com sua nova senha.");
    }

    public async Task<OperationResult> UpdatePasswordAsync(
        long userId,
        string currentPassword,
        string newPassword,
        CancellationToken ct = default)
    {
        var user = await _users.GetByIdAsync(userId, ct);
        if (user is null)
        {
            return OperationResult.Fail("Usuário não encontrado.");
        }

        if (!_passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
        {
            return OperationResult.Fail("A senha atual informada está incorreta.");
        }

        var (okPass, errPass) = UserValidator.ValidatePassword(newPassword);
        if (!okPass) return OperationResult.Fail(errPass);

        var now = DateFormatterBr.CurrentTimestamp();
        var newHash = _passwordHasher.HashPassword(newPassword);
        await _users.UpdatePasswordAsync(userId, newHash, now, ct);

        // Atualiza credenciais memorizadas caso pertençam ao mesmo usuário
        var saved = await _users.GetSavedCredentialsAsync(ct);
        if (saved is not null && saved.RememberEnabled &&
            string.Equals(saved.Username.Trim(), user.Username.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            var protectedPass = _credentialProtector.Protect(newPassword);
            await _users.SaveCredentialsAsync(user.Username, protectedPass, now, ct);
        }

        _logger.LogInformation("Senha alterada pelo próprio usuário Id={UserId}", userId);
        return OperationResult.Ok("Senha atualizada com sucesso!");
    }

    public async Task<OperationResult> AdminResetPasswordAsync(
        User requester,
        long targetUserId,
        string newPassword,
        CancellationToken ct = default)
    {
        if (!requester.IsAdmin)
        {
            return OperationResult.Fail("Apenas administradores podem redefinir senhas de outros usuários.");
        }

        var (okPass, errPass) = UserValidator.ValidatePassword(newPassword);
        if (!okPass) return OperationResult.Fail(errPass);

        var target = await _users.GetByIdAsync(targetUserId, ct);
        if (target is null)
        {
            return OperationResult.Fail("Usuário não encontrado.");
        }

        var now = DateFormatterBr.CurrentTimestamp();
        await _users.UpdatePasswordAsync(targetUserId, _passwordHasher.HashPassword(newPassword), now, ct);
        await ClearSavedCredentialsIfMatchingUsernameAsync(target.Username, ct);

        _logger.LogInformation("Senha do usuário {Target} redefinida por administrador {Admin}", target.Username, requester.Username);
        return OperationResult.Ok($"Senha de '{target.Username}' redefinida com sucesso!");
    }

    public async Task<OperationResult> UpdateUserPermissionsAsync(
        User requester,
        long targetUserId,
        string fullName,
        string role,
        bool canViewAllDiaries,
        bool isActive,
        string? cpf = null,
        bool requireCpfForAdmin = false,
        CancellationToken ct = default)
    {
        if (!requester.IsAdmin)
        {
            return OperationResult.Fail("Apenas administradores podem alterar permissões.");
        }

        var (okName, errName) = UserValidator.ValidateFullName(fullName);
        if (!okName) return OperationResult.Fail(errName);

        var target = await _users.GetByIdAsync(targetUserId, ct);
        if (target is null)
        {
            return OperationResult.Fail("Usuário não encontrado.");
        }

        var cleanRole = string.Equals(role?.Trim(), "admin", StringComparison.OrdinalIgnoreCase) ? "admin" : "user";
        var effectiveViewAll = cleanRole == "admin" && canViewAllDiaries;

        if (target.Id == requester.Id)
        {
            if (cleanRole != "admin")
            {
                return OperationResult.Fail("Você não pode remover seu próprio perfil de administrador.");
            }

            if (!isActive)
            {
                return OperationResult.Fail("Você não pode desativar sua própria conta.");
            }
        }

        if (target.IsAdmin && target.IsActive && (cleanRole != "admin" || !isActive))
        {
            var activeAdmins = await _users.CountActiveAdminsAsync(ct);
            if (activeAdmins <= 1)
            {
                return OperationResult.Fail("Não é possível remover ou desativar o último administrador ativo.");
            }
        }

        string? cpfHash = null;
        string? cpfDigest = null;
        string? cpfLast2 = null;
        var updateCpf = false;

        var rawCpf = (cpf ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(rawCpf))
        {
            var (okCpf, errCpf) = CpfValidator.Validate(rawCpf);
            if (!okCpf) return OperationResult.Fail(errCpf);

            var digits = CpfValidator.NormalizeDigits(rawCpf);
            cpfDigest = _cpfCrypto.ComputeLookupDigest(digits);
            var conflict = await _users.GetByCpfLookupDigestAsync(cpfDigest, ct);
            if (conflict is not null && conflict.Id != targetUserId)
            {
                return OperationResult.Fail("Este CPF já está vinculado a outro usuário.");
            }

            cpfHash = _cpfCrypto.HashCpf(digits);
            cpfLast2 = digits[^2..];
            updateCpf = true;
        }
        else if (cleanRole == "admin" && requireCpfForAdmin && !target.HasCpf)
        {
            return OperationResult.Fail("O CPF é obrigatório para contas com perfil Administrador.");
        }

        var now = DateFormatterBr.CurrentTimestamp();
        await _users.UpdatePermissionsAsync(
            targetUserId,
            fullName.Trim(),
            cleanRole,
            effectiveViewAll,
            isActive,
            cpfHash,
            cpfDigest,
            cpfLast2,
            updateCpf,
            now,
            ct);

        if (!isActive)
        {
            await ClearSavedCredentialsIfMatchingUsernameAsync(target.Username, ct);
        }

        _logger.LogInformation("Permissões atualizadas para {Target} por {Admin}", target.Username, requester.Username);
        return OperationResult.Ok("Dados e permissões atualizados com sucesso!");
    }

    public async Task<OperationResult> DeleteUserAsync(User requester, long targetUserId, CancellationToken ct = default)
    {
        if (!requester.IsAdmin)
        {
            return OperationResult.Fail("Apenas administradores podem excluir usuários.");
        }

        if (requester.Id == targetUserId)
        {
            return OperationResult.Fail("Você não pode excluir sua própria conta.");
        }

        var target = await _users.GetByIdAsync(targetUserId, ct);
        if (target is null)
        {
            return OperationResult.Fail("Usuário não encontrado.");
        }

        if (target.IsAdmin && target.IsActive)
        {
            var activeAdmins = await _users.CountActiveAdminsAsync(ct);
            if (activeAdmins <= 1)
            {
                return OperationResult.Fail("Não é possível excluir o último administrador ativo do sistema.");
            }
        }

        var deleted = await _users.DeleteAsync(targetUserId, ct);
        if (!deleted)
        {
            return OperationResult.Fail("Não foi possível excluir o usuário.");
        }

        await ClearSavedCredentialsIfMatchingUsernameAsync(target.Username, ct);
        _logger.LogInformation("Usuário {Target} (Id={Id}) excluído por {Admin}", target.Username, targetUserId, requester.Username);
        return OperationResult.Ok($"Usuário '{target.Username}' excluído com sucesso.");
    }

    public async Task<OperationResult> SaveLoginCredentialsAsync(string username, string password, CancellationToken ct = default)
    {
        var cleanUser = (username ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cleanUser) || string.IsNullOrEmpty(password))
        {
            return OperationResult.Fail("Usuário e senha são necessários para memorizar o login.");
        }

        var protectedPassword = _credentialProtector.Protect(password);
        await _users.SaveCredentialsAsync(cleanUser, protectedPassword, DateFormatterBr.CurrentTimestamp(), ct);
        return OperationResult.Ok("Credenciais salvas de forma protegida.");
    }

    public Task ClearSavedLoginCredentialsAsync(CancellationToken ct = default) =>
        _users.ClearSavedCredentialsAsync(DateFormatterBr.CurrentTimestamp(), ct);

    public async Task<SavedCredentialsDto> GetSavedLoginCredentialsAsync(CancellationToken ct = default)
    {
        var saved = await _users.GetSavedCredentialsAsync(ct);
        if (saved is null || !saved.RememberEnabled || string.IsNullOrWhiteSpace(saved.Username) || string.IsNullOrWhiteSpace(saved.PasswordProtected))
        {
            return new SavedCredentialsDto(false, string.Empty, string.Empty);
        }

        var user = await _users.GetByUsernameAsync(saved.Username.Trim(), ct);
        if (user is null || !user.IsActive)
        {
            return new SavedCredentialsDto(false, string.Empty, string.Empty);
        }

        var plainPassword = _credentialProtector.Unprotect(saved.PasswordProtected);
        if (string.IsNullOrEmpty(plainPassword))
        {
            return new SavedCredentialsDto(false, string.Empty, string.Empty);
        }

        return new SavedCredentialsDto(true, saved.Username.Trim(), plainPassword);
    }

    public Task UpdateThemePreferenceAsync(long userId, string themePreference, CancellationToken ct = default)
    {
        var normalized = string.Equals(themePreference, "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";
        return _users.UpdateThemePreferenceAsync(userId, normalized, DateFormatterBr.CurrentTimestamp(), ct);
    }

    public async Task<string> GetLastThemePreferenceAsync(CancellationToken ct = default) =>
        await _users.GetLastThemePreferenceAsync(ct) ?? "light";

    // =========================================================================
    // Helpers de anti-força bruta e tokens efêmeros de recuperação
    // =========================================================================

    private static string BuildUserAttemptKey(string username)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(username.Trim().ToLowerInvariant()));
        return "u:" + Convert.ToHexStringLower(hash);
    }

    private static double CurrentUnixSeconds() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

    private async Task<int> GetLockoutRemainingSecondsAsync(string username, CancellationToken ct)
    {
        var now = CurrentUnixSeconds();
        var userAttempt = await _users.GetRecoveryAttemptAsync(BuildUserAttemptKey(username), ct);
        var globalAttempt = await _users.GetRecoveryAttemptAsync(GlobalAttemptKey, ct);

        var maxUntil = Math.Max(userAttempt?.LockedUntil ?? 0, globalAttempt?.LockedUntil ?? 0);
        return maxUntil > now ? (int)Math.Ceiling(maxUntil - now) : 0;
    }

    private async Task<int> RecordRecoveryFailureAsync(string username, CancellationToken ct)
    {
        var now = CurrentUnixSeconds();
        var nowTs = DateFormatterBr.CurrentTimestamp();

        var userLock = await IncrementAttemptKeyAsync(BuildUserAttemptKey(username), RecoveryMaxAttemptsPerUser, now, nowTs, ct);
        var globalLock = await IncrementAttemptKeyAsync(GlobalAttemptKey, RecoveryMaxAttemptsGlobal, now, nowTs, ct);

        return Math.Max(userLock, globalLock);
    }

    private async Task<int> IncrementAttemptKeyAsync(string key, int threshold, double now, string nowTs, CancellationToken ct)
    {
        var current = await _users.GetRecoveryAttemptAsync(key, ct);
        int failedCount;
        double firstFailedAt;
        double lockedUntil;

        if (current is null || ((now - current.FirstFailedAt) > RecoveryWindowSeconds && current.LockedUntil <= now))
        {
            failedCount = 1;
            firstFailedAt = now;
            lockedUntil = 0;
        }
        else
        {
            failedCount = current.FailedCount + 1;
            firstFailedAt = current.FirstFailedAt > 0 ? current.FirstFailedAt : now;
            lockedUntil = current.LockedUntil;
        }

        if (failedCount >= threshold)
        {
            var over = failedCount - threshold;
            var lockSecs = Math.Min(RecoveryMaxLockoutSeconds, RecoveryBaseLockoutSeconds * Math.Pow(2, Math.Min(over, 4)));
            lockedUntil = now + lockSecs;
        }

        await _users.UpsertRecoveryAttemptAsync(new PasswordRecoveryAttempt
        {
            AttemptKey = key,
            FailedCount = failedCount,
            FirstFailedAt = firstFailedAt,
            LockedUntil = lockedUntil,
            UpdatedAt = nowTs
        }, ct);

        return lockedUntil > now ? (int)Math.Ceiling(lockedUntil - now) : 0;
    }

    private async Task ClearRecoveryFailuresAsync(string username, CancellationToken ct)
    {
        await _users.DeleteRecoveryAttemptAsync(BuildUserAttemptKey(username), ct);
        await _users.DeleteRecoveryAttemptAsync(GlobalAttemptKey, ct);
    }

    private string IssueRecoveryToken(User user, bool requiresCpfRegistration)
    {
        PruneExpiredTokens();
        var bytes = RandomNumberGenerator.GetBytes(32);
        var token = Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        _recoveryTokens[token] = new RecoveryTokenState
        {
            UserId = user.Id,
            Username = user.Username,
            RequiresCpfRegistration = requiresCpfRegistration,
            ExpiresAtTicks = Stopwatch.GetTimestamp() + (long)(RecoveryTokenTtlSeconds * Stopwatch.Frequency)
        };
        return token;
    }

    private void PruneExpiredTokens()
    {
        var nowTicks = Stopwatch.GetTimestamp();
        foreach (var kv in _recoveryTokens)
        {
            if (kv.Value.ExpiresAtTicks <= nowTicks)
            {
                _recoveryTokens.TryRemove(kv.Key, out _);
            }
        }
    }

    private async Task ClearSavedCredentialsIfMatchingUsernameAsync(string username, CancellationToken ct)
    {
        var saved = await _users.GetSavedCredentialsAsync(ct);
        if (saved is not null && saved.RememberEnabled &&
            string.Equals(saved.Username.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            await _users.ClearSavedCredentialsAsync(DateFormatterBr.CurrentTimestamp(), ct);
        }
    }

    private static string FormatLockoutMessage(int remainingSeconds)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(remainingSeconds / 60.0));
        return $"Muitas tentativas inválidas. Aguarde aproximadamente {minutes} minuto(s) antes de tentar novamente.";
    }
}
