using System.Security.Cryptography;
using System.Text;
using DailyNotes.Application.Abstractions;
using Isopoh.Cryptography.Argon2;

namespace DailyNotes.Infrastructure.Security;

/// <summary>
/// Implementação 100% interoperável com o módulo Python <c>authentication_service.py</c>:
/// - Primário: Argon2id (<c>m=65536, t=2, p=1, hashLen=32, salt=16B</c>, formato PHC <c>$argon2id$v=19$...</c>);
/// - Fallback legado: <c>pbkdf2$sha256$100000$&lt;salt_hex&gt;$&lt;key_hex&gt;</c>.
/// </summary>
public sealed class Argon2Pbkdf2PasswordHasher : IPasswordHasher
{
    public string HashPassword(string plainPassword)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var config = new Argon2Config
        {
            Type = Argon2Type.HybridAddressing, // Argon2id
            Version = Argon2Version.Nineteen,   // v=19
            TimeCost = 2,
            MemoryCost = 65536,                 // 64 MiB
            Lanes = 1,
            Threads = 1,
            HashLength = 32,
            Salt = salt,
            Password = Encoding.UTF8.GetBytes(plainPassword)
        };

        return Argon2.Hash(config);
    }

    public bool VerifyPassword(string plainPassword, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(storedHash) || plainPassword is null)
        {
            return false;
        }

        if (storedHash.StartsWith("$argon2", StringComparison.Ordinal))
        {
            try
            {
                return Argon2.Verify(storedHash, plainPassword);
            }
            catch
            {
                return false;
            }
        }

        if (storedHash.StartsWith("pbkdf2$", StringComparison.Ordinal))
        {
            return VerifyPbkdf2Legacy(plainPassword, storedHash);
        }

        return false;
    }

    private static bool VerifyPbkdf2Legacy(string plainPassword, string storedHash)
    {
        // Formato: pbkdf2$sha256$100000$<salt_hex>$<key_hex>
        var parts = storedHash.Split('$');
        if (parts.Length != 5 || !string.Equals(parts[1], "sha256", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!int.TryParse(parts[2], out var iterations) || iterations <= 0)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromHexString(parts[3]);
            var expectedKey = Convert.FromHexString(parts[4]);
            var derived = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(plainPassword),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expectedKey.Length);

            return CryptographicOperations.FixedTimeEquals(derived, expectedKey);
        }
        catch
        {
            return false;
        }
    }
}
