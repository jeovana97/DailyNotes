using System.IO;
using System.Windows;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Domain.Entities;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed class NotesSaveAndFolderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public NotesSaveAndFolderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesSaveFolderTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "notes_save_folder_test.db");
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
    public async Task SaveNoteCommand_DeveEstarHabilitadoParaNovaNotaEEdicaoESalvarNoBanco()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pasta = (await noteService.CreateFolderAsync(user.Id, "Projetos")).Value!;

        var vm = CreateNotesViewModel(noteService, diaryService, paths, imageService);
        await vm.ActivateAsync(user);

        // 1. Nova nota: SaveNoteCommand deve aceitar null (binding sem CommandParameter no WPF)
        vm.SaveNoteCommand.CanExecute(null).Should().BeTrue();
        vm.NewNoteCommand.CanExecute(null).Should().BeTrue();
        vm.CreateFolderCommand.CanExecute(null).Should().BeTrue();

        // Seleciona pasta na árvore e salva nova nota via SaveNoteCommand
        var pastaRow = vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pasta.Id);
        await vm.ActivateTreeRowAsync(pastaRow);

        vm.NoteTitle = "Nota Criada Pelo Botao Salvar";
        vm.OnEditorContentModified("Conteúdo inicial da nova nota", string.Empty);

        await vm.SaveNoteCommand.ExecuteAsync(null);

        vm.EditingNoteId.Should().NotBeNull();
        vm.HasSavedNoteLoaded.Should().BeTrue();
        vm.HasUnsavedChanges.Should().BeFalse();

        var savedInDb = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        savedInDb.Should().NotBeNull();
        savedInDb!.Title.Should().Be("Nota Criada Pelo Botao Salvar");
        savedInDb.FolderId.Should().Be(pasta.Id);

        // 2. Edição de nota existente: SaveNoteCommand deve continuar habilitado e salvar alterações
        vm.SaveNoteCommand.CanExecute(null).Should().BeTrue();
        vm.NoteTitle = "Nota Editada Pelo Botao Salvar";
        vm.OnEditorContentModified("Conteúdo atualizado", string.Empty);

        await vm.SaveNoteCommand.ExecuteAsync(null);

        vm.HasUnsavedChanges.Should().BeFalse();
        var updatedInDb = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        updatedInDb!.Title.Should().Be("Nota Editada Pelo Botao Salvar");
        updatedInDb.Content.Should().Be("Conteúdo atualizado");
        updatedInDb.FolderId.Should().Be(pasta.Id);
    }

    [Fact]
    public async Task EdicaoDoTitulo_DeveDispararAutoSaveEPersistirNovoTitulo()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pasta = (await noteService.CreateFolderAsync(user.Id, "Trabalho")).Value!;
        var nota = (await noteService.SaveNoteAsync(user.Id, null, pasta.Id, "Título Original", "Corpo preservado")).Value!;

        var vm = CreateNotesViewModel(noteService, diaryService, paths, imageService);
        var autoSaveRequests = 0;
        var autoSaveCancels = 0;
        vm.AutoSaveRequested += () => autoSaveRequests++;
        vm.AutoSaveCancelRequested += () => autoSaveCancels++;

        await vm.ActivateAsync(user, openNoteId: nota.Id);
        autoSaveRequests = 0;
        autoSaveCancels = 0;

        // 1. Alterar somente o título deve marcar alteração não salva e solicitar agendamento do auto-save
        vm.NoteTitle = "Título Atualizado Automaticamente";

        vm.HasUnsavedChanges.Should().BeTrue();
        autoSaveRequests.Should().Be(1);

        // Simula disparo do timer de auto-save (silent: true)
        var saved = await vm.SaveNoteAsync(silent: true);
        saved.Should().BeTrue();
        vm.HasUnsavedChanges.Should().BeFalse();

        // Verifica persistência no banco e atualização imediata na árvore lateral
        var persisted = await noteService.GetNoteAsync(user.Id, nota.Id);
        persisted!.Title.Should().Be("Título Atualizado Automaticamente");
        persisted.Content.Should().Be("Corpo preservado");
        persisted.FolderId.Should().Be(pasta.Id);
        vm.VisibleTreeRows.Single(r => !r.IsFolder && r.Id == nota.Id).DisplayName.Should().Be("Título Atualizado Automaticamente");

        // 2. Apagar o título (deixar em branco) não deve agendar auto-save, mas cancelar eventual timer pendente
        autoSaveRequests = 0;
        autoSaveCancels = 0;
        vm.NoteTitle = "   ";
        autoSaveRequests.Should().Be(0);
        autoSaveCancels.Should().BeGreaterThanOrEqualTo(1);

        // 3. Digitar título válido em nova nota (após conteúdo) deve disparar auto-save
        await vm.NewNoteInFolderAsync(pasta.Id);
        vm.HasUnsavedChanges = false;
        autoSaveRequests = 0;

        vm.OnEditorContentModified("Texto digitado antes do título", string.Empty);
        vm.NoteTitle = "Nova Nota Com Autosave no Titulo";
        autoSaveRequests.Should().Be(1);

        (await vm.SaveNoteAsync(silent: true)).Should().BeTrue();
        var newSaved = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        newSaved!.Title.Should().Be("Nova Nota Com Autosave no Titulo");
        newSaved.FolderId.Should().Be(pasta.Id);
    }

    [Fact]
    public async Task SelecionarPastaEGerarNovaNota_DeveSalvarNaPastaSelecionadaENaoNaRaiz()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pastaPai = (await noteService.CreateFolderAsync(user.Id, "Clientes")).Value!;
        var subPasta = (await noteService.CreateFolderAsync(user.Id, "Fiscal", pastaPai.Id)).Value!;
        var notaNaRaiz = (await noteService.SaveNoteAsync(user.Id, null, null, "Nota Raiz Existente", "Texto raiz")).Value!;

        var vm = CreateNotesViewModel(noteService, diaryService, paths, imageService);
        await vm.ActivateAsync(user);

        // Cenário 1: Em nova nota já aberta, clicar na pasta na árvore deve atualizar imediatamente a pasta do editor
        var rowPai = vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pastaPai.Id);
        await vm.ActivateTreeRowAsync(rowPai);

        vm.ActiveFolderId.Should().Be(pastaPai.Id);
        vm.SelectedEditorFolder.Should().NotBeNull();
        vm.SelectedEditorFolder!.FolderId.Should().Be(pastaPai.Id);

        vm.NoteTitle = "Nota Direta na Pasta Pai";
        await vm.SaveNoteCommand.ExecuteAsync(null);
        var n1 = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        n1!.FolderId.Should().Be(pastaPai.Id);

        // Cenário 2: Com uma nota da Raiz aberta, selecionar subpasta na árvore e clicar em "+ Nota"
        await vm.OpenNoteByIdAsync(notaNaRaiz.Id);
        vm.SelectedEditorFolder!.FolderId.Should().BeNull();

        // Expande Pasta Pai se necessário e seleciona Subpasta
        if (!vm.VisibleTreeRows.Any(r => r.IsFolder && r.Id == subPasta.Id))
        {
            await vm.ActivateTreeRowAsync(vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pastaPai.Id));
        }

        var rowSub = vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == subPasta.Id);
        await vm.ActivateTreeRowAsync(rowSub);

        // A nota da raiz ainda aberta não deve ter sido movida, mas ActiveFolderId e destaque visual apontam para a subpasta
        vm.ActiveFolderId.Should().Be(subPasta.Id);
        vm.SelectedEditorFolder!.FolderId.Should().BeNull();
        vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == subPasta.Id).IsActiveFolder.Should().BeTrue();

        // Gera nova nota via botão "+ Nota" / "+ Nova" (NewNoteCommand)
        await vm.NewNoteCommand.ExecuteAsync(null);

        vm.EditingNoteId.Should().BeNull();
        vm.ActiveFolderId.Should().Be(subPasta.Id);
        vm.SelectedEditorFolder.Should().NotBeNull();
        vm.SelectedEditorFolder!.FolderId.Should().Be(subPasta.Id);

        vm.NoteTitle = "Nota na Subpasta Fiscal";
        await vm.SaveNoteCommand.ExecuteAsync(null);
        var n2 = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        n2!.FolderId.Should().Be(subPasta.Id);
        vm.SelectedEditorFolder!.FolderId.Should().Be(subPasta.Id);

        // Cenário 3: Menu de contexto "Nova Nota nesta Pasta" (NewNoteInFolderAsync)
        await vm.NewNoteInFolderAsync(pastaPai.Id);
        vm.SelectedEditorFolder!.FolderId.Should().Be(pastaPai.Id);
        vm.NoteTitle = "Nota Via Menu de Contexto";
        await vm.SaveNoteCommand.ExecuteAsync(null);
        var n3 = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        n3!.FolderId.Should().Be(pastaPai.Id);

        // Cenário 4: Selecionar Raiz explicitamente continua salvando na Raiz (FolderId == null)
        await vm.NewNoteInFolderAsync(null);
        vm.SelectedEditorFolder!.FolderId.Should().BeNull();
        vm.NoteTitle = "Nota Explicita na Raiz";
        await vm.SaveNoteCommand.ExecuteAsync(null);
        var n4 = await noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value);
        n4!.FolderId.Should().BeNull();
    }

    [Fact]
    public async Task NotesViewWpf_BotaoSalvarDeveEstarHabilitado_TituloDeveIniciarTimerAutosave_EComboPastaDeveSincronizar()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pasta = (await noteService.CreateFolderAsync(user.Id, "Financeiro")).Value!;

        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                WpfTestBootstrap.EnsureInitialized();
                var vm = CreateNotesViewModel(noteService, diaryService, paths, imageService);
                var view = new NotesView { DataContext = vm };

                vm.ActivateAsync(user).GetAwaiter().GetResult();

                view.Measure(new Size(1100, 720));
                view.Arrange(new Rect(0, 0, 1100, 720));
                view.UpdateLayout();

                // 1. Botão Salvar habilitado na criação de nova nota
                view.BtnSaveNote.IsEnabled.Should().BeTrue();
                view.BtnExplorerNewNote.IsEnabled.Should().BeTrue();
                view.BtnEditorNewNote.IsEnabled.Should().BeTrue();

                // 2. Selecionar pasta na árvore -> gerar nova nota -> ComboBox e ViewModel refletem a pasta selecionada
                var pastaRow = vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pasta.Id);
                vm.ActivateTreeRowAsync(pastaRow).GetAwaiter().GetResult();
                vm.NewNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                view.UpdateLayout();

                vm.SelectedEditorFolder.Should().NotBeNull();
                vm.SelectedEditorFolder!.FolderId.Should().Be(pasta.Id);
                view.CmbEditorFolder.SelectedItem.Should().Be(vm.SelectedEditorFolder);

                // 3. Digitar no campo de título deve ativar o timer de auto-save (5s)
                view.IsAutosaveTimerRunning.Should().BeFalse();
                view.TxtNoteTitle.Text = "Relatório Mensal Financeiro";
                view.UpdateLayout();

                vm.NoteTitle.Should().Be("Relatório Mensal Financeiro");
                vm.HasUnsavedChanges.Should().BeTrue();
                view.IsAutosaveTimerRunning.Should().BeTrue();

                // 4. Salvar via botão -> nota salva na pasta Financeiro, timer parado e botão Salvar segue habilitado em edição
                vm.SaveNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                view.UpdateLayout();

                view.BtnSaveNote.IsEnabled.Should().BeTrue();
                view.IsAutosaveTimerRunning.Should().BeFalse();

                var saved = noteService.GetNoteAsync(user.Id, vm.EditingNoteId!.Value).GetAwaiter().GetResult();
                saved.Should().NotBeNull();
                saved!.FolderId.Should().Be(pasta.Id);
                saved.Title.Should().Be("Relatório Mensal Financeiro");

                // 5. Editar apenas o título da nota existente -> timer de auto-save volta a rodar
                view.TxtNoteTitle.Text = "Relatório Mensal Financeiro v2";
                view.UpdateLayout();

                view.IsAutosaveTimerRunning.Should().BeTrue();
                view.BtnSaveNote.IsEnabled.Should().BeTrue();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private async Task<(User User, NoteService NoteService, DiaryService DiaryService, AppPaths Paths, LocalImageService ImageService)> CreateEnvironmentAsync()
    {
        var paths = AppPaths.ForCustomDatabase(_dbPath);
        var factory = new SqliteConnectionFactory(paths);
        var initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);
        await initializer.InitializeAsync();

        var userRepo = new UserRepository(factory);
        var hasher = new Argon2Pbkdf2PasswordHasher();
        var authService = new AuthenticationService(
            userRepo,
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);

        var user = (await authService.CreateInitialAdminAsync("admin", "Administrador", "1234")).Value!;
        var imageService = new LocalImageService(paths, factory, NullLogger<LocalImageService>.Instance);
        var noteService = new NoteService(new NoteRepository(factory), NullLogger<NoteService>.Instance, imageService);
        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance, imageService);

        return (user, noteService, diaryService, paths, imageService);
    }

    private static NotesViewModel CreateNotesViewModel(
        INoteService noteService,
        IDiaryService diaryService,
        IAppPaths paths,
        IImageService imageService)
    {
        var themeManager = Substitute.For<IThemeManager>();
        themeManager.CurrentSettings.Returns(AppSettings.CreateDefault());
        var dialogService = Substitute.For<IDialogService>();
        var clipSvc = Substitute.For<IRichClipboardService>();
        var spellSvc = Substitute.For<ISpellCheckService>();
        var thumbCache = new ImageThumbnailCache();

        return new NotesViewModel(
            noteService,
            diaryService,
            themeManager,
            dialogService,
            paths,
            imageService,
            clipSvc,
            spellSvc,
            thumbCache);
    }
}
