using System.Globalization;
using System.Text;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.RichEditor;

public sealed record InNoteMatch(int StartOffset, int Length);

/// <summary>
/// Motor de pesquisa interna (<c>Ctrl+F</c>) insensível a maiúsculas e acentos com mapeamento exato
/// de índices sobre o texto original (incluindo caracteres compostos e <c>Ø/ø</c>) e cache por versão.
/// </summary>
public sealed class InNoteSearchEngine
{
    private string _cachedSource = string.Empty;
    private string _cachedNormalized = string.Empty;
    private int[] _normToOrigIndex = [];

    public IReadOnlyList<InNoteMatch> FindLiteralMatches(string? sourceText, string? query)
    {
        var source = sourceText ?? string.Empty;
        var normQuery = TextNormalizer.NormalizeText(query);
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(normQuery))
        {
            return [];
        }

        EnsureIndexBuilt(source);

        var matches = new List<InNoteMatch>();
        var searchFrom = 0;

        while (searchFrom <= _cachedNormalized.Length - normQuery.Length)
        {
            var found = _cachedNormalized.IndexOf(normQuery, searchFrom, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            var origStart = _normToOrigIndex[found];
            var lastNormIdx = found + normQuery.Length - 1;
            var origEndExclusive = (lastNormIdx + 1 < _normToOrigIndex.Length)
                ? _normToOrigIndex[lastNormIdx + 1]
                : source.Length;

            // Garante comprimento mínimo >= 1 mesmo se o último char tinha diacrítico combinante
            var len = Math.Max(1, origEndExclusive - origStart);
            matches.Add(new InNoteMatch(origStart, len));

            searchFrom = found + normQuery.Length;
        }

        return matches;
    }

    private void EnsureIndexBuilt(string source)
    {
        if (ReferenceEquals(source, _cachedSource) || string.Equals(source, _cachedSource, StringComparison.Ordinal))
        {
            return;
        }

        var sb = new StringBuilder(source.Length);
        var map = new List<int>(source.Length);

        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            if (ch <= 0x7F)
            {
                sb.Append(char.ToLowerInvariant(ch));
                map.Add(i);
                continue;
            }

            // Preserva pares substitutos UTF-16 (emojis e símbolos fora do BMP) sem fragmentar code points
            if (char.IsHighSurrogate(ch) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
            {
                sb.Append(ch);
                map.Add(i);
                sb.Append(source[i + 1]);
                map.Add(i + 1);
                i++;
                continue;
            }

            if (char.IsSurrogate(ch))
            {
                sb.Append(ch);
                map.Add(i);
                continue;
            }

            // Trata explicitamente acentos e Ø/ø via TextNormalizer.RemoveAccents
            var cleaned = TextNormalizer.RemoveAccents(ch.ToString()).ToLowerInvariant();
            if (cleaned.Length == 0)
            {
                // Marca combinante isolada (Mn) — não emite char no normalizado
                continue;
            }

            foreach (var mappedCh in cleaned)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(mappedCh) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(mappedCh);
                    map.Add(i);
                }
            }
        }

        _cachedSource = source;
        _cachedNormalized = sb.ToString();
        _normToOrigIndex = map.ToArray();
    }
}
