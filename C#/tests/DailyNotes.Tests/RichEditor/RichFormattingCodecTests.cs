using System.Diagnostics;
using System.IO;
using DailyNotes.Application.RichEditor;
using DailyNotes.Infrastructure.Configuration;
using DailyNotes.Infrastructure.Persistence;
using Dapper;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

public sealed class RichFormattingCodecTests
{
    [Fact]
    public void Serialize_DeveRetornarStringVaziaQuandoDocumentoEstaNoPadrao()
    {
        var model = new RichDocumentModel("Texto simples", "Segoe UI", 15, [], []);
        RichFormattingCodec.Serialize(model, "Segoe UI", 15).Should().BeEmpty();
    }

    [Fact]
    public void Codec_DevePreservarSpansRicosEImagensInlineComDeslocamentoMaisUmColuna()
    {
        // Cenário crítico do Tkinter:
        // Linha 1 possui imagem em "1.0" seguida pelo texto "Olá Mundo" em negrito+itálico (colunas 1..10 no Tk!).
        // Linha 2 possui "SELECT 1" em Consolas tamanho 12.
        const string plain = "Olá Mundo\nSELECT 1";
        const string json =
            """{"font_family":"Segoe UI","font_size":15,"spans":[{"tag":"bold","start":"1.1","end":"1.10"},{"tag":"italic","start":"1.1","end":"1.4"},{"tag":"family:Consolas","start":"2.0","end":"2.8"},{"tag":"size:12","start":"2.0","end":"2.8"}],"images":[{"path":"images/2026/12/abcdef1234567890abcdef12.png","index":"1.0","name":"print.png"}]}""";

        var parsed = RichFormattingCodec.Parse(plain, json);
        parsed.Images.Should().HaveCount(1);
        parsed.Images[0].PositionIndex.Should().Be("1.0");
        parsed.Spans.Should().HaveCount(4);

        // Converte para segmentos (simulando construção off-tree do FlowDocument)
        var lines = RichFormattingCodec.BuildLineSegments(parsed);
        lines.Should().HaveCount(2);

        // Linha 1: [Image("print.png"), Run("Olá", bold+italic), Run(" Mundo", bold)]
        lines[0].Should().HaveCount(3);
        lines[0][0].Should().BeOfType<RichImageSegment>()
            .Which.RelativePath.Should().Be("images/2026/12/abcdef1234567890abcdef12.png");

        var run1 = lines[0][1].Should().BeOfType<RichTextRunSegment>().Subject;
        run1.Text.Should().Be("Olá");
        run1.Bold.Should().BeTrue();
        run1.Italic.Should().BeTrue();

        var run2 = lines[0][2].Should().BeOfType<RichTextRunSegment>().Subject;
        run2.Text.Should().Be(" Mundo");
        run2.Bold.Should().BeTrue();
        run2.Italic.Should().BeFalse();

        // Linha 2: [Run("SELECT 1", Consolas, 12)]
        var sqlRun = lines[1][0].Should().BeOfType<RichTextRunSegment>().Subject;
        sqlRun.Text.Should().Be("SELECT 1");
        sqlRun.FontFamily.Should().Be("Consolas");
        sqlRun.FontSize.Should().Be(12);

        // Round-trip: volta dos segmentos para RichDocumentModel e serializa
        var rebuilt = RichFormattingCodec.FromLineSegments(lines, parsed.BaseFontFamily, parsed.BaseFontSize);
        rebuilt.PlainText.Should().Be(plain);
        rebuilt.Images.Should().HaveCount(1);
        rebuilt.Images[0].PositionIndex.Should().Be("1.0");
        rebuilt.Spans.Should().Contain(new RichTextSpan("bold", 1, 1, 1, 10));
        rebuilt.Spans.Should().Contain(new RichTextSpan("italic", 1, 1, 1, 4));
        rebuilt.Spans.Should().Contain(new RichTextSpan("family:Consolas", 2, 0, 2, 8));
        rebuilt.Spans.Should().Contain(new RichTextSpan("size:12", 2, 0, 2, 8));
    }

    [Fact]
    public async Task DevDataCopy_RoundTripMassivoDeTodosOs1337DiariosE234NotasReais()
    {
        var devDbPath = @"D:\Projetos\DailyNotes\C#\dev-data\data\diario.db";
        if (!File.Exists(devDbPath)) return;

        var paths = AppPaths.ForCustomDatabase(devDbPath, isDevMode: true);
        var factory = new SqliteConnectionFactory(paths);
        await using var conn = await factory.OpenConnectionAsync();

        var diaries = (await conn.QueryAsync<(long Id, string Content, string FormattingJson)>(
            "SELECT id, content, formatting_json FROM diaries")).ToList();
        var notes = (await conn.QueryAsync<(long Id, string Content, string FormattingJson)>(
            "SELECT id, content, formatting_json FROM notes")).ToList();

        var sw = Stopwatch.StartNew();

        foreach (var (_, content, json) in diaries.Concat(notes))
        {
            var normalizedInput = (content ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
            var model = RichFormattingCodec.Parse(normalizedInput, json);
            var segments = RichFormattingCodec.BuildLineSegments(model);
            var rebuilt = RichFormattingCodec.FromLineSegments(segments, model.BaseFontFamily, model.BaseFontSize);

            // Se imagens estavam além do fim do texto, BuildLineSegments pode adicionar '\n' finais (comportamento oficial do Tk)
            rebuilt.PlainText.TrimEnd('\n').Should().Be(normalizedInput.TrimEnd('\n'));
            rebuilt.Images.Should().HaveCount(model.Images.Count);
            rebuilt.Images.Select(i => i.RelativePath).Should().Equal(model.Images.Select(i => i.RelativePath));

            var reserialized = RichFormattingCodec.Serialize(rebuilt);
            if (model.Images.Count > 0)
            {
                reserialized.Should().Contain("\"images\"");
            }
        }

        sw.Stop();
        // Processar todas as 1.571 entradas reais (incl. nota de 230 KB) deve ser muito rápido
        sw.ElapsedMilliseconds.Should().BeLessThan(5000);
    }
}
