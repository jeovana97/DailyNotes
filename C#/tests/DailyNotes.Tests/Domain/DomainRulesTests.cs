using DailyNotes.Domain.Entities;
using DailyNotes.Domain.Rules;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.Domain;

public sealed class DomainRulesTests
{
    [Theory]
    [InlineData("Sessão de Anotações", "sessao de anotacoes")]
    [InlineData("  ÁÉÍÓÚ ÇÃÕ Ñ  ", "aeiou cao n")]
    [InlineData("Øresund / øl", "oresund / ol")] // Paridade exata com _LATIN_ACCENT_MAP do Python
    [InlineData("ASCII puro 123", "ascii puro 123")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void TextNormalizer_DeveReproduzirNormalizacaoExataDoPython(string? input, string expected)
    {
        TextNormalizer.NormalizeText(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("52998224725", true)]
    [InlineData("529.982.247-25", true)]
    [InlineData("111.111.111-11", false)]
    [InlineData("123.456.789-00", false)]
    [InlineData("5299822472", false)]
    [InlineData("abc.982.247-25", false)]
    [InlineData("", false)]
    public void CpfValidator_DeveValidarCorretamente(string cpf, bool expectedValid)
    {
        var (isValid, _) = CpfValidator.Validate(cpf);
        isValid.Should().Be(expectedValid);
    }

    [Fact]
    public void CpfValidator_DeveFormatarEMascarar()
    {
        CpfValidator.Format("52998224725").Should().Be("529.982.247-25");
        CpfValidator.MaskDisplay("25").Should().Be("•••.•••.•••-25");
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("user.name_01", true)]
    [InlineData("ab", false)]
    [InlineData("user space", false)]
    [InlineData("usuário", false)]
    public void UserValidator_DeveValidarUsername(string username, bool expectedValid)
    {
        UserValidator.ValidateUsername(username).IsValid.Should().Be(expectedValid);
    }

    [Fact]
    public void DateFormatterBr_DeveFormatarDataPorExtensoEPadraoBr()
    {
        DateFormatterBr.FormatDateBr("2026-10-27").Should().Be("27/10/2026");
        DateFormatterBr.FormatDateLongBr("2026-10-27").Should().Be("Terça-feira, 27 de Outubro de 2026");
        DateFormatterBr.FormatTimestampBr("2026-12-18 14:35:00").Should().Be("18/12/2026 14:35");
    }

    [Fact]
    public void WcagContrastCalculator_DeveCalcularModoClaroEscuroEContraste()
    {
        WcagContrastCalculator.ResolveAppearanceMode("#F8FAFC").Should().Be("light");
        WcagContrastCalculator.ResolveAppearanceMode("#0B1120").Should().Be("dark");
        WcagContrastCalculator.ContrastTextColor("#0B1120").Should().Be("#FFFFFF");
        WcagContrastCalculator.ContrastTextColor("#FFFFFF").Should().Be("#0F172A");
        WcagContrastCalculator.ContrastRatio("#FFFFFF", "#000000").Should().BeApproximately(21.0, 0.05);
    }

    [Fact]
    public void ThemePresets_DeveConterTodosOs11TemasOficiaisEAliasesLegados()
    {
        ThemePresets.All.Should().HaveCount(11);
        ThemePresets.NormalizeThemeKey("light").Should().Be("claro");
        ThemePresets.NormalizeThemeKey("dark").Should().Be("escuro");
        ThemePresets.NormalizeThemeKey("lilás").Should().Be("lilas");
        ThemePresets.NormalizeThemeKey("desconhecido").Should().Be("claro");
    }

    [Fact]
    public void SemVerComparer_DeveCompararVersoesCorretamente()
    {
        SemVerComparer.IsVersionNewer("v2.0.0", "1.12.0").Should().BeTrue();
        SemVerComparer.IsVersionNewer("2.0.1", "2.0.0").Should().BeTrue();
        SemVerComparer.IsVersionNewer("2.0.0", "2.0.0").Should().BeFalse();
        SemVerComparer.IsVersionNewer("1.12.0", "2.0.0").Should().BeFalse();
    }
}
