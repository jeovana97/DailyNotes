using System.Windows;
using System.Windows.Documents;
using DailyNotes.Application.Abstractions;
using DailyNotes.Application.RichEditor;
using DailyNotes.Desktop.Controls;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

[Collection(WpfTestCollection.Name)]
public sealed class RichNoteEditorHighlightTests
{
    [Fact]
    public void NavegacaoF3_ShiftF3_EFecharBusca_EmModoSomenteLeitura_DeveNavegarELimparDestaquesSemExcecao()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfResourcesLoaded();

            var editor = new RichNoteEditor { IsReadOnly = true };
            var model = new RichDocumentModel(
                PlainText: "Definição Simplificada:\nErro ao efetuar devolução de entrega.\nSistema deve permitir devolução de um item.\nSistema não permite devolução de nota.",
                BaseFontFamily: "Segoe UI",
                BaseFontSize: 15,
                Spans: [new RichTextSpan("bold", 1, 0, 1, 23)],
                Images: []);
            var json = RichFormattingCodec.Serialize(model, "Segoe UI", 15);
            editor.LoadDocument(model.PlainText, json);

            var reportedStates = new List<(int Current, int Total)>();
            editor.FindStateChanged += (cur, total) => reportedStates.Add((cur, total));

            // Destaca a pesquisa vinda da Pesquisa Avançada (1 de 3)
            editor.HighlightExternalQuery("DEVOLU");
            editor.MatchCount.Should().Be(3);
            editor.CurrentMatchNumber.Should().Be(1);
            editor.GetMatchCounterText().Should().Be("1 de 3");

            // Avança F3 -> 2 de 3 -> 3 de 3 -> 1 de 3 (sem ArgumentException de NamedObject!)
            editor.NavigateNextMatch();
            editor.CurrentMatchNumber.Should().Be(2);
            editor.GetMatchCounterText().Should().Be("2 de 3");

            editor.NavigateNextMatch();
            editor.CurrentMatchNumber.Should().Be(3);
            editor.GetMatchCounterText().Should().Be("3 de 3");

            editor.NavigateNextMatch();
            editor.CurrentMatchNumber.Should().Be(1);

            // Volta Shift+F3 -> 3 de 3
            editor.NavigatePreviousMatch();
            editor.CurrentMatchNumber.Should().Be(3);

            // Fecha busca -> limpa destaques de fundo/cor preservando formatação original (negrito) e texto
            editor.CloseFindBar();
            editor.MatchCount.Should().Be(0);
            editor.CurrentMatchNumber.Should().Be(0);

            foreach (var para in editor.EditorBox.Document.Blocks.OfType<Paragraph>())
            {
                foreach (var run in para.Inlines.OfType<Run>())
                {
                    run.Background.Should().BeNull("todo destaque de fundo da pesquisa deve ser removido");
                    run.ReadLocalValue(TextElement.ForegroundProperty).Should().Be(DependencyProperty.UnsetValue,
                        "o Foreground deve voltar a herdar o tema do editor");
                }
            }

            var (plain, extractedJson) = editor.ExtractDocument();
            plain.Should().Be(model.PlainText);
            var reparsed = RichFormattingCodec.Parse(plain, extractedJson, "Segoe UI", 15);
            reparsed.Spans.Should().Contain(s => s.Tag == "bold");
            reportedStates.Should().Contain((2, 3));
            reportedStates.Should().Contain((3, 3));
        });
    }

    [Fact]
    public void LimpezaDeRealceDeSintaxeEOrtografia_DeveExecutarSemErroEPreservarSublinhadoDoUsuario()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfResourcesLoaded();

            var editor = new RichNoteEditor();
            var model = new RichDocumentModel(
                PlainText: "SELECT id FROM clientes WHERE nome = 'errado'",
                BaseFontFamily: "Consolas",
                BaseFontSize: 14,
                Spans: [new RichTextSpan("underline", 1, 0, 1, 6)],
                Images: []);
            editor.LoadDocument(model.PlainText, RichFormattingCodec.Serialize(model, "Segoe UI", 15));

            // Aplica e limpa destaque de sintaxe SQL
            editor.ApplySyntaxHighlightingForTest(model.PlainText);
            editor.ClearSyntaxHighlightsForTest();

            // Aplica e limpa sublinhados de ortografia (um sobre palavra sem underline e outro sobre 'SELECT' sublinhado)
            editor.ApplySpellUnderlinesForTest(
            [
                new SpellingErrorSpan(0, 6, "SELECT"),
                new SpellingErrorSpan(38, 6, "errado")
            ]);
            editor.ClearSpellUnderlinesForTest();

            var (_, extractedJson) = editor.ExtractDocument();
            var reparsed = RichFormattingCodec.Parse(model.PlainText, extractedJson, "Segoe UI", 15);
            reparsed.Spans.Should().Contain(s => s.Tag == "underline" && s.StartCol == 0 && s.EndCol == 6,
                "limpar sublinhados de ortografia deve preservar o sublinhado intencional do usuário");
        });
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
