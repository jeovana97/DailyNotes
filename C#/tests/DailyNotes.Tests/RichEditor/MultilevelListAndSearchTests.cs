using System.Diagnostics;
using DailyNotes.Application.RichEditor;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

public sealed class MultilevelListAndSearchTests
{
    [Fact]
    public void MultilevelListEngine_DeveRenumerarPreservandoParagrafosEReiniciarApenasEmSeparador()
    {
        var lines = new List<string>
        {
            "1. Primeiro item",
            "   1.1. Subitem A",
            "   1.9. Subitem B fora de ordem",
            "Observação comum no meio da lista",
            "",
            "9. Segundo item (deve virar 2.)",
            "---",
            "5. Nova lista após separador (deve virar 1.)"
        };

        var renumbered = MultilevelListEngine.RenumberLines(lines);

        renumbered[0].Should().Be("1. Primeiro item");
        renumbered[1].Should().Be("   1.1. Subitem A");
        renumbered[2].Should().Be("   1.2. Subitem B fora de ordem");
        renumbered[3].Should().Be("Observação comum no meio da lista");
        renumbered[4].Should().Be("");
        renumbered[5].Should().Be("2. Segundo item (deve virar 2.)");
        renumbered[6].Should().Be("---");
        renumbered[7].Should().Be("1. Nova lista após separador (deve virar 1.)");
    }

    [Fact]
    public void MultilevelListEngine_DeveLimitarAvancoParaEvitarSaltoDeNivel()
    {
        var lines = new List<string>
        {
            "1. Item raiz",
            "   1.1. Subitem"
        };

        MultilevelListEngine.ComputeMaxAllowedNumberedLevel(lines, 0).Should().Be(0);
        MultilevelListEngine.ComputeMaxAllowedNumberedLevel(lines, 1).Should().Be(1);
    }

    [Fact]
    public void MultilevelListEngine_DevePadronizarMarcadoresCiclicosPorNivel()
    {
        var lines = new List<string>
        {
            "- Nível 0",
            "   - Nível 1",
            "      - Nível 2",
            "         - Nível 3"
        };

        var renumbered = MultilevelListEngine.RenumberLines(lines);
        renumbered[0].Should().Be("• Nível 0");
        renumbered[1].Should().Be("   ◦ Nível 1");
        renumbered[2].Should().Be("      ▪ Nível 2");
        renumbered[3].Should().Be("         ▫ Nível 3");
    }

    [Fact]
    public void InNoteSearchEngine_DeveEncontrarIgnorandoAcentosEMaiusculasEComAltaPerformanceEm230KB()
    {
        var engine = new InNoteSearchEngine();
        const string sample = "Primeira Sessão de Anotações em Øresund. Nova SESSÃO amanhã.";

        var hits = engine.FindLiteralMatches(sample, "sessao");
        hits.Should().HaveCount(2);
        sample.Substring(hits[0].StartOffset, hits[0].Length).Should().Be("Sessão");
        sample.Substring(hits[1].StartOffset, hits[1].Length).Should().Be("SESSÃO");

        var oHits = engine.FindLiteralMatches(sample, "oresund");
        oHits.Should().HaveCount(1);
        sample.Substring(oHits[0].StartOffset, oHits[0].Length).Should().Be("Øresund");

        // Benchmark em nota de 230.000 caracteres
        var huge = string.Concat(Enumerable.Repeat("Linha de anotação técnica com Oracle SQL e configuração.\n", 4200));
        var sw = Stopwatch.StartNew();
        var hugeHits = engine.FindLiteralMatches(huge, "configuracao");
        sw.Stop();

        hugeHits.Should().HaveCount(4200);
        sw.ElapsedMilliseconds.Should().BeLessThan(200);
    }

    [Fact]
    public void EditorHistoryStack_DeveSuportarUndoRedoERamificacao()
    {
        var stack = new EditorHistoryStack(maxStates: 50);
        stack.Reset(new EditorSnapshot("A", "", 1));
        stack.CanUndo.Should().BeFalse();
        stack.CanRedo.Should().BeFalse();

        stack.Record(new EditorSnapshot("AB", "", 2)).Should().BeTrue();
        stack.Record(new EditorSnapshot("AB", "", 2)).Should().BeFalse(); // duplicado ignorado
        stack.Record(new EditorSnapshot("ABC", "", 3)).Should().BeTrue();

        stack.Undo()!.PlainText.Should().Be("AB");
        stack.Undo()!.PlainText.Should().Be("A");
        stack.CanUndo.Should().BeFalse();
        stack.Redo()!.PlainText.Should().Be("AB");

        // Nova edição descarta ramo 'ABC'
        stack.Record(new EditorSnapshot("ABX", "", 3));
        stack.CanRedo.Should().BeFalse();
        stack.Undo()!.PlainText.Should().Be("AB");
    }
}
