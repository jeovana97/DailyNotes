using System.Text;
using System.Text.RegularExpressions;

namespace DailyNotes.Application.RichEditor;

/// <summary>
/// Formatador léxico/sintático voltado a <b>Oracle SQL</b> (paridade com <c>utils/sql_formatter.py</c>):
/// - Preserva strings <c>'...'</c>, <c>N'...'</c>, Q-quoting (<c>q'[...]'</c>), comentários <c>--</c> e <c>/* */</c>,
///   Oracle Hints (<c>/*+ ... */</c>), outer join <c>(+)</c>, DBLinks (<c>TAB@LINK</c>) e bind variables (<c>:P</c>, <c>&amp;V</c>);
/// - River Alignment de 6 colunas (<c>SELECT</c>, <c>  FROM</c>, <c> WHERE</c>, <c>HAVING</c>, <c>   AND</c>, <c>    OR</c>, <c>    ON</c>, <c>   SET</c>);
/// - Protege <c>BETWEEN x AND y</c>, <c>CASE ... END</c>, funções Oracle (<c>NVL</c>, <c>DECODE</c>, <c>TO_DATE</c>, <c>TRUNC</c>) e blocos PL/SQL;
/// - Detecção seletiva em notas mistas (ignora prosa PT-BR, listas multiníveis e linhas com imagens inline);
/// - Auto-indentação interativa ao pressionar <c>Enter</c>.
/// </summary>
public static partial class OracleSqlFormatter
{
    public const int RiverWidth = 6;

    private static readonly HashSet<string> UpperKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "DISTINCT", "UNIQUE", "ALL", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "EXISTS",
        "BETWEEN", "LIKE", "IS", "NULL", "AS", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT",
        "FULL", "OUTER", "CROSS", "NATURAL", "GROUP", "BY", "HAVING", "ORDER", "ASC", "DESC",
        "NULLS", "FIRST", "LAST", "UNION", "INTERSECT", "MINUS", "EXCEPT", "WITH", "RECURSIVE",
        "INSERT", "INTO", "VALUES", "UPDATE", "SET", "DELETE", "MERGE", "WHEN", "MATCHED", "THEN",
        "ELSE", "END", "CASE", "START", "CONNECT", "NOCYCLE", "PRIOR", "SIBLINGS", "FETCH", "NEXT",
        "ROWS", "ROW", "ONLY", "OFFSET", "LIMIT", "FOR", "OF", "NOWAIT", "WAIT", "SKIP", "LOCKED",
        "RETURNING", "BULK", "COLLECT", "CREATE", "OR", "REPLACE", "TABLE", "VIEW", "INDEX",
        "PROCEDURE", "FUNCTION", "TRIGGER", "PACKAGE", "BODY", "DECLARE", "BEGIN", "EXCEPTION",
        "LOOP", "WHILE", "IF", "ELSIF", "RETURN", "COMMIT", "ROLLBACK", "SAVEPOINT", "ALTER",
        "DROP", "TRUNCATE", "GRANT", "REVOKE", "DUAL", "SYSDATE", "SYSTIMESTAMP", "ROWNUM",
        "LEVEL", "CONNECT_BY_ROOT", "CONNECT_BY_ISLEAF", "OVER", "PARTITION", "RANGE", "UNBOUNDED",
        "PRECEDING", "FOLLOWING", "CURRENT", "WITHIN", "PIVOT", "UNPIVOT", "LATERAL", "APPLY",
        "TRUE", "FALSE", "ESCAPE", "ANY", "SOME", "DEFAULT", "CONSTRAINT", "PRIMARY", "FOREIGN",
        "KEY", "REFERENCES", "CHECK", "NVL", "NVL2", "DECODE", "COALESCE", "TO_DATE", "TO_CHAR",
        "TO_NUMBER", "TO_TIMESTAMP", "TRUNC", "ROUND", "SUBSTR", "INSTR", "LENGTH", "TRIM",
        "LTRIM", "RTRIM", "UPPER", "LOWER", "INITCAP", "LPAD", "RPAD", "LISTAGG", "COUNT",
        "SUM", "AVG", "MIN", "MAX", "ROW_NUMBER", "RANK", "DENSE_RANK", "LEAD", "LAG",
        "REGEXP_LIKE", "REGEXP_REPLACE", "REGEXP_SUBSTR", "REGEXP_INSTR", "CAST", "EXTRACT"
    };

    private static readonly HashSet<string> KeywordsWithSpaceBeforeLParen = new(StringComparer.OrdinalIgnoreCase)
    {
        "IN", "NOT", "AND", "OR", "ON", "WHERE", "HAVING", "SELECT", "FROM", "JOIN", "USING",
        "VALUES", "SET", "WHEN", "THEN", "ELSE", "CASE", "EXISTS", "OVER", "AS", "BY", "INTO",
        "UNION", "INTERSECT", "MINUS", "EXCEPT", "RETURN", "IF", "ELSIF", "WHILE"
    };

    private static readonly HashSet<string> UnaryPrefixKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "WHERE", "AND", "OR", "ON", "HAVING", "SET", "VALUES", "THEN", "ELSE", "WHEN",
        "RETURN", "BETWEEN", "LIKE", "IN", "CASE", "NOT", "BY", "OFFSET", "LIMIT"
    };

    private static readonly HashSet<string> PlSqlStarters = new(StringComparer.OrdinalIgnoreCase)
    {
        "DECLARE", "BEGIN"
    };

    private static readonly HashSet<string> MajorClauseWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "GROUP", "HAVING", "ORDER", "START", "CONNECT", "UNION",
        "INTERSECT", "MINUS", "EXCEPT", "FETCH", "OFFSET", "LIMIT", "FOR", "RETURNING",
        "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "NATURAL", "JOIN", "SET", "VALUES",
        "INTO", "USING", "WHEN", "UPDATE", "DELETE", "INSERT", "MERGE", "WITH"
    };

    public enum SqlTokenKind
    {
        Word,
        StringLiteral,
        QuotedIdentifier,
        Number,
        LineComment,
        BlockComment,
        OracleHint,
        BindVariable,
        OuterJoin,
        Operator,
        LParen,
        RParen,
        Comma,
        Semicolon,
        Dot,
        AtSign
    }

    public sealed record SqlToken(SqlTokenKind Kind, string Value, int StartOffset, int Length);

    public static List<SqlToken> Tokenize(string sql)
    {
        var tokens = new List<SqlToken>();
        var i = 0;
        var n = sql.Length;

        while (i < n)
        {
            var ch = sql[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            // Comentário de linha --
            if (ch == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                var start = i;
                i += 2;
                while (i < n && sql[i] != '\n') i++;
                tokens.Add(new SqlToken(SqlTokenKind.LineComment, sql[start..i].TrimEnd('\r'), start, i - start));
                continue;
            }

            // Comentário de bloco /* ... */ ou Oracle Hint /*+ ... */
            if (ch == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                var start = i;
                var isHint = i + 2 < n && sql[i + 2] == '+';
                i += 2;
                while (i + 1 < n && !(sql[i] == '*' && sql[i + 1] == '/')) i++;
                i = i + 1 < n ? i + 2 : n;
                tokens.Add(new SqlToken(
                    isHint ? SqlTokenKind.OracleHint : SqlTokenKind.BlockComment,
                    sql[start..i],
                    start,
                    i - start));
                continue;
            }

            // Oracle Q-quoting: q'[...]' ou nq'[...]'
            if ((ch is 'q' or 'Q' && i + 2 < n && sql[i + 1] == '\'') ||
                (ch is 'n' or 'N' && i + 3 < n && sql[i + 1] is 'q' or 'Q' && sql[i + 2] == '\''))
            {
                var start = i;
                var quotePos = ch is 'n' or 'N' ? i + 2 : i + 1;
                var openDelim = sql[quotePos + 1];
                var closeDelim = openDelim switch
                {
                    '[' => ']',
                    '(' => ')',
                    '{' => '}',
                    '<' => '>',
                    _ => openDelim
                };

                i = quotePos + 2;
                while (i + 1 < n && !(sql[i] == closeDelim && sql[i + 1] == '\'')) i++;
                i = i + 1 < n ? i + 2 : n;
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, sql[start..i], start, i - start));
                continue;
            }

            // Literal nacional N'...' ou string '...'
            if ((ch is 'n' or 'N' && i + 1 < n && sql[i + 1] == '\'') || ch == '\'')
            {
                var start = i;
                if (ch is 'n' or 'N') i++;
                i++; // pula ' inicial
                while (i < n)
                {
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, sql[start..i], start, i - start));
                continue;
            }

            // Identificador entre aspas duplas "..."
            if (ch == '"')
            {
                var start = i;
                i++;
                while (i < n)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < n && sql[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, sql[start..i], start, i - start));
                continue;
            }

            // Operador Oracle Outer Join (+)
            if (ch == '(' && i + 2 < n && sql[i + 1] == '+' && sql[i + 2] == ')')
            {
                tokens.Add(new SqlToken(SqlTokenKind.OuterJoin, "(+)", i, 3));
                i += 3;
                continue;
            }

            // Bind variables :PARAM, :1, &VAR, &&VAR
            if ((ch == ':' && i + 1 < n && (char.IsLetterOrDigit(sql[i + 1]) || sql[i + 1] == '_')) ||
                (ch == '&' && i + 1 < n && (sql[i + 1] == '&' || char.IsLetterOrDigit(sql[i + 1]) || sql[i + 1] == '_')))
            {
                var start = i;
                i++;
                if (ch == '&' && i < n && sql[i] == '&') i++;
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' or '#')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.BindVariable, sql[start..i], start, i - start));
                continue;
            }

            // Números (inteiros, decimais, científicos)
            if (char.IsDigit(ch))
            {
                var start = i;
                while (i < n && char.IsDigit(sql[i])) i++;
                if (i < n && sql[i] == '.' && i + 1 < n && char.IsDigit(sql[i + 1]))
                {
                    i++;
                    while (i < n && char.IsDigit(sql[i])) i++;
                }
                if (i < n && sql[i] is 'e' or 'E')
                {
                    var expPos = i + 1;
                    if (expPos < n && sql[expPos] is '+' or '-') expPos++;
                    if (expPos < n && char.IsDigit(sql[expPos]))
                    {
                        i = expPos;
                        while (i < n && char.IsDigit(sql[i])) i++;
                    }
                }
                tokens.Add(new SqlToken(SqlTokenKind.Number, sql[start..i], start, i - start));
                continue;
            }

            // Palavra / Identificador (inclui $ e # do Oracle)
            if (char.IsLetter(ch) || ch == '_')
            {
                var start = i;
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '$' or '#')) i++;
                tokens.Add(new SqlToken(SqlTokenKind.Word, sql[start..i], start, i - start));
                continue;
            }

            // Operadores compostos de 2 chars
            if (i + 1 < n)
            {
                var two = sql.Substring(i, 2);
                if (two is "||" or ":=" or "=>" or "<>" or "!=" or "^=" or "<=" or ">=" or ".." or "::")
                {
                    tokens.Add(new SqlToken(SqlTokenKind.Operator, two, i, 2));
                    i += 2;
                    continue;
                }
            }

            // Pontuação e operadores simples
            var kind = ch switch
            {
                '(' => SqlTokenKind.LParen,
                ')' => SqlTokenKind.RParen,
                ',' => SqlTokenKind.Comma,
                ';' => SqlTokenKind.Semicolon,
                '.' => SqlTokenKind.Dot,
                '@' => SqlTokenKind.AtSign,
                _ => SqlTokenKind.Operator
            };
            tokens.Add(new SqlToken(kind, ch.ToString(), i, 1));
            i++;
        }

        return tokens;
    }

    /// <summary>
    /// Formata um ou mais comandos Oracle SQL separados por <c>;</c> utilizando River Alignment (6 colunas).
    /// Blocos PL/SQL preservam indentação original com normalização de palavras-chave para MAIÚSCULAS.
    /// </summary>
    public static string FormatSql(string sql)
    {
        if (string.IsNullOrWhiteSpace(sql)) return sql ?? string.Empty;

        var tokens = Tokenize(sql);
        if (tokens.Count == 0) return sql.Trim();

        if (IsPlSqlBlock(tokens))
        {
            return FormatPlSqlPreservingStructure(sql, tokens);
        }

        // Divide em comandos por ';' no nível 0 de parênteses
        var statements = SplitTopLevelStatements(tokens);
        var formattedParts = new List<string>(statements.Count);

        foreach (var (stmtTokens, hasSemicolon) in statements)
        {
            if (stmtTokens.Count == 0) continue;
            var formatted = FormatSingleStatement(stmtTokens, baseIndent: 0).TrimEnd();
            if (hasSemicolon) formatted += ";";
            formattedParts.Add(formatted);
        }

        return string.Join("\n\n", formattedParts);
    }

    /// <summary>
    /// Formata seletivamente blocos SQL em notas mistas (prosa + listas + imagens + SQL),
    /// preservando intactas linhas não-SQL e linhas com imagens inline.
    /// </summary>
    public static (string FormattedText, List<(int StartLine, int EndLine)> SqlBlocks) FormatMixedDocument(
        string text,
        ISet<int>? skipLines1Based = null)
    {
        var normalized = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();
        var blocks = FindSqlLineBlocks(lines, skipLines1Based);
        if (blocks.Count == 0)
        {
            return (normalized, []);
        }

        var resultBlocks = new List<(int StartLine, int EndLine)>();
        var lineDelta = 0;

        foreach (var (start1, end1) in blocks)
        {
            var adjStart0 = start1 - 1 + lineDelta;
            var adjEnd0 = end1 - 1 + lineDelta;
            var blockLines = lines.GetRange(adjStart0, adjEnd0 - adjStart0 + 1);
            var rawBlock = string.Join("\n", blockLines);
            var formattedBlock = FormatSql(rawBlock);
            var newBlockLines = formattedBlock.Split('\n');

            lines.RemoveRange(adjStart0, adjEnd0 - adjStart0 + 1);
            lines.InsertRange(adjStart0, newBlockLines);

            var newStart1 = adjStart0 + 1;
            var newEnd1 = adjStart0 + newBlockLines.Length;
            resultBlocks.Add((newStart1, newEnd1));
            lineDelta += newBlockLines.Length - blockLines.Count;
        }

        return (string.Join("\n", lines), resultBlocks);
    }

    [GeneratedRegex(@"^\s*(?:obs|nota|resultado|erro|descri[çc][ãa]o|passo|exemplo|coment[áa]rio)\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex PortugueseLabelRegex();

    public static List<(int StartLine1, int EndLine1)> FindSqlLineBlocks(
        IReadOnlyList<string> lines,
        ISet<int>? skipLines1Based = null)
    {
        var blocks = new List<(int StartLine1, int EndLine1)>();
        var i = 0;

        while (i < lines.Count)
        {
            var lineNum = i + 1;
            var line = lines[i];

            if ((skipLines1Based?.Contains(lineNum) ?? false) || !CanStartSqlBlock(line))
            {
                i++;
                continue;
            }

            var startIdx = i;
            var endIdx = i;
            var j = i + 1;

            while (j < lines.Count)
            {
                var nextNum = j + 1;
                var nextLine = lines[j];
                if (skipLines1Based?.Contains(nextNum) ?? false) break;

                if (string.IsNullOrWhiteSpace(nextLine))
                {
                    // Permite linha em branco dentro do bloco se a seguinte continua SQL
                    if (j + 1 < lines.Count && !(skipLines1Based?.Contains(j + 2) ?? false) &&
                        IsSqlContinuationLine(lines[j + 1]))
                    {
                        j++;
                        continue;
                    }
                    break;
                }

                if (MultilevelListEngine.ParseLine(nextLine).Kind != ListKind.None ||
                    PortugueseLabelRegex().IsMatch(nextLine) ||
                    HasUnquotedPortugueseAccent(nextLine))
                {
                    break;
                }

                endIdx = j;
                if (nextLine.TrimEnd().EndsWith(';'))
                {
                    j++;
                    break;
                }
                j++;
            }

            var candidate = string.Join("\n", lines.Skip(startIdx).Take(endIdx - startIdx + 1));
            if (IsValidSqlBlock(candidate))
            {
                blocks.Add((startIdx + 1, endIdx + 1));
                i = endIdx + 1;
            }
            else
            {
                i++;
            }
        }

        return blocks;
    }

    /// <summary>
    /// Calcula a auto-indentação SQL ao pressionar <c>Enter</c> na linha atual (alinhado ao River Width = 6).
    /// </summary>
    public static string? ComputeSqlEnterIndent(IReadOnlyList<string> linesAboveIncludingCurrent)
    {
        if (linesAboveIncludingCurrent.Count == 0) return null;
        var currentLine = linesAboveIncludingCurrent[^1] ?? string.Empty;
        var trimmed = currentLine.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        // Verifica se a janela acima parece pertencer a um bloco SQL
        var window = linesAboveIncludingCurrent.TakeLast(40).ToList();
        var joined = string.Join("\n", window);
        var hasSqlContext = window.Any(CanStartSqlBlock) || IsSqlContinuationLine(currentLine);
        if (!hasSqlContext || HasUnquotedPortugueseAccent(trimmed)) return null;

        var leadingSpaces = currentLine.Length - currentLine.TrimStart(' ').Length;
        var baseIndent = Math.Max(0, leadingSpaces);
        var upper = trimmed.ToUpperInvariant();

        // Parêntese aberto sem fechar na linha atual -> subconsulta ou lista de função
        var openParens = trimmed.Count(c => c == '(') - trimmed.Count(c => c == ')');
        if (openParens > 0)
        {
            var parenPos = currentLine.LastIndexOf('(');
            return new string(' ', Math.Max(baseIndent + 4, parenPos + 1));
        }

        if (upper.StartsWith("SELECT", StringComparison.Ordinal))
        {
            return trimmed.EndsWith(',') || upper == "SELECT"
                ? new string(' ', baseIndent + RiverWidth + 1)
                : new string(' ', baseIndent + 2); // alinha para "  FROM"
        }

        if (upper.StartsWith("FROM", StringComparison.Ordinal))
        {
            var anchor = Math.Max(0, baseIndent - 2);
            return trimmed.EndsWith(',') ? new string(' ', anchor + RiverWidth + 1) : new string(' ', anchor + 1);
        }

        if (upper.StartsWith("WHERE", StringComparison.Ordinal) || upper.StartsWith("HAVING", StringComparison.Ordinal))
        {
            var anchor = upper.StartsWith("WHERE", StringComparison.Ordinal) ? Math.Max(0, baseIndent - 1) : baseIndent;
            return new string(' ', anchor + 3); // alinha para "   AND"
        }

        if (upper.Contains("JOIN", StringComparison.Ordinal))
        {
            var anchor = Math.Max(0, baseIndent - 2);
            return new string(' ', anchor + 4); // alinha para "    ON"
        }

        if (upper.StartsWith("ON ", StringComparison.Ordinal) || upper == "ON")
        {
            var anchor = Math.Max(0, baseIndent - 4);
            return new string(' ', anchor + 3); // alinha para "   AND"
        }

        if (upper.StartsWith("AND ", StringComparison.Ordinal) || upper.StartsWith("OR ", StringComparison.Ordinal))
        {
            return new string(' ', baseIndent);
        }

        if (upper.StartsWith("UPDATE ", StringComparison.Ordinal))
        {
            return new string(' ', baseIndent + 3); // alinha para "   SET"
        }

        if (upper.StartsWith("SET ", StringComparison.Ordinal) || upper == "SET")
        {
            var anchor = Math.Max(0, baseIndent - 3);
            return new string(' ', anchor + RiverWidth + 1);
        }

        if (upper.StartsWith("DELETE", StringComparison.Ordinal))
        {
            return new string(' ', baseIndent + 1); // alinha para " WHERE"
        }

        if (trimmed.EndsWith(','))
        {
            return new string(' ', baseIndent);
        }

        // Mantém indentação atual dentro de SQL válido
        return IsValidSqlBlock(joined) ? new string(' ', baseIndent) : null;
    }

    // =========================================================================
    // Implementação do Formatador River Alignment
    // =========================================================================

    private static bool IsPlSqlBlock(List<SqlToken> tokens)
    {
        var first = tokens.FirstOrDefault(t => t.Kind is not (SqlTokenKind.LineComment or SqlTokenKind.BlockComment));
        if (first is null) return false;
        if (first.Kind == SqlTokenKind.Word && PlSqlStarters.Contains(first.Value)) return true;

        if (first.Kind == SqlTokenKind.Word && first.Value.Equals("CREATE", StringComparison.OrdinalIgnoreCase))
        {
            var words = tokens.Where(t => t.Kind == SqlTokenKind.Word).Take(5).Select(t => t.Value.ToUpperInvariant()).ToList();
            return words.Any(w => w is "PROCEDURE" or "FUNCTION" or "TRIGGER" or "PACKAGE");
        }

        return false;
    }

    private static string FormatPlSqlPreservingStructure(string sql, List<SqlToken> tokens)
    {
        var sb = new StringBuilder(sql.Length);
        var lastPos = 0;

        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            sb.Append(sql, lastPos, tok.StartOffset - lastPos);
            var prev = i > 0 ? tokens[i - 1] : null;
            var isAttr = prev?.Kind is SqlTokenKind.Dot or SqlTokenKind.AtSign;

            if (tok.Kind == SqlTokenKind.Word && !isAttr && UpperKeywords.Contains(tok.Value))
            {
                sb.Append(tok.Value.ToUpperInvariant());
            }
            else
            {
                sb.Append(tok.Value);
            }

            lastPos = tok.StartOffset + tok.Length;
        }

        sb.Append(sql, lastPos, sql.Length - lastPos);
        return sb.ToString();
    }

    private static List<(List<SqlToken> Tokens, bool HasSemicolon)> SplitTopLevelStatements(List<SqlToken> tokens)
    {
        var list = new List<(List<SqlToken>, bool)>();
        var current = new List<SqlToken>();
        var depth = 0;

        foreach (var tok in tokens)
        {
            if (tok.Kind == SqlTokenKind.LParen) depth++;
            else if (tok.Kind == SqlTokenKind.RParen) depth = Math.Max(0, depth - 1);

            if (tok.Kind == SqlTokenKind.Semicolon && depth == 0)
            {
                list.Add((current, true));
                current = [];
            }
            else
            {
                current.Add(tok);
            }
        }

        if (current.Count > 0)
        {
            list.Add((current, false));
        }

        return list;
    }

    private static string RiverKeyword(string kw, int baseIndent)
    {
        var pad = Math.Max(0, RiverWidth - kw.Length);
        return new string(' ', baseIndent + pad) + kw;
    }

    private static string FormatSingleStatement(List<SqlToken> tokens, int baseIndent)
    {
        var sb = new StringBuilder();
        var contIndent = baseIndent + RiverWidth + 1;
        var i = 0;
        var n = tokens.Count;
        var inBetween = false;
        var caseDepth = 0;
        var currentClause = string.Empty;

        while (i < n)
        {
            var tok = tokens[i];
            var prev = i > 0 ? tokens[i - 1] : null;
            var next = i + 1 < n ? tokens[i + 1] : null;

            // Comentários de linha e Hints
            if (tok.Kind == SqlTokenKind.LineComment)
            {
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append(' ');
                sb.Append(tok.Value).Append('\n').Append(new string(' ', contIndent));
                i++;
                continue;
            }

            if (tok.Kind == SqlTokenKind.OracleHint)
            {
                if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n') sb.Append(' ');
                sb.Append(tok.Value);
                i++;
                continue;
            }

            // Subconsulta entre parênteses (SELECT ... / WITH ...)
            if (tok.Kind == SqlTokenKind.LParen)
            {
                var closeIdx = FindMatchingRParen(tokens, i);
                if (closeIdx > i + 1)
                {
                    var inner = tokens.GetRange(i + 1, closeIdx - i - 1);
                    var firstInnerWord = inner.FirstOrDefault(t => t.Kind == SqlTokenKind.Word);
                    if (firstInnerWord is not null &&
                        (firstInnerWord.Value.Equals("SELECT", StringComparison.OrdinalIgnoreCase) ||
                         firstInnerWord.Value.Equals("WITH", StringComparison.OrdinalIgnoreCase)))
                    {
                        var subIndent = baseIndent + RiverWidth + 1;
                        if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n' && sb[^1] != '(') sb.Append(' ');
                        sb.Append("(\n");
                        sb.Append(FormatSingleStatement(inner, subIndent));
                        sb.Append('\n').Append(new string(' ', subIndent)).Append(')');
                        i = closeIdx + 1;
                        continue;
                    }

                    // INSERT INTO tabela (c1, c2, c3) VALUES (v1, v2, v3) com >= 3 itens expande multi-linha
                    if (currentClause is "INSERT" or "VALUES")
                    {
                        var items = SplitByTopLevelComma(inner);
                        if (items.Count >= 3)
                        {
                            if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n') sb.Append(' ');
                            sb.Append("(\n");
                            for (var k = 0; k < items.Count; k++)
                            {
                                sb.Append(new string(' ', contIndent + 2));
                                sb.Append(RenderInlineExpression(items[k]));
                                if (k < items.Count - 1) sb.Append(',');
                                sb.Append('\n');
                            }
                            sb.Append(new string(' ', contIndent)).Append(')');
                            i = closeIdx + 1;
                            continue;
                        }
                    }

                    // Expressão/função normal entre parênteses
                    var needsSpaceBeforeParen = prev is not null &&
                        (prev.Kind == SqlTokenKind.Operator ||
                         prev.Kind == SqlTokenKind.Comma ||
                         (prev.Kind == SqlTokenKind.Word && KeywordsWithSpaceBeforeLParen.Contains(prev.Value)));

                    if (needsSpaceBeforeParen && sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n' && sb[^1] != '(')
                    {
                        sb.Append(' ');
                    }

                    sb.Append('(').Append(RenderInlineExpression(inner)).Append(')');
                    i = closeIdx + 1;
                    continue;
                }
            }

            if (tok.Kind == SqlTokenKind.Word)
            {
                var isAttr = prev?.Kind is SqlTokenKind.Dot or SqlTokenKind.AtSign;
                var up = tok.Value.ToUpperInvariant();

                if (!isAttr)
                {
                    if (up == "CASE") caseDepth++;
                    else if (up == "END" && caseDepth > 0) caseDepth--;
                    else if (up == "BETWEEN") inBetween = true;

                    // Cláusulas compostas de múltiplas palavras (apenas fora de CASE)
                    if (caseDepth == 0)
                    {
                        if (TryConsumeCompoundClause(tokens, i, out var compoundName, out var consumed))
                        {
                            AppendLineIfNeeded(sb);
                            if (compoundName is "GROUP BY" or "ORDER BY")
                            {
                                sb.Append(new string(' ', baseIndent + 1)).Append(compoundName);
                            }
                            else if (compoundName.EndsWith("JOIN", StringComparison.Ordinal))
                            {
                                sb.Append(new string(' ', baseIndent + 2)).Append(compoundName);
                            }
                            else if (compoundName is "UNION" or "UNION ALL" or "INTERSECT" or "MINUS" or "EXCEPT")
                            {
                                sb.Append('\n').Append(new string(' ', baseIndent)).Append(compoundName);
                            }
                            else
                            {
                                sb.Append(new string(' ', baseIndent)).Append(compoundName);
                            }

                            currentClause = compoundName;
                            i += consumed;
                            continue;
                        }

                        // Cláusulas principais River Alignment (<= 6 chars)
                        if (up is "SELECT" or "FROM" or "WHERE" or "HAVING" or "SET" or "ON")
                        {
                            AppendLineIfNeeded(sb);
                            sb.Append(RiverKeyword(up, baseIndent));
                            currentClause = up;
                            inBetween = false;
                            i++;
                            continue;
                        }

                        if (up is "AND" or "OR")
                        {
                            if (up == "AND" && inBetween)
                            {
                                inBetween = false;
                                AppendSpaced(sb, "AND");
                                i++;
                                continue;
                            }

                            AppendLineIfNeeded(sb);
                            sb.Append(RiverKeyword(up, baseIndent));
                            i++;
                            continue;
                        }

                        if (up is "JOIN")
                        {
                            AppendLineIfNeeded(sb);
                            sb.Append(new string(' ', baseIndent + 2)).Append("JOIN");
                            currentClause = "JOIN";
                            i++;
                            continue;
                        }

                        if (up is "UPDATE" or "DELETE" or "INSERT" or "MERGE" or "WITH" or "VALUES" or "USING" or "RETURNING")
                        {
                            AppendLineIfNeeded(sb);
                            sb.Append(new string(' ', baseIndent)).Append(up);
                            currentClause = up;
                            i++;
                            continue;
                        }
                    }

                    var rendered = UpperKeywords.Contains(tok.Value) ? up : tok.Value;
                    AppendSpaced(sb, rendered);
                    i++;
                    continue;
                }

                // Após '.' ou '@' nunca coloca espaço nem altera caixa
                sb.Append(tok.Value);
                i++;
                continue;
            }

            if (tok.Kind == SqlTokenKind.Comma)
            {
                sb.Append(',');
                if (caseDepth == 0 && currentClause is "SELECT" or "FROM" or "SET" or "GROUP BY" or "ORDER BY")
                {
                    sb.Append('\n').Append(new string(' ', contIndent));
                }
                i++;
                continue;
            }

            if (tok.Kind is SqlTokenKind.Dot or SqlTokenKind.AtSign or SqlTokenKind.OuterJoin)
            {
                sb.Append(tok.Value);
                i++;
                continue;
            }

            if (tok.Kind == SqlTokenKind.Operator)
            {
                var isUnary = tok.Value is "+" or "-" &&
                              (prev is null || prev.Kind is SqlTokenKind.Operator or SqlTokenKind.Comma or SqlTokenKind.LParen ||
                               (prev.Kind == SqlTokenKind.Word && UnaryPrefixKeywords.Contains(prev.Value)));

                if (isUnary)
                {
                    AppendSpaced(sb, tok.Value);
                    // Não coloca espaço após sinal unário antes do número
                    if (next?.Kind == SqlTokenKind.Number)
                    {
                        sb.Append(next.Value);
                        i += 2;
                        continue;
                    }
                }
                else
                {
                    AppendSpaced(sb, tok.Value);
                }

                i++;
                continue;
            }

            AppendSpaced(sb, tok.Value);
            i++;
        }

        return sb.ToString();
    }

    private static bool TryConsumeCompoundClause(List<SqlToken> tokens, int idx, out string clause, out int consumed)
    {
        clause = string.Empty;
        consumed = 0;

        string? WordAt(int offset) =>
            idx + offset < tokens.Count && tokens[idx + offset].Kind == SqlTokenKind.Word
                ? tokens[idx + offset].Value.ToUpperInvariant()
                : null;

        var w0 = WordAt(0);
        var w1 = WordAt(1);
        var w2 = WordAt(2);

        if (w0 == "ORDER" && w1 == "SIBLINGS" && w2 == "BY") { clause = "ORDER SIBLINGS BY"; consumed = 3; return true; }
        if (w0 is "LEFT" or "RIGHT" or "FULL" && w1 == "OUTER" && w2 == "JOIN") { clause = $"{w0} OUTER JOIN"; consumed = 3; return true; }
        if (w0 is "INNER" or "LEFT" or "RIGHT" or "FULL" or "CROSS" or "NATURAL" && w1 == "JOIN") { clause = $"{w0} JOIN"; consumed = 2; return true; }
        if (w0 == "GROUP" && w1 == "BY") { clause = "GROUP BY"; consumed = 2; return true; }
        if (w0 == "ORDER" && w1 == "BY") { clause = "ORDER BY"; consumed = 2; return true; }
        if (w0 == "START" && w1 == "WITH") { clause = "START WITH"; consumed = 2; return true; }
        if (w0 == "CONNECT" && w1 == "BY" && w2 == "NOCYCLE") { clause = "CONNECT BY NOCYCLE"; consumed = 3; return true; }
        if (w0 == "CONNECT" && w1 == "BY") { clause = "CONNECT BY"; consumed = 2; return true; }
        if (w0 == "UNION" && w1 == "ALL") { clause = "UNION ALL"; consumed = 2; return true; }
        if (w0 is "UNION" or "INTERSECT" or "MINUS" or "EXCEPT") { clause = w0; consumed = 1; return true; }
        if (w0 == "FETCH" && w1 is "FIRST" or "NEXT") { clause = $"FETCH {w1}"; consumed = 2; return true; }
        if (w0 == "FOR" && w1 == "UPDATE") { clause = "FOR UPDATE"; consumed = 2; return true; }
        if (w0 == "INSERT" && w1 == "INTO") { clause = "INSERT INTO"; consumed = 2; return true; }
        if (w0 == "DELETE" && w1 == "FROM") { clause = "DELETE FROM"; consumed = 2; return true; }
        if (w0 == "MERGE" && w1 == "INTO") { clause = "MERGE INTO"; consumed = 2; return true; }

        return false;
    }

    private static string RenderInlineExpression(List<SqlToken> tokens)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < tokens.Count; i++)
        {
            var tok = tokens[i];
            var prev = i > 0 ? tokens[i - 1] : null;
            var isAttr = prev?.Kind is SqlTokenKind.Dot or SqlTokenKind.AtSign;

            if (tok.Kind is SqlTokenKind.Dot or SqlTokenKind.AtSign or SqlTokenKind.OuterJoin or SqlTokenKind.Comma or SqlTokenKind.RParen)
            {
                sb.Append(tok.Value);
                continue;
            }

            if (tok.Kind == SqlTokenKind.LParen)
            {
                var spaceBefore = prev is not null &&
                                  (prev.Kind == SqlTokenKind.Operator || prev.Kind == SqlTokenKind.Comma ||
                                   (prev.Kind == SqlTokenKind.Word && KeywordsWithSpaceBeforeLParen.Contains(prev.Value)));
                if (spaceBefore && sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '(') sb.Append(' ');
                sb.Append('(');
                continue;
            }

            var text = tok.Kind == SqlTokenKind.Word && !isAttr && UpperKeywords.Contains(tok.Value)
                ? tok.Value.ToUpperInvariant()
                : tok.Value;

            if (sb.Length > 0 && sb[^1] != '(' && sb[^1] != '.' && sb[^1] != '@' && sb[^1] != ' ')
            {
                sb.Append(' ');
            }

            sb.Append(text);
        }

        return sb.ToString();
    }

    private static List<List<SqlToken>> SplitByTopLevelComma(List<SqlToken> tokens)
    {
        var parts = new List<List<SqlToken>>();
        var cur = new List<SqlToken>();
        var depth = 0;
        foreach (var t in tokens)
        {
            if (t.Kind == SqlTokenKind.LParen) depth++;
            else if (t.Kind == SqlTokenKind.RParen) depth = Math.Max(0, depth - 1);

            if (t.Kind == SqlTokenKind.Comma && depth == 0)
            {
                parts.Add(cur);
                cur = [];
            }
            else
            {
                cur.Add(t);
            }
        }
        if (cur.Count > 0) parts.Add(cur);
        return parts;
    }

    private static int FindMatchingRParen(List<SqlToken> tokens, int openIdx)
    {
        var depth = 0;
        for (var i = openIdx; i < tokens.Count; i++)
        {
            if (tokens[i].Kind == SqlTokenKind.LParen) depth++;
            else if (tokens[i].Kind == SqlTokenKind.RParen)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static void AppendLineIfNeeded(StringBuilder sb)
    {
        if (sb.Length == 0) return;
        while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
    }

    private static void AppendSpaced(StringBuilder sb, string text)
    {
        if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n' && sb[^1] != '(' && sb[^1] != '.' && sb[^1] != '@')
        {
            sb.Append(' ');
        }
        sb.Append(text);
    }

    private static bool CanStartSqlBlock(string line)
    {
        var trimmed = (line ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            MultilevelListEngine.ParseLine(trimmed).Kind != ListKind.None ||
            PortugueseLabelRegex().IsMatch(trimmed) ||
            HasUnquotedPortugueseAccent(trimmed))
        {
            return false;
        }

        var tokens = Tokenize(trimmed);
        var first = tokens.FirstOrDefault(t => t.Kind == SqlTokenKind.Word);
        if (first is null) return false;

        return first.Value.ToUpperInvariant() is
            "SELECT" or "WITH" or "INSERT" or "UPDATE" or "DELETE" or "MERGE" or "DECLARE" or "BEGIN" or "CREATE";
    }

    private static bool IsSqlContinuationLine(string line)
    {
        var trimmed = (line ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed) || HasUnquotedPortugueseAccent(trimmed)) return false;
        var tokens = Tokenize(trimmed);
        var first = tokens.FirstOrDefault(t => t.Kind == SqlTokenKind.Word);
        return first is not null && MajorClauseWords.Contains(first.Value);
    }

    private static bool IsValidSqlBlock(string candidate)
    {
        var tokens = Tokenize(candidate);
        var words = tokens.Where(t => t.Kind == SqlTokenKind.Word)
            .Select(t => t.Value.ToUpperInvariant())
            .ToHashSet();

        return (words.Contains("SELECT") && words.Contains("FROM")) ||
               (words.Contains("UPDATE") && words.Contains("SET")) ||
               (words.Contains("INSERT") && words.Contains("INTO") && (words.Contains("VALUES") || words.Contains("SELECT"))) ||
               (words.Contains("DELETE") && words.Contains("FROM")) ||
               (words.Contains("MERGE") && words.Contains("INTO") && words.Contains("USING")) ||
               (words.Contains("BEGIN") && words.Contains("END"));
    }

    private static bool HasUnquotedPortugueseAccent(string line)
    {
        var inSingle = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '\'') { inSingle = !inSingle; continue; }
            if (!inSingle && ch == '-' && i + 1 < line.Length && line[i + 1] == '-') break;
            if (!inSingle && ch > 127 && char.IsLetter(ch)) return true;
        }
        return false;
    }
}
