using System.IO;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Domain.Entities;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly DatabaseInitializer _initializer;
    private readonly AuthenticationService _authService;
    private readonly SettingsService _settingsService;
    private readonly WpfProfilePhotoValidator _photoValidator = new();

    public SettingsViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesSettingsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "settings_test.db");

        _paths = AppPaths.ForCustomDatabase(dbPath);
        var factory = new SqliteConnectionFactory(_paths);
        _initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);

        var userRepo = new UserRepository(factory);
        var settingsRepo = new SettingsRepository(factory);
        var hasher = new Argon2Pbkdf2PasswordHasher();

        _authService = new AuthenticationService(
            userRepo,
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);

        _settingsService = new SettingsService(settingsRepo, userRepo, _photoValidator);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task SettingsViewModel_FluxoTemasCoresWcagPreviewCancelarSalvarERestaurar()
    {
        await _initializer.InitializeAsync();
        var admin = (await _authService.CreateInitialAdminAsync("admin", "Admin Teste", "1234")).Value!;

        var themeManager = Substitute.For<IThemeManager>();
        var fontsProvider = Substitute.For<ISystemFontsProvider>();
        fontsProvider.GetInstalledFontFamilies().Returns(["Segoe UI", "Arial", "Calibri", "Consolas", "Verdana"]);

        var dialogService = Substitute.For<IDialogService>();
        dialogService.AskConfirmation(Arg.Any<string>(), Arg.Any<string>()).Returns(true);

        var vm = new SettingsViewModel(
            _settingsService,
            themeManager,
            fontsProvider,
            _photoValidator,
            dialogService,
            _paths);

        await vm.LoadAsync(admin);

        // 11 temas carregados e estado inicial limpo
        vm.ThemeCards.Should().HaveCount(11);
        vm.Tema.Should().Be("claro");
        vm.HasUnsavedChanges.Should().BeFalse();

        // Seleciona tema 'roxo'
        vm.SelectThemePresetCommand.Execute("roxo");
        vm.Tema.Should().Be("roxo");
        vm.CorDestaque.Should().Be("#7C3AED");
        vm.HasUnsavedChanges.Should().BeTrue();

        // Personaliza cor manualmente -> alterna automaticamente para 'personalizado' + valida WCAG
        vm.CorTexto = "#FFFFFF"; // Branco sobre painel branco -> baixo contraste!
        vm.Tema.Should().Be("personalizado");
        vm.ContrastWarning.Should().NotBeNullOrEmpty("branco sobre branco deve emitir alerta WCAG");

        // Corrige cor do texto -> alerta desaparece
        vm.CorTexto = "#0F172A";
        vm.ContrastWarning.Should().BeEmpty();

        // Pré-visualizar aplica tema sem salvar; Cancelar reverte para 'claro'
        vm.PreviewChangesCommand.Execute(null);
        vm.IsPreviewActive.Should().BeTrue();
        themeManager.Received().ApplySettings(Arg.Is<AppSettings>(s => s.Tema == "personalizado"));

        vm.CancelChangesCommand.Execute(null);
        vm.IsPreviewActive.Should().BeFalse();
        vm.HasUnsavedChanges.Should().BeFalse();
        vm.Tema.Should().Be("claro");
        themeManager.Received().ApplySettings(Arg.Is<AppSettings>(s => s.Tema == "claro"));

        // Filtro sob demanda de fontes
        vm.SelectCategoryCommand.Execute("fonts");
        vm.FilteredFonts.Should().Contain(["Segoe UI", "Consolas"]);
        vm.FontSearchFilter = "Cons";
        vm.FilteredFonts.Should().Contain("Consolas");

        // Escolhe tema escuro + fonte Consolas nas anotações e SALVA
        vm.SelectThemePresetCommand.Execute("escuro");
        vm.FonteAnotacao = "Consolas";
        vm.TamanhoFonteAnotacao = 18;
        vm.EstiloFonteAnotacao = "bold";
        await vm.SaveSettingsCommand.ExecuteAsync(null);

        vm.HasUnsavedChanges.Should().BeFalse();
        vm.IsPreviewActive.Should().BeFalse();

        var persisted = await _settingsService.GetSettingsAsync(admin.Id);
        persisted.Tema.Should().Be("escuro");
        persisted.FonteAnotacao.Should().Be("Consolas");
        persisted.TamanhoFonteAnotacao.Should().Be(18);
        persisted.EstiloFonteAnotacao.Should().Be("bold");

        // Restaurar Padrão volta para Claro e mantém integridade
        await vm.RestoreDefaultsCommand.ExecuteAsync(null);
        vm.Tema.Should().Be("claro");
        vm.FonteAnotacao.Should().Be("Segoe UI");
        (await _settingsService.GetSettingsAsync(admin.Id)).Tema.Should().Be("claro");
    }

    [Fact]
    public void WpfProfilePhotoValidator_DeveValidarPngRealERejeitarInvalidos()
    {
        // Arquivo inexistente
        _photoValidator.ValidatePhotoPath(Path.Combine(_tempDir, "nao_existe.png")).Success.Should().BeFalse();

        // Extensão inválida (.txt)
        var txtFile = Path.Combine(_tempDir, "foto.txt");
        File.WriteAllText(txtFile, "nao e imagem");
        _photoValidator.ValidatePhotoPath(txtFile).Success.Should().BeFalse();

        // PNG corrompido
        var corruptPng = Path.Combine(_tempDir, "corrupt.png");
        File.WriteAllText(corruptPng, "bytes invalidos");
        _photoValidator.ValidatePhotoPath(corruptPng).Success.Should().BeFalse();

        // PNG real 1x1 válido
        var validPng = Path.Combine(_tempDir, "valid.png");
        var png1x1Bytes = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        File.WriteAllBytes(validPng, png1x1Bytes);

        _photoValidator.ValidatePhotoPath(validPng).Success.Should().BeTrue();
    }

    [Fact]
    public async Task SettingsViewModel_DeveProtegerContraSaidaComAlteracoesNaoSalvas()
    {
        await _initializer.InitializeAsync();
        var admin = (await _authService.CreateInitialAdminAsync("admin2", "Admin 2", "1234")).Value!;

        var themeManager = Substitute.For<IThemeManager>();
        var fontsProvider = Substitute.For<ISystemFontsProvider>();
        var dialogService = Substitute.For<IDialogService>();

        var vm = new SettingsViewModel(_settingsService, themeManager, fontsProvider, _photoValidator, dialogService, _paths);
        await vm.LoadAsync(admin);

        // Sem alterações -> permite sair sem perguntar
        vm.ConfirmDiscardIfUnsaved().Should().BeTrue();
        dialogService.DidNotReceive().AskConfirmation(Arg.Any<string>(), Arg.Any<string>());

        // Com alteração e usuário recusa descartar -> bloqueia saída
        vm.SelectThemePresetCommand.Execute("verde");
        dialogService.AskConfirmation(Arg.Any<string>(), Arg.Any<string>()).Returns(false);
        vm.ConfirmDiscardIfUnsaved().Should().BeFalse();
        vm.Tema.Should().Be("verde");

        // Com alteração e usuário aceita descartar -> reverte e permite saída
        dialogService.AskConfirmation(Arg.Any<string>(), Arg.Any<string>()).Returns(true);
        vm.ConfirmDiscardIfUnsaved().Should().BeTrue();
        vm.Tema.Should().Be("claro");
        vm.HasUnsavedChanges.Should().BeFalse();
    }
}
