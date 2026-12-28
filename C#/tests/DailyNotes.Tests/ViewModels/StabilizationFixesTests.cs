using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.DTOs;
using DailyNotes.Application.RichEditor;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Themes;
using DailyNotes.Desktop.ViewModels;
using DailyNotes.Desktop.Views;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Enums;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using DailyNotes.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.ViewModels;

[Collection(WpfTestCollection.Name)]
public sealed class StabilizationFixesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public StabilizationFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesStabilizationTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "stabilization.db");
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

    // =========================================================================
    // 1. Persistência do TAB sem afetar Listas Multiníveis
    // =========================================================================

    [Fact]
    public async Task TabEmTextoComum_DevePersistirAoSalvarEReabrir_PreservandoListasMultiniveis()
    {
        var (user, noteService, _, paths, _) = await CreateEnvironmentAsync();
        var pasta = (await noteService.CreateFolderAsync(user.Id, "Documentação")).Value!;

        RunOnSta(() =>
        {
            WpfTestBootstrap.EnsureInitialized();
            var editor = new RichNoteEditor();
            editor.ConfigureDefaults("Segoe UI", 15, paths.ImagesDirectory, isDarkTheme: false);
            editor.LoadDocument("Linha recuada\nColunaA ColunaB\n1. Item pai\n2. Item filho\n• Marcador A\n• Marcador B", string.Empty);

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            paragraphs.Should().HaveCount(6);

            // 1. TAB no início de parágrafo comum (linha 0) -> deve inserir \t persistente (e não recuo transitório)
            editor.EditorBox.Selection.Select(paragraphs[0].ContentStart, paragraphs[0].ContentStart);
            editor.HandleTabKey(isShift: false).Should().BeTrue();
            editor.HandleTabKey(isShift: false).Should().BeTrue(); // duplo TAB

            // 2. TAB no meio da linha 1 (entre "ColunaA" e " ColunaB")
            var p1Run = paragraphs[1].Inlines.OfType<Run>().First();
            var midPtr = p1Run.ContentStart.GetPositionAtOffset(7);
            editor.EditorBox.Selection.Select(midPtr!, midPtr!);
            editor.HandleTabKey(isShift: false).Should().BeTrue();

            // 3. TAB em lista numerada (linha 3: "2. Item filho") -> deve virar "   1.1. Item filho"
            editor.EditorBox.Selection.Select(paragraphs[3].ContentStart, paragraphs[3].ContentStart);
            editor.HandleTabKey(isShift: false).Should().BeTrue();

            // 4. TAB em lista com marcadores (linha 5: "• Marcador B") -> deve virar "   ◦ Marcador B"
            paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            editor.EditorBox.Selection.Select(paragraphs[5].ContentStart, paragraphs[5].ContentStart);
            editor.HandleTabKey(isShift: false).Should().BeTrue();

            var (plainBefore, jsonBefore) = editor.ExtractDocument();
            var linesBefore = plainBefore.Split('\n');
            linesBefore[0].Should().Be("\t\tLinha recuada");
            linesBefore[1].Should().Be("ColunaA\t ColunaB");
            linesBefore[2].Should().Be("1. Item pai");
            linesBefore[3].Should().Be("   1.1. Item filho");
            linesBefore[4].Should().Be("• Marcador A");
            linesBefore[5].Should().Be("   ◦ Marcador B");

            // Salva no SQLite real e reabre em um novo editor
            var saved = noteService.SaveNoteAsync(user.Id, null, pasta.Id, "Nota Com Tab E Listas", plainBefore, jsonBefore).GetAwaiter().GetResult();
            saved.Success.Should().BeTrue();

            var reloadedFromDb = noteService.GetNoteAsync(user.Id, saved.Value!.Id).GetAwaiter().GetResult()!;
            var editor2 = new RichNoteEditor();
            editor2.ConfigureDefaults("Segoe UI", 15, paths.ImagesDirectory, isDarkTheme: false);
            editor2.LoadDocument(reloadedFromDb.Content, reloadedFromDb.FormattingJson);

            var (plainAfter, _) = editor2.ExtractDocument();
            var linesAfter = plainAfter.Split('\n');
            linesAfter[0].Should().Be("\t\tLinha recuada");
            linesAfter[1].Should().Be("ColunaA\t ColunaB");
            linesAfter[2].Should().Be("1. Item pai");
            linesAfter[3].Should().Be("   1.1. Item filho");
            linesAfter[4].Should().Be("• Marcador A");
            linesAfter[5].Should().Be("   ◦ Marcador B");

            // Shift+TAB na lista numerada e no texto com TAB deve retroceder corretamente
            var pAfter = editor2.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            editor2.EditorBox.Selection.Select(pAfter[3].ContentStart, pAfter[3].ContentStart);
            editor2.HandleTabKey(isShift: true).Should().BeTrue();

            pAfter = editor2.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            editor2.EditorBox.Selection.Select(pAfter[0].ContentStart, pAfter[0].ContentStart);
            editor2.HandleTabKey(isShift: true).Should().BeTrue();

            var (plainAfterShiftTab, _) = editor2.ExtractDocument();
            var linesShift = plainAfterShiftTab.Split('\n');
            linesShift[0].Should().Be("\tLinha recuada");
            linesShift[3].Should().Be("2. Item filho");
        });
    }

    // =========================================================================
    // 2. Pesquisa Avançada: abertura no início + botão Copiar restaurado
    // =========================================================================

    [Fact]
    public async Task NoteReaderDialog_PesquisaAvancada_DeveAbrirNoInicioEDisponibilizarBotaoCopiar()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pasta = (await noteService.CreateFolderAsync(user.Id, "Contratos")).Value!;

        var sb = new StringBuilder();
        sb.AppendLine("INICIO_DO_DOCUMENTO — Cabeçalho principal da nota.");
        for (var i = 1; i <= 80; i++)
        {
            sb.AppendLine($"Linha intermediária número {i} com conteúdo extenso para gerar rolagem vertical.");
        }
        sb.AppendLine("FINAL_DO_DOCUMENTO — TermoBuscadoEspecial aparece no fim.");

        var nota = (await noteService.SaveNoteAsync(user.Id, null, pasta.Id, "Contrato Longo", sb.ToString())).Value!;

        var searchItem = new SearchResultItemDto(
            SourceType: "note",
            ItemId: nota.Id,
            UserId: user.Id,
            AuthorName: user.FullName,
            AuthorUsername: user.Username,
            EntryDateIso: string.Empty,
            UpdatedAt: "2026-12-28 10:00:00",
            Title: nota.Title,
            FolderPath: pasta.Name,
            FolderId: pasta.Id,
            Snippet: "...TermoBuscadoEspecial...",
            FullContent: nota.Content);

        RunOnSta(() =>
        {
            WpfTestBootstrap.EnsureInitialized();
            var themeManager = new ThemeManager();
            themeManager.ApplySettings(AppSettings.CreateDefault(user.Id));

            IReadOnlyList<IReadOnlyList<RichLineSegment>>? copiedLines = null;
            var clipboardMock = Substitute.For<IRichClipboardService>();
            clipboardMock
                .When(c => c.CopyRichContent(
                    Arg.Any<IReadOnlyList<IReadOnlyList<RichLineSegment>>>(),
                    Arg.Any<string>(),
                    Arg.Any<int>(),
                    Arg.Any<bool>()))
                .Do(call => copiedLines = call.ArgAt<IReadOnlyList<IReadOnlyList<RichLineSegment>>>(0));

            var dialog = new NoteReaderDialog(
                requester: user,
                item: searchItem,
                initialQuery: "TermoBuscadoEspecial",
                diaryService: diaryService,
                noteService: noteService,
                imageService: imageService,
                clipboardService: clipboardMock,
                spellCheckService: Substitute.For<ISpellCheckService>(),
                thumbnailCache: new ImageThumbnailCache(),
                themeManager: themeManager,
                dialogService: Substitute.For<IDialogService>(),
                paths: paths);

            dialog.LoadFullDocumentForTestAsync().GetAwaiter().GetResult();

            // 1. Cursor posicionado no início do documento (1º parágrafo, offset 0 — NÃO no final) e ocorrência destacada para F3
            var firstPara = dialog.NoteEditor.EditorBox.Document.Blocks.OfType<Paragraph>().First();
            dialog.NoteEditor.EditorBox.CaretPosition.Paragraph.Should().BeSameAs(firstPara);
            new TextRange(firstPara.ContentStart, dialog.NoteEditor.EditorBox.CaretPosition).Text.Should().BeEmpty();
            dialog.NoteEditor.EditorBox.VerticalOffset.Should().Be(0);
            dialog.NoteEditor.MatchCount.Should().Be(1);
            dialog.TxtMatchCounter.Text.Should().Be("1 de 1");

            // 2. Botão Copiar presente, visível, habilitado e funcional
            dialog.BtnCopy.Should().NotBeNull();
            dialog.BtnCopy.Visibility.Should().Be(Visibility.Visible);
            dialog.BtnCopy.IsEnabled.Should().BeTrue();

            var copiedOk = dialog.CopyContentToClipboard();
            copiedOk.Should().BeTrue();
            copiedLines.Should().NotBeNull();
            var copiedPlain = string.Join("\n", copiedLines!.Select(l => string.Concat(l.OfType<RichTextRunSegment>().Select(r => r.Text))));
            copiedPlain.Should().StartWith("INICIO_DO_DOCUMENTO");
            copiedPlain.Should().Contain("TermoBuscadoEspecial");
        });
    }

    // =========================================================================
    // 3. Importação de Notas: associação correta à pasta + atualização imediata
    // =========================================================================

    [Fact]
    public async Task ImportarNotas_DeveAssociarPastaCorretaSemDuplicarRaizEAtualizarArvoreImediatamente()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();
        var pastaDestino = (await noteService.CreateFolderAsync(user.Id, "Faturamento")).Value!;
        var subPastaDestino = (await noteService.CreateFolderAsync(user.Id, "Notas Fiscais", pastaDestino.Id)).Value!;

        var txtPath = Path.Combine(_tempDir, "Manual Importado.txt");
        await File.WriteAllTextAsync(txtPath, "Linha 1 importada\n\tLinha 2 com tab\nLinha 3 acentuada: ação, coração.", new UTF8Encoding(false));

        var docxPath = Path.Combine(_tempDir, "Procedimento Word.docx");
        CreateSampleDocx(docxPath, "Parágrafo em negrito no Word");

        var factory = new SqliteConnectionFactory(paths);
        var importHistoryRepo = new ImportHistoryRepository(factory);
        var importService = new ImportService(
            new DocumentReader(),
            diaryService,
            noteService,
            importHistoryRepo,
            NullLogger<ImportService>.Instance);

        var dialogMock = Substitute.For<IDialogService>();
        dialogMock.PickImportFiles(true).Returns([txtPath, docxPath]);

        var themeManager = new ThemeManager();
        var notesVm = new NotesViewModel(
            noteService,
            diaryService,
            themeManager,
            dialogMock,
            paths,
            imageService,
            Substitute.For<IRichClipboardService>(),
            Substitute.For<ISpellCheckService>(),
            new ImageThumbnailCache());

        // Usuário já havia aberto Notas & Pastas antes (cenário real de cache!)
        await notesVm.ActivateAsync(user);
        notesVm.TotalNotesCount.Should().Be(0);

        var importVm = new ImportViewModel(importService, noteService, dialogMock);
        importVm.ImportCompleted += (isNotes, targetFolderId, _) =>
        {
            if (isNotes)
            {
                notesVm.RefreshAfterExternalImportAsync(targetFolderId).GetAwaiter().GetResult();
            }
        };

        await importVm.ActivateAsync(user);

        // 1. Não deve haver opção "Raiz" duplicada no seletor de pasta de importação
        importVm.FolderOptions.Count(f => !f.FolderId.HasValue).Should().Be(1);

        // 2. Seleciona a subpasta "Faturamento / Notas Fiscais" e importa os 2 arquivos
        importVm.SelectedFolderOption = importVm.FolderOptions.Single(f => f.FolderId == subPastaDestino.Id);
        await importVm.ImportFilesCommand.ExecuteAsync(null);

        importVm.LastBatchImported.Should().Be(2);
        importVm.LastBatchErrors.Should().Be(0);

        // 3. Notas devem estar persistidas na subpasta correta no banco
        var notesInSub = await noteService.ListNoteSummariesAsync(user.Id, subPastaDestino.Id, filterByFolder: true);
        notesInSub.Should().HaveCount(2);
        notesInSub.Select(n => n.Title).Should().BeEquivalentTo(["Manual Importado", "Procedimento Word"]);

        var notesInRoot = await noteService.ListNoteSummariesAsync(user.Id, null, filterByFolder: true);
        notesInRoot.Should().BeEmpty();

        // 4. Árvore do NotesViewModel já deve exibir imediatamente as notas dentro da pasta expandida (sem reiniciar o app!)
        notesVm.TotalNotesCount.Should().Be(2);
        notesVm.VisibleTreeRows.Should().Contain(r => !r.IsFolder && r.DisplayName == "Manual Importado" && r.FolderId == subPastaDestino.Id);
        notesVm.VisibleTreeRows.Should().Contain(r => !r.IsFolder && r.DisplayName == "Procedimento Word" && r.FolderId == subPastaDestino.Id);

        // 5. Abrir, editar e salvar a nota importada mantém a pasta e o conteúdo atualizado
        var importedNoteRow = notesVm.VisibleTreeRows.Single(r => !r.IsFolder && r.DisplayName == "Manual Importado");
        await notesVm.ActivateTreeRowAsync(importedNoteRow);
        notesVm.NoteTitle.Should().Be("Manual Importado");
        notesVm.SelectedEditorFolder!.FolderId.Should().Be(subPastaDestino.Id);

        notesVm.OnEditorContentModified("Linha 1 editada após importação\n\tLinha 2 com tab", string.Empty);
        (await notesVm.SaveNoteAsync(silent: false)).Should().BeTrue();

        var persistedEdited = await noteService.GetNoteAsync(user.Id, importedNoteRow.Id);
        persistedEdited!.FolderId.Should().Be(subPastaDestino.Id);
        persistedEdited.Content.Should().Contain("Linha 1 editada após importação");
    }

    // =========================================================================
    // 4. Cor Personalizada do Texto nas Configurações + Preservação de Cores Individuais
    // =========================================================================

    [Fact]
    public async Task CorPersonalizadaDoTexto_DeveAplicarNoEditorEPreservarCoresIndividuaisAoSalvarEReabrir()
    {
        var (user, noteService, diaryService, paths, imageService) = await CreateEnvironmentAsync();

        RunOnSta(() =>
        {
            WpfTestBootstrap.EnsureInitialized();
            var themeManager = new ThemeManager();
            var customSettings = AppSettings.CreateDefault(user.Id, "personalizado");
            customSettings.CorTexto = "#6D28D9"; // Roxo personalizado
            themeManager.ApplySettings(customSettings);

            var notesVm = new NotesViewModel(
                noteService,
                diaryService,
                themeManager,
                Substitute.For<IDialogService>(),
                paths,
                imageService,
                Substitute.For<IRichClipboardService>(),
                Substitute.For<ISpellCheckService>(),
                new ImageThumbnailCache());

            var view = new NotesView { DataContext = notesVm };
            notesVm.ActivateAsync(user).GetAwaiter().GetResult();

            // 1. Nova nota deve herdar imediatamente a cor personalizada #6D28D9
            var docFg = view.NoteEditor.EditorBox.Document.Foreground as SolidColorBrush;
            docFg.Should().NotBeNull();
            $"#{docFg!.Color.R:X2}{docFg.Color.G:X2}{docFg.Color.B:X2}".Should().Be("#6D28D9");

            // 2. Carrega texto e aplica cor manual vermelha (#DC2626) apenas na palavra "Destaque"
            view.NoteEditor.LoadDocument("Texto padrao Destaque final", string.Empty);
            var para = view.NoteEditor.EditorBox.Document.Blocks.OfType<Paragraph>().First();
            var run = para.Inlines.OfType<Run>().First();
            var start = run.ContentStart.GetPositionAtOffset(13)!;
            var end = run.ContentStart.GetPositionAtOffset(21)!;
            view.NoteEditor.EditorBox.Selection.Select(start, end);
            view.NoteEditor.ApplyTextColor("#DC2626");

            // 3. Executa busca interna e limpa destaque -> NÃO pode gravar cor fixa do tema nem apagar o vermelho!
            view.NoteEditor.HighlightExternalQuery("padrao", scrollToFirstMatch: false);
            view.NoteEditor.CloseFindBar();

            // 4. Altera a cor personalizada em Configurações para Verde (#047857)
            customSettings.CorTexto = "#047857";
            themeManager.ApplySettings(customSettings);

            // O documento deve atualizar imediatamente para #047857...
            var updatedDocFg = view.NoteEditor.EditorBox.Document.Foreground as SolidColorBrush;
            updatedDocFg.Should().NotBeNull();
            $"#{updatedDocFg!.Color.R:X2}{updatedDocFg.Color.G:X2}{updatedDocFg.Color.B:X2}".Should().Be("#047857");

            // ...enquanto a palavra "Destaque" preserva #DC2626 e o restante continua sem cor local fixa!
            var (plain, json) = view.NoteEditor.ExtractDocument();
            plain.Should().Be("Texto padrao Destaque final");
            json.Should().Contain("color:#DC2626");
            json.Should().NotContain("color:#6D28D9");
            json.Should().NotContain("color:#047857");

            // 5. Salva no banco e reabre -> cores individuais preservadas e texto base continua respeitando #047857
            var saved = noteService.SaveNoteAsync(user.Id, null, null, "Nota Cores", plain, json).GetAwaiter().GetResult();
            var reloaded = noteService.GetNoteAsync(user.Id, saved.Value!.Id).GetAwaiter().GetResult()!;

            var editor2 = new RichNoteEditor();
            editor2.ConfigureDefaults("Segoe UI", 15, paths.ImagesDirectory, isDarkTheme: false, defaultTextColorHex: "#047857");
            editor2.LoadDocument(reloaded.Content, reloaded.FormattingJson);

            var reloadedRuns = editor2.EditorBox.Document.Blocks.OfType<Paragraph>().First().Inlines.OfType<Run>().ToList();
            var normalRun = reloadedRuns.First(r => r.Text.Contains("padrao"));
            var redRun = reloadedRuns.Single(r => r.Text == "Destaque");

            normalRun.ReadLocalValue(TextElement.ForegroundProperty).Should().Be(DependencyProperty.UnsetValue);
            var normalEffective = normalRun.Foreground as SolidColorBrush;
            $"#{normalEffective!.Color.R:X2}{normalEffective.Color.G:X2}{normalEffective.Color.B:X2}".Should().Be("#047857");

            var redEffective = redRun.Foreground as SolidColorBrush;
            $"#{redEffective!.Color.R:X2}{redEffective.Color.G:X2}{redEffective.Color.B:X2}".Should().Be("#DC2626");

            // 6. "Cor automática do tema" em parte de um trecho colorido remove a cor local (sem fixar cor do tema)
            var redSliceStart = redRun.ContentStart.GetPositionAtOffset(0)!;
            var redSliceEnd = redRun.ContentStart.GetPositionAtOffset(4)!;
            editor2.EditorBox.Selection.Select(redSliceStart, redSliceEnd);
            editor2.ApplyTextColor(null);

            var (_, jsonAfterAuto) = editor2.ExtractDocument();
            jsonAfterAuto.Should().NotContain("color:#047857");
            jsonAfterAuto.Should().Contain("color:#DC2626");
        });
    }

    // =========================================================================
    // 5. Menu de Contexto do Botão Direito Restaurado
    // =========================================================================

    [Fact]
    public void MenuDeContextoDoEditor_DeveEstarDisponivelComTodasAsOpcoesEFuncionar()
    {
        RunOnSta(() =>
        {
            WpfTestBootstrap.EnsureInitialized();
            var spellMock = Substitute.For<ISpellCheckService>();
            spellMock.IsAvailable.Returns(true);
            spellMock.GetSuggestionsAsync("errado", 5).Returns(Task.FromResult<IReadOnlyList<string>>(["correto"]));

            var editor = new RichNoteEditor();
            editor.ConfigureServices(
                Substitute.For<IImageService>(),
                Substitute.For<IRichClipboardService>(),
                spellMock,
                new ImageThumbnailCache());

            editor.EditorBox.ContextMenu.Should().NotBeNull();
            editor.LoadDocument("texto de exemplo", string.Empty);

            // Seleciona "exemplo" e constrói o menu em modo Edição
            var para = editor.EditorBox.Document.Blocks.OfType<Paragraph>().First();
            var run = para.Inlines.OfType<Run>().First();
            editor.EditorBox.Selection.Select(run.ContentStart.GetPositionAtOffset(9)!, run.ContentEnd);

            var editMenu = editor.BuildContextMenuForTest();
            var headers = editMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();

            headers.Should().Contain(h => h.Contains("Desfazer"));
            headers.Should().Contain(h => h.Contains("Refazer"));
            headers.Should().Contain(h => h.Contains("Recortar"));
            headers.Should().Contain(h => h.Contains("Copiar"));
            headers.Should().Contain(h => h.Contains("Colar"));
            headers.Should().Contain(h => h.Contains("Inserir Imagem"));
            headers.Should().Contain(h => h.Contains("MAIÚSCULO"));
            headers.Should().Contain(h => h.Contains("minúsculo"));
            headers.Should().Contain(h => h.Contains("XML"));
            headers.Should().Contain(h => h.Contains("SQL"));
            headers.Should().Contain(h => h.Contains("Limpar Cores"));
            headers.Should().Contain(h => h.Contains("Localizar"));
            headers.Should().Contain(h => h.Contains("Selecionar Tudo"));
            headers.Should().Contain(h => h.Contains("Corretor Ortográfico"));

            // Testa execução da opção MAIÚSCULO via clique do MenuItem
            var upperItem = editMenu.Items.OfType<MenuItem>().Single(m => (m.Header?.ToString() ?? "").Contains("MAIÚSCULO"));
            upperItem.IsEnabled.Should().BeTrue();
            upperItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.GetPlainTextFast().Should().Be("texto de EXEMPLO");

            // Testa Desfazer pelo menu de contexto
            var editMenuAfter = editor.BuildContextMenuForTest();
            var undoItem = editMenuAfter.Items.OfType<MenuItem>().Single(m => (m.Header?.ToString() ?? "").Contains("Desfazer"));
            undoItem.IsEnabled.Should().BeTrue();
            undoItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.GetPlainTextFast().Should().Be("texto de exemplo");

            // Testa Selecionar Tudo pelo menu de contexto
            var selectAllItem = editMenuAfter.Items.OfType<MenuItem>().Single(m => (m.Header?.ToString() ?? "").Contains("Selecionar Tudo"));
            selectAllItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            editor.EditorBox.Selection.Text.Trim().Should().Be("texto de exemplo");

            // Em modo Somente Leitura (ex.: Leitor da Pesquisa Avançada), deve exibir Copiar, Copiar Tudo, Localizar e Selecionar Tudo
            editor.IsReadOnly = true;
            var readOnlyMenu = editor.BuildContextMenuForTest();
            var roHeaders = readOnlyMenu.Items.OfType<MenuItem>().Select(m => m.Header?.ToString() ?? string.Empty).ToList();
            roHeaders.Should().Contain(h => h.Contains("Copiar Seleção"));
            roHeaders.Should().Contain(h => h.Contains("Copiar Tudo"));
            roHeaders.Should().Contain(h => h.Contains("Localizar"));
            roHeaders.Should().Contain(h => h.Contains("Selecionar Tudo"));
            roHeaders.Should().NotContain(h => h.Contains("Recortar"));
        });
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

    private static void CreateSampleDocx(string path, string boldParagraphText)
    {
        const string documentXml = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:body>
                <w:p>
                  <w:r>
                    <w:rPr><w:b/></w:rPr>
                    <w:t>{TEXT}</w:t>
                  </w:r>
                </w:p>
              </w:body>
            </w:document>
            """;

        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("word/document.xml");
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(documentXml.Replace("{TEXT}", boldParagraphText, StringComparison.Ordinal));
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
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
}
