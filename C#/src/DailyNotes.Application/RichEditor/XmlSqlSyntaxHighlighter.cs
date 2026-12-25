using System.Text;
using System.Text.RegularExpressions;

namespace DailyNotes.Application.RichEditor;

public sealed record SyntaxHighlightSpan(int StartOffset, int Length, string ColorHex, bool Bold = false, bool Italic = false);

/// <summary>
/// Formatador XML e motor de realce colorido de sintaxe XML + Oracle SQL
/// usando a paleta exata Claro/Escuro do Python (<c>utils/syntax_highlighter.py</c>).
/// </summary>
public static partial class XmlSqlSyntaxHighlighter
{
    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "DISTINCT", "UNIQUE", "ALL", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "EXISTS",
        "BETWEEN", "LIKE", "IS", "NULL", "AS", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT",
        "FULL", "OUTER", "CROSS", "NATURAL", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC",
        "NULLS", "FIRST", "LAST", "UNION", "INTERSECT", "MINUS", "EXCEPT", "WITH", "RECURSIVE",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "MERGE", "WHEN", "MATCHED", "THEN",
        "ELSE", "END", "CASE", "START", "CONNECT", "NOCYCLE", "PRIOR", "SIBLINGS", "FETCH", "NEXT",
        "ROWS", "ROW", "ONLY", "OFFSET", "LIMIT", "FOR", "OF", "NOWAIT", "WAIT", "SKIP", "LOCKED",
        "RETURNING", "BULK", "COLLECT", "CREATE", "REPLACE", "TABLE", "VIEW", "INDEX", "SEQUENCE",
        "PROCEDURE", "FUNCTION", "TRIGGER", "PACKAGE", "BODY", "DECLARE", "BEGIN", "EXCEPTION",
        "LOOP", "WHILE", "IF", "ELSIF", "RETURN", "COMMIT", "ROLLBACK", "SAVEPOINT", "ALTER",
        "DROP", "TRUNCATE", "GRANT", "REVOKE", "DUAL", "SYSDATE", "SYSTIMESTAMP", "ROWNUM",
        "LEVEL", "OVER", "PARTITION", "RANGE", "UNBOUNDED", "PRECEDING", "FOLLOWING", "CURRENT",
        "WITHIN", "PIVOT", "UNPIVOT", "LATERAL", "TRUE", "FALSE", "ESCAPE", "ANY", "SOME",
        "DEFAULT", "CONSTRAINT", "PRIMARY", "FOREIGN", "KEY", "REFERENCES", "CHECK", "RECORD",
        "CURSOR", "OPEN", "CLOSE", "TYPE", "SUBTYPE", "PRAGMA", "RAISE", "OTHERS", "VARCHAR2",
        "NUMBER", "DATE", "TIMESTAMP", "CLOB", "BLOB", "INTEGER", "BOOLEAN", "PLS_INTEGER"
    };

    private static readonly HashSet<string> SqlFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "NVL", "NVL2", "DECODE", "COALESCE", "NULLIF", "TO_CHAR", "TO_DATE", "TO_NUMBER",
        "TO_TIMESTAMP", "TO_CLOB", "TRUNC", "ROUND", "CEIL", "FLOOR", "MOD", "ABS", "POWER",
        "SUBSTR", "INSTR", "LENGTH", "TRIM", "LTRIM", "RTRIM", "UPPER", "LOWER", "INITCAP",
        "LPAD", "RPAD", "REPLACE", "TRANSLATE", "CONCAT", "LISTAGG", "WM_CONCAT", "COUNT",
        "SUM", "AVG", "MIN", "MAX", "ROW_NUMBER", "RANK", "DENSE_RANK", "LEAD", "LAG",
        "FIRST_VALUE", "LAST_VALUE", "ADD_MONTHS", "MONTHS_BETWEEN", "LAST_DAY", "NEXT_DAY",
        "EXTRACT", "CAST", "REGEXP_LIKE", "REGEXP_REPLACE", "REGEXP_SUBSTR", "REGEXP_INSTR",
        "REGEXP_COUNT", "XMLELEMENT", "XMLAGG", "XMLFOREST", "XMLPARSE", "XMLTABLE",
        "JSON_VALUE", "JSON_QUERY", "JSON_TABLE", "DBMS_OUTPUT", "SQLCODE", "SQLERRM", "GREATEST", "LEAST"
    };

    [GeneratedRegex(@"<!--[\s\S]*?-->|<!\[CDATA\[[\s\S]*?\]\]>|<\?[\s\S]*?\?>|<!DOCTYPE[\s\S]*?>|</?[A-Za-z_][\w:\-\.]*(?:\s+[^<>]*)?/?>")]
    private static partial Regex XmlTokenRegex();

    [GeneratedRegex(@"([A-Za-z_][\w:\-\.]*)(\s*=\s*)(""[^""]*""|'[^']*')")]
    private static partial Regex XmlAttrRegex();

    [GeneratedRegex(@">\s*<")]
    private static partial Regex XmlBetweenTagsRegex();

    public static bool LooksLikeXml(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        return XmlTokenRegex().Matches(text).Count >= 2;
    }

    public static bool LooksLikeSql(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return OracleSqlFormatter.FindSqlLineBlocks(lines).Count > 0;
    }

    /// <summary>
    /// Formata e indenta XML com 2 espaços preservando <c>&lt;?...?&gt;</c>, <c>&lt;!...&gt;</c>,
    /// tags auto-fechadas e <c>&lt;tag&gt;valor&lt;/tag&gt;</c> na mesma linha.
    /// </summary>
    public static string FormatXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return xml ?? string.Empty;

        var separated = XmlBetweenTagsRegex().Replace(xml.Trim(), ">\n<");
        var rawLines = separated.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();
        var indent = 0;

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            var isClosingOnly = line.StartsWith("</", StringComparison.Ordinal);
            var isDeclarationOrComment = line.StartsWith("<?", StringComparison.Ordinal) ||
                                         line.StartsWith("<!", StringComparison.Ordinal);
            var isSelfClosing = line.EndsWith("/>", StringComparison.Ordinal);
            var isInlinePair = line.StartsWith('<') && !isClosingOnly && !isDeclarationOrComment &&
                               line.Contains("</", StringComparison.Ordinal) && line.EndsWith('>');

            if (isClosingOnly)
            {
                indent = Math.Max(0, indent - 1);
            }

            if (sb.Length > 0) sb.Append('\n');
            sb.Append(new string(' ', indent * 2)).Append(line);

            if (line.StartsWith('<') && !isClosingOnly && !isDeclarationOrComment && !isSelfClosing && !isInlinePair && line.EndsWith('>'))
            {
                indent++;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Gera spans de realce de sintaxe XML e/ou Oracle SQL para aplicação não-destrutiva no editor.
    /// </summary>
    public static List<SyntaxHighlightSpan> ComputeHighlights(string text, bool isDarkTheme)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var spans = new List<SyntaxHighlightSpan>();
        var xmlExclusions = new List<(int Start, int End)>();

        // 1. Coleta realce XML primeiro (e registra intervalos para não colidir com SQL)
        var xmlMatches = XmlTokenRegex().Matches(text);
        if (xmlMatches.Count >= 2)
        {
            var colBracket = isDarkTheme ? "#38BDF8" : "#0369A1";
            var colTag = isDarkTheme ? "#60A5FA" : "#1D4ED8";
            var colAttrName = isDarkTheme ? "#C084FC" : "#7C3AED";
            var colAttrVal = isDarkTheme ? "#4ADE80" : "#15803D";
            var colComment = isDarkTheme ? "#94A3B8" : "#64748B";
            var colCdata = isDarkTheme ? "#FBBF24" : "#B45309";

            foreach (Match m in xmlMatches)
            {
                var v = m.Value;
                xmlExclusions.Add((m.Index, m.Index + m.Length));

                if (v.StartsWith("<!--", StringComparison.Ordinal))
                {
                    spans.Add(new SyntaxHighlightSpan(m.Index, m.Length, colComment, Italic: true));
                    continue;
                }

                if (v.StartsWith("<![CDATA[", StringComparison.Ordinal))
                {
                    spans.Add(new SyntaxHighlightSpan(m.Index, m.Length, colCdata));
                    continue;
                }

                if (v.StartsWith("<?", StringComparison.Ordinal) || v.StartsWith("<!", StringComparison.Ordinal))
                {
                    spans.Add(new SyntaxHighlightSpan(m.Index, m.Length, colBracket));
                    continue;
                }

                var openLen = v.StartsWith("</", StringComparison.Ordinal) ? 2 : 1;
                var closeLen = v.EndsWith("/>", StringComparison.Ordinal) ? 2 : 1;
                spans.Add(new SyntaxHighlightSpan(m.Index, openLen, colBracket));
                spans.Add(new SyntaxHighlightSpan(m.Index + m.Length - closeLen, closeLen, colBracket));

                // Nome da tag
                var nameStart = openLen;
                var nameEnd = nameStart;
                while (nameEnd < v.Length - closeLen && !char.IsWhiteSpace(v[nameEnd])) nameEnd++;
                if (nameEnd > nameStart)
                {
                    spans.Add(new SyntaxHighlightSpan(m.Index + nameStart, nameEnd - nameStart, colTag, Bold: true));
                }

                // Atributos
                if (nameEnd < v.Length - closeLen)
                {
                    var attrRegion = v[nameEnd..(v.Length - closeLen)];
                    foreach (Match am in XmlAttrRegex().Matches(attrRegion))
                    {
                        spans.Add(new SyntaxHighlightSpan(m.Index + nameEnd + am.Groups[1].Index, am.Groups[1].Length, colAttrName));
                        spans.Add(new SyntaxHighlightSpan(m.Index + nameEnd + am.Groups[3].Index, am.Groups[3].Length, colAttrVal));
                    }
                }
            }
        }

        // 2. Coleta realce SQL nos blocos SQL válidos (excluindo intervalos XML)
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sqlBlocks = OracleSqlFormatter.FindSqlLineBlocks(lines);
        if (sqlBlocks.Count > 0)
        {
            var colKeyword = isDarkTheme ? "#F472B6" : "#BE185D";
            var colFunc = isDarkTheme ? "#38BDF8" : "#0284C7";
            var colString = isDarkTheme ? "#4ADE80" : "#15803D";
            var colNumber = isDarkTheme ? "#FB923C" : "#C2410C";
            var colOp = isDarkTheme ? "#A78BFA" : "#6D28D9";
            var colComment = isDarkTheme ? "#94A3B8" : "#64748B";

            // Mapa de offset inicial de cada linha (1-based)
            var lineOffsets = new int[lines.Length + 1];
            var pos = 0;
            for (var li = 0; li < lines.Length; li++)
            {
                lineOffsets[li + 1] = pos;
                pos += lines[li].Length + 1;
            }

            foreach (var (startLine, endLine) in sqlBlocks)
            {
                var blockStartOffset = lineOffsets[startLine];
                var blockEndOffset = endLine < lines.Length ? lineOffsets[endLine + 1] - 1 : text.Length;
                if (blockEndOffset <= blockStartOffset || blockEndOffset > text.Length) continue;

                var blockSlice = text[blockStartOffset..blockEndOffset];
                var tokens = OracleSqlFormatter.Tokenize(blockSlice);

                for (var tIdx = 0; tIdx < tokens.Count; tIdx++)
                {
                    var tok = tokens[tIdx];
                    var absStart = blockStartOffset + tok.StartOffset;
                    var absEnd = absStart + tok.Length;
                    if (OverlapsXml(xmlExclusions, absStart, absEnd)) continue;

                    switch (tok.Kind)
                    {
                        case OracleSqlFormatter.SqlTokenKind.LineComment:
                        case OracleSqlFormatter.SqlTokenKind.BlockComment:
                        case OracleSqlFormatter.SqlTokenKind.OracleHint:
                            spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colComment));
                            break;
                        case OracleSqlFormatter.SqlTokenKind.StringLiteral:
                            spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colString));
                            break;
                        case OracleSqlFormatter.SqlTokenKind.Number:
                            spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colNumber));
                            break;
                        case OracleSqlFormatter.SqlTokenKind.Operator:
                        case OracleSqlFormatter.SqlTokenKind.OuterJoin:
                            spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colOp));
                            break;
                        case OracleSqlFormatter.SqlTokenKind.Word:
                            var prev = tIdx > 0 ? tokens[tIdx - 1] : null;
                            if (prev?.Kind is OracleSqlFormatter.SqlTokenKind.Dot or OracleSqlFormatter.SqlTokenKind.AtSign)
                                break;

                            var next = tIdx + 1 < tokens.Count ? tokens[tIdx + 1] : null;
                            if (SqlFunctions.Contains(tok.Value) ||
                                (next?.Kind == OracleSqlFormatter.SqlTokenKind.LParen && !SqlKeywords.Contains(tok.Value)))
                            {
                                spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colFunc));
                            }
                            else if (SqlKeywords.Contains(tok.Value))
                            {
                                spans.Add(new SyntaxHighlightSpan(absStart, tok.Length, colKeyword));
                            }
                            break;
                    }
                }
            }
        }

        return spans;
    }

    private static bool OverlapsXml(List<(int Start, int End)> exclusions, int start, int end)
    {
        foreach (var (s, e) in exclusions)
        {
            if (start < e && end > s) return true;
        }
        return false;
    }
}
