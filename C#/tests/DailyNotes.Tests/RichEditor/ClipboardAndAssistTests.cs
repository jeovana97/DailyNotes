using System.Text;
using DailyNotes.Application.RichEditor;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

public sealed class ClipboardAndAssistTests
{
    private static readonly byte[] Png1x1 = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [Fact]
    public void RichClipboardBuilder_DeveGerarRtfECfHtmlComOffsetsUtf8ExatosEImagemBase64()
    {
        IReadOnlyList<IReadOnlyList<RichLineSegment>> lines =
        [
            [new RichTextRunSegment("Anotação Importante", Bold: true, Italic: false, Underline: true, Overstrike: false, FontFamily: "Consolas", FontSize: 16)],
            [new RichImageSegment("images/2026/12/test.png", "print.png")]
        ];

        var images = new Dictionary<string, ClipboardImageData>
        {
            ["images/2026/12/test.png"] = new(Png1x1, "image/png", 100, 50, "print.png")
        };

        var rtf = RichClipboardBuilder.BuildRtf(lines, images);
        rtf.Should().StartWith(@"{\rtf1\ansi");
        rtf.Should().Contain("Consolas");
        rtf.Should().Contain(@"\b");
        rtf.Should().Contain(@"\ul");
        rtf.Should().Contain(@"\pict\pngblip");
        rtf.Should().Contain(@"\picwgoal1500\pichgoal750");

        var cfHtml = RichClipboardBuilder.BuildCfHtml(lines, images);
        cfHtml.Should().StartWith("Version:0.9\r\n");
        cfHtml.Should().Contain("data:image/png;base64,");

        // Valida que os offsets StartHTML/EndHTML/StartFragment/EndFragment batem exatamente em BYTES UTF-8!
        var utf8Bytes = Encoding.UTF8.GetBytes(cfHtml);
        var startHtml = ParseCfHeader(cfHtml, "StartHTML:");
        var endHtml = ParseCfHeader(cfHtml, "EndHTML:");
        var startFrag = ParseCfHeader(cfHtml, "StartFragment:");
        var endFrag = ParseCfHeader(cfHtml, "EndFragment:");

        endHtml.Should().Be(utf8Bytes.Length);
        Encoding.UTF8.GetString(utf8Bytes, startHtml, 6).Should().Be("<html>");
        Encoding.UTF8.GetString(utf8Bytes, startFrag, endFrag - startFrag).Should().Contain("Anota&#231;&#227;o Importante");

        // Round-trip do parser de CF_HTML externo
        var extracted = RichClipboardBuilder.ExtractItemsFromExternalCfHtml(cfHtml);
        extracted.Should().HaveCount(2);
        extracted[0].IsImage.Should().BeFalse();
        extracted[0].Text.Should().Contain("Anotação Importante");
        extracted[1].IsImage.Should().BeTrue();
        extracted[1].ImageBytes.Should().Equal(Png1x1);
    }

    [Fact]
    public void DocumentAssistEngine_DeveAgregarOrtografiaDicionarioPalavrasEFrasesPreservandoCaixa()
    {
        const string doc =
            "Reunião semanal de alinhamento técnico.\n" +
            "Configuração do servidor Oracle.\n" +
            "Reunião semanal de ali";

        var suggestions = DocumentAssistEngine.BuildSuggestions(
            doc,
            caretOffset: doc.Length,
            spellingSuggestions: ["alinhar"],
            customDictionaryWords: ["alinhamentoCustom"]);

        suggestions.Should().NotBeEmpty();
        suggestions.Should().Contain(s => s.Kind == AssistSuggestionKind.Spelling && s.ReplacementText == "alinhar");
        suggestions.Should().Contain(s => s.Kind == AssistSuggestionKind.Word && s.ReplacementText == "alinhamentoCustom");
        suggestions.Should().Contain(s => s.Kind == AssistSuggestionKind.Phrase && s.ReplacementText == "Reunião semanal de alinhamento técnico.");

        DocumentAssistEngine.PreserveCase("TESTE", "exemplo").Should().Be("EXEMPLO");
        DocumentAssistEngine.PreserveCase("Teste", "exemplo").Should().Be("Exemplo");
        DocumentAssistEngine.PreserveCase("teste", "Exemplo").Should().Be("Exemplo");
    }

    private static int ParseCfHeader(string cfHtml, string key)
    {
        var idx = cfHtml.IndexOf(key, StringComparison.Ordinal);
        idx.Should().BeGreaterThanOrEqualTo(0);
        return int.Parse(cfHtml.Substring(idx + key.Length, 10));
    }
}
