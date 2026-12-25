using System.IO;
using System.Windows;
using System.Windows.Documents;
using DailyNotes.Application.RichEditor;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Services;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using DailyNotes.Infrastructure.Storage;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

[Collection(WpfTestCollection.Name)]
public sealed class RichNoteEditorDragDropTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly LocalImageService _imageService;

    private static readonly byte[] PngImageA = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly byte[] PngImageB = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M/wHwAEBgIApD5fRAAAAABJRU5ErkJggg==");

    public RichNoteEditorDragDropTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesDragDropTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "dragdrop_test.db");

        _paths = AppPaths.ForCustomDatabase(dbPath);
        var factory = new SqliteConnectionFactory(_paths);
        var initializer = new DatabaseInitializer(factory, NullLogger<DatabaseInitializer>.Instance);
        initializer.InitializeAsync().GetAwaiter().GetResult();

        _imageService = new LocalImageService(_paths, factory, NullLogger<LocalImageService>.Instance);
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
    public async Task ArrastarImagemInterna_ComOutraImagemNoClipboard_DeveMoverOriginalSemSubstituir_EManterCtrlVFuncionando()
    {
        var imgA = (await _imageService.ImportImageBytesAsync(PngImageA, "imagem_A.png")).Value!;
        var imgB = (await _imageService.ImportImageBytesAsync(PngImageB, "imagem_B.png")).Value!;

        RunOnStaThread(() =>
        {
            // Mock do Clipboard simulando que a IMAGEM B está copiada no Ctrl+C!
            var clipboardMock = Substitute.For<IRichClipboardService>();
            var segB = new RichImageSegment(imgB.RelativePath, imgB.OriginalName);
            var payloadImgB = new ClipboardRichPayload(
                string.Empty,
                [[segB]],
                new Dictionary<string, ClipboardImageData>(),
                IsSingleImageOnly: true);
            clipboardMock.TryGetInternalPayloadMatchingClipboard().Returns(payloadImgB);
            clipboardMock.TryReadClipboardImageAsPngBytes().Returns(PngImageB);

            var editor = CreateConfiguredEditor(clipboardMock);

            // Carrega nota com: Linha 1 | Imagem A | Linha 3
            var initialModel = new RichDocumentModel(
                PlainText: "Linha 1\n\nLinha 3",
                BaseFontFamily: "Segoe UI",
                BaseFontSize: 15,
                Spans: [new RichTextSpan("bold", 1, 0, 1, 7)],
                Images: [new RichImagePlacement(imgA.RelativePath, 2, 0, imgA.OriginalName)]);
            var initialJson = RichFormattingCodec.Serialize(initialModel, "Segoe UI", 15);
            editor.LoadDocument(initialModel.PlainText, initialJson);

            var paragraphsBefore = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            paragraphsBefore.Should().HaveCount(3);
            var sourceContainer = paragraphsBefore[1].Inlines.OfType<InlineUIContainer>().Single();
            var segA = (RichImageSegment)sourceContainer.Tag;
            segA.RelativePath.Should().Be(imgA.RelativePath);

            // 1. Soltar sobre a própria linha da imagem A -> no-op (não apaga nem duplica)
            var droppedOnSelf = editor.MoveInlineImageContainer(sourceContainer, segA, paragraphsBefore[1].ContentStart);
            droppedOnSelf.Should().BeFalse();

            // 2. Arrastar Imagem A para depois da "Linha 3" (enquanto Imagem B está no Clipboard!)
            var moved = editor.MoveInlineImageContainer(sourceContainer, segA, paragraphsBefore[2].ContentEnd);
            moved.Should().BeTrue();

            var (plainAfterMove, jsonAfterMove) = editor.ExtractDocument();
            var parsedAfterMove = RichFormattingCodec.Parse(plainAfterMove, jsonAfterMove, "Segoe UI", 15);

            // Imagem A foi movida para depois da "Linha 3", sem duplicação e SEM ser substituída pela Imagem B!
            parsedAfterMove.Images.Should().ContainSingle();
            parsedAfterMove.Images[0].RelativePath.Should().Be(imgA.RelativePath);
            parsedAfterMove.Images[0].Line.Should().BeGreaterThan(2);
            parsedAfterMove.PlainText.Should().Contain("Linha 1");
            parsedAfterMove.PlainText.Should().Contain("Linha 3");
            parsedAfterMove.Spans.Should().Contain(s => s.Tag == "bold");

            // 3. Mesmo se o WPF disparar DataObject.Pasting com IsDragDrop=true durante um drag,
            //    o editor NUNCA pode consultar o Clipboard (Imagem B)!
            var dragData = new DataObject();
            dragData.SetData(DataFormats.UnicodeText, "trecho arrastado");
            var dragPasteArgs = new DataObjectPastingEventArgs(dragData, isDragDrop: true, DataFormats.UnicodeText);
            editor.ProcessPastingForTest(dragPasteArgs);

            dragPasteArgs.CommandCancelled.Should().BeFalse();
            dragPasteArgs.FormatToApply.Should().Be(DataFormats.UnicodeText);
            clipboardMock.DidNotReceive().TryGetInternalPayloadMatchingClipboard();
            clipboardMock.DidNotReceive().TryReadClipboardImageAsPngBytes();

            // 4. Agora o usuário pressiona Ctrl+V explicitamente (IsDragDrop=false) -> DEVE colar Imagem B normalmente!
            var ctrlVData = new DataObject();
            ctrlVData.SetData("PNG", new MemoryStream(PngImageB));
            var ctrlVPasteArgs = new DataObjectPastingEventArgs(ctrlVData, isDragDrop: false, "PNG");
            editor.ProcessPastingForTest(ctrlVPasteArgs);

            ctrlVPasteArgs.CommandCancelled.Should().BeTrue("colagem interna rica cancela o comando padrão e insere o bloco inline");
            clipboardMock.Received(1).TryGetInternalPayloadMatchingClipboard();

            var (plainAfterPaste, jsonAfterPaste) = editor.ExtractDocument();
            var parsedAfterPaste = RichFormattingCodec.Parse(plainAfterPaste, jsonAfterPaste, "Segoe UI", 15);
            parsedAfterPaste.Images.Should().HaveCount(2);
            parsedAfterPaste.Images.Select(i => i.RelativePath).Should().ContainInOrder(imgA.RelativePath, imgB.RelativePath);
        });
    }

    [Fact]
    public async Task ArrastarSelecaoComImagem_ComOutraImagemNoClipboard_DeveMoverSelecaoPreservandoImagemOriginal()
    {
        var imgA = (await _imageService.ImportImageBytesAsync(PngImageA, "origem_A.png")).Value!;
        var imgB = (await _imageService.ImportImageBytesAsync(PngImageB, "clipboard_B.png")).Value!;

        RunOnStaThread(() =>
        {
            var clipboardMock = Substitute.For<IRichClipboardService>();
            var segB = new RichImageSegment(imgB.RelativePath, imgB.OriginalName);
            clipboardMock.TryGetInternalPayloadMatchingClipboard().Returns(
                new ClipboardRichPayload(string.Empty, [[segB]], new Dictionary<string, ClipboardImageData>(), true));

            var editor = CreateConfiguredEditor(clipboardMock);

            var initialModel = new RichDocumentModel(
                PlainText: "Topo\n\nRodapé",
                BaseFontFamily: "Segoe UI",
                BaseFontSize: 15,
                Spans: [],
                Images: [new RichImagePlacement(imgA.RelativePath, 2, 0, imgA.OriginalName)]);
            editor.LoadDocument(initialModel.PlainText, RichFormattingCodec.Serialize(initialModel, "Segoe UI", 15));

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            var containerA = paragraphs[1].Inlines.OfType<InlineUIContainer>().Single();

            // Seleciona o container da Imagem A no editor e simula arraste de seleção para o início (antes de "Topo")
            editor.EditorBox.Selection.Select(containerA.ElementStart, containerA.ElementEnd);
            var moved = editor.MoveSelectionWithImages(
                [[new RichImageSegment(imgA.RelativePath, imgA.OriginalName)]],
                paragraphs[0].ContentStart);

            moved.Should().BeTrue();
            clipboardMock.DidNotReceive().TryGetInternalPayloadMatchingClipboard();

            var (plain, json) = editor.ExtractDocument();
            var parsed = RichFormattingCodec.Parse(plain, json, "Segoe UI", 15);
            parsed.Images.Should().ContainSingle();
            parsed.Images[0].RelativePath.Should().Be(imgA.RelativePath);
            parsed.Images[0].Line.Should().Be(1, "a imagem foi movida para antes da primeira linha 'Topo'");
            parsed.PlainText.Should().Contain("Topo");
            parsed.PlainText.Should().Contain("Rodapé");
        });
    }

    private RichNoteEditor CreateConfiguredEditor(IRichClipboardService clipboardService)
    {
        EnsureWpfResourcesLoaded();
        var editor = new RichNoteEditor();
        editor.ConfigureServices(_imageService, clipboardService, spellService: null, thumbnailCache: null);
        editor.ConfigureDefaults("Segoe UI", 15, _paths.ImagesDirectory, isDarkTheme: false);
        return editor;
    }

    private static void EnsureWpfResourcesLoaded()
    {
        if (System.Windows.Application.Current is null)
        {
            _ = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        var appResources = System.Windows.Application.Current!.Resources;
        if (!appResources.Contains("SecondaryButtonStyle"))
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/AnotacoesInteligente;component/Themes/AppStyles.xaml", UriKind.Absolute)
            };
            appResources.MergedDictionaries.Add(dict);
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
