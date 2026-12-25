using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using Dapper;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed class NotesDragDropTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public NotesDragDropTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesDragDropTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "dragdrop_test.db");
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
    public async Task ArrastarEMoverNota_EntrePastasNiveisESubpastas_DevePreservarIdConteudoFormatacaoImagensHistoricoPesquisaEPersistencia()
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
        var noteRepo = new NoteRepository(factory);
        var noteService = new NoteService(noteRepo, NullLogger<NoteService>.Instance, imageService);
        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance, imageService);
        var searchService = new SearchService(new SearchRepository(factory), noteRepo);
        var taskService = new TaskService(new TaskRepository(factory), NullLogger<TaskService>.Instance);
        var importHistoryRepo = new ImportHistoryRepository(factory);

        // Cria hierarquia multinível de pastas
        var pastaA = (await noteService.CreateFolderAsync(user.Id, "Projetos")).Value!;
        var pastaB = (await noteService.CreateFolderAsync(user.Id, "Clientes")).Value!;
        var subB1 = (await noteService.CreateFolderAsync(user.Id, "Fiscal", pastaB.Id)).Value!;
        var subB2 = (await noteService.CreateFolderAsync(user.Id, "NFe 2026", subB1.Id)).Value!;
        var arquivoMorto = (await noteService.CreateFolderAsync(user.Id, "Arquivo Morto")).Value!;
        await noteService.SetFolderIgnoreInSearchAsync(user.Id, arquivoMorto.Id, ignoreInSearch: true, includeSubfolders: false);

        // Salva uma imagem real e vincula à nota via formatting_json
        var pngBytes = CreateSamplePngBytes();
        var savedImg = await imageService.ImportImageBytesAsync(pngBytes, "comprovante.png");
        savedImg.Success.Should().BeTrue();
        var relPath = savedImg.Value!.RelativePath.Replace("\\", "/", StringComparison.Ordinal);

        var formattingJson = $$"""
            {"font_family":"Consolas","font_size":14,"spans":[{"tag":"bold","start":"1.0","end":"1.9"}],"images":[{"path":"{{relPath}}","index":"2.0","name":"comprovante.png","width":320}]}
            """;
        const string content = "Relatório de Integração Fiscal\n\nDetalhes preservados após movimentação.";

        var createdNote = (await noteService.SaveNoteAsync(
            user.Id,
            null,
            pastaA.Id,
            "Guia Fiscal DragDrop",
            content,
            formattingJson)).Value!;

        var originalId = createdNote.Id;
        var originalCreatedAt = createdNote.CreatedAt;

        // Vincula histórico de importação e cria uma tarefa com histórico no banco
        await importHistoryRepo.RecordImportAsync(new ImportHistoryEntry
        {
            UserId = user.Id,
            Filename = "guia.docx",
            FilePath = @"C:\docs\guia.docx",
            TargetType = "note",
            FolderId = pastaA.Id,
            FolderName = pastaA.Name,
            NoteId = originalId,
            ImportedAt = "2026-12-22 10:00:00"
        });

        var createdTask = (await taskService.CreateTaskAsync(
            user.Id,
            new TaskCreateOrUpdateDto(
                Title: "Revisar Guia Fiscal",
                Description: "Validar após reorganização",
                StartDate: "2026-12-22",
                DueDate: "2026-12-25",
                DueTime: "10:00",
                Priority: "alta",
                Status: "pendente",
                Category: "Fiscal",
                ReminderEnabled: false))).Value!.Task;

        await taskService.AddProgressUpdateAsync(user.Id, createdTask.Id, "Tarefa criada antes do drag and drop");

        // Inicializa o NotesViewModel e ativa para o usuário
        var vm = CreateNotesViewModel(noteService, diaryService, paths, imageService);
        await vm.ActivateAsync(user);

        // Expande PastaA para expor a nota na árvore (PastaB continua recolhida!)
        var rowPastaA = vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pastaA.Id);
        await vm.ActivateTreeRowAsync(rowPastaA);

        var noteRow = vm.VisibleTreeRows.Single(r => !r.IsFolder && r.Id == originalId);
        noteRow.FolderId.Should().Be(pastaA.Id);

        // 1. Inicia arraste -> feedback visual na nota e no banner
        vm.BeginNoteDrag(noteRow);
        vm.IsDraggingNote.Should().BeTrue();
        noteRow.IsDragging.Should().BeTrue();
        vm.DragPreviewBannerText.Should().Contain("Guia Fiscal DragDrop");

        // Arrastar sobre a mesma pasta deve ser rejeitado
        vm.CanDropNoteOnTarget(originalId, pastaA.Id, pastaA.Id).Should().BeFalse();
        vm.UpdateDragTarget(pastaA.Id, isOverAnyDropZone: true);
        vm.IsDragPreviewValid.Should().BeFalse();
        vm.VisibleTreeRows.Where(r => r.IsDragTarget).Should().BeEmpty();

        // Arrastar sobre PastaB (recolhida!) destaca PastaB
        vm.CanDropNoteOnTarget(originalId, pastaA.Id, pastaB.Id).Should().BeTrue();
        vm.UpdateDragTarget(pastaB.Id, isOverAnyDropZone: true);
        vm.IsDragPreviewValid.Should().BeTrue();
        vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == pastaB.Id).IsDragTarget.Should().BeTrue();
        vm.DragPreviewBannerText.Should().Contain("Clientes");

        // Auto-expansão durante arraste (pasta recolhida -> subpasta nível 2 -> subpasta nível 3)
        vm.ExpandFolderForDrag(pastaB.Id).Should().BeTrue();
        vm.VisibleTreeRows.Should().Contain(r => r.IsFolder && r.Id == subB1.Id);
        // Estado de arraste preservado após reconstrução da árvore!
        vm.VisibleTreeRows.Single(r => !r.IsFolder && r.Id == originalId).IsDragging.Should().BeTrue();

        vm.ExpandFolderForDrag(subB1.Id).Should().BeTrue();
        vm.VisibleTreeRows.Should().Contain(r => r.IsFolder && r.Id == subB2.Id);

        // Destaca subpasta de nível 3 como destino
        vm.UpdateDragTarget(subB2.Id, isOverAnyDropZone: true);
        vm.VisibleTreeRows.Single(r => r.IsFolder && r.Id == subB2.Id).IsDragTarget.Should().BeTrue();
        vm.DragPreviewBannerText.Should().Contain("Clientes / Fiscal / NFe 2026");

        // 2. Solta a nota na subpasta SubB2
        long? notifiedMovedNoteId = null;
        vm.NoteMovedVisualFeedbackRequested += id => notifiedMovedNoteId = id;

        var moveRes = await vm.MoveNoteByDragDropAsync(originalId, subB2.Id);
        vm.EndNoteDrag();

        moveRes.Success.Should().BeTrue();
        notifiedMovedNoteId.Should().Be(originalId);
        vm.IsDraggingNote.Should().BeFalse();
        vm.HasMoveFeedback.Should().BeTrue();
        vm.IsMoveFeedbackError.Should().BeFalse();
        vm.MoveFeedbackMessage.Should().Contain("Guia Fiscal DragDrop").And.Contain("Clientes / Fiscal / NFe 2026");

        // Confirma atualização na árvore e destaque temporário da nota movida
        var movedRow = vm.VisibleTreeRows.Single(r => !r.IsFolder && r.Id == originalId);
        movedRow.FolderId.Should().Be(subB2.Id);
        movedRow.Depth.Should().Be(3);
        movedRow.IsRecentlyMoved.Should().BeTrue();

        // 3. Integridade no SQLite: mesmo ID, sem duplicação, conteúdo, formatação, imagens, histórico e tarefas preservados
        await using (var conn = await factory.OpenConnectionAsync())
        {
            var noteCount = await conn.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM notes WHERE user_id = @UserId", new { UserId = user.Id });
            noteCount.Should().Be(1, "não deve duplicar nem recriar registros ao mover");

            var linkCount = await conn.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM note_image_links WHERE owner_type = 'note' AND owner_id = @NoteId",
                new { NoteId = originalId });
            linkCount.Should().Be(1, "vínculo da imagem inline deve permanecer intacto");

            var importLinkCount = await conn.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM import_history WHERE note_id = @NoteId",
                new { NoteId = originalId });
            importLinkCount.Should().Be(1, "histórico de importação deve manter a referência ao ID original");

            var taskHistoryCount = await conn.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM historico_tarefas WHERE task_id = @TaskId",
                new { TaskId = createdTask.Id });
            taskHistoryCount.Should().BeGreaterThanOrEqualTo(1);
        }

        var reloadedFromDb = await noteService.GetNoteAsync(user.Id, originalId);
        reloadedFromDb.Should().NotBeNull();
        reloadedFromDb!.Id.Should().Be(originalId);
        reloadedFromDb.FolderId.Should().Be(subB2.Id);
        reloadedFromDb.Content.Should().Be(content);
        reloadedFromDb.FormattingJson.Should().Be(formattingJson);
        reloadedFromDb.CreatedAt.Should().Be(originalCreatedAt);
        File.Exists(imageService.ResolveAbsolutePath(relPath)).Should().BeTrue();

        // 4. Pesquisa Avançada (FTS5 Trigram) encontra a nota com o novo caminho da subpasta
        var searchInSub = await searchService.SearchAsync(user, new SearchRequestDto(Query: "integracao fiscal", Scope: SearchScope.Notes));
        searchInSub.Items.Should().ContainSingle(i => i.ItemId == originalId && i.FolderPath == "Clientes / Fiscal / NFe 2026");

        // 5. Mover para a Raiz (null) e depois para pasta ignorada na pesquisa e de volta para SubB1
        var moveToRoot = await vm.MoveNoteByDragDropAsync(originalId, null);
        moveToRoot.Success.Should().BeTrue();
        var searchInRoot = await searchService.SearchAsync(user, new SearchRequestDto(Query: "integracao fiscal", Scope: SearchScope.Notes));
        searchInRoot.Items.Should().ContainSingle(i => i.ItemId == originalId && i.FolderPath == "Raiz (Sem pasta)");

        var moveToIgnored = await vm.MoveNoteByDragDropAsync(originalId, arquivoMorto.Id);
        moveToIgnored.Success.Should().BeTrue();
        var searchWhileIgnored = await searchService.SearchAsync(user, new SearchRequestDto(Query: "integracao fiscal", Scope: SearchScope.Notes));
        searchWhileIgnored.Items.Should().BeEmpty("pasta de destino está marcada como ignorada na pesquisa");

        var moveToSubB1 = await vm.MoveNoteByDragDropAsync(originalId, subB1.Id);
        moveToSubB1.Success.Should().BeTrue();
        var searchBack = await searchService.SearchAsync(user, new SearchRequestDto(Query: "integracao fiscal", Scope: SearchScope.Notes));
        searchBack.Items.Should().ContainSingle(i => i.ItemId == originalId && i.FolderPath == "Clientes / Fiscal");

        // 6. Simula fechar e reabrir o aplicativo (nova conexão, novos serviços e novo ViewModel)
        SqliteConnection.ClearAllPools();
        var reopenedFactory = new SqliteConnectionFactory(paths);
        var reopenedNoteService = new NoteService(new NoteRepository(reopenedFactory), NullLogger<NoteService>.Instance);
        var reopenedDiaryService = new DiaryService(new DiaryRepository(reopenedFactory), NullLogger<DiaryService>.Instance);
        var reopenedVm = CreateNotesViewModel(reopenedNoteService, reopenedDiaryService, paths, imageService);

        await reopenedVm.ActivateAsync(user, openNoteId: originalId);
        reopenedVm.EditingNoteId.Should().Be(originalId);
        reopenedVm.SelectedEditorFolder?.FolderId.Should().Be(subB1.Id);
        reopenedVm.VisibleTreeRows.Should().ContainSingle(r => !r.IsFolder && r.Id == originalId && r.FolderId == subB1.Id);
    }

    [Fact]
    public async Task MoverNotaAbertaComAlteracoesNaoSalvas_DeveSincronizarPastaSemPerderRascunho()
    {
        var paths = AppPaths.ForCustomDatabase(_dbPath);
        var factory = new SqliteConnectionFactory(paths);
        await new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var hasher = new Argon2Pbkdf2PasswordHasher();
        var authService = new AuthenticationService(
            new UserRepository(factory),
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);
        var user = (await authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;

        var noteService = new NoteService(new NoteRepository(factory), NullLogger<NoteService>.Instance);
        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance);

        var pastaOrigem = (await noteService.CreateFolderAsync(user.Id, "Origem")).Value!;
        var pastaDestino = (await noteService.CreateFolderAsync(user.Id, "Destino")).Value!;
        var nota = (await noteService.SaveNoteAsync(user.Id, null, pastaOrigem.Id, "Rascunho Vivo", "Conteúdo inicial")).Value!;

        var vm = CreateNotesViewModel(noteService, diaryService, paths);
        await vm.ActivateAsync(user, openNoteId: nota.Id);

        // Usuário edita texto sem salvar ainda
        vm.OnEditorContentModified("Texto editado ainda não salvo", string.Empty);
        vm.HasUnsavedChanges.Should().BeTrue();

        // Arrasta a nota aberta para outra pasta
        var res = await vm.MoveNoteByDragDropAsync(nota.Id, pastaDestino.Id);
        res.Success.Should().BeTrue();

        vm.SelectedEditorFolder?.FolderId.Should().Be(pastaDestino.Id);
        vm.HasUnsavedChanges.Should().BeTrue("não deve descartar alterações pendentes no editor");
        vm.GetCurrentDraftForViewBind().PlainText.Should().Be("Texto editado ainda não salvo");

        // Ao salvar depois, persiste o rascunho na nova pasta com o mesmo ID
        var saved = await vm.SaveNoteAsync(silent: true);
        saved.Should().BeTrue();

        var persisted = await noteService.GetNoteAsync(user.Id, nota.Id);
        persisted!.Id.Should().Be(nota.Id);
        persisted.FolderId.Should().Be(pastaDestino.Id);
        persisted.Content.Should().Be("Texto editado ainda não salvo");
    }

    [Fact]
    public async Task ErroAoMoverNota_DeveManterNotaNaPastaOriginalEExibirFeedbackDeErro()
    {
        var paths = AppPaths.ForCustomDatabase(_dbPath);
        var factory = new SqliteConnectionFactory(paths);
        await new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var hasher = new Argon2Pbkdf2PasswordHasher();
        var authService = new AuthenticationService(
            new UserRepository(factory),
            hasher,
            new CpfCryptoService(hasher),
            new WindowsDpapiProtector(),
            NullLogger<AuthenticationService>.Instance);
        var user = (await authService.CreateInitialAdminAsync("admin", "Admin", "1234")).Value!;

        var noteService = new NoteService(new NoteRepository(factory), NullLogger<NoteService>.Instance);
        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance);

        var pastaOrigem = (await noteService.CreateFolderAsync(user.Id, "Financeiro")).Value!;
        var nota = (await noteService.SaveNoteAsync(user.Id, null, pastaOrigem.Id, "Balanço", "Dados seguros")).Value!;

        var vm = CreateNotesViewModel(noteService, diaryService, paths);
        await vm.ActivateAsync(user);

        // 1. Tentativa de mover para pasta inexistente (ou de outro usuário)
        var failRes = await vm.MoveNoteByDragDropAsync(nota.Id, 999999);
        failRes.Success.Should().BeFalse();
        vm.HasMoveFeedback.Should().BeTrue();
        vm.IsMoveFeedbackError.Should().BeTrue();

        // Nota permanece intacta na pasta original no banco
        var stillInOrigin = await noteService.GetNoteAsync(user.Id, nota.Id);
        stillInOrigin.Should().NotBeNull();
        stillInOrigin!.FolderId.Should().Be(pastaOrigem.Id);
        stillInOrigin.Content.Should().Be("Dados seguros");

        // 2. Exceção inesperada no serviço -> capturada sem quebrar UI, nota permanece na pasta original
        var failingNoteService = Substitute.For<INoteService>();
        failingNoteService.ListFoldersAsync(user.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<NoteFolder>>([pastaOrigem]));
        failingNoteService.ListNoteSummariesAsync(user.Id, null, false, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<NoteSummaryDto>>([
                new NoteSummaryDto(nota.Id, user.Id, pastaOrigem.Id, nota.Title, nota.CreatedAt, nota.UpdatedAt, pastaOrigem.Name)
            ]));
        failingNoteService.GetFolderTreeOptionsAsync(user.Id, null, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<FolderOptionDto>>([
                new FolderOptionDto(null, "📁 Sem pasta (Raiz)", "Raiz", 0, false),
                new FolderOptionDto(pastaOrigem.Id, "📁 Financeiro", "Financeiro", 0, false)
            ]));
        failingNoteService.MoveNoteAsync(user.Id, nota.Id, null, Arg.Any<CancellationToken>())
            .Returns<Task<DailyNotes.Application.Common.OperationResult>>(_ => throw new IOException("Disco protegido"));

        var vmWithFailure = CreateNotesViewModel(failingNoteService, diaryService, paths);
        await vmWithFailure.ActivateAsync(user);

        var exRes = await vmWithFailure.MoveNoteByDragDropAsync(nota.Id, null);
        exRes.Success.Should().BeFalse();
        vmWithFailure.IsMoveFeedbackError.Should().BeTrue();
        vmWithFailure.MoveFeedbackMessage.Should().Contain("Disco protegido");
    }

    [Fact]
    public void NotesView_DragDropEIndicadoresVisuais_DevemFuncionarComMenuLateralExpandidoERecolhido()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                EnsureAppResourcesLoaded();

                var sp = Substitute.For<IServiceProvider>();
                var auth = Substitute.For<IAuthenticationService>();
                var settings = Substitute.For<ISettingsService>();
                var reminders = Substitute.For<ITaskReminderService>();
                var backup = Substitute.For<IBackupService>();
                var theme = new ThemeManager();
                var dialog = Substitute.For<IDialogService>();
                var paths = AppPaths.ForCustomDatabase(_dbPath);

                var loginVm = new LoginViewModel(auth, paths);
                var mainVm = new MainWindowViewModel(sp, auth, settings, reminders, backup, theme, dialog, paths, loginVm);
                mainVm.CurrentUser = new User { Id = 1, Username = "admin", FullName = "Admin", Role = "admin" };

                var noteService = Substitute.For<INoteService>();
                var diaryService = Substitute.For<IDiaryService>();
                var notesVm = CreateNotesViewModel(noteService, diaryService, paths);
                var notesView = new NotesView { DataContext = notesVm };
                notesView.Measure(new Size(1000, 700));
                notesView.Arrange(new Rect(0, 0, 1000, 700));
                notesView.UpdateLayout();

                // Verifica que ExplorerList e BtnRootFolder aceitam drop
                notesView.ExplorerList.AllowDrop.Should().BeTrue();
                notesView.BtnRootFolder.AllowDrop.Should().BeTrue();

                // Testa visibilidade dos banners de arraste e confirmação visual
                notesView.DragPreviewBanner.Visibility.Should().Be(Visibility.Collapsed);
                notesView.MoveFeedbackBanner.Visibility.Should().Be(Visibility.Collapsed);

                notesVm.IsDraggingNote = true;
                notesVm.DragPreviewBannerText = "📥 Soltar \"Nota\" em: Projetos";
                notesView.UpdateLayout();
                notesView.DragPreviewBanner.Visibility.Should().Be(Visibility.Visible);

                notesVm.IsDraggingNote = false;
                notesVm.MoveFeedbackMessage = "✅ \"Nota\" movida para Projetos";
                notesView.UpdateLayout();
                notesView.DragPreviewBanner.Visibility.Should().Be(Visibility.Collapsed);
                notesView.MoveFeedbackBanner.Visibility.Should().Be(Visibility.Visible);

                // Valida layout funcional na MainWindow tanto com menu recolhido quanto expandido
                mainVm.CurrentViewModel = notesVm;
                var window = new MainWindow(mainVm);
                var rootContent = (FrameworkElement)window.Content;

                foreach (var collapsed in new[] { false, true })
                {
                    mainVm.IsSidebarCollapsed = collapsed;
                    rootContent.Measure(new Size(1240, 780));
                    rootContent.Arrange(new Rect(0, 0, 1240, 780));
                    rootContent.UpdateLayout();

                    mainVm.SidebarWidth.Should().Be(collapsed ? 76 : 244);
                    notesView.ExplorerList.AllowDrop.Should().BeTrue();
                    notesView.BtnRootFolder.AllowDrop.Should().BeTrue();
                }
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

    private static NotesViewModel CreateNotesViewModel(
        INoteService noteService,
        IDiaryService diaryService,
        IAppPaths paths,
        IImageService? imageService = null)
    {
        var themeManager = Substitute.For<IThemeManager>();
        themeManager.CurrentSettings.Returns(AppSettings.CreateDefault());
        var dialogService = Substitute.For<IDialogService>();
        var imgSvc = imageService ?? Substitute.For<IImageService>();
        var clipSvc = Substitute.For<IRichClipboardService>();
        var spellSvc = Substitute.For<ISpellCheckService>();
        var thumbCache = new ImageThumbnailCache();

        return new NotesViewModel(
            noteService,
            diaryService,
            themeManager,
            dialogService,
            paths,
            imgSvc,
            clipSvc,
            spellSvc,
            thumbCache);
    }

    private static byte[] CreateSamplePngBytes()
    {
        var pixels = new byte[4 * 4 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 200;
            pixels[i + 1] = 100;
            pixels[i + 2] = 120;
            pixels[i + 3] = 255;
        }

        var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 4 * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static readonly object WpfInitLock = new();

    private static void EnsureAppResourcesLoaded()
    {
        lock (WpfInitLock)
        {
            if (System.Windows.Application.Current is null)
            {
                try
                {
                    _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }
                catch (InvalidOperationException)
                {
                    // Outro teste paralelo acabou de inicializar Application.Current neste AppDomain
                }
            }

            var app = System.Windows.Application.Current!;
            void EnsureResources()
            {
                var appResources = app.Resources;
                if (!appResources.Contains("CardBorderStyle"))
                {
                    appResources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                    });
                }

                if (!appResources.Contains("BoolToVis"))
                {
                    appResources["BoolToVis"] = new DailyNotes.Desktop.Converters.BoolToVisibilityConverter();
                    appResources["InvBoolToVis"] = new DailyNotes.Desktop.Converters.BoolToVisibilityConverter { Invert = true };
                    appResources["InvBool"] = new DailyNotes.Desktop.Converters.InverseBoolConverter();
                    appResources["ActiveTag"] = new DailyNotes.Desktop.Converters.ActiveSectionTagConverter();
                    appResources["StrToVis"] = new DailyNotes.Desktop.Converters.StringNotEmptyToVisibilityConverter();
                    appResources["StringNotEmptyToVis"] = new DailyNotes.Desktop.Converters.StringNotEmptyToVisibilityConverter();
                    appResources["HexToBrush"] = new DailyNotes.Desktop.Converters.HexToBrushConverter();
                    appResources["StyleToWeight"] = new DailyNotes.Desktop.Converters.FontWeightFromStyleConverter();
                }
            }

            if (app.Dispatcher.CheckAccess())
            {
                EnsureResources();
            }
            else
            {
                EnsureResources();
            }
        }
    }
}
