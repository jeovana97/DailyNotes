using System.Security.Cryptography;
using System.Text;
using DailyNotes.Application.Abstractions;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Infrastructure.Security;

/// <summary>
/// Proteção criptográfica de CPF com paridade bit-a-bit ao Python:
/// - <c>cpf_lookup_digest</c>: HMAC-SHA256(key="DailyNotes::CPF::LookupDigest::v1", msg=11 dígitos ASCII), hex lowercase;
/// - <c>cpf_hash</c>: Argon2id/PBKDF2 sobre <c>"cpf::" + 11 dígitos</c>.
/// </summary>
public sealed class CpfCryptoService : ICpfCryptoService
{
    private static readonly byte[] LookupKey = Encoding.ASCII.GetBytes("DailyNotes::CPF::LookupDigest::v1");
    private readonly IPasswordHasher _passwordHasher;

    public CpfCryptoService(IPasswordHasher passwordHasher)
    {
        _passwordHasher = passwordHasher;
    }

    public string ComputeLookupDigest(string cpfDigits)
    {
        var digits = CpfValidator.NormalizeDigits(cpfDigits);
        var hash = HMACSHA256.HashData(LookupKey, Encoding.ASCII.GetBytes(digits));
        return Convert.ToHexStringLower(hash);
    }

    public string HashCpf(string cpfDigits)
    {
        var digits = CpfValidator.NormalizeDigits(cpfDigits);
        return _passwordHasher.HashPassword($"cpf::{digits}");
    }

    public bool VerifyCpf(string cpfDigits, string storedHash)
    {
        var digits = CpfValidator.NormalizeDigits(cpfDigits);
        return _passwordHasher.VerifyPassword($"cpf::{digits}", storedHash);
    }
}
