using System.Text.RegularExpressions;

namespace DailyNotes.Application.RichEditor;

public enum ListKind
{
    None = 0,
    Numbered = 1,
    Bullet = 2
}

public sealed record ListLineInfo(
    ListKind Kind,
    int Level,
    int PrefixLength,
    string BodyText);

/// <summary>
/// Motor de Listas Multiníveis com paridade completa ao Python (<c>utils/multilevel_list.py</c>):
/// - 6 níveis (<c>0..5</c>), 3 espaços por nível;
/// - Numeradas (<c>1. </c>, <c>   1.1. </c>, <c>      1.1.1. </c>) e marcadores cíclicos (<c>•</c>, <c>◦</c>, <c>▪</c>, <c>▫</c>);
/// - Parágrafos intermediários e linhas vazias NÃO reiniciam a numeração;
/// - Apenas separadores explícitos (<c>---</c>, <c>===</c>, <c>___</c> com 3+ chars) reiniciam os contadores.
/// </summary>
public static partial class MultilevelListEngine
{
    public const int MaxListLevel = 5;
    public const int IndentSpacesPerLevel = 3;

    private static readonly string[] BulletSymbols = ["•", "◦", "▪", "▫"];

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<num>(?:[1-9]\d{0,2})(?:\.[1-9]\d{0,2}){0,5})\.(?<sp>[ \t]+)(?<body>.*)$")]
    private static partial Regex NumberedLineRegex();

    [GeneratedRegex(@"^(?<indent>[ \t]*)(?<bullet>[•◦▪▫\-\*])(?<sp>[ \t]+)(?<body>.*)$")]
    private static partial Regex BulletLineRegex();

    [GeneratedRegex(@"^[ \t]*(?:---+|===+|___+)[ \t]*$")]
    private static partial Regex ExplicitSeparatorRegex();

    public static bool IsExplicitSeparator(string line) => ExplicitSeparatorRegex().IsMatch(line ?? string.Empty);

    public static string GetBulletSymbol(int level) => BulletSymbols[Math.Clamp(level, 0, MaxListLevel) % BulletSymbols.Length];

    public static string BuildBulletPrefix(int level)
    {
        var lvl = Math.Clamp(level, 0, MaxListLevel);
        return new string(' ', lvl * IndentSpacesPerLevel) + GetBulletSymbol(lvl) + " ";
    }

    public static ListLineInfo ParseLine(string? line)
    {
        var raw = line ?? string.Empty;

        var numMatch = NumberedLineRegex().Match(raw);
        if (numMatch.Success)
        {
            var numToken = numMatch.Groups["num"].Value;
            var segments = numToken.Split('.');
            var level = Math.Clamp(segments.Length - 1, 0, MaxListLevel);
            var body = numMatch.Groups["body"].Value;
            var prefixLen = raw.Length - body.Length;
            return new ListLineInfo(ListKind.Numbered, level, prefixLen, body);
        }

        var bulMatch = BulletLineRegex().Match(raw);
        if (bulMatch.Success)
        {
            var indent = bulMatch.Groups["indent"].Value.Replace("\t", "   ", StringComparison.Ordinal).Length;
            var bullet = bulMatch.Groups["bullet"].Value;
            // Evita falso positivo em "-" ou "*" só quando precedido de traços múltiplos já tratados
            if (bullet is "-" or "*" && IsExplicitSeparator(raw))
            {
                return new ListLineInfo(ListKind.None, 0, 0, raw);
            }

            var level = Math.Clamp(indent / IndentSpacesPerLevel, 0, MaxListLevel);
            var body = bulMatch.Groups["body"].Value;
            var prefixLen = raw.Length - body.Length;
            return new ListLineInfo(ListKind.Bullet, level, prefixLen, body);
        }

        return new ListLineInfo(ListKind.None, 0, 0, raw);
    }

    /// <summary>
    /// Recalcula todos os prefixos de listas numeradas e marcadores preservando integralmente o corpo das linhas.
    /// Retorna lista paralela com <c>(NewPrefix, OldPrefixLength)</c> apenas onde houve mudança (ou null se inalterada).
    /// </summary>
    public static IReadOnlyList<(string NewPrefix, int OldPrefixLength)?> ComputeRenumberedPrefixes(IReadOnlyList<string> lines)
    {
        var counters = new int[MaxListLevel + 1];
        var changes = new (string NewPrefix, int OldPrefixLength)?[lines.Count];

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i] ?? string.Empty;
            if (IsExplicitSeparator(line))
            {
                Array.Clear(counters);
                continue;
            }

            var info = ParseLine(line);
            if (info.Kind == ListKind.Numbered)
            {
                var lvl = info.Level;
                // Garante que níveis ancestrais tenham pelo menos 1 antes de incrementar o nível atual
                for (var ancestor = 0; ancestor < lvl; ancestor++)
                {
                    if (counters[ancestor] == 0) counters[ancestor] = 1;
                }

                counters[lvl]++;
                for (var deeper = lvl + 1; deeper <= MaxListLevel; deeper++)
                {
                    counters[deeper] = 0;
                }

                var numParts = string.Join('.', counters.Take(lvl + 1));
                var expectedPrefix = new string(' ', lvl * IndentSpacesPerLevel) + numParts + ". ";
                var currentPrefix = line[..info.PrefixLength];
                if (!string.Equals(currentPrefix, expectedPrefix, StringComparison.Ordinal))
                {
                    changes[i] = (expectedPrefix, info.PrefixLength);
                }
            }
            else if (info.Kind == ListKind.Bullet)
            {
                var expectedPrefix = BuildBulletPrefix(info.Level);
                var currentPrefix = line[..info.PrefixLength];
                if (!string.Equals(currentPrefix, expectedPrefix, StringComparison.Ordinal))
                {
                    changes[i] = (expectedPrefix, info.PrefixLength);
                }
            }
        }

        return changes;
    }

    /// <summary>
    /// Calcula o nível máximo permitido ao avançar (<c>Tab</c>) uma linha numerada:
    /// nunca salta mais de 1 nível além do item numerado anterior (evita <c>1.</c> → <c>1.1.1.</c>).
    /// </summary>
    public static int ComputeMaxAllowedNumberedLevel(IReadOnlyList<string> lines, int lineIndex)
    {
        for (var i = lineIndex - 1; i >= 0; i--)
        {
            var line = lines[i] ?? string.Empty;
            if (IsExplicitSeparator(line))
            {
                return 0;
            }

            var info = ParseLine(line);
            if (info.Kind == ListKind.Numbered)
            {
                return Math.Min(MaxListLevel, info.Level + 1);
            }
        }

        return 0;
    }

    /// <summary>
    /// Aplica <see cref="ComputeRenumberedPrefixes"/> em um array de linhas retornando o resultado renumerado.
    /// </summary>
    public static List<string> RenumberLines(IReadOnlyList<string> lines)
    {
        var result = lines.ToList();
        var changes = ComputeRenumberedPrefixes(result);
        for (var i = 0; i < changes.Count; i++)
        {
            if (changes[i] is { } ch)
            {
                result[i] = ch.NewPrefix + result[i][ch.OldPrefixLength..];
            }
        }

        return result;
    }

    /// <summary>
    /// Calcula recuo visual (em pixels WPF) para <c>Margin.Left</c> e <c>TextIndent</c> (hanging indent).
    /// </summary>
    public static (double MarginLeft, double TextIndent) GetVisualMargins(ListLineInfo info)
    {
        if (info.Kind == ListKind.None)
        {
            return (0, 0);
        }

        var hanging = 22.0 + info.Level * 22.0;
        var marginLeft = info.Level * 6.0 + hanging;
        return (marginLeft, -hanging);
    }
}
