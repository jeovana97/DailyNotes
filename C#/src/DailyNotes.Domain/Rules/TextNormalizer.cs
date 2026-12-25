using System.Globalization;
using System.Text;

namespace DailyNotes.Domain.Rules;

/// <summary>
/// Normalização textual com paridade exata ao módulo Python <c>utils/text_utils.py</c>,
/// garantindo 100% de compatibilidade com as colunas <c>*_normalized</c> e os índices FTS5 trigram.
/// </summary>
public static class TextNormalizer
{
    private const string LatinAccentSources =
        "ÁÀÂÃÄÅáàâãäåÉÈÊËéèêëÍÌÎÏíìîïÓÒÔÕÖØóòôõöøÚÙÛÜúùûüÇçÑñÝŸýÿ";

    private const string LatinAccentTargets =
        "AAAAAAaaaaaaEEEEeeeeIIIIiiiiOOOOOOooooooUUUUuuuuCcNnYYyy";

    private static readonly Dictionary<char, char> LatinAccentMap = BuildLatinMap();

    private static Dictionary<char, char> BuildLatinMap()
    {
        var map = new Dictionary<char, char>(LatinAccentSources.Length);
        for (var i = 0; i < LatinAccentSources.Length; i++)
        {
            map[LatinAccentSources[i]] = LatinAccentTargets[i];
        }

        return map;
    }

    public static string RemoveAccents(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // Fast-path ASCII
        var allAscii = true;
        foreach (var ch in text)
        {
            if (ch > 0x7F)
            {
                allAscii = false;
                break;
            }
        }

        if (allAscii)
        {
            return text;
        }

        // Passo 1: tradução direta da tabela latina (inclui Ø/ø -> O/o, que FormD puro não decompõe)
        var sb = new StringBuilder(text.Length);
        var hasRemainingNonAscii = false;
        foreach (var ch in text)
        {
            if (ch <= 0x7F)
            {
                sb.Append(ch);
            }
            else if (LatinAccentMap.TryGetValue(ch, out var mapped))
            {
                sb.Append(mapped);
            }
            else
            {
                sb.Append(ch);
                hasRemainingNonAscii = true;
            }
        }

        var translated = sb.ToString();
        if (!hasRemainingNonAscii)
        {
            return translated;
        }

        // Passo 2: decomposição Unicode NFD removendo marcas diacríticas (categoria Mn),
        // tolerando eventuais surrogates UTF-16 órfãos em textos legados/importados
        string normalized;
        try
        {
            normalized = translated.Normalize(NormalizationForm.FormD);
        }
        catch (ArgumentException)
        {
            normalized = NormalizeTolerantFormD(translated);
        }

        var finalSb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                finalSb.Append(ch);
            }
        }

        return finalSb.ToString();
    }

    private static string NormalizeTolerantFormD(string input)
    {
        var sb = new StringBuilder(input.Length);
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (char.IsHighSurrogate(ch) && i + 1 < input.Length && char.IsLowSurrogate(input[i + 1]))
            {
                sb.Append(ch);
                sb.Append(input[i + 1]);
                i++;
            }
            else if (char.IsSurrogate(ch))
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append(ch.ToString().Normalize(NormalizationForm.FormD));
            }
        }
        return sb.ToString();
    }

    public static string NormalizeText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return RemoveAccents(text).ToLowerInvariant().Trim();
    }
}
