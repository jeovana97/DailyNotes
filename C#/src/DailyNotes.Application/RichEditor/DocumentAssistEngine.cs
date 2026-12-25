using System.Text.RegularExpressions;
using DailyNotes.Domain.Rules;

namespace DailyNotes.Application.RichEditor;

public enum AssistSuggestionKind
{
    Spelling = 0,
    Word = 1,
    Phrase = 2
}

public sealed record AssistSuggestion(
    string DisplayText,
    string ReplacementText,
    AssistSuggestionKind Kind,
    int ReplaceStartOffset,
    int ReplaceLength);

/// <summary>
/// Motor de sugestões interativas para <c>Ctrl+Space</c> (paridade com <c>utils/editor_shortcuts.py</c>):
/// agrega até 10 opções vindas do corretor ortográfico Windows, dicionário personalizado,
/// palavras da própria nota e completamento de frases anteriores, preservando capitalização.
/// </summary>
public static partial class DocumentAssistEngine
{
    public const int MaxSuggestions = 10;

    [GeneratedRegex(@"[\p{L}\p{N}_\-']{2,}")]
    private static partial Regex WordTokenRegex();

    public static (int StartOffset, int Length, string Word) ExtractWordAtCaret(string text, int caretOffset)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0, string.Empty);

        var pos = Math.Clamp(caretOffset, 0, text.Length);
        var start = pos;
        while (start > 0 && IsWordChar(text[start - 1])) start--;

        var end = pos;
        while (end < text.Length && IsWordChar(text[end])) end++;

        if (end > start)
        {
            return (start, end - start, text[start..end]);
        }

        // Se o cursor está logo após espaço/pontuação curta (1..4 chars) na mesma linha, verifica palavra anterior
        var scan = pos;
        var skipped = 0;
        while (scan > 0 && skipped < 4 && !IsWordChar(text[scan - 1]) && text[scan - 1] != '\n')
        {
            scan--;
            skipped++;
        }

        if (scan > 0 && IsWordChar(text[scan - 1]))
        {
            var prevEnd = scan;
            var prevStart = scan;
            while (prevStart > 0 && IsWordChar(text[prevStart - 1])) prevStart--;
            return (prevStart, prevEnd - prevStart, text[prevStart..prevEnd]);
        }

        return (pos, 0, string.Empty);
    }

    public static List<AssistSuggestion> BuildSuggestions(
        string fullText,
        int caretOffset,
        IReadOnlyList<string> spellingSuggestions,
        IEnumerable<string> customDictionaryWords)
    {
        var text = fullText ?? string.Empty;
        var pos = Math.Clamp(caretOffset, 0, text.Length);
        var (wordStart, wordLen, currentWord) = ExtractWordAtCaret(text, pos);

        var results = new List<AssistSuggestion>(MaxSuggestions);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Correções ortográficas do Windows (prioridade máxima)
        if (wordLen > 0)
        {
            foreach (var sug in spellingSuggestions)
            {
                if (results.Count >= MaxSuggestions) break;
                var adapted = PreserveCase(currentWord, sug);
                if (!string.Equals(adapted, currentWord, StringComparison.Ordinal) && seen.Add("W:" + adapted))
                {
                    results.Add(new AssistSuggestion($"✓ {adapted}  (ortografia)", adapted, AssistSuggestionKind.Spelling, wordStart, wordLen));
                }
            }
        }

        // 2. Completamentos de prefixo (>= 2 chars) do dicionário personalizado e do vocabulário da nota
        if (wordLen >= 2)
        {
            var normPrefix = TextNormalizer.NormalizeText(currentWord);
            var candidates = new List<string>();
            candidates.AddRange(customDictionaryWords);

            foreach (Match m in WordTokenRegex().Matches(text))
            {
                if (m.Index == wordStart && m.Length == wordLen) continue;
                candidates.Add(m.Value);
            }

            foreach (var cand in candidates)
            {
                if (results.Count >= MaxSuggestions) break;
                var normCand = TextNormalizer.NormalizeText(cand);
                if (normCand.Length > normPrefix.Length && normCand.StartsWith(normPrefix, StringComparison.Ordinal))
                {
                    var adapted = PreserveCase(currentWord, cand);
                    if (seen.Add("W:" + adapted))
                    {
                        results.Add(new AssistSuggestion($"📝 {adapted}", adapted, AssistSuggestionKind.Word, wordStart, wordLen));
                    }
                }
            }
        }

        // 3. Completamentos de frase (fragmento atual da linha >= 2 palavras e >= 4 chars)
        var lineStart = text.LastIndexOf('\n', Math.Max(0, pos - 1)) + 1;
        if (pos > lineStart)
        {
            var fragment = text[lineStart..pos].TrimStart();
            var fragStart = pos - fragment.Length;
            var fragWords = fragment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fragWords.Length >= 2 && fragment.Length >= 4)
            {
                var normFrag = TextNormalizer.NormalizeText(fragment);
                var prevLines = text[..lineStart].Split('\n');
                var phraseAdded = 0;

                foreach (var prevLine in prevLines.Reverse())
                {
                    if (results.Count >= MaxSuggestions || phraseAdded >= 4) break;
                    var cleanLine = prevLine.Trim();
                    if (cleanLine.Length <= fragment.Length) continue;

                    var normLine = TextNormalizer.NormalizeText(cleanLine);
                    if (normLine.StartsWith(normFrag, StringComparison.Ordinal) && seen.Add("P:" + cleanLine))
                    {
                        var preview = cleanLine.Length > 68 ? cleanLine[..65] + "..." : cleanLine;
                        results.Add(new AssistSuggestion($"💬 {preview}", cleanLine, AssistSuggestionKind.Phrase, fragStart, pos - fragStart));
                        phraseAdded++;
                    }
                }
            }
        }

        return results;
    }

    public static string PreserveCase(string sourceWord, string targetWord)
    {
        if (string.IsNullOrEmpty(sourceWord) || string.IsNullOrEmpty(targetWord)) return targetWord;

        var hasLetter = sourceWord.Any(char.IsLetter);
        if (!hasLetter) return targetWord;

        if (sourceWord.All(c => !char.IsLetter(c) || char.IsUpper(c)))
        {
            return targetWord.ToUpper();
        }

        if (char.IsUpper(sourceWord[0]) && sourceWord.Skip(1).All(c => !char.IsLetter(c) || char.IsLower(c)))
        {
            return char.ToUpper(targetWord[0]) + targetWord[1..];
        }

        return targetWord;
    }

    private static bool IsWordChar(char ch) => char.IsLetterOrDigit(ch) || ch is '_' or '-';
}
