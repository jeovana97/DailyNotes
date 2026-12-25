using System.IO;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Application;

public sealed class AuthenticationServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AuthenticationService _authService;
    private readonly SettingsService _settingsService;
    private readonly DatabaseInitializer _initializer;

    public AuthenticationServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesAuthTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "auth_test.db");

        var paths = AppPaths.ForCustomDatabase(dbPath);
        var factory = new SqliteConnectionFactory(paths);
        _initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);

        var userRepo = new UserRepository(factory);
        var settingsRepo = new SettingsRepository(factory);
        var hasher = new Argon2Pbkdf2PasswordHasher();
        var cpfCrypto = new CpfCryptoService(hasher);
        var dpapi = new WindowsDpapiProtector();

        _authService = new AuthenticationService(
            userRepo,
            hasher,
            cpfCrypto,
            dpapi,
            NullLogger<AuthenticationService>.Instance);

        _settingsService = new SettingsService(settingsRepo, userRepo);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task FluxoCompleto_SetupAdmin_Login_Dpapi_Usuarios_E_Settings()
    {
        await _initializer.InitializeAsync();

        // 1. Setup Admin inicial
        var setup = await _authService.CreateInitialAdminAsync("admin", "Administrador", "Admin@123", "529.982.247-25", requireCpf: true);
        setup.Success.Should().BeTrue();
        setup.Value.Should().NotBeNull();
        setup.Value!.IsAdmin.Should().BeTrue();
        setup.Value.MaskedCpf.Should().Be("•••.•••.•••-25");

        // Bloqueia segundo setup
        var secondSetup = await _authService.CreateInitialAdminAsync("admin2", "Outro", "1234", "52998224725");
        secondSetup.Success.Should().BeFalse();

        // 2. Autenticação case-insensitive + credenciais DPAPI
        var login = await _authService.AuthenticateAsync("ADMIN", "Admin@123");
        login.Success.Should().BeTrue();

        await _authService.SaveLoginCredentialsAsync("admin", "Admin@123");
        var saved = await _authService.GetSavedLoginCredentialsAsync();
        saved.RememberEnabled.Should().BeTrue();
        saved.Username.Should().Be("admin");
        saved.Password.Should().Be("Admin@123");

        // 3. Autocadastro de usuário comum (sem CPF obrigatório)
        var reg = await _authService.RegisterUserAsync("joao", "João Silva", "1234");
        reg.Success.Should().BeTrue();
        reg.Value!.IsAdmin.Should().BeFalse();
        reg.Value.HasCpf.Should().BeFalse();

        // 4. Proteções de Admin: não pode excluir nem rebaixar a si mesmo
        var selfDelete = await _authService.DeleteUserAsync(setup.Value, setup.Value.Id);
        selfDelete.Success.Should().BeFalse();

        var selfDemote = await _authService.UpdateUserPermissionsAsync(
            setup.Value, setup.Value.Id, "Administrador", "user", false, true);
        selfDemote.Success.Should().BeFalse();

        // 5. Settings + persistência de menu recolhido + sync de theme_preference
        var settings = AppSettings.CreateDefault(setup.Value.Id, "escuro");
        settings.MenuRecolhido = true;
        var savedSettings = await _settingsService.SaveSettingsAsync(settings, menuRecolhidoOverride: true);
        savedSettings.Tema.Should().Be("escuro");
        savedSettings.MenuRecolhido.Should().BeTrue();

        var loadedSettings = await _settingsService.GetSettingsAsync(setup.Value.Id);
        loadedSettings.Tema.Should().Be("escuro");
        loadedSettings.MenuRecolhido.Should().BeTrue();

        var refreshedAdmin = await _authService.GetUserByIdAsync(setup.Value.Id);
        refreshedAdmin!.ThemePreference.Should().Be("dark");
    }

    [Fact]
    public async Task RecuperacaoSenha_DeveSuportarAdminLegadoSemCpfComChave11111111111EBloqueioProgressivo()
    {
        await _initializer.InitializeAsync();

        // Cria Admin legado sem CPF (requireCpf: false)
        var adminRes = await _authService.CreateInitialAdminAsync("legacyadmin", "Admin Legado", "OldPass1", cpf: null, requireCpf: false);
        adminRes.Success.Should().BeTrue();
        adminRes.Value!.HasCpf.Should().BeFalse();

        // Etapa 1: Admin legado sem CPF segue para etapa de CPF (não bloqueia em admin_reset_required)
        var check = await _authService.CheckPasswordRecoveryRequirementAsync("legacyadmin");
        check.Requirement.Should().Be(PasswordRecoveryRequirement.RequireCpf);

        // Etapa 2: Chave legada 111.111.111-11 exige cadastro obrigatório de CPF real
        var verify = await _authService.VerifyPasswordRecoveryIdentityAsync("legacyadmin", CpfValidator.LegacyNoCpfRecoveryKey);
        verify.Success.Should().BeTrue();
        verify.RequiresCpfRegistration.Should().BeTrue();
        verify.Token.Should().NotBeNullOrEmpty();

        // Tentar completar sem vincular CPF real deve falhar
        var premature = await _authService.CompletePasswordRecoveryAsync(verify.Token!, "NovaSenha1", "NovaSenha1");
        premature.Success.Should().BeFalse();

        // Etapa 2B: Vincular CPF real rejeita 111.111.111-11 e aceita CPF válido
        var badBind = await _authService.BindCpfInPasswordRecoveryAsync(verify.Token!, "111.111.111-11");
        badBind.Success.Should().BeFalse();

        var goodBind = await _authService.BindCpfInPasswordRecoveryAsync(verify.Token!, "529.982.247-25");
        goodBind.Success.Should().BeTrue();

        // Etapa 3: Redefine senha e persiste CPF atomicamente
        var complete = await _authService.CompletePasswordRecoveryAsync(verify.Token!, "NovaSenha@2026", "NovaSenha@2026");
        complete.Success.Should().BeTrue();

        var login = await _authService.AuthenticateAsync("legacyadmin", "NovaSenha@2026");
        login.Success.Should().BeTrue();
        login.Value!.HasCpf.Should().BeTrue();
        login.Value.MaskedCpf.Should().Be("•••.•••.•••-25");

        // Bloqueio progressivo após 5 tentativas inválidas
        for (var i = 0; i < 5; i++)
        {
            var fail = await _authService.VerifyPasswordRecoveryIdentityAsync("legacyadmin", "111.222.333-44");
            fail.Success.Should().BeFalse();
            if (i == 4)
            {
                fail.RemainingLockSeconds.Should().BeGreaterThan(0);
            }
        }

        var lockedCheck = await _authService.CheckPasswordRecoveryRequirementAsync("legacyadmin");
        lockedCheck.Requirement.Should().Be(PasswordRecoveryRequirement.Locked);
    }
}
