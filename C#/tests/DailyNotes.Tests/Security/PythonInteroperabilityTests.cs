using System.IO;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Security;
using Dapper;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.Security;

public sealed class PythonInteroperabilityTests
{
    // Vetores reais gerados diretamente pelo módulo Python services/authentication_service.py
    private const string PythonArgon2PasswordHash =
        "$argon2id$v=19$m=65536,t=2,p=1$uvUHxMT81YXlJAvcPEk8kA$M3l/dGfBqrUtMmMWvgdc/UKmYgkGKlmWpnNqSk98Z5o";

    private const string PythonPbkdf2PasswordHash =
        "pbkdf2$sha256$100000$00112233445566778899aabbccddeeff$b8fe6eab1b7b4a57f0817625ca2a2eab2dfd3af2c32007ec1fe376d3f35657cf";

    private const string PythonCpfDigest =
        "2102d371d85530c0fdbd568f217747ec9324e17b0c0fd6c70edbb88d96fb9ffe";

    private const string PythonCpfArgon2Hash =
        "$argon2id$v=19$m=65536,t=2,p=1$E2nW/fpQHTAfNjqLnxYhXA$8Zc327bLumBgiWk9874kT5jkWUDOxj6XlfqT/a5mWx4";

    [Fact]
    public void Argon2Hasher_DeveValidarHashGeradoPeloPythonEGerarFormatoPhcCompativel()
    {
        var hasher = new Argon2Pbkdf2PasswordHasher();

        hasher.VerifyPassword("SenhaTeste@2026", PythonArgon2PasswordHash).Should().BeTrue();
        hasher.VerifyPassword("SenhaErrada", PythonArgon2PasswordHash).Should().BeFalse();

        var csharpHash = hasher.HashPassword("MinhaNovaSenha!");
        csharpHash.Should().StartWith("$argon2id$v=19$m=65536,t=2,p=1$");
        hasher.VerifyPassword("MinhaNovaSenha!", csharpHash).Should().BeTrue();
    }

    [Fact]
    public void Pbkdf2Fallback_DeveValidarHashLegadoDoPython()
    {
        var hasher = new Argon2Pbkdf2PasswordHasher();

        hasher.VerifyPassword("SenhaLegada123", PythonPbkdf2PasswordHash).Should().BeTrue();
        hasher.VerifyPassword("OutraSenha", PythonPbkdf2PasswordHash).Should().BeFalse();
    }

    [Fact]
    public void CpfCryptoService_DeveBaterBitABitComPython()
    {
        var hasher = new Argon2Pbkdf2PasswordHasher();
        var cpfCrypto = new CpfCryptoService(hasher);

        cpfCrypto.ComputeLookupDigest("529.982.247-25").Should().Be(PythonCpfDigest);
        cpfCrypto.VerifyCpf("529.982.247-25", PythonCpfArgon2Hash).Should().BeTrue();
        cpfCrypto.VerifyCpf("111.111.111-11", PythonCpfArgon2Hash).Should().BeFalse();
    }

    [Fact]
    public void WindowsDpapiProtector_DeveProtegerEDesprotegerComPrefixoCompativel()
    {
        var protector = new WindowsDpapiProtector();

        var protectedValue = protector.Protect("SenhaSecreta#123");
        protectedValue.Should().StartWith("dpapi:");
        protector.Unprotect(protectedValue).Should().Be("SenhaSecreta#123");

        // Fallback legado b64:
        var legacyB64 = "b64:" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("FallbackPass"));
        protector.Unprotect(legacyB64).Should().Be("FallbackPass");
    }

    [Fact]
    public void AppPaths_DeveBloquearAcessoAoBancoOriginalDoProjetoPython()
    {
        var act = () => AppPaths.ForCustomDatabase(@"D:\Projetos\DailyNotes\python\data\diario.db");
        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*banco original do projeto Python*");
    }

    [Fact]
    public async Task DevDataCopy_DeveLerDadosReaisEFts5TrigramECredencialDpapiDoPython()
    {
        var devDbPath = @"D:\Projetos\DailyNotes\C#\dev-data\data\diario.db";
        if (!File.Exists(devDbPath))
        {
            return; // Ignora graciosamente em ambientes CI sem cópia local
        }

        var paths = AppPaths.ForCustomDatabase(devDbPath, isDevMode: true);
        var factory = new SqliteConnectionFactory(paths);

        await using var conn = await factory.OpenConnectionAsync();

        var usersCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM users");
        var diariesCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM diaries");
        var notesCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM notes");
        var foldersCount = await conn.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM note_folders");

        usersCount.Should().BeGreaterThanOrEqualTo(1);
        diariesCount.Should().BeGreaterThan(1000);
        notesCount.Should().BeGreaterThan(100);
        foldersCount.Should().BeGreaterThan(10);

        // Valida consulta FTS5 Trigram real no runtime SQLite .NET 10
        var ftsCount = await conn.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM diaries_fts_trigram WHERE diaries_fts_trigram MATCH '\"com\"'");
        ftsCount.Should().BeGreaterThan(0);

        // Valida que DPAPI do C# descriptografa credencial gravada pelo Python no mesmo usuário Windows
        var savedProtected = await conn.ExecuteScalarAsync<string?>(
            "SELECT password_protected FROM login_credentials WHERE id = 1 AND remember_enabled = 1");

        if (!string.IsNullOrWhiteSpace(savedProtected) && savedProtected.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            var protector = new WindowsDpapiProtector();
            var decrypted = protector.Unprotect(savedProtected);
            decrypted.Should().NotBeNullOrEmpty("o DPAPI C# deve ser 100% interoperável com o DPAPI gravado pelo Python");
        }
    }
}
