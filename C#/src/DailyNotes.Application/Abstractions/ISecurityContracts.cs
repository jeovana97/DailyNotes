namespace DailyNotes.Application.Abstractions;

/// <summary>
/// Hash de senhas interoperável com Python (<c>Argon2id</c> PHC + fallback <c>pbkdf2$sha256$</c>).
/// </summary>
public interface IPasswordHasher
{
    string HashPassword(string plainPassword);
    bool VerifyPassword(string plainPassword, string storedHash);
}

/// <summary>
/// Proteção criptográfica de CPF (nunca em texto puro):
/// - <see cref="ComputeLookupDigest"/>: HMAC-SHA256 determinístico para unicidade;
/// - <see cref="HashCpf"/> / <see cref="VerifyCpf"/>: Argon2id sobre <c>"cpf::" + digits</c>.
/// </summary>
public interface ICpfCryptoService
{
    string ComputeLookupDigest(string cpfDigits);
    string HashCpf(string cpfDigits);
    bool VerifyCpf(string cpfDigits, string storedHash);
}

/// <summary>
/// Proteção local de credenciais memorizadas (Windows DPAPI com prefixo <c>dpapi:</c>).
/// </summary>
public interface ICredentialProtector
{
    string Protect(string plainText);
    string? Unprotect(string protectedValue);
}
