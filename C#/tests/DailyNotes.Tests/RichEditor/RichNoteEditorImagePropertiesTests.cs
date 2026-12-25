using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DailyNotes.Application.RichEditor;
using DailyNotes.Desktop.Controls;
using DailyNotes.Desktop.Services;
using DailyNotes.Desktop.Views.Dialogs;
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
public sealed class RichNoteEditorImagePropertiesTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;
    private readonly LocalImageService _imageService;

    public RichNoteEditorImagePropertiesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DailyNotesImagePropsTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        var dbPath = Path.Combine(_tempDir, "data", "imageprops_test.db");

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
    public void Codec_PropriedadesDeImagem_DevePersistirSomenteCamposCustomizadosEPreservarPadraoCompacto()
    {
        var model = new RichDocumentModel(
            PlainText: "Texto inicial\n\nMeio\n\nFim",
            BaseFontFamily: "Segoe UI",
            BaseFontSize: 15,
            Spans: [new RichTextSpan("bold", 1, 0, 1, 5)],
            Images:
            [
                new RichImagePlacement(
                    "images/2026/12/img_a.png",
                    Line: 2,
                    Col: 0,
                    Name: "Diagrama Principal",
                    DisplayWidth: 320,
                    DisplayHeight: 180,
                    Alignment: "center",
                    ShowCaption: false,
                    ShowBorder: false,
                    KeepAspectRatio: true),
                new RichImagePlacement(
                    "images/2026/12/img_b.png",
                    Line: 4,
                    Col: 0,
                    Name: "foto_padrao.png")
            ]);

        var json = RichFormattingCodec.Serialize(model, "Segoe UI", 15);
        json.Should().Contain("\"width\":320");
        json.Should().Contain("\"height\":180");
        json.Should().Contain("\"align\":\"center\"");
        json.Should().Contain("\"show_caption\":false");
        json.Should().Contain("\"show_border\":false");
        json.Should().NotContain("keep_aspect_ratio", "valor padrão true é omitido para manter JSON compacto");

        // Round-trip completo: Parse -> BuildLineSegments -> FromLineSegments
        var parsed = RichFormattingCodec.Parse(model.PlainText, json, "Segoe UI", 15);
        parsed.Images.Should().HaveCount(2);

        var imgA = parsed.Images[0];
        imgA.Name.Should().Be("Diagrama Principal");
        imgA.DisplayWidth.Should().Be(320);
        imgA.DisplayHeight.Should().Be(180);
        imgA.Alignment.Should().Be("center");
        imgA.ShowCaption.Should().BeFalse();
        imgA.ShowBorder.Should().BeFalse();
        imgA.KeepAspectRatio.Should().BeTrue();

        var imgB = parsed.Images[1];
        imgB.Name.Should().Be("foto_padrao.png");
        imgB.DisplayWidth.Should().BeNull();
        imgB.DisplayHeight.Should().BeNull();
        imgB.Alignment.Should().Be("left");
        imgB.ShowCaption.Should().BeTrue();
        imgB.ShowBorder.Should().BeTrue();
        imgB.KeepAspectRatio.Should().BeTrue();

        var lineSegments = RichFormattingCodec.BuildLineSegments(parsed);
        var rebuilt = RichFormattingCodec.FromLineSegments(lineSegments, parsed.BaseFontFamily, parsed.BaseFontSize);
        rebuilt.Images.Should().BeEquivalentTo(parsed.Images);
    }

    [Fact]
    public async Task DuploCliqueNaImagem_DeveAplicarSomenteNaImagemSelecionada_EPersistirAposReabrirNota()
    {
        var imgA = (await _imageService.ImportImageBytesAsync(CreateSolidPng(400, 200, Colors.SteelBlue), "diagrama_A.png")).Value!;
        var imgB = (await _imageService.ImportImageBytesAsync(CreateSolidPng(200, 200, Colors.ForestGreen), "foto_B.png")).Value!;

        RunOnStaThread(() =>
        {
            var clipboardMock = Substitute.For<IRichClipboardService>();
            var editor = CreateConfiguredEditor(clipboardMock);

            var initialModel = new RichDocumentModel(
                PlainText: "Cabeçalho\n\nTexto no meio\n\nRodapé",
                BaseFontFamily: "Segoe UI",
                BaseFontSize: 15,
                Spans: [new RichTextSpan("bold", 1, 0, 1, 9)],
                Images:
                [
                    new RichImagePlacement(imgA.RelativePath, 2, 0, imgA.OriginalName),
                    new RichImagePlacement(imgB.RelativePath, 4, 0, imgB.OriginalName)
                ]);
            editor.LoadDocument(initialModel.PlainText, RichFormattingCodec.Serialize(initialModel, "Segoe UI", 15));

            var modifiedCount = 0;
            editor.ContentModified += (_, _) => modifiedCount++;

            RichImageSegment? inspectedSegment = null;
            editor.ImagePropertiesHandlerOverride = (_, current) =>
            {
                inspectedSegment = current;
                return current with
                {
                    Name = "Diagrama Revisado",
                    DisplayWidth = 300,
                    DisplayHeight = 150,
                    Alignment = "center",
                    ShowCaption = false,
                    ShowBorder = false,
                    KeepAspectRatio = true
                };
            };

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            var containerA = paragraphs[1].Inlines.OfType<InlineUIContainer>().Single();
            var containerB = paragraphs[3].Inlines.OfType<InlineUIContainer>().Single();

            // 1º clique + 2º clique rápido (mesmo quando RichTextBox reseta clickCount para 1!)
            editor.SimulateImageClickForTest(containerA, new Point(120, 80), clickCount: 1, nowTickMs: 1000).Should().BeFalse();
            editor.SimulateImageClickForTest(containerA, new Point(122, 81), clickCount: 1, nowTickMs: 1180).Should().BeTrue();

            inspectedSegment.Should().NotBeNull();
            inspectedSegment!.RelativePath.Should().Be(imgA.RelativePath);
            modifiedCount.Should().BeGreaterThan(0);

            // Verifica visual da Imagem A (alterada) e Imagem B (intacta) no FlowDocument atual
            var paragraphsAfter = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            paragraphsAfter[1].TextAlignment.Should().Be(TextAlignment.Center);
            paragraphsAfter[3].TextAlignment.Should().Be(TextAlignment.Left);

            var updatedContainerA = paragraphsAfter[1].Inlines.OfType<InlineUIContainer>().Single();
            var cardA = (Border)updatedContainerA.Child;
            cardA.BorderThickness.Should().Be(new Thickness(0));
            cardA.Background.Should().Be(Brushes.Transparent);
            var stackA = (StackPanel)cardA.Child;
            stackA.Children.OfType<Image>().Single().Width.Should().Be(300);
            stackA.Children.OfType<Image>().Single().Height.Should().Be(150);
            stackA.Children.OfType<TextBlock>().Should().BeEmpty("legenda foi ocultada apenas para a Imagem A");

            var untouchedContainerB = paragraphsAfter[3].Inlines.OfType<InlineUIContainer>().Single();
            var cardB = (Border)untouchedContainerB.Child;
            cardB.BorderThickness.Should().Be(new Thickness(1));
            var stackB = (StackPanel)cardB.Child;
            stackB.Children.OfType<TextBlock>().Should().ContainSingle()
                .Which.Text.Should().Be($"🖼️ {imgB.OriginalName}");

            // Salva a nota (ExtractDocument) e reabre em um NOVO editor (simulando fechar e reabrir o registro)
            var (savedPlain, savedJson) = editor.ExtractDocument();

            var reopenedEditor = CreateConfiguredEditor(clipboardMock);
            reopenedEditor.LoadDocument(savedPlain, savedJson);

            var reopenedParagraphs = reopenedEditor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            reopenedParagraphs[1].TextAlignment.Should().Be(TextAlignment.Center);
            reopenedParagraphs[3].TextAlignment.Should().Be(TextAlignment.Left);

            var reopenedA = (RichImageSegment)reopenedParagraphs[1].Inlines.OfType<InlineUIContainer>().Single().Tag;
            reopenedA.Name.Should().Be("Diagrama Revisado");
            reopenedA.DisplayWidth.Should().Be(300);
            reopenedA.DisplayHeight.Should().Be(150);
            reopenedA.Alignment.Should().Be("center");
            reopenedA.ShowCaption.Should().BeFalse();
            reopenedA.ShowBorder.Should().BeFalse();

            var reopenedB = (RichImageSegment)reopenedParagraphs[3].Inlines.OfType<InlineUIContainer>().Single().Tag;
            reopenedB.Name.Should().Be(imgB.OriginalName);
            reopenedB.DisplayWidth.Should().BeNull();
            reopenedB.Alignment.Should().Be("left");
            reopenedB.ShowCaption.Should().BeTrue();
            reopenedB.ShowBorder.Should().BeTrue();

            // Arrastar a Imagem A personalizada para o fim preserva TODAS as propriedades customizadas e alinhamento!
            var reopenedContainerA = reopenedParagraphs[1].Inlines.OfType<InlineUIContainer>().Single();
            reopenedEditor.MoveInlineImageContainer(reopenedContainerA, reopenedA, reopenedParagraphs[4].ContentEnd).Should().BeTrue();

            var (afterMovePlain, afterMoveJson) = reopenedEditor.ExtractDocument();
            var parsedAfterMove = RichFormattingCodec.Parse(afterMovePlain, afterMoveJson, "Segoe UI", 15);
            var movedImgA = parsedAfterMove.Images.Single(i => i.RelativePath == imgA.RelativePath);
            movedImgA.DisplayWidth.Should().Be(300);
            movedImgA.DisplayHeight.Should().Be(150);
            movedImgA.Alignment.Should().Be("center");
            movedImgA.ShowCaption.Should().BeFalse();
            movedImgA.ShowBorder.Should().BeFalse();
            parsedAfterMove.Spans.Should().Contain(s => s.Tag == "bold");
        });
    }

    [Fact]
    public async Task DuploCliqueEmImagensDiferentes_NaoDeveConfundirCliquesEntreImagensDistintas()
    {
        var imgA = (await _imageService.ImportImageBytesAsync(CreateSolidPng(120, 80, Colors.OrangeRed), "a.png")).Value!;
        var imgB = (await _imageService.ImportImageBytesAsync(CreateSolidPng(120, 80, Colors.RoyalBlue), "b.png")).Value!;

        RunOnStaThread(() =>
        {
            var editor = CreateConfiguredEditor(Substitute.For<IRichClipboardService>());
            var model = new RichDocumentModel(
                "\n\n",
                "Segoe UI",
                15,
                [],
                [
                    new RichImagePlacement(imgA.RelativePath, 1, 0, imgA.OriginalName),
                    new RichImagePlacement(imgB.RelativePath, 3, 0, imgB.OriginalName)
                ]);
            editor.LoadDocument(model.PlainText, RichFormattingCodec.Serialize(model, "Segoe UI", 15));

            var openedPaths = new List<string>();
            editor.ImagePropertiesHandlerOverride = (_, seg) =>
            {
                openedPaths.Add(seg.RelativePath);
                return null;
            };

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            var containerA = paragraphs[0].Inlines.OfType<InlineUIContainer>().Single();
            var containerB = paragraphs[2].Inlines.OfType<InlineUIContainer>().Single();

            // Clique 1 na Imagem A seguido de Clique 1 na Imagem B em 100ms NÃO é duplo clique
            editor.SimulateImageClickForTest(containerA, new Point(50, 50), 1, 2000).Should().BeFalse();
            editor.SimulateImageClickForTest(containerB, new Point(50, 50), 1, 2100).Should().BeFalse();
            openedPaths.Should().BeEmpty();

            // Clique 2 na Imagem B em 150ms abre propriedades somente da Imagem B
            editor.SimulateImageClickForTest(containerB, new Point(51, 50), 1, 2250).Should().BeTrue();
            openedPaths.Should().ContainSingle().Which.Should().Be(imgB.RelativePath);
        });
    }

    [Fact]
    public async Task ImagePropertiesDialog_DeveManterProporcaoOriginalEPermitirEdicaoLivreEModoSomenteLeitura()
    {
        var imported = (await _imageService.ImportImageBytesAsync(CreateSolidPng(800, 400, Colors.Teal), "banner.png")).Value!;
        var fullPath = _imageService.ResolveAbsolutePath(imported.RelativePath);

        RunOnStaThread(() =>
        {
            EnsureWpfResourcesLoaded();
            var initial = new RichImageSegment(imported.RelativePath, imported.OriginalName);

            var dialog = new ImagePropertiesDialog(fullPath, initial, isReadOnly: false);

            // Proporção travada (800x400 = 2:1): alterar largura para 400 deve calcular altura 200 automaticamente
            dialog.SetWidthForTest(400);
            var propResult = dialog.BuildUpdatedSegment();
            propResult.DisplayWidth.Should().Be(400);
            propResult.DisplayHeight.Should().Be(200);
            propResult.KeepAspectRatio.Should().BeTrue();

            // Proporção destravada + alinhamento à direita + legenda customizada + sem borda
            dialog.SetKeepAspectRatioForTest(false);
            dialog.SetWidthForTest(350);
            dialog.SetHeightForTest(300);
            dialog.SetAlignmentForTest("right");
            dialog.SetDisplayOptionsForTest("Banner Final", showCaption: true, showBorder: false);

            var customResult = dialog.BuildUpdatedSegment();
            customResult.DisplayWidth.Should().Be(350);
            customResult.DisplayHeight.Should().Be(300);
            customResult.KeepAspectRatio.Should().BeFalse();
            customResult.Alignment.Should().Be("right");
            customResult.Name.Should().Be("Banner Final");
            customResult.ShowCaption.Should().BeTrue();
            customResult.ShowBorder.Should().BeFalse();

            // Modo somente leitura deve bloquear controles de edição
            var roDialog = new ImagePropertiesDialog(fullPath, customResult, isReadOnly: true);
            roDialog.BtnApply.Visibility.Should().Be(Visibility.Collapsed);
            roDialog.TxtWidth.IsEnabled.Should().BeFalse();
            roDialog.RbAlignCenter.IsEnabled.Should().BeFalse();
        });
    }

    [Fact]
    public async Task FluxoCombinado_SelecionarArrastarDuploCliqueEArrastarAposDuploClique_ComOutraImagemNoClipboard_DeveFuncionarSemConflitos()
    {
        var imgA = (await _imageService.ImportImageBytesAsync(CreateSolidPng(320, 160, Colors.CornflowerBlue), "img_A.png")).Value!;
        var imgB = (await _imageService.ImportImageBytesAsync(CreateSolidPng(240, 180, Colors.MediumSeaGreen), "img_B.png")).Value!;
        var imgClipboard = (await _imageService.ImportImageBytesAsync(CreateSolidPng(100, 100, Colors.Crimson), "clipboard_C.png")).Value!;

        RunOnStaThread(() =>
        {
            // Simula outra imagem (imgClipboard) copiada no Ctrl+C durante todo o fluxo
            var clipboardMock = Substitute.For<IRichClipboardService>();
            var segClipboard = new RichImageSegment(imgClipboard.RelativePath, imgClipboard.OriginalName);
            clipboardMock.TryGetInternalPayloadMatchingClipboard().Returns(
                new ClipboardRichPayload(string.Empty, [[segClipboard]], new Dictionary<string, ClipboardImageData>(), true));
            clipboardMock.TryReadClipboardImageAsPngBytes().Returns(CreateSolidPng(100, 100, Colors.Crimson));

            var editor = CreateConfiguredEditor(clipboardMock);
            var initialModel = new RichDocumentModel(
                PlainText: "Linha 1\n\nLinha 3\n\nLinha 5",
                BaseFontFamily: "Segoe UI",
                BaseFontSize: 15,
                Spans: [new RichTextSpan("bold", 1, 0, 1, 7)],
                Images:
                [
                    new RichImagePlacement(imgA.RelativePath, 2, 0, imgA.OriginalName),
                    new RichImagePlacement(imgB.RelativePath, 4, 0, imgB.OriginalName)
                ]);
            editor.LoadDocument(initialModel.PlainText, RichFormattingCodec.Serialize(initialModel, "Segoe UI", 15));

            var propertiesOpenedFor = new List<string>();
            var dragsStartedFor = new List<string>();

            editor.ImagePropertiesHandlerOverride = (_, seg) =>
            {
                propertiesOpenedFor.Add(seg.RelativePath);
                return seg with { DisplayWidth = 280, DisplayHeight = 140, Alignment = "center", ShowCaption = false };
            };

            editor.ImageDragStartedOverride = (srcContainer, seg) =>
            {
                dragsStartedFor.Add(seg.RelativePath);
                // Move a imagem arrastada para depois do último parágrafo da nota
                var lastPara = editor.EditorBox.Document.Blocks.OfType<Paragraph>().Last();
                editor.MoveInlineImageContainer(srcContainer, seg, lastPara.ContentEnd).Should().BeTrue();
            };

            var paragraphs = editor.EditorBox.Document.Blocks.OfType<Paragraph>().ToList();
            var containerA = paragraphs[1].Inlines.OfType<InlineUIContainer>().Single();

            // 1. Clique simples na Imagem A -> apenas seleciona (NÃO abre propriedades, NÃO inicia arraste)
            editor.SimulateImageMouseDownForTest(containerA, new Point(100, 100), clickCount: 1, nowTickMs: 1000);
            editor.SimulateImageMouseUpForTest(new Point(100, 100), nowTickMs: 1030);
            propertiesOpenedFor.Should().BeEmpty("clique simples não deve abrir propriedades");
            dragsStartedFor.Should().BeEmpty();

            // 2. Imediatamente (150ms depois), usuário pressiona novamente na Imagem A e ARRASTA (move 20px):
            //    ARRASTE deve vencer e CANCELAR o duplo clique pendente!
            editor.SimulateImageMouseDownForTest(containerA, new Point(100, 100), clickCount: 2, nowTickMs: 1180);
            editor.SimulateImageMouseMoveForTest(new Point(120, 115)).Should().BeTrue("movimento deve iniciar arraste mesmo em 2º clique rápido");
            editor.SimulateImageMouseUpForTest(new Point(120, 115), nowTickMs: 1300);

            propertiesOpenedFor.Should().BeEmpty("arraste tem prioridade e cancela qualquer duplo clique");
            dragsStartedFor.Should().ContainSingle().Which.Should().Be(imgA.RelativePath);
            clipboardMock.DidNotReceive().TryGetInternalPayloadMatchingClipboard();

            // 3. Agora dá DUPLO CLIQUE genuíno na Imagem A (já na nova posição, sem mover) -> DEVE abrir propriedades!
            var movedContainerA = editor.EditorBox.Document.Blocks
                .OfType<Paragraph>()
                .SelectMany(p => p.Inlines.OfType<InlineUIContainer>())
                .Single(c => c.Tag is RichImageSegment s && s.RelativePath == imgA.RelativePath);

            editor.SimulateImageMouseDownForTest(movedContainerA, new Point(150, 260), clickCount: 1, nowTickMs: 2000);
            editor.SimulateImageMouseUpForTest(new Point(150, 260), nowTickMs: 2020);
            editor.SimulateImageMouseDownForTest(movedContainerA, new Point(151, 261), clickCount: 2, nowTickMs: 2180);
            editor.SimulateImageMouseMoveForTest(new Point(152, 261)).Should().BeFalse("tremor de 1px não inicia arraste");
            editor.SimulateImageMouseUpForTest(new Point(152, 261), nowTickMs: 2210);

            propertiesOpenedFor.Should().ContainSingle().Which.Should().Be(imgA.RelativePath);

            // 4. Imediatamente após o duplo clique na Imagem A, ARRASTA a Imagem B -> deve funcionar sem conflito!
            var containerB = editor.EditorBox.Document.Blocks
                .OfType<Paragraph>()
                .SelectMany(p => p.Inlines.OfType<InlineUIContainer>())
                .Single(c => c.Tag is RichImageSegment s && s.RelativePath == imgB.RelativePath);

            editor.SimulateImageMouseDownForTest(containerB, new Point(100, 180), clickCount: 1, nowTickMs: 2350);
            editor.SimulateImageMouseMoveForTest(new Point(130, 220)).Should().BeTrue("arrastar outra imagem logo após duplo clique deve funcionar");
            editor.SimulateImageMouseUpForTest(new Point(130, 220), nowTickMs: 2450);

            dragsStartedFor.Should().Equal(imgA.RelativePath, imgB.RelativePath);
            propertiesOpenedFor.Should().HaveCount(1, "arrastar Imagem B não deve disparar propriedades");
            clipboardMock.DidNotReceive().TryGetInternalPayloadMatchingClipboard();

            // 5. Salva, fecha e reabre a nota em um NOVO editor -> posicionamento, propriedades e texto intactos!
            var (savedPlain, savedJson) = editor.ExtractDocument();

            var reopened = CreateConfiguredEditor(clipboardMock);
            reopened.LoadDocument(savedPlain, savedJson);

            var (reopenedPlain, reopenedJson) = reopened.ExtractDocument();
            var parsed = RichFormattingCodec.Parse(reopenedPlain, reopenedJson, "Segoe UI", 15);

            parsed.Images.Should().HaveCount(2);
            parsed.Images.Select(i => i.RelativePath).Should().Equal(imgA.RelativePath, imgB.RelativePath);
            parsed.Images[0].RelativePath.Should().Be(imgA.RelativePath);
            parsed.Images[0].DisplayWidth.Should().Be(280);
            parsed.Images[0].DisplayHeight.Should().Be(140);
            parsed.Images[0].Alignment.Should().Be("center");
            parsed.Images[0].ShowCaption.Should().BeFalse();

            // Imagem B foi movida para depois da Imagem A e manteve sua imagem original (não substituída pelo Clipboard!)
            parsed.Images[1].RelativePath.Should().Be(imgB.RelativePath);
            parsed.Images[1].Line.Should().BeGreaterThan(parsed.Images[0].Line);
            parsed.Images[1].DisplayWidth.Should().BeNull();
            parsed.Images[1].Alignment.Should().Be("left");

            // Formatação e texto da nota preservados
            parsed.PlainText.Should().Contain("Linha 1");
            parsed.PlainText.Should().Contain("Linha 3");
            parsed.PlainText.Should().Contain("Linha 5");
            parsed.Spans.Should().Contain(s => s.Tag == "bold");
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

    private static byte[] CreateSolidPng(int width, int height, Color color)
    {
        var stride = width * 4;
        var pixels = new byte[height * stride];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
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
