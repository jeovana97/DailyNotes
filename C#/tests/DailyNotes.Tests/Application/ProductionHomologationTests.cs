using System.IO;
using System.Windows;
using System.Windows.Documents;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Converters;
using DailyNotes.Desktop.Themes;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Infrastructure.Backup;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.Application;

/// <summary>
/// Suíte de Homologação de Produção cobrindo os 15 critérios obrigatórios da transição
/// definitiva Python → C#, incluindo pasta de dados independente do executável,
/// cor de texto e recuo de parágrafo no editor rico, migração auditada com backup prévio
/// e persistência integral após fechamento e reabertura.
/// </summary>
[Collection(WpfTestCollection.Name)]
public sealed class ProductionHomologationTests : IDisposable
{
    private static readonly object WpfInitLock = new();

    private readonly string _tempRoot;

    public ProductionHomologationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "DailyNotesHomolog_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void Producao_AppPaths_SeparaDadosDoExecutavel_ERespeitaNomeOficialETravaPython()
    {
        var fakeExeDir = Path.Combine(_tempRoot, "app_exe_v2");
        Directory.CreateDirectory(fakeExeDir);

        // 1. Sem override nem portable.mode: dados ficam em %LOCALAPPDATA%\DiarioAnotacoes (fora da pasta do executável!)
        var defaultProdRoot = AppPaths.ResolveProductionRootDirectory(fakeExeDir, envOverride: null);
        defaultProdRoot.Should().NotStartWith(fakeExeDir, "atualizações do executável nunca podem sobrescrever os dados do usuário");
        Path.GetFileName(defaultProdRoot).Should().Be(AppPaths.ProductionFolderName);

        // 2. Override explícito via DAILYNOTES_DATA_DIR
        var customDataRoot = Path.Combine(_tempRoot, "dados_custom");
        AppPaths.ResolveProductionRootDirectory(fakeExeDir, envOverride: customDataRoot)
            .Should().Be(Path.GetFullPath(customDataRoot));

        // 3. Modo portátil explícito via arquivo marcador portable.mode
        File.WriteAllText(Path.Combine(fakeExeDir, AppPaths.PortableModeMarkerFile), "portable");
        AppPaths.ResolveProductionRootDirectory(fakeExeDir, envOverride: null)
            .Should().Be(Path.GetFullPath(fakeExeDir));

        // 4. Nome oficial do aplicativo, executável e trava contra banco legado Python
        var paths = AppPaths.ForCustomDatabase(Path.Combine(_tempRoot, "data", "diario.db"), isDevMode: false);
        paths.AppName.Should().Be("Anotações Inteligente");
        paths.AppVersion.Should().NotBeNullOrWhiteSpace();
        typeof(RichNoteEditor).Assembly.GetName().Name.Should().Be("AnotacoesInteligente");

        var pythonLegacyPath = Path.Combine(_tempRoot, "python", "data", "diario.db");
        Action guardAct = () => AppPaths.ForCustomDatabase(pythonLegacyPath);
        guardAct.Should().Throw<InvalidOperationException>()
            .WithMessage("*banco original do projeto Python*");
    }

    [Fact]
    public void RichFormattingCodec_E_RichNoteEditor_PersistemCorDeTexto_Recuo_Espacamento_E_EstilosCompletos()
    {
        // 1. Teste puro do codec: cor + recuo + espaçamento + B/I/U/S + fonte/tamanho
        var lines = new List<IReadOnlyList<RichLineSegment>>
        {
            new RichLineSegment[]
            {
                new RichTextRunSegment("Título colorido", Bold: true, Italic: false, Underline: true, Overstrike: false, FontFamily: "Georgia", FontSize: 18, ForegroundHex: "#DC2626")
            },
            new RichLineSegment[]
            {
                new RichTextRunSegment("Parágrafo recuado em azul", Bold: false, Italic: true, Underline: false, Overstrike: true, FontFamily: null, FontSize: null, ForegroundHex: "#2563EB")
            }
        };

        var model = RichFormattingCodec.FromLineSegments(
            lines,
            baseFontFamily: "Segoe UI",
            baseFontSize: 15,
            lineSpacingsPerLine: [1.0, 1.5],
            indentsPerLine: [0, 2]);

        var json = RichFormattingCodec.Serialize(model, "Segoe UI", 15);
        json.Should().Contain("\"color:#DC2626\"").And.Contain("\"color:#2563EB\"");
        json.Should().Contain("\"indents\"").And.Contain("\"line_spacings\"");

        var parsed = RichFormattingCodec.Parse(model.PlainText, json, "Segoe UI", 15);
        var roundTripSegments = RichFormattingCodec.BuildLineSegments(parsed);
        var run0 = roundTripSegments[0][0].Should().BeOfType<RichTextRunSegment>().Subject;
        run0.Bold.Should().BeTrue();
        run0.Underline.Should().BeTrue();
        run0.FontFamily.Should().Be("Georgia");
        run0.FontSize.Should().Be(18);
        run0.ForegroundHex.Should().Be("#DC2626");

        var run1 = roundTripSegments[1][0].Should().BeOfType<RichTextRunSegment>().Subject;
        run1.Italic.Should().BeTrue();
        run1.Overstrike.Should().BeTrue();
        run1.ForegroundHex.Should().Be("#2563EB");

        RichFormattingCodec.BuildParagraphIndentMap(parsed, 2)[2].Should().Be(2);
        RichFormattingCodec.BuildLineSpacingMap(parsed, 2)[2].Should().Be(1.5);

        // 2. Teste real no controle WPF RichNoteEditor (STA): aplicar cor, recuo, espaçamento, limpar sintaxe sem perder cor do usuário, extrair e recarregar
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                EnsureWpfAppInitialized();

                var editor = new RichNoteEditor();
                editor.ConfigureDefaults("Segoe UI", 15, _tempRoot, isDarkTheme: false);
                editor.LoadDocument("Linha normal\nParágrafo recuado e colorido", string.Empty);

                var editorBox = (System.Windows.Controls.RichTextBox)editor.FindName("EditorBox");
                var paras = editorBox.Document.Blocks.OfType<Paragraph>().ToList();

                // Seleciona o 2º parágrafo e aplica cor vermelha + recuo nível 2 + espaçamento 1,5
                editorBox.Selection.Select(paras[1].ContentStart, paras[1].ContentEnd);
                editor.ApplyTextColor("#DC2626");
                editor.ChangeIndentOnSelection(+1);
                editor.ChangeIndentOnSelection(+1);
                editor.ApplyLineSpacing(1.5);

                // Destaque temporário de sintaxe + limpeza NÃO pode apagar a cor explícita do usuário
                editor.ClearSyntaxHighlightsForTest();

                var (plain1, json1) = editor.ExtractDocument();
                plain1.Should().Be("Linha normal\nParágrafo recuado e colorido");
                json1.Should().Contain("color:#DC2626");
                json1.Should().Contain("\"indents\"");
                json1.Should().Contain("\"line_spacings\"");

                // Recarrega em uma nova instância do editor (simulando fechar e reabrir a nota)
                var editor2 = new RichNoteEditor();
                editor2.ConfigureDefaults("Segoe UI", 15, _tempRoot, isDarkTheme: false);
                editor2.LoadDocument(plain1, json1);

                var editorBox2 = (System.Windows.Controls.RichTextBox)editor2.FindName("EditorBox");
                var paras2 = editorBox2.Document.Blocks.OfType<Paragraph>().ToList();
                RichNoteEditor.GetParagraphIndentLevel(paras2[1]).Should().Be(2);
                RichNoteEditor.GetParagraphLineSpacing(paras2[1]).Should().Be(1.5);

                var (plain2, json2) = editor2.ExtractDocument();
                plain2.Should().Be(plain1);
                json2.Should().Contain("color:#DC2626").And.Contain("\"indents\"").And.Contain("\"line_spacings\"");
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        threadEx.Should().BeNull();
    }

    [Fact]
    public async Task HomologacaoCompleta_15Criterios_FluxoDeProducao_BackupRestauracao_MigracaoEReabertura()
    {
        var prodRoot = Path.Combine(_tempRoot, "prod_app_data");
        var dbPath = Path.Combine(prodRoot, "data", "diario.db");
        var paths = AppPaths.ForCustomDatabase(dbPath, isDevMode: false);

        // 1. Inicialização
        var factory = new SqliteConnectionFactory(paths);
        var initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);
        await initializer.InitializeAsync();
        (await initializer.IsFts5TrigramAvailableAsync()).Should().BeTrue();

        var hasher = new Argon2Pbkdf2PasswordHasher();
        var userRepo = new UserRepository(factory);
        var authService = new AuthenticationService(
            userRepo, hasher, new CpfCryptoService(hasher),
            new WindowsDpapiProtector(), NullLogger<AuthenticationService>.Instance);
        var settingsService = new SettingsService(new SettingsRepository(factory), userRepo);
        var imageService = new LocalImageService(paths, factory, NullLogger<LocalImageService>.Instance);
        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance, imageService);
        var noteRepo = new NoteRepository(factory);
        var noteService = new NoteService(noteRepo, NullLogger<NoteService>.Instance, imageService);
        var searchService = new SearchService(new SearchRepository(factory), noteRepo);
        var taskService = new TaskService(new TaskRepository(factory), NullLogger<TaskService>.Instance);
        var calendarService = new CalendarService(new CalendarRepository(factory));
        var backupService = new BackupService(paths, factory, initializer, imageService, NullLogger<BackupService>.Instance);

        // 2. Login e acesso
        var admin = (await authService.CreateInitialAdminAsync("admin", "Usuário Produção", "SenhaForte@2026")).Value!;
        var loginRes = await authService.AuthenticateAsync("admin", "SenhaForte@2026");
        loginRes.Success.Should().BeTrue();

        // 3, 4, 5, 6, 7. Criação, edição, formatação completa (cor + recuo + espaçamento) e imagem inline
        var png1x1 = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        var savedImg = (await imageService.ImportImageBytesAsync(png1x1, "anexo_prod.png")).Value!;

        var richJson =
            $$"""{"font_family":"Segoe UI","font_size":15,"spans":[{"tag":"bold","start":"1.0","end":"1.9"},{"tag":"color:#DC2626","start":"1.0","end":"1.9"}],"images":[{"path":"{{savedImg.RelativePath}}","index":"2.0","name":"anexo_prod.png"}],"line_spacings":[{"line":1,"value":1.5}],"indents":[{"line":1,"level":1}]}""";

        var diarySave = await diaryService.SaveEntryAsync(admin, admin.Id, "2026-12-25", "Devolução de compra validada em produção.\n", richJson);
        diarySave.Success.Should().BeTrue();

        // 9. Organização de pastas + movimentação de nota preservando ID e vínculos
        var pastaFin = (await noteService.CreateFolderAsync(admin.Id, "Financeiro")).Value!;
        var pastaSub = (await noteService.CreateFolderAsync(admin.Id, "Auditorias", pastaFin.Id)).Value!;
        var pastaIgnorada = (await noteService.CreateFolderAsync(admin.Id, "Arquivo Morto")).Value!;
        await noteService.SetFolderIgnoreInSearchAsync(admin.Id, pastaIgnorada.Id, true);

        var noteCreated = (await noteService.SaveNoteAsync(admin.Id, null, pastaFin.Id, "Relatório Final", "Conciliação e devolução referente à compra.", richJson)).Value!;
        await noteService.SaveNoteAsync(admin.Id, null, pastaIgnorada.Id, "Nota Oculta", "Devolução de compra arquivada.");

        var moveRes = await noteService.MoveNoteAsync(admin.Id, noteCreated.Id, pastaSub.Id);
        moveRes.Success.Should().BeTrue();

        // 8. Pesquisa avançada (AND, %, exclusão, sem acentos, pasta, respeitando ignoradas)
        var advSearch = await searchService.SearchAsync(admin, new SearchRequestDto(
            Query: "Devolu%Compr -arquivada",
            FolderId: pastaFin.Id,
            FilterByFolder: true));
        advSearch.Items.Should().ContainSingle(i => i.IsNote && i.ItemId == noteCreated.Id);

        // 10 & 11. Agendamentos, tarefas e calendário unificado
        var refNow = new DateTime(2026, 12, 25, 10, 0, 0);
        var tOpen = (await taskService.CreateTaskAsync(admin.Id, new TaskCreateOrUpdateDto(
            Title: "Revisar publicação", DueDate: "2026-12-25", DueTime: "14:00", Priority: "alta", ReminderEnabled: true), now: refNow)).Value!.Task;
        var tDone = (await taskService.CreateTaskAsync(admin.Id, new TaskCreateOrUpdateDto(
            Title: "Checklist anterior", DueDate: "2026-12-24", Status: "concluida"), now: refNow)).Value!.Task;

        var openTasks = await taskService.ListTasksAsync(admin.Id, new TaskFilterDto(Tab: "abertas"), now: refNow);
        openTasks.Select(t => t.Id).Should().Equal(tOpen.Id);
        openTasks.Should().NotContain(t => t.Id == tDone.Id);

        var calMonth = await calendarService.GetEventsForMonthAsync(admin.Id, 2026, 12, "all", now: refNow);
        calMonth["2026-12-25"].Should().Contain(e => e.Source == "diary");
        calMonth["2026-12-25"].Should().Contain(e => e.Title == "Revisar publicação");

        // 12. Configurações, tema e persistência do menu recolhido
        var cfg = await settingsService.GetSettingsAsync(admin.Id);
        cfg.Tema = "roxo";
        cfg.MenuRecolhido = true;
        await settingsService.SaveSettingsAsync(cfg, menuRecolhidoOverride: true);

        // 13. Backup WAL-safe + Migração auditada + Restauração
        var bkpFile = Path.Combine(_tempRoot, "backups_manual", "backup_diario_homolog.db");
        var bkpRes = await backupService.CreateDatabaseBackupAsync(bkpFile);
        bkpRes.Success.Should().BeTrue();
        File.Exists(bkpFile).Should().BeTrue();

        var migrationTool = new DatabaseMigrationTool(NullLoggerFactory.Instance);
        var migratedRoot = Path.Combine(_tempRoot, "migrated_prod");
        var preMigBackupDir = Path.Combine(_tempRoot, "pre_mig_backup");
        var migReport = await migrationTool.MigrateAndValidateAsync(
            dbPath, paths.ImagesDirectory, preMigBackupDir, migratedRoot);
        migReport.Success.Should().BeTrue(string.Join("; ", migReport.Issues));
        migReport.BackupIntegrityOk.Should().BeTrue();
        migReport.TargetIntegrityOk.Should().BeTrue();
        migReport.ForeignKeyViolations.Should().Be(0);
        migReport.ImagesExpected.Should().Be(1);
        migReport.ImagesCopiedAndVerified.Should().Be(1);
        migReport.TableAudits.Should().OnlyContain(r => r.Matches);

        // 14 & 15. Fechamento e reabertura completa sobre o banco migrado — verifica 100% da persistência
        SqliteConnection.ClearAllPools();

        var paths2 = AppPaths.ForCustomDatabase(migReport.TargetDatabasePath, isDevMode: false);
        var factory2 = new SqliteConnectionFactory(paths2);
        var noteRepo2 = new NoteRepository(factory2);
        var diaryRepo2 = new DiaryRepository(factory2);
        var settingsRepo2 = new SettingsRepository(factory2);
        var searchService2 = new SearchService(new SearchRepository(factory2), noteRepo2);

        var reopenedNote = await noteRepo2.GetNoteByIdAsync(admin.Id, noteCreated.Id);
        reopenedNote.Should().NotBeNull();
        reopenedNote!.Id.Should().Be(noteCreated.Id);
        reopenedNote.FolderId.Should().Be(pastaSub.Id);
        reopenedNote.FormattingJson.Should().Be(richJson);

        var reopenedDiary = await diaryRepo2.GetByDateAsync(admin.Id, "2026-12-25");
        reopenedDiary.Should().NotBeNull();
        reopenedDiary!.FormattingJson.Should().Be(richJson);

        var reopenedCfg = await settingsRepo2.GetByUserIdAsync(admin.Id);
        reopenedCfg.Should().NotBeNull();
        reopenedCfg!.Tema.Should().Be("roxo");
        reopenedCfg.MenuRecolhido.Should().BeTrue();

        var reopenedSearch = await searchService2.SearchAsync(admin, new SearchRequestDto(Query: "conciliacao devolucao"));
        reopenedSearch.Items.Should().ContainSingle(i => i.IsNote && i.ItemId == noteCreated.Id);
    }

    private static void EnsureWpfAppInitialized()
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
                }
            }

            var app = System.Windows.Application.Current!;
            if (!app.Resources.Contains("BoolToVis"))
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                });
                app.Resources["BoolToVis"] = new BoolToVisibilityConverter();
                app.Resources["InvBoolToVis"] = new BoolToVisibilityConverter { Invert = true };
                app.Resources["InvBool"] = new InverseBoolConverter();
                app.Resources["StrToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["StringNotEmptyToVis"] = new StringNotEmptyToVisibilityConverter();
                app.Resources["ActiveTag"] = new ActiveSectionTagConverter();
                app.Resources["HexToBrush"] = new HexToBrushConverter();
                app.Resources["StyleToWeight"] = new FontWeightFromStyleConverter();

                new ThemeManager().ApplySettings(AppSettings.CreateDefault());
            }
        }
    }
}
