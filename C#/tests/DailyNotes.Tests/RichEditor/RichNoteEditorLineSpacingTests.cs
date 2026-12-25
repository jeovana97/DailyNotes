using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using DailyNotes.Application.RichEditor;
using DailyNotes.Application.Services;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Views.Dialogs;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Persistence.Repositories;
using DailyNotes.Infrastructure.Security;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

[Collection(WpfTestCollection.Name)]
public sealed class RichNoteEditorLineSpacingTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public RichNoteEditorLineSpacingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesLineSpacingTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "data", "line_spacing_test.db");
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
    public void Codec_DeveSerializarCompactarERestaurarLineSpacingsPreservandoSpansEImagens()
    {
        // Documento com tudo 1,0 (Simples) continua retornando JSON vazio (100% retrocompatível)
        var defaultModel = new RichDocumentModel(
            "Linha 1\nLinha 2",
            "Segoe UI",
            15,
            [],
            [],
            [new RichParagraphLineSpacing(1, 2, 1.0)]);
        RichFormattingCodec.Serialize(defaultModel, "Segoe UI", 15).Should().BeEmpty();

        // Documento com múltiplos parágrafos, negrito, fonte, tamanho, imagem e espaçamentos variados
        var lines = new List<IReadOnlyList<RichLineSegment>>
        {
            new RichLineSegment[] { new RichTextRunSegment("Título em destaque", Bold: true, Italic: false, Underline: true, Overstrike: false, FontFamily: "Georgia", FontSize: 18) },
            new RichLineSegment[] { new RichTextRunSegment("Parágrafo dois", Bold: false, Italic: true, Underline: false, Overstrike: false, FontFamily: null, FontSize: null) },
            new RichLineSegment[] { new RichTextRunSegment("Parágrafo três", Bold: false, Italic: false, Underline: false, Overstrike: false, FontFamily: null, FontSize: null) },
            new RichLineSegment[] { new RichTextRunSegment("Parágrafo quatro padrão", Bold: false, Italic: false, Underline: false, Overstrike: false, FontFamily: null, FontSize: null) },
            new RichLineSegment[] { new RichImageSegment("images/2026/12/abcdef1234567890abcdef12.png", "foto.png") }
        };
        var spacings = new[] { 1.5, 2.0, 2.0, 1.0, 1.25 };

        var model = RichFormattingCodec.FromLineSegments(lines, "Segoe UI", 15, spacings);
        var json = RichFormattingCodec.Serialize(model, "Segoe UI", 15);

        json.Should().Contain("\"line_spacings\"");
        json.Should().Contain("\"bold\"");
        json.Should().Contain("\"underline\"");
        json.Should().Contain("\"italic\"");
        json.Should().Contain("family:Georgia");
        json.Should().Contain("size:18");
        json.Should().Contain("\"images\"");

        var parsed = RichFormattingCodec.Parse(model.PlainText, json);
        var map = RichFormattingCodec.BuildLineSpacingMap(parsed, 5);

        map[1].Should().Be(1.5);
        map[2].Should().Be(2.0);
        map[3].Should().Be(2.0);
        map.ContainsKey(4).Should().BeFalse("valor 1,0 é o padrão e não precisa ocupar espaço no JSON");
        map[5].Should().Be(1.25);

        // Linhas 2 e 3 com mesmo valor 2,0 devem ser compactadas em um único intervalo [2..3]
        parsed.LineSpacings.Should().Contain(new RichParagraphLineSpacing(2, 3, 2.0));
        parsed.Images.Should().ContainSingle(i => i.Line == 5 && i.Name == "foto.png");
    }

    [Fact]
    public void LineSpacingDialog_ValidacaoEFormatacaoPtBr_DevemAceitarVirgulaEPontoERejeitarForaDosLimites()
    {
        LineSpacingDialog.TryParseSpacingInput("1,15", out var v1, out _).Should().BeTrue();
        v1.Should().Be(1.15);

        LineSpacingDialog.TryParseSpacingInput("1.75", out var v2, out _).Should().BeTrue();
        v2.Should().Be(1.75);

        LineSpacingDialog.TryParseSpacingInput("0,7", out var v3, out _).Should().BeTrue();
        v3.Should().Be(0.7);

        LineSpacingDialog.TryParseSpacingInput("5,0", out var v4, out _).Should().BeTrue();
        v4.Should().Be(5.0);

        LineSpacingDialog.TryParseSpacingInput("", out _, out _).Should().BeFalse();
        LineSpacingDialog.TryParseSpacingInput("abc", out _, out _).Should().BeFalse();
        LineSpacingDialog.TryParseSpacingInput("0,5", out _, out _).Should().BeFalse();
        LineSpacingDialog.TryParseSpacingInput("5,5", out _, out _).Should().BeFalse();

        LineSpacingDialog.FormatSpacingBr(1.0).Should().Be("1,0");
        LineSpacingDialog.FormatSpacingBr(1.15).Should().Be("1,15");
        LineSpacingDialog.FormatSpacingBr(1.5).Should().Be("1,5");
        LineSpacingDialog.FormatSpacingBr(2.0).Should().Be("2,0");
        LineSpacingDialog.FormatSpacingBr(1.35).Should().Be("1,35");
    }

    [Fact]
    public void Editor_EspacamentoNoParagrafoAtualSelecaoMultiplaPersonalizadoDestaquePreservacaoEUndoRedo()
    {
        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();

            var editor = new RichNoteEditor();
            editor.ConfigureDefaults("Segoe UI", 15, string.Empty, isDarkTheme: false);

            // Carrega 3 parágrafos com formatações ricas existentes (negrito, itálico, sublinhado, fonte e tamanho)
            const string initialPlain = "Primeiro parágrafo formatado\nSegundo parágrafo importante\nTerceiro parágrafo final";
            const string initialJson =
                """{"font_family":"Segoe UI","font_size":15,"spans":[{"tag":"bold","start":"1.0","end":"1.8"},{"tag":"italic","start":"1.9","end":"1.18"},{"tag":"underline","start":"2.0","end":"2.7"},{"tag":"family:Georgia","start":"2.0","end":"2.17"},{"tag":"size:18","start":"2.0","end":"2.17"}]}""";

            editor.LoadDocument(initialPlain, initialJson);

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            paragraphs.Should().HaveCount(3);

            // 1. Sem seleção: posiciona cursor no parágrafo 1 e aplica 1,5
            editor.EditorBox.CaretPosition = paragraphs[0].ContentStart;
            editor.ApplyLineSpacing(1.5);

            RichNoteEditor.GetParagraphLineSpacing(paragraphs[0]).Should().Be(1.5);
            RichNoteEditor.GetParagraphLineSpacing(paragraphs[1]).Should().Be(1.0);
            RichNoteEditor.GetParagraphLineSpacing(paragraphs[2]).Should().Be(1.0);
            double.IsNaN(paragraphs[0].LineHeight).Should().BeFalse();
            paragraphs[0].LineHeight.Should().BeGreaterThan(22);
            editor.TxtLineSpacingValue.Text.Should().Be("1,5");
            editor.BtnSpacing15.Tag.Should().Be("Active");
            editor.BtnSpacing10.Tag.Should().BeNull();

            // 2. Seleciona parágrafos 2 e 3 simultaneamente e aplica Duplo (2,0)
            editor.EditorBox.Selection.Select(paragraphs[1].ContentStart, paragraphs[2].ContentEnd);
            editor.ApplyLineSpacing(2.0);

            RichNoteEditor.GetParagraphLineSpacing(paragraphs[0]).Should().Be(1.5);
            RichNoteEditor.GetParagraphLineSpacing(paragraphs[1]).Should().Be(2.0);
            RichNoteEditor.GetParagraphLineSpacing(paragraphs[2]).Should().Be(2.0);
            // Parágrafo 2 tem fonte 18pt (Georgia) -> LineHeight deve ser maior que parágrafo 3 (15pt Segoe UI)
            paragraphs[1].LineHeight.Should().BeGreaterThan(paragraphs[2].LineHeight);
            editor.TxtLineSpacingValue.Text.Should().Be("2,0");
            editor.BtnSpacing20.Tag.Should().Be("Active");

            // 3. Seleção mista (parágrafo 1 com 1,5 + parágrafo 2 com 2,0) -> exibe "—" e nenhum preset único ativo
            editor.EditorBox.Selection.Select(paragraphs[0].ContentStart, paragraphs[1].ContentEnd);
            editor.GetCurrentLineSpacing().Should().BeNull();
            editor.TxtLineSpacingValue.Text.Should().Be("—");
            editor.BtnSpacing15.Tag.Should().BeNull();
            editor.BtnSpacing20.Tag.Should().BeNull();

            // 4. Espaçamento personalizado (1,35) no parágrafo 3 -> destaca BtnSpacingCustom
            editor.EditorBox.Selection.Select(paragraphs[2].ContentStart, paragraphs[2].ContentStart);
            editor.CustomLineSpacingHandlerOverride = _ => 1.35;
            editor.BtnSpacingCustom.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

            RichNoteEditor.GetParagraphLineSpacing(paragraphs[2]).Should().Be(1.35);
            editor.TxtLineSpacingValue.Text.Should().Be("1,35");
            editor.BtnSpacingCustom.Tag.Should().Be("Active");
            editor.BtnSpacingCustom.Content.ToString().Should().Contain("1,35");

            // 5. Verifica que TODAS as formatações anteriores (negrito, itálico, sublinhado, fonte, tamanho) foram mantidas!
            var (extractedPlain, extractedJson) = editor.ExtractDocument();
            extractedPlain.Should().Be(initialPlain);

            var parsed = RichFormattingCodec.Parse(extractedPlain, extractedJson);
            parsed.Spans.Should().Contain(new RichTextSpan("bold", 1, 0, 1, 8));
            parsed.Spans.Should().Contain(new RichTextSpan("italic", 1, 9, 1, 18));
            parsed.Spans.Should().Contain(new RichTextSpan("underline", 2, 0, 2, 7));
            parsed.Spans.Should().Contain(new RichTextSpan("family:Georgia", 2, 0, 2, 17));
            parsed.Spans.Should().Contain(new RichTextSpan("size:18", 2, 0, 2, 17));
            var spacingMap = RichFormattingCodec.BuildLineSpacingMap(parsed, 3);
            spacingMap[1].Should().Be(1.5);
            spacingMap[2].Should().Be(2.0);
            spacingMap[3].Should().Be(1.35);

            // 6. Recarrega em uma nova instância do editor -> restaura exatamente os mesmos espaçamentos e spans
            var reopenedEditor = new RichNoteEditor();
            reopenedEditor.ConfigureDefaults("Segoe UI", 15, string.Empty, isDarkTheme: false);
            reopenedEditor.LoadDocument(extractedPlain, extractedJson);

            var reloadedParas = reopenedEditor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            reloadedParas.Should().HaveCount(3);
            RichNoteEditor.GetParagraphLineSpacing(reloadedParas[0]).Should().Be(1.5);
            RichNoteEditor.GetParagraphLineSpacing(reloadedParas[1]).Should().Be(2.0);
            RichNoteEditor.GetParagraphLineSpacing(reloadedParas[2]).Should().Be(1.35);
            reopenedEditor.TxtLineSpacingValue.Text.Should().Be("1,35", "cursor abre no fim (parágrafo 3 com 1,35)");

            // 7. Undo (Ctrl+Z) e Redo (Ctrl+Y) no editor original
            editor.BtnUndo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var afterUndoParas = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            RichNoteEditor.GetParagraphLineSpacing(afterUndoParas[2]).Should().Be(2.0, "Undo deve voltar parágrafo 3 de 1,35 para 2,0");

            editor.BtnRedo.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var afterRedoParas = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            RichNoteEditor.GetParagraphLineSpacing(afterRedoParas[2]).Should().Be(1.35, "Redo deve reaplicar 1,35 no parágrafo 3");
        });
    }

    [Fact]
    public void Editor_AoPressionarEnter_DeveManterEspacamentoDoParagrafoAnteriorEmTextoNormalEListas()
    {
        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();

            var editor = new RichNoteEditor();
            editor.ConfigureDefaults("Segoe UI", 15, string.Empty, isDarkTheme: false);
            editor.LoadDocument("1. Primeiro item da lista", string.Empty);

            var p0 = editor.EditorBox.Document.Blocks.OfType<Paragraph>().Single();
            editor.EditorBox.CaretPosition = p0.ContentEnd;
            editor.ApplyLineSpacing(1.5);
            RichNoteEditor.GetParagraphLineSpacing(p0).Should().Be(1.5);

            // Simula Enter na lista multinível -> novo item deve herdar 1,5
            var enterArgs = new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                new FakePresentationSource(editor),
                0,
                System.Windows.Input.Key.Enter)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            editor.EditorBox.RaiseEvent(enterArgs);

            var listParas = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            listParas.Should().HaveCount(2);
            RichNoteEditor.GetParagraphLineSpacing(listParas[0]).Should().Be(1.5);
            RichNoteEditor.GetParagraphLineSpacing(listParas[1]).Should().Be(1.5);

            // Testa Enter REAL do WPF em parágrafo normal (PreviewKeyDown + EditingCommands.EnterParagraphBreak)
            editor.LoadDocument("Parágrafo normal", string.Empty);
            var normalPara = editor.EditorBox.Document.Blocks.OfType<Paragraph>().Single();
            editor.EditorBox.CaretPosition = normalPara.ContentEnd;
            editor.ApplyLineSpacing(2.5);

            var normalEnterArgs = new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice,
                new FakePresentationSource(editor),
                0,
                System.Windows.Input.Key.Enter)
            {
                RoutedEvent = UIElement.PreviewKeyDownEvent
            };
            editor.EditorBox.RaiseEvent(normalEnterArgs);
            var afterBreak = editor.EditorBox.CaretPosition.InsertParagraphBreak();
            editor.EditorBox.CaretPosition = afterBreak;

            var afterEnterParas = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            afterEnterParas.Should().HaveCount(2);
            RichNoteEditor.GetParagraphLineSpacing(afterEnterParas[0]).Should().Be(2.5);
            RichNoteEditor.GetParagraphLineSpacing(afterEnterParas[1]).Should().Be(2.5);
            double.IsNaN(afterEnterParas[1].LineHeight).Should().BeFalse();
            editor.TxtLineSpacingValue.Text.Should().Be("2,5");
        });
    }

    [Fact]
    public async Task PersistenciaEndToEnd_DiaryServiceENoteService_DevemSalvarERecarregarEspacamentoAposReabrirBanco()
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

        var diaryService = new DiaryService(new DiaryRepository(factory), NullLogger<DiaryService>.Instance);
        var noteService = new NoteService(new NoteRepository(factory), NullLogger<NoteService>.Instance);

        string savedPlain = string.Empty;
        string savedJson = string.Empty;

        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();
            var editor = new RichNoteEditor();
            editor.ConfigureDefaults("Segoe UI", 15, string.Empty, isDarkTheme: false);
            editor.LoadDocument("Linha A\nLinha B\nLinha C", """{"font_family":"Segoe UI","font_size":15,"spans":[{"tag":"bold","start":"1.0","end":"1.7"}]}""");

            var paras = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            editor.EditorBox.Selection.Select(paras[0].ContentStart, paras[0].ContentStart);
            editor.ApplyLineSpacing(1.15);

            editor.EditorBox.Selection.Select(paras[1].ContentStart, paras[2].ContentEnd);
            editor.ApplyLineSpacing(3.0);

            (savedPlain, savedJson) = editor.ExtractDocument();
        });

        // Salva no Diário e em Notas
        var diarySave = await diaryService.SaveEntryAsync(user, user.Id, "2026-12-23", savedPlain, savedJson);
        diarySave.Success.Should().BeTrue();

        var noteSave = await noteService.SaveNoteAsync(user.Id, null, null, "Nota com Espaçamento", savedPlain, savedJson);
        noteSave.Success.Should().BeTrue();
        var noteId = noteSave.Value!.Id;

        // Fecha conexões e reabre o banco do zero
        SqliteConnection.ClearAllPools();
        var reopenedFactory = new SqliteConnectionFactory(paths);
        var reopenedDiary = await new DiaryService(new DiaryRepository(reopenedFactory), NullLogger<DiaryService>.Instance)
            .GetEntryByDateAsync(user, user.Id, "2026-12-23");
        var reopenedNote = await new NoteService(new NoteRepository(reopenedFactory), NullLogger<NoteService>.Instance)
            .GetNoteAsync(user.Id, noteId);

        reopenedDiary.Should().NotBeNull();
        reopenedNote.Should().NotBeNull();

        RunOnStaThread(() =>
        {
            EnsureAppResourcesLoaded();

            foreach (var (content, json) in new[]
            {
                (reopenedDiary!.Content, reopenedDiary.FormattingJson),
                (reopenedNote!.Content, reopenedNote.FormattingJson)
            })
            {
                var editor = new RichNoteEditor();
                editor.ConfigureDefaults("Segoe UI", 15, string.Empty, isDarkTheme: false);
                editor.LoadDocument(content, json);

                var paras = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
                paras.Should().HaveCount(3);
                RichNoteEditor.GetParagraphLineSpacing(paras[0]).Should().Be(1.15);
                RichNoteEditor.GetParagraphLineSpacing(paras[1]).Should().Be(3.0);
                RichNoteEditor.GetParagraphLineSpacing(paras[2]).Should().Be(3.0);

                var model = RichFormattingCodec.Parse(content, json);
                model.Spans.Should().Contain(new RichTextSpan("bold", 1, 0, 1, 7));
            }
        });
    }

    private sealed class FakePresentationSource : PresentationSource
    {
        private readonly Visual _root;
        public FakePresentationSource(Visual root) => _root = root;
        public override Visual RootVisual { get => _root; set { } }
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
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
                }
            }

            var appResources = System.Windows.Application.Current!.Resources;
            if (!appResources.Contains("SecondaryButtonStyle"))
            {
                appResources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
                });
            }
        }
    }

    private static void RunOnStaThread(Action action)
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
