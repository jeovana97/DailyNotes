using System.Text;
using DailyNotes.Domain.Enums;

namespace DailyNotes.Domain.Rules;

public enum SearchTermKind
{
    WordOrPrefix = 0,
    ExactPhrase = 1,
    WildcardSequence = 2
}

/// <summary>
/// Condição individual de busca (palavra/prefixo, frase exata ou sequência com curinga '%'),
/// sempre normalizada sem acentos e em minúsculas para comparação consistente com os índices.
/// </summary>
public sealed record SearchTermCondition(
    SearchTermKind Kind,
    string NormalizedValue,
    IReadOnlyList<string> WildcardSegments,
    string RawDisplay)
{
    /// <summary>
    /// Retorna os fragmentos literais com 3 ou mais caracteres aptos a pré-filtragem no FTS5 Trigram.
    /// </summary>
    public IEnumerable<string> GetTrigramFragments()
    {
        if (Kind == SearchTermKind.WildcardSequence)
        {
            foreach (var seg in WildcardSegments)
            {
                if (seg.Length >= 3) yield return seg;
            }
            yield break;
        }

        if (NormalizedValue.Length >= 3)
        {
            yield return NormalizedValue;
        }
    }

    /// <summary>
    /// Indica se o termo tem algum fragmento com 3+ caracteres para usar o índice FTS5 Trigram.
    /// </summary>
    public bool CanUseTrigramIndex => GetTrigramFragments().Any();
}

/// <summary>
/// Grupo de condições combinadas por AND. Múltiplos grupos são combinados entre si por OR (forma normal disjuntiva).
/// </summary>
public sealed record SearchClauseGroup(IReadOnlyList<SearchTermCondition> Terms);

/// <summary>
/// Resultado estruturado e validado do parser de Pesquisa Avançada.
/// </summary>
public sealed record ParsedSearchQuery(
    string RawQuery,
    SearchQueryMode RequestedMode,
    bool IsValid,
    string? ErrorMessage,
    string InterpretedModeLabel,
    IReadOnlyList<SearchClauseGroup> PositiveGroups,
    IReadOnlyList<SearchTermCondition> ExcludedTerms)
{
    public bool IsEmpty => PositiveGroups.Count == 0 && ExcludedTerms.Count == 0;

    /// <summary>
    /// Extrai todos os fragmentos positivos (ignorando operadores e exclusões) para centralizar snippets e destaques.
    /// </summary>
    public IReadOnlyList<string> GetHighlightFragments()
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in PositiveGroups)
        {
            foreach (var term in group.Terms)
            {
                if (term.Kind == SearchTermKind.WildcardSequence)
                {
                    foreach (var seg in term.WildcardSegments)
                    {
                        if (seg.Length > 0 && seen.Add(seg)) list.Add(seg);
                    }
                }
                else if (!string.IsNullOrEmpty(term.NormalizedValue) && seen.Add(term.NormalizedValue))
                {
                    list.Add(term.NormalizedValue);
                }
            }
        }

        return list;
    }

    /// <summary>
    /// Avalia localmente se um texto normalizado satisfaz a expressão (usado em validação fina e termos curtos).
    /// </summary>
    public bool MatchesNormalizedText(string? normalizedPrimary, string? normalizedSecondary = null)
    {
        var primary = normalizedPrimary ?? string.Empty;
        var secondary = normalizedSecondary ?? string.Empty;

        // 1. Exclusões: se qualquer termo excluído estiver presente em qualquer campo, rejeita
        foreach (var excluded in ExcludedTerms)
        {
            if (MatchesSingleCondition(excluded, primary, secondary))
            {
                return false;
            }
        }

        // 2. Se não há termos positivos (ex.: busca só por data/pasta ou só exclusão), aceita
        if (PositiveGroups.Count == 0)
        {
            return true;
        }

        // 3. OR entre grupos, AND dentro de cada grupo
        foreach (var group in PositiveGroups)
        {
            var groupMatches = true;
            foreach (var term in group.Terms)
            {
                if (!MatchesSingleCondition(term, primary, secondary))
                {
                    groupMatches = false;
                    break;
                }
            }

            if (groupMatches) return true;
        }

        return false;
    }

    private static bool MatchesSingleCondition(SearchTermCondition cond, string primary, string secondary)
    {
        return cond.Kind switch
        {
            SearchTermKind.ExactPhrase =>
                ContainsNormalized(primary, cond.NormalizedValue) ||
                ContainsNormalized(secondary, cond.NormalizedValue),

            SearchTermKind.WildcardSequence =>
                MatchesSequence(primary, cond.WildcardSegments) ||
                MatchesSequence(secondary, cond.WildcardSegments) ||
                (!string.IsNullOrEmpty(primary) && !string.IsNullOrEmpty(secondary) &&
                 MatchesSequence(primary + " " + secondary, cond.WildcardSegments)),

            // Palavra / prefixo: para fragmentos muito curtos (1-2 chars), exige fronteira de início de palavra
            // para evitar correspondências excessivamente abrangentes; para 3+ chars, aceita substring/prefixo FTS5
            _ => cond.NormalizedValue.Length <= 2
                ? MatchesWordPrefix(primary, cond.NormalizedValue) || MatchesWordPrefix(secondary, cond.NormalizedValue)
                : ContainsNormalized(primary, cond.NormalizedValue) || ContainsNormalized(secondary, cond.NormalizedValue)
        };
    }

    private static bool ContainsNormalized(string haystack, string needle) =>
        !string.IsNullOrEmpty(haystack) &&
        !string.IsNullOrEmpty(needle) &&
        haystack.Contains(needle, StringComparison.Ordinal);

    private static bool MatchesWordPrefix(string haystack, string prefix)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(prefix)) return false;

        var startIdx = 0;
        while (startIdx <= haystack.Length - prefix.Length)
        {
            var found = haystack.IndexOf(prefix, startIdx, StringComparison.Ordinal);
            if (found < 0) return false;

            if (found == 0 || !char.IsLetterOrDigit(haystack[found - 1]))
            {
                return true;
            }

            startIdx = found + 1;
        }

        return false;
    }

    private static bool MatchesSequence(string haystack, IReadOnlyList<string> segments)
    {
        if (segments.Count == 0) return false;
        if (string.IsNullOrEmpty(haystack)) return false;

        var pos = 0;
        foreach (var seg in segments)
        {
            var idx = haystack.IndexOf(seg, pos, StringComparison.Ordinal);
            if (idx < 0) return false;
            pos = idx + seg.Length;
        }

        return true;
    }
}

/// <summary>
/// Interpretador seguro e determinístico de expressões de Pesquisa Avançada.
/// Suporta AND implícito/explícito, OR, sequência com curinga '%', frase exata entre aspas e exclusão com '-'.
/// </summary>
public static class SearchQueryParser
{
    private enum RawTokenKind
    {
        Word,
        QuotedPhrase,
        OrOperator,
        AndOperator
    }

    private sealed record RawToken(RawTokenKind Kind, string RawText, bool IsNegated);

    public static ParsedSearchQuery Parse(string? rawQuery, SearchQueryMode mode = SearchQueryMode.Auto)
    {
        var raw = (rawQuery ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(raw))
        {
            var emptyLabel = mode == SearchQueryMode.Auto
                ? "Automático (sem filtro de texto)"
                : $"Manual: {GetModeShortName(mode)}";
            return new ParsedSearchQuery(raw, mode, true, null, emptyLabel, [], []);
        }

        return mode switch
        {
            SearchQueryMode.ExactPhrase => ParseExactPhraseMode(raw),
            SearchQueryMode.Wildcard => ParseWildcardMode(raw),
            SearchQueryMode.AnyTerm => ParseManualOrMode(raw),
            SearchQueryMode.AllTerms => ParseManualAndMode(raw),
            _ => ParseAutoMode(raw)
        };
    }

    private static ParsedSearchQuery ParseExactPhraseMode(string raw)
    {
        var inner = raw;
        if (inner.Length >= 2 && inner.StartsWith('"') && inner.EndsWith('"'))
        {
            inner = inner[1..^1].Trim();
        }

        var norm = TextNormalizer.NormalizeText(inner);
        if (string.IsNullOrEmpty(norm))
        {
            return Invalid(raw, SearchQueryMode.ExactPhrase, "Informe uma frase válida para pesquisar.");
        }

        var cond = new SearchTermCondition(SearchTermKind.ExactPhrase, norm, [], inner);
        return new ParsedSearchQuery(
            raw,
            SearchQueryMode.ExactPhrase,
            true,
            null,
            "Frase exata (manual)",
            [new SearchClauseGroup([cond])],
            []);
    }

    private static ParsedSearchQuery ParseWildcardMode(string raw)
    {
        // No modo Sequência (%) manual, espaços sem '%' são convertidos em '%' para conveniência do usuário
        var normalizedInput = raw.Contains('%')
            ? raw
            : string.Join('%', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        var cond = BuildWildcardCondition(normalizedInput, out var error);
        if (cond is null)
        {
            return Invalid(raw, SearchQueryMode.Wildcard, error!);
        }

        return new ParsedSearchQuery(
            raw,
            SearchQueryMode.Wildcard,
            true,
            null,
            "Sequência com curinga % (manual)",
            [new SearchClauseGroup([cond])],
            []);
    }

    private static ParsedSearchQuery ParseManualOrMode(string raw)
    {
        if (!Tokenize(raw, allowLogicalKeywords: true, out var tokens, out var tokError))
        {
            return Invalid(raw, SearchQueryMode.AnyTerm, tokError!);
        }

        var groups = new List<SearchClauseGroup>();
        var excluded = new List<SearchTermCondition>();

        foreach (var tok in tokens)
        {
            if (tok.Kind is RawTokenKind.OrOperator or RawTokenKind.AndOperator) continue;

            var cond = BuildConditionFromToken(tok, out var condErr);
            if (cond is null) return Invalid(raw, SearchQueryMode.AnyTerm, condErr!);

            if (tok.IsNegated)
            {
                excluded.Add(cond);
            }
            else
            {
                groups.Add(new SearchClauseGroup([cond]));
            }
        }

        if (groups.Count == 0 && excluded.Count == 0)
        {
            return Invalid(raw, SearchQueryMode.AnyTerm, "Informe ao menos um termo válido para pesquisar.");
        }

        var contradiction = FindContradiction(groups, excluded);
        if (contradiction is not null)
        {
            return Invalid(raw, SearchQueryMode.AnyTerm, contradiction);
        }

        return new ParsedSearchQuery(
            raw,
            SearchQueryMode.AnyTerm,
            true,
            null,
            excluded.Count > 0 ? "Qualquer termo OR + Exclusão (manual)" : "Qualquer termo OR (manual)",
            groups,
            excluded);
    }

    private static ParsedSearchQuery ParseManualAndMode(string raw)
    {
        if (!Tokenize(raw, allowLogicalKeywords: true, out var tokens, out var tokError))
        {
            return Invalid(raw, SearchQueryMode.AllTerms, tokError!);
        }

        var positive = new List<SearchTermCondition>();
        var excluded = new List<SearchTermCondition>();

        foreach (var tok in tokens)
        {
            if (tok.Kind is RawTokenKind.OrOperator or RawTokenKind.AndOperator) continue;

            var cond = BuildConditionFromToken(tok, out var condErr);
            if (cond is null) return Invalid(raw, SearchQueryMode.AllTerms, condErr!);

            if (tok.IsNegated) excluded.Add(cond);
            else positive.Add(cond);
        }

        if (positive.Count == 0 && excluded.Count == 0)
        {
            return Invalid(raw, SearchQueryMode.AllTerms, "Informe ao menos um termo válido para pesquisar.");
        }

        var groups = positive.Count > 0 ? new List<SearchClauseGroup> { new(positive) } : [];
        var contradiction = FindContradiction(groups, excluded);
        if (contradiction is not null)
        {
            return Invalid(raw, SearchQueryMode.AllTerms, contradiction);
        }

        return new ParsedSearchQuery(
            raw,
            SearchQueryMode.AllTerms,
            true,
            null,
            excluded.Count > 0 ? "Todos os termos AND + Exclusão (manual)" : "Todos os termos AND (manual)",
            groups,
            excluded);
    }

    private static ParsedSearchQuery ParseAutoMode(string raw)
    {
        if (!Tokenize(raw, allowLogicalKeywords: true, out var tokens, out var tokError))
        {
            return Invalid(raw, SearchQueryMode.Auto, tokError!);
        }

        // Permite também 'TermoA % TermoB' (com espaços ao redor de '%') unindo em uma sequência curinga
        tokens = MergeSpacedWildcardTokens(tokens);

        if (tokens.Count == 0)
        {
            return new ParsedSearchQuery(raw, SearchQueryMode.Auto, true, null, "Automático (sem filtro de texto)", [], []);
        }

        // Valida operadores posicionais OR / AND
        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            if (tok.Kind is RawTokenKind.OrOperator or RawTokenKind.AndOperator)
            {
                var opName = tok.Kind == RawTokenKind.OrOperator ? "OR" : "AND";
                if (tok.IsNegated)
                {
                    return Invalid(raw, SearchQueryMode.Auto, $"Operadores incompatíveis: não combine '-' diretamente com '{opName}'.");
                }

                if (i == 0 || i == tokens.Count - 1)
                {
                    return Invalid(raw, SearchQueryMode.Auto, $"O operador {opName} precisa estar entre dois termos (ex.: Devolução {opName} Compra).");
                }

                var prev = tokens[i - 1];
                var next = tokens[i + 1];
                if (prev.Kind is RawTokenKind.OrOperator or RawTokenKind.AndOperator ||
                    next.Kind is RawTokenKind.OrOperator or RawTokenKind.AndOperator)
                {
                    return Invalid(raw, SearchQueryMode.Auto, $"Operadores incompatíveis ou repetidos próximos a '{opName}'.");
                }

                if (tok.Kind == RawTokenKind.OrOperator && next.IsNegated)
                {
                    return Invalid(raw, SearchQueryMode.Auto, "Operadores incompatíveis: não utilize 'OR' seguido diretamente de exclusão '-'.");
                }
            }
        }

        var groups = new List<SearchClauseGroup>();
        var currentGroupTerms = new List<SearchTermCondition>();
        var excluded = new List<SearchTermCondition>();
        var usedOr = false;

        foreach (var tok in tokens)
        {
            if (tok.Kind == RawTokenKind.AndOperator)
            {
                continue;
            }

            if (tok.Kind == RawTokenKind.OrOperator)
            {
                if (currentGroupTerms.Count == 0)
                {
                    return Invalid(raw, SearchQueryMode.Auto, "O operador OR precisa ter pelo menos um termo positivo antes dele.");
                }

                groups.Add(new SearchClauseGroup(currentGroupTerms.ToList()));
                currentGroupTerms.Clear();
                usedOr = true;
                continue;
            }

            var cond = BuildConditionFromToken(tok, out var condErr);
            if (cond is null)
            {
                return Invalid(raw, SearchQueryMode.Auto, condErr!);
            }

            if (tok.IsNegated)
            {
                excluded.Add(cond);
            }
            else
            {
                currentGroupTerms.Add(cond);
            }
        }

        if (currentGroupTerms.Count > 0)
        {
            groups.Add(new SearchClauseGroup(currentGroupTerms));
        }
        else if (usedOr)
        {
            return Invalid(raw, SearchQueryMode.Auto, "O operador OR precisa ter pelo menos um termo positivo após ele.");
        }

        if (groups.Count == 0 && excluded.Count == 0)
        {
            return Invalid(raw, SearchQueryMode.Auto, "Informe ao menos um termo válido para pesquisar.");
        }

        var contradiction = FindContradiction(groups, excluded);
        if (contradiction is not null)
        {
            return Invalid(raw, SearchQueryMode.Auto, contradiction);
        }

        var modeLabel = DescribeAutoMode(groups, excluded);
        return new ParsedSearchQuery(raw, SearchQueryMode.Auto, true, null, modeLabel, groups, excluded);
    }

    private static bool Tokenize(
        string raw,
        bool allowLogicalKeywords,
        out List<RawToken> tokens,
        out string? error)
    {
        tokens = [];
        error = null;

        var i = 0;
        var len = raw.Length;

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(raw[i])) i++;
            if (i >= len) break;

            var isNegated = false;
            if (raw[i] == '-')
            {
                if (i + 1 >= len || char.IsWhiteSpace(raw[i + 1]))
                {
                    error = "Informe o termo a excluir logo após o sinal '-' (ex.: Devolução -Cancelada).";
                    return false;
                }

                if (raw[i + 1] == '-')
                {
                    error = "Operador de exclusão duplicado '--'. Utilize apenas um sinal '-' antes do termo.";
                    return false;
                }

                isNegated = true;
                i++;
            }

            if (raw[i] == '"')
            {
                i++; // pula aspa de abertura
                var sb = new StringBuilder();
                var closed = false;
                while (i < len)
                {
                    if (raw[i] == '"')
                    {
                        closed = true;
                        i++;
                        break;
                    }
                    sb.Append(raw[i]);
                    i++;
                }

                if (!closed)
                {
                    error = "Aspas não fechadas na expressão. Feche as aspas (\") para buscar por frase exata.";
                    return false;
                }

                var phrase = sb.ToString().Trim();
                if (string.IsNullOrEmpty(phrase))
                {
                    error = "A frase entre aspas está vazia. Informe o texto desejado dentro das aspas.";
                    return false;
                }

                tokens.Add(new RawToken(RawTokenKind.QuotedPhrase, phrase, isNegated));
                continue;
            }

            var start = i;
            while (i < len && !char.IsWhiteSpace(raw[i]) && raw[i] != '"')
            {
                i++;
            }

            var word = raw[start..i];
            if (allowLogicalKeywords && string.Equals(word, "OR", StringComparison.Ordinal))
            {
                tokens.Add(new RawToken(RawTokenKind.OrOperator, word, isNegated));
            }
            else if (allowLogicalKeywords && string.Equals(word, "AND", StringComparison.Ordinal))
            {
                tokens.Add(new RawToken(RawTokenKind.AndOperator, word, isNegated));
            }
            else
            {
                tokens.Add(new RawToken(RawTokenKind.Word, word, isNegated));
            }
        }

        return true;
    }

    private static List<RawToken> MergeSpacedWildcardTokens(List<RawToken> tokens)
    {
        if (tokens.Count < 3) return tokens;

        var merged = new List<RawToken>(tokens.Count);
        var i = 0;
        while (i < tokens.Count)
        {
            if (i + 2 < tokens.Count &&
                tokens[i].Kind == RawTokenKind.Word &&
                tokens[i + 1].Kind == RawTokenKind.Word &&
                !tokens[i + 1].IsNegated &&
                tokens[i + 1].RawText.All(c => c == '%') &&
                tokens[i + 2].Kind == RawTokenKind.Word &&
                !tokens[i + 2].IsNegated)
            {
                var sb = new StringBuilder(tokens[i].RawText);
                var isNegated = tokens[i].IsNegated;
                i++;
                while (i + 1 < tokens.Count &&
                       tokens[i].Kind == RawTokenKind.Word &&
                       !tokens[i].IsNegated &&
                       tokens[i].RawText.All(c => c == '%') &&
                       tokens[i + 1].Kind == RawTokenKind.Word &&
                       !tokens[i + 1].IsNegated)
                {
                    sb.Append('%').Append(tokens[i + 1].RawText);
                    i += 2;
                }
                merged.Add(new RawToken(RawTokenKind.Word, sb.ToString(), isNegated));
                continue;
            }

            merged.Add(tokens[i]);
            i++;
        }

        return merged;
    }

    private static SearchTermCondition? BuildConditionFromToken(RawToken tok, out string? error)
    {
        error = null;

        if (tok.Kind == RawTokenKind.QuotedPhrase)
        {
            var normPhrase = TextNormalizer.NormalizeText(tok.RawText);
            if (string.IsNullOrEmpty(normPhrase))
            {
                error = "A frase entre aspas não contém caracteres pesquisáveis.";
                return null;
            }

            return new SearchTermCondition(SearchTermKind.ExactPhrase, normPhrase, [], tok.RawText);
        }

        if (tok.RawText.Contains('%'))
        {
            return BuildWildcardCondition(tok.RawText, out error);
        }

        var normWord = TextNormalizer.NormalizeText(tok.RawText);
        if (string.IsNullOrEmpty(normWord))
        {
            error = $"Termo inválido: '{tok.RawText}'.";
            return null;
        }

        return new SearchTermCondition(SearchTermKind.WordOrPrefix, normWord, [], tok.RawText);
    }

    private static SearchTermCondition? BuildWildcardCondition(string rawPattern, out string? error)
    {
        error = null;
        var rawParts = rawPattern.Split('%', StringSplitOptions.RemoveEmptyEntries);
        var normSegments = rawParts
            .Select(p => TextNormalizer.NormalizeText(p))
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();

        if (normSegments.Count == 0)
        {
            error = "Informe ao menos parte de um termo junto com o curinga '%' (ex.: Devolu%Compr).";
            return null;
        }

        // Se só sobrou 1 segmento (ex.: "%Devol%" ou "Devol%"), ainda é válido como prefixo/substring
        if (normSegments.Count == 1)
        {
            return new SearchTermCondition(SearchTermKind.WildcardSequence, normSegments[0], normSegments, rawPattern);
        }

        return new SearchTermCondition(
            SearchTermKind.WildcardSequence,
            string.Join('%', normSegments),
            normSegments,
            rawPattern);
    }

    private static string? FindContradiction(
        IReadOnlyList<SearchClauseGroup> groups,
        IReadOnlyList<SearchTermCondition> excluded)
    {
        if (groups.Count != 1 || excluded.Count == 0) return null;

        var excludedSet = excluded
            .Where(e => e.Kind != SearchTermKind.WildcardSequence)
            .Select(e => e.NormalizedValue)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var term in groups[0].Terms)
        {
            if (term.Kind != SearchTermKind.WildcardSequence && excludedSet.Contains(term.NormalizedValue))
            {
                return $"Termo incompatível: '{term.RawDisplay}' foi incluído e excluído ao mesmo tempo.";
            }
        }

        return null;
    }

    private static string DescribeAutoMode(
        IReadOnlyList<SearchClauseGroup> groups,
        IReadOnlyList<SearchTermCondition> excluded)
    {
        var allPositiveTerms = groups.SelectMany(g => g.Terms).ToList();
        var hasOr = groups.Count > 1;
        var hasWildcard = allPositiveTerms.Any(t => t.Kind == SearchTermKind.WildcardSequence) ||
                          excluded.Any(t => t.Kind == SearchTermKind.WildcardSequence);
        var hasPhrase = allPositiveTerms.Any(t => t.Kind == SearchTermKind.ExactPhrase) ||
                        excluded.Any(t => t.Kind == SearchTermKind.ExactPhrase);
        var hasExclusion = excluded.Count > 0;
        var hasMultiAnd = groups.Any(g => g.Terms.Count > 1);

        var features = new List<string>();
        if (hasPhrase) features.Add("Frase exata");
        if (hasWildcard) features.Add("Sequência (%)");
        if (hasOr) features.Add("Qualquer termo (OR)");
        else if (hasMultiAnd) features.Add($"Todos os termos (AND • {groups[0].Terms.Count})");
        if (hasExclusion) features.Add("Exclusão (-)");

        if (features.Count == 0)
        {
            return "Termo / Prefixo";
        }

        return string.Join(" + ", features);
    }

    private static string GetModeShortName(SearchQueryMode mode) => mode switch
    {
        SearchQueryMode.AllTerms => "Todos os termos (AND)",
        SearchQueryMode.AnyTerm => "Qualquer termo (OR)",
        SearchQueryMode.Wildcard => "Sequência (%)",
        SearchQueryMode.ExactPhrase => "Frase exata",
        _ => "Automático"
    };

    private static ParsedSearchQuery Invalid(string raw, SearchQueryMode mode, string errorMessage) =>
        new(raw, mode, false, errorMessage, "Expressão inválida", [], []);
}
