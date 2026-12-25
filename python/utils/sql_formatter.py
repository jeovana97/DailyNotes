"""
Formatador SQL Profissional baseado em análise léxica e sintática (foco em Oracle SQL).

Recursos:
- Lexer SQL/Oracle completo: preserva strings ('...'), Q-quoting Oracle (q'[...]'),
  identificadores entre aspas duplas ("..."), comentários (-- e /* */), hints Oracle (/*+ ... */),
  parâmetros/bind variables (:P_ID, &VAR, ?), operadores compostos ((+), ||, :=, =>, <=, >=, <>)
  e DBLinks (TABELA@LINK).
- Parser sintático por árvore de tokens/parênteses (sem substituições frágeis por regex):
  - Reconhece cláusulas multi-palavra (INNER JOIN, LEFT OUTER JOIN, GROUP BY, ORDER BY,
    ORDER SIBLINGS BY, START WITH, CONNECT BY, UNION ALL, FETCH FIRST, etc.).
  - Distingue corretamente `BETWEEN x AND y` de operadores lógicos `AND` em WHERE/ON/HAVING.
  - Preserva integralmente funções Oracle (DECODE, NVL, NVL2, TO_DATE, TO_CHAR, TRUNC,
    COALESCE, LISTAGG, ROW_NUMBER, etc.) sem alterar argumentos ou sintaxe.
  - Indenta recursivamente subconsultas (inline views, IN/EXISTS/escalar) e CTEs (WITH).
  - Suporta SELECT, INSERT, UPDATE, DELETE, MERGE, múltiplos comandos separados por ';'
    e preserva blocos PL/SQL sem corromper sua estrutura procedural.
- Padrão de alinhamento "River" (estilo Oracle SQL Developer / PL/SQL Developer):
    SELECT C.PEDIDO_ID,
           C.DT_EMISSAO,
           ROWID
      FROM CAPA_MOVIMENTO C
     WHERE C.PEDIDO_ID = 2536
- Detecção seletiva de blocos SQL dentro de anotações mistas, permitindo formatar
  apenas os comandos SQL sem tocar no texto comum, listas ou imagens ao redor.
"""

from dataclasses import dataclass, field
import re
from typing import Dict, List, Optional, Sequence, Tuple, Union


# Palavras-chave SQL padronizadas em MAIÚSCULAS (quando não precedidas por '.')
SQL_UPPER_KEYWORDS = frozenset({
    "SELECT", "DISTINCT", "ALL", "UNIQUE", "FROM", "WHERE", "AND", "OR", "NOT",
    "IN", "EXISTS", "BETWEEN", "LIKE", "ILIKE", "ESCAPE", "IS", "NULL", "TRUE", "FALSE",
    "AS", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "NATURAL",
    "GROUP", "ORDER", "BY", "SIBLINGS", "HAVING", "ASC", "DESC", "NULLS", "FIRST", "LAST",
    "UNION", "INTERSECT", "MINUS", "EXCEPT",
    "START", "WITH", "CONNECT", "NOCYCLE", "PRIOR", "RECURSIVE",
    "FETCH", "NEXT", "ROWS", "ROW", "ONLY", "PERCENT", "TIES", "OFFSET", "LIMIT", "TOP",
    "FOR", "UPDATE", "NOWAIT", "WAIT", "SKIP", "LOCKED", "OF",
    "INSERT", "INTO", "VALUES", "SET", "DELETE", "MERGE", "MATCHED", "WHEN", "THEN", "ELSE", "END", "CASE",
    "RETURNING", "BULK", "COLLECT", "OVER", "PARTITION", "RANGE", "UNBOUNDED", "PRECEDING", "FOLLOWING", "CURRENT",
    "WITHIN", "KEEP", "DENSE_RANK", "ROWNUM", "ROWID", "LEVEL", "DUAL",
    "SYSDATE", "SYSTIMESTAMP", "CURRENT_DATE", "CURRENT_TIMESTAMP",
    "CREATE", "ALTER", "DROP", "TRUNCATE", "REPLACE", "TABLE", "VIEW", "MATERIALIZED",
    "INDEX", "SEQUENCE", "SYNONYM", "PROCEDURE", "FUNCTION", "PACKAGE", "BODY", "TRIGGER",
    "COMMIT", "ROLLBACK", "SAVEPOINT", "BEGIN", "DECLARE", "EXCEPTION", "IF", "ELSIF", "LOOP", "WHILE",
    "RETURN", "EXIT", "CONTINUE", "OPEN", "CLOSE", "CURSOR", "PRAGMA", "RAISE",
})

# Palavras-chave que exigem espaço antes de '(' (diferenciando de chamadas de função como NVL(...) ou DECODE(...))
_KEYWORDS_WITH_SPACE_BEFORE_LPAREN = frozenset({
    "SELECT", "DISTINCT", "ALL", "FROM", "WHERE", "AND", "OR", "NOT", "IN", "EXISTS",
    "ON", "USING", "JOIN", "HAVING", "WHEN", "THEN", "ELSE", "CASE", "AS", "INTO",
    "VALUES", "SET", "UNION", "INTERSECT", "MINUS", "EXCEPT", "BY", "WITH", "OVER",
    "GROUP", "LIKE", "ILIKE", "BETWEEN", "IS", "CONNECT", "START", "PRIOR", "RETURNING",
    "IF", "ELSIF", "WHILE", "RETURN", "CHECK", "CONSTRAINT",
})

# Palavras-chave que precedem um sinal unário (+1, -1)
_UNARY_PREFIX_KEYWORDS = frozenset({
    "SELECT", "WHERE", "AND", "OR", "NOT", "ON", "HAVING", "WHEN", "THEN", "ELSE",
    "CASE", "IN", "BETWEEN", "SET", "VALUES", "RETURN", "BY", "OFFSET", "LIMIT",
    "LIKE", "IS", "PRIOR",
})

# Delimitadores pareados do Oracle Q-quoting literal: q'[...]', q'(...)', q'{...}', q'<...>'
_ORACLE_Q_CLOSERS: Dict[str, str] = {
    "[": "]",
    "(": ")",
    "{": "}",
    "<": ">",
}

# Largura do "rio" de alinhamento das cláusulas principais (SELECT = 6 chars + 1 espaço = coluna 7)
RIVER_WIDTH = 6

# Padrão rápido para rejeitar linhas de lista multinível / texto comum ao detectar blocos SQL em notas mistas
_RE_LIST_PREFIX = re.compile(r"^[ \t]*(?:(?:\d+\.)(?:\d+\.?)*|[•◦▪▫])[ \t]+")


@dataclass
class Token:
    kind: str
    value: str
    is_hint: bool = False


@dataclass
class ParenGroup:
    children: List[Union[Token, "ParenGroup"]] = field(default_factory=list)


Node = Union[Token, ParenGroup]


# ==============================================================================
# 1. LEXER SQL / ORACLE
# ==============================================================================


def tokenize_sql(sql: str) -> List[Token]:
    """
    Tokeniza uma string SQL/Oracle preservando integralmente comentários, hints,
    strings (inclusive Q-quotes Oracle), identificadores entre aspas duplas,
    bind variables, operador (+) e operadores compostos.
    """
    tokens: List[Token] = []
    n = len(sql)
    i = 0

    while i < n:
        ch = sql[i]

        # 1. Espaços em branco
        if ch.isspace():
            start = i
            while i < n and sql[i].isspace():
                i += 1
            tokens.append(Token("WS", sql[start:i]))
            continue

        # 2. Comentário de linha (-- ...)
        if ch == "-" and i + 1 < n and sql[i + 1] == "-":
            start = i
            while i < n and sql[i] != "\n":
                i += 1
            tokens.append(Token("LINE_COMMENT", sql[start:i]))
            continue

        # 3. Comentário de bloco (/* ... */) e Oracle Hint (/*+ ... */)
        if ch == "/" and i + 1 < n and sql[i + 1] == "*":
            start = i
            is_hint = (i + 2 < n and sql[i + 2] == "+")
            end_pos = sql.find("*/", i + 2)
            if end_pos == -1:
                i = n
            else:
                i = end_pos + 2
            tokens.append(Token("BLOCK_COMMENT", sql[start:i], is_hint=is_hint))
            continue

        # 4. Oracle Q-quoting literal: q'[...]' ou nq'[...]'
        if (
            ch in ("q", "Q")
            and i + 2 < n
            and sql[i + 1] == "'"
            and (i == 0 or not (sql[i - 1].isalnum() or sql[i - 1] in ("_", "$", "#")))
        ) or (
            ch in ("n", "N")
            and i + 3 < n
            and sql[i + 1] in ("q", "Q")
            and sql[i + 2] == "'"
            and (i == 0 or not (sql[i - 1].isalnum() or sql[i - 1] in ("_", "$", "#")))
        ):
            start = i
            q_offset = 2 if ch in ("q", "Q") else 3
            open_delim = sql[i + q_offset]
            close_delim = _ORACLE_Q_CLOSERS.get(open_delim, open_delim)
            end_seq = close_delim + "'"
            end_pos = sql.find(end_seq, i + q_offset + 1)
            if end_pos == -1:
                i = n
            else:
                i = end_pos + len(end_seq)
            tokens.append(Token("STRING", sql[start:i]))
            continue

        # 5. String literal com prefixo nacional N'...' ou padrão '...'
        if ch in ("n", "N") and i + 1 < n and sql[i + 1] == "'" and (
            i == 0 or not (sql[i - 1].isalnum() or sql[i - 1] in ("_", "$", "#"))
        ):
            start = i
            i += 2
            while i < n:
                if sql[i] == "'":
                    if i + 1 < n and sql[i + 1] == "'":
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            tokens.append(Token("STRING", sql[start:i]))
            continue

        if ch == "'":
            start = i
            i += 1
            while i < n:
                if sql[i] == "'":
                    if i + 1 < n and sql[i + 1] == "'":
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            tokens.append(Token("STRING", sql[start:i]))
            continue

        # 6. Identificador entre aspas duplas ("...")
        if ch == '"':
            start = i
            i += 1
            while i < n:
                if sql[i] == '"':
                    if i + 1 < n and sql[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
            tokens.append(Token("DQUOTED", sql[start:i]))
            continue

        # 7. Operador Oracle Outer Join (+)
        if ch == "(" and i + 2 < n and sql[i + 1] == "+" and sql[i + 2] == ")":
            tokens.append(Token("ORACLE_JOIN", "(+)"))
            i += 3
            continue

        # 8. Bind variables / parâmetros (:PARAM, :1, &VAR, &&VAR)
        if ch == ":" and i + 1 < n and (sql[i + 1].isalnum() or sql[i + 1] == "_"):
            start = i
            i += 1
            while i < n and (sql[i].isalnum() or sql[i] in ("_", "$", "#")):
                i += 1
            tokens.append(Token("PARAM", sql[start:i]))
            continue

        if ch == "&" and i + 1 < n and (sql[i + 1] == "&" or sql[i + 1].isalnum() or sql[i + 1] == "_"):
            start = i
            i += 1
            if i < n and sql[i] == "&":
                i += 1
            while i < n and (sql[i].isalnum() or sql[i] in ("_", "$", "#")):
                i += 1
            tokens.append(Token("PARAM", sql[start:i]))
            continue

        if ch == "?":
            tokens.append(Token("PARAM", "?"))
            i += 1
            continue

        # 9. Números (inteiros, decimais e notação científica)
        if ch.isdigit():
            start = i
            while i < n and sql[i].isdigit():
                i += 1
            if i + 1 < n and sql[i] == "." and sql[i + 1].isdigit():
                i += 1
                while i < n and sql[i].isdigit():
                    i += 1
            if i < n and sql[i] in ("e", "E"):
                j = i + 1
                if j < n and sql[j] in ("+", "-"):
                    j += 1
                if j < n and sql[j].isdigit():
                    i = j
                    while i < n and sql[i].isdigit():
                        i += 1
            tokens.append(Token("NUMBER", sql[start:i]))
            continue

        # 10. Operadores compostos de 2 caracteres
        if i + 1 < n:
            two = sql[i : i + 2]
            if two in ("||", ":=", "=>", "<>", "!=", "^=", "<=", ">=", "..", "::"):
                tokens.append(Token("OP", two))
                i += 2
                continue

        # 11. Pontuação estrutural
        if ch == "(":
            tokens.append(Token("LPAREN", "("))
            i += 1
            continue
        if ch == ")":
            tokens.append(Token("RPAREN", ")"))
            i += 1
            continue
        if ch == ",":
            tokens.append(Token("COMMA", ","))
            i += 1
            continue
        if ch == ";":
            tokens.append(Token("SEMI", ";"))
            i += 1
            continue
        if ch == ".":
            tokens.append(Token("DOT", "."))
            i += 1
            continue

        # 12. Palavras (keywords, funções e identificadores com suporte a $ e # do Oracle)
        if ch.isalpha() or ch == "_":
            start = i
            while i < n and (sql[i].isalnum() or sql[i] in ("_", "$", "#")):
                i += 1
            tokens.append(Token("WORD", sql[start:i]))
            continue

        # 13. Operadores simples e demais símbolos
        tokens.append(Token("OP", ch))
        i += 1

    return tokens


# ==============================================================================
# 2. ÁRVORE SINTÁTICA DE PARÊNTESES E UTILITÁRIOS DE PARSER
# ==============================================================================


def _build_node_tree(tokens: Sequence[Token]) -> List[Node]:
    """Agrupa parênteses balanceados em nós `ParenGroup`, descartando tokens de espaço."""
    stack: List[List[Node]] = [[]]
    for tok in tokens:
        if tok.kind == "WS":
            continue
        if tok.kind == "LPAREN":
            new_children: List[Node] = []
            stack[-1].append(ParenGroup(new_children))
            stack.append(new_children)
        elif tok.kind == "RPAREN":
            if len(stack) > 1:
                stack.pop()
            else:
                # Parêntese de fechamento sem abertura: preserva sem perder caractere
                stack[-1].append(tok)
        else:
            stack[-1].append(tok)
    return stack[0]


def _is_comment_node(node: Node) -> bool:
    return isinstance(node, Token) and node.kind in ("LINE_COMMENT", "BLOCK_COMMENT")


def _first_significant_token(nodes: Sequence[Node]) -> Optional[Token]:
    for node in nodes:
        if isinstance(node, Token) and not _is_comment_node(node):
            return node
    return None


def _is_word(node: Node, expected_upper: str) -> bool:
    return isinstance(node, Token) and node.kind == "WORD" and node.value.upper() == expected_upper


def _is_subquery_group(group: ParenGroup) -> bool:
    first = _first_significant_token(group.children)
    return bool(first and first.kind == "WORD" and first.value.upper() in ("SELECT", "WITH"))


def _split_top_level_statements(nodes: Sequence[Node]) -> List[Tuple[List[Node], bool]]:
    """Separa múltiplos comandos SQL por ';' no nível 0, preservando se cada um termina com ';'."""
    statements: List[Tuple[List[Node], bool]] = []
    cur: List[Node] = []
    for node in nodes:
        if isinstance(node, Token) and node.kind == "SEMI":
            if cur:
                statements.append((cur, True))
                cur = []
        else:
            cur.append(node)
    if cur:
        statements.append((cur, False))
    return statements


def _split_by_comma(nodes: Sequence[Node]) -> List[List[Node]]:
    """Divide uma lista de nós pelas vírgulas no nível atual (ignorando vírgulas em parênteses)."""
    parts: List[List[Node]] = []
    cur: List[Node] = []
    for node in nodes:
        if isinstance(node, Token) and node.kind == "COMMA":
            parts.append(cur)
            cur = []
        else:
            cur.append(node)
    if cur or parts:
        parts.append(cur)
    return parts


def _normalize_word(word: str, after_dot: bool = False) -> str:
    """Converte keywords SQL para MAIÚSCULAS preservando nomes de colunas após '.' e identificadores."""
    if after_dot:
        return word
    upper = word.upper()
    if upper in SQL_UPPER_KEYWORDS:
        return upper
    return word


def _match_multi_word(nodes: Sequence[Node], idx: int, seq: Tuple[str, ...]) -> int:
    """
    Se os próximos tokens WORD (pulando comentários apenas se não quebrarem a frase) a partir de `idx`
    casarem exatamente com `seq`, retorna o número de nós consumidos; caso contrário retorna 0.
    """
    n = len(nodes)
    if idx + len(seq) > n:
        return 0
    for offset, expected in enumerate(seq):
        if not _is_word(nodes[idx + offset], expected):
            return 0
    return len(seq)


# Cláusulas principais de SELECT (ordenadas da mais longa para a mais curta para match guloso)
_SELECT_CLAUSE_SPECS: List[Tuple[Tuple[str, ...], str]] = [
    (("LEFT", "OUTER", "JOIN"), "LEFT OUTER JOIN"),
    (("RIGHT", "OUTER", "JOIN"), "RIGHT OUTER JOIN"),
    (("FULL", "OUTER", "JOIN"), "FULL OUTER JOIN"),
    (("ORDER", "SIBLINGS", "BY"), "ORDER SIBLINGS BY"),
    (("CONNECT", "BY", "NOCYCLE"), "CONNECT BY NOCYCLE"),
    (("INNER", "JOIN"), "INNER JOIN"),
    (("LEFT", "JOIN"), "LEFT JOIN"),
    (("RIGHT", "JOIN"), "RIGHT JOIN"),
    (("FULL", "JOIN"), "FULL JOIN"),
    (("CROSS", "JOIN"), "CROSS JOIN"),
    (("NATURAL", "JOIN"), "NATURAL JOIN"),
    (("GROUP", "BY"), "GROUP BY"),
    (("ORDER", "BY"), "ORDER BY"),
    (("START", "WITH"), "START WITH"),
    (("CONNECT", "BY"), "CONNECT BY"),
    (("FOR", "UPDATE"), "FOR UPDATE"),
    (("FETCH", "FIRST"), "FETCH FIRST"),
    (("FETCH", "NEXT"), "FETCH NEXT"),
    (("SELECT",), "SELECT"),
    (("INTO",), "INTO"),
    (("FROM",), "FROM"),
    (("JOIN",), "JOIN"),
    (("ON",), "ON"),
    (("USING",), "USING"),
    (("WHERE",), "WHERE"),
    (("HAVING",), "HAVING"),
    (("OFFSET",), "OFFSET"),
    (("LIMIT",), "LIMIT"),
]

_SET_OP_SPECS: List[Tuple[Tuple[str, ...], str]] = [
    (("UNION", "ALL"), "UNION ALL"),
    (("UNION",), "UNION"),
    (("INTERSECT",), "INTERSECT"),
    (("MINUS",), "MINUS"),
    (("EXCEPT",), "EXCEPT"),
]


def _align_clause_label(label: str, base_indent: int) -> str:
    """
    Aplica alinhamento "River" à direita na largura de 6 caracteres (padrão Oracle):
    - SELECT (6) -> 'SELECT'
    - FROM   (4) -> '  FROM'
    - WHERE  (5) -> ' WHERE'
    - HAVING (6) -> 'HAVING'
    - AND    (3) -> '   AND'
    - OR     (2) -> '    OR'
    - ON     (2) -> '    ON'
    - SET    (3) -> '   SET'
    - Cláusulas > 6 chars (ex.: INNER JOIN, LEFT JOIN, GROUP BY, ORDER BY):
      recuadas em base_indent + 2 para JOINs ou alinhadas limpamente a partir de base_indent.
    """
    pad = " " * base_indent
    if len(label) <= RIVER_WIDTH:
        return pad + (" " * (RIVER_WIDTH - len(label))) + label
    if label.endswith("JOIN"):
        return pad + "  " + label
    return pad + label


# ==============================================================================
# 3. FORMATAÇÃO DE EXPRESSÕES E SUBCONSULTAS
# ==============================================================================


def _format_expr_nodes(
    nodes: Sequence[Node],
    base_indent: int,
    preserve_line_comments: bool = True,
) -> str:
    """
    Formata uma expressão SQL (campo do SELECT, tabela, condição, chamada de função Oracle,
    expressão CASE ou subconsulta aninhada) preservando 100% da sintaxe e lógica original.
    """
    parts: List[str] = []
    prev_node: Optional[Node] = None
    prev_was_dot_or_at = False
    prev_was_unary_sign = False
    n = len(nodes)

    for i, node in enumerate(nodes):
        next_node = nodes[i + 1] if i + 1 < n else None

        if isinstance(node, ParenGroup):
            need_space = False
            if prev_node is not None:
                if isinstance(prev_node, Token):
                    if prev_node.kind == "WORD":
                        # Funções Oracle (NVL, DECODE, TO_DATE, TRUNC...) ficam coladas ao '('
                        # Keywords de controle (IN, EXISTS, WHERE, AND, FROM...) levam espaço antes de '('
                        need_space = prev_node.value.upper() in _KEYWORDS_WITH_SPACE_BEFORE_LPAREN
                    elif prev_node.kind in ("OP", "COMMA", "BLOCK_COMMENT", "LINE_COMMENT"):
                        need_space = prev_node.value not in (".", "@")
                    elif prev_node.kind == "ORACLE_JOIN":
                        need_space = True
                elif isinstance(prev_node, ParenGroup):
                    need_space = True

            if _is_subquery_group(node):
                sub_indent = base_indent + RIVER_WIDTH + 1
                sub_sql = _format_statement_nodes(node.children, base_indent=sub_indent)
                sub_pad = " " * sub_indent
                if need_space:
                    parts.append(" ")
                parts.append(f"(\n{sub_sql}\n{sub_pad})")
            else:
                inner = _format_expr_nodes(node.children, base_indent=base_indent)
                if need_space:
                    parts.append(" ")
                parts.append(f"({inner})")

            prev_node = node
            prev_was_dot_or_at = False
            prev_was_unary_sign = False
            continue

        # Token individual
        tok = node

        if tok.kind == "LINE_COMMENT":
            if parts and not parts[-1].endswith((" ", "\n")):
                parts.append(" ")
            parts.append(tok.value.rstrip())
            if preserve_line_comments and next_node is not None:
                parts.append("\n" + " " * (base_indent + RIVER_WIDTH + 1))
            prev_node = tok
            prev_was_dot_or_at = False
            prev_was_unary_sign = False
            continue

        if tok.kind == "BLOCK_COMMENT":
            if parts and not parts[-1].endswith((" ", "\n", "(")):
                parts.append(" ")
            parts.append(tok.value)
            prev_node = tok
            prev_was_dot_or_at = False
            prev_was_unary_sign = False
            continue

        if tok.kind == "DOT":
            parts.append(".")
            prev_node = tok
            prev_was_dot_or_at = True
            prev_was_unary_sign = False
            continue

        if tok.kind == "ORACLE_JOIN":
            # Operador Oracle (+) sempre colado ao identificador à esquerda
            parts.append("(+)")
            prev_node = tok
            prev_was_dot_or_at = False
            prev_was_unary_sign = False
            continue

        if tok.kind == "COMMA":
            parts.append(",")
            prev_node = tok
            prev_was_dot_or_at = False
            prev_was_unary_sign = False
            continue

        if tok.kind == "OP" and tok.value == "@":
            parts.append("@")
            prev_node = tok
            prev_was_dot_or_at = True
            prev_was_unary_sign = False
            continue

        # Operador unário '+' ou '-' (ex.: -1, NVL(X, -1), = -5)
        if tok.kind == "OP" and tok.value in ("+", "-"):
            is_unary = (
                prev_node is None
                or (
                    isinstance(prev_node, Token)
                    and (
                        prev_node.kind in ("OP", "COMMA")
                        or (prev_node.kind == "WORD" and prev_node.value.upper() in _UNARY_PREFIX_KEYWORDS)
                    )
                )
            )
            if is_unary:
                if parts and not parts[-1].endswith((" ", "\n", "(")):
                    parts.append(" ")
                parts.append(tok.value)
                prev_node = tok
                prev_was_dot_or_at = False
                prev_was_unary_sign = True
                continue

        # Decide espaço antes do token atual
        need_space = False
        if (
            parts
            and not parts[-1].endswith((" ", "\n", "("))
            and not prev_was_dot_or_at
            and not prev_was_unary_sign
        ):
            need_space = True

        if need_space:
            parts.append(" ")

        if tok.kind == "WORD":
            # Se o próximo nó for ParenGroup e o token não for keyword de controle, é chamada de função
            is_func_call = (
                isinstance(next_node, ParenGroup)
                and tok.value.upper() not in _KEYWORDS_WITH_SPACE_BEFORE_LPAREN
            )
            if prev_was_dot_or_at:
                parts.append(tok.value)
            elif is_func_call:
                # Preserva funções Oracle/customizadas exatamente como escritas (ex.: DECODE, NVL, TO_DATE, TRUNC)
                parts.append(tok.value)
            else:
                parts.append(_normalize_word(tok.value, after_dot=False))
        else:
            parts.append(tok.value)

        prev_node = tok
        prev_was_dot_or_at = False
        prev_was_unary_sign = False

    return "".join(parts).strip()


def _split_boolean_conditions(nodes: Sequence[Node]) -> List[Tuple[Optional[str], List[Node]]]:
    """
    Divide uma cláusula condicional (WHERE / ON / HAVING) pelos operadores lógicos
    AND e OR no nível 0, respeitando:
    - Parênteses (já agrupados em ParenGroup);
    - Expressões `BETWEEN <expr1> AND <expr2>` (o AND do BETWEEN NÃO quebra linha!).
    Retorna lista de `(operador_ou_None, lista_de_nos)`.
    """
    result: List[Tuple[Optional[str], List[Node]]] = []
    cur: List[Node] = []
    cur_op: Optional[str] = None
    in_between = False
    case_depth = 0

    for node in nodes:
        if _is_word(node, "CASE"):
            case_depth += 1
            cur.append(node)
            continue
        if _is_word(node, "END") and case_depth > 0:
            case_depth -= 1
            cur.append(node)
            continue

        if case_depth == 0:
            if _is_word(node, "BETWEEN"):
                in_between = True
                cur.append(node)
                continue
            if _is_word(node, "AND"):
                if in_between:
                    in_between = False
                    cur.append(node)
                    continue
                if cur:
                    result.append((cur_op, cur))
                    cur = []
                cur_op = "AND"
                continue
            if _is_word(node, "OR"):
                in_between = False
                if cur:
                    result.append((cur_op, cur))
                    cur = []
                cur_op = "OR"
                continue

        cur.append(node)

    if cur or not result:
        result.append((cur_op, cur))
    return result


def _format_conditions_clause(
    clause_label: str,
    nodes: Sequence[Node],
    base_indent: int,
) -> List[str]:
    """Formata WHERE / ON / HAVING com alinhamento River de AND / OR."""
    conds = _split_boolean_conditions(nodes)
    lines: List[str] = []
    first_prefix = _align_clause_label(clause_label, base_indent)

    for idx, (op, cond_nodes) in enumerate(conds):
        expr = _format_expr_nodes(cond_nodes, base_indent=base_indent)
        if idx == 0:
            lines.append(f"{first_prefix} {expr}" if expr else first_prefix)
        else:
            op_prefix = _align_clause_label(op or "AND", base_indent)
            lines.append(f"{op_prefix} {expr}" if expr else op_prefix)
    return lines


def _attach_trailing_line_comments(items: List[List[Node]]) -> List[List[Node]]:
    """
    Quando um comentário `-- ...` aparece imediatamente após a vírgula de um item,
    mantém-no associado adequadamente sem gerar itens vazios espúrios.
    """
    return [it for it in items if it]


# ==============================================================================
# 4. FORMATADORES POR TIPO DE INSTRUÇÃO (SELECT, WITH, UPDATE, DELETE, INSERT)
# ==============================================================================


def _split_select_clauses(nodes: Sequence[Node]) -> List[Tuple[str, List[Node]]]:
    """
    Divide um único ramo SELECT em pares `(NOME_CLAUSULA, nos_da_clausula)` no nível 0,
    respeitando blocos `CASE ... END` e parênteses já agrupados.
    """
    clauses: List[Tuple[str, List[Node]]] = []
    cur_name: Optional[str] = None
    cur_nodes: List[Node] = []
    case_depth = 0
    i = 0
    n = len(nodes)

    while i < n:
        node = nodes[i]
        if _is_word(node, "CASE"):
            case_depth += 1
            cur_nodes.append(node)
            i += 1
            continue
        if _is_word(node, "END") and case_depth > 0:
            case_depth -= 1
            cur_nodes.append(node)
            i += 1
            continue

        matched_name: Optional[str] = None
        consumed = 0
        if case_depth == 0:
            for seq, cname in _SELECT_CLAUSE_SPECS:
                c = _match_multi_word(nodes, i, seq)
                if c > 0:
                    # `ORDER BY` dentro de `WITHIN GROUP (ORDER BY ...)` já está em ParenGroup,
                    # e `SELECT` só abre nova cláusula se ainda não temos cláusula atual
                    if cname == "SELECT" and cur_name is not None:
                        continue
                    # Evita confundir `FROM` dentro de `EXTRACT(YEAR FROM x)` (já está em ParenGroup)
                    # ou `TRIM(BOTH ' ' FROM x)` (já está em ParenGroup)
                    matched_name = cname
                    consumed = c
                    break

        if matched_name is not None:
            if cur_name is not None:
                clauses.append((cur_name, cur_nodes))
            elif cur_nodes:
                # Comentários anteriores ao SELECT
                clauses.append(("_LEADING_", cur_nodes))
            cur_name = matched_name
            cur_nodes = []
            i += consumed
            continue

        cur_nodes.append(node)
        i += 1

    if cur_name is not None:
        clauses.append((cur_name, cur_nodes))
    elif cur_nodes:
        clauses.append(("_RAW_", cur_nodes))

    return clauses


def _format_single_select(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata um único ramo SELECT com River Alignment estilo Oracle."""
    clauses = _split_select_clauses(nodes)
    lines: List[str] = []
    river_pad = " " * (base_indent + RIVER_WIDTH + 1)
    base_pad = " " * base_indent

    for cname, cnodes in clauses:
        if cname == "_LEADING_":
            for c in cnodes:
                if isinstance(c, Token):
                    lines.append(f"{base_pad}{c.value.rstrip()}")
            continue

        if cname == "_RAW_":
            lines.append(f"{base_pad}{_format_expr_nodes(cnodes, base_indent=base_indent)}")
            continue

        if cname == "SELECT":
            # Extrai hints Oracle (/*+ ... */) e modificadores (DISTINCT / ALL / UNIQUE) do início
            mod_tokens: List[str] = []
            pos = 0
            while pos < len(cnodes):
                nd = cnodes[pos]
                if isinstance(nd, Token) and nd.kind == "BLOCK_COMMENT" and nd.is_hint:
                    mod_tokens.append(nd.value)
                    pos += 1
                elif isinstance(nd, Token) and nd.kind == "WORD" and nd.value.upper() in ("DISTINCT", "ALL", "UNIQUE"):
                    mod_tokens.append(nd.value.upper())
                    pos += 1
                else:
                    break

            select_items = _attach_trailing_line_comments(_split_by_comma(cnodes[pos:]))
            select_prefix = _align_clause_label("SELECT", base_indent)
            if mod_tokens:
                mod_str = " ".join(mod_tokens) + " "
            else:
                mod_str = ""

            if not select_items:
                lines.append(f"{select_prefix} {mod_str}".rstrip())
            else:
                total = len(select_items)
                for idx_item, item_nodes in enumerate(select_items):
                    # Separa eventual comentário de fim de linha após a expressão para mantê-lo após a vírgula
                    trailing_comment = ""
                    expr_part = list(item_nodes)
                    if expr_part and isinstance(expr_part[-1], Token) and expr_part[-1].kind == "LINE_COMMENT":
                        trailing_comment = " " + expr_part.pop().value.rstrip()

                    expr_str = _format_expr_nodes(expr_part, base_indent=base_indent)
                    comma = "," if idx_item < total - 1 else ""
                    if idx_item == 0:
                        lines.append(f"{select_prefix} {mod_str}{expr_str}{comma}{trailing_comment}")
                    else:
                        lines.append(f"{river_pad}{expr_str}{comma}{trailing_comment}")
            continue

        if cname == "FROM":
            from_items = _attach_trailing_line_comments(_split_by_comma(cnodes))
            from_prefix = _align_clause_label("FROM", base_indent)
            if not from_items:
                lines.append(from_prefix)
            else:
                total = len(from_items)
                for idx_t, t_nodes in enumerate(from_items):
                    expr_str = _format_expr_nodes(t_nodes, base_indent=base_indent)
                    comma = "," if idx_t < total - 1 else ""
                    if idx_t == 0:
                        lines.append(f"{from_prefix} {expr_str}{comma}")
                    else:
                        lines.append(f"{river_pad}{expr_str}{comma}")
            continue

        if cname in ("WHERE", "ON", "HAVING"):
            lines.extend(_format_conditions_clause(cname, cnodes, base_indent=base_indent))
            continue

        if cname in ("GROUP BY", "ORDER BY", "ORDER SIBLINGS BY"):
            items = _attach_trailing_line_comments(_split_by_comma(cnodes))
            # Alinhamento elegante: " GROUP BY " (ou " ORDER BY ") com itens seguintes alinhados ao 1º item
            if cname in ("GROUP BY", "ORDER BY"):
                lbl = f"{base_pad} {cname}"
            else:
                lbl = f"{base_pad}{cname}"
            cont_pad = " " * (len(lbl) + 1)
            if not items:
                lines.append(lbl)
            else:
                total = len(items)
                for idx_it, it_nodes in enumerate(items):
                    expr_str = _format_expr_nodes(it_nodes, base_indent=base_indent)
                    comma = "," if idx_it < total - 1 else ""
                    if idx_it == 0:
                        lines.append(f"{lbl} {expr_str}{comma}")
                    else:
                        lines.append(f"{cont_pad}{expr_str}{comma}")
            continue

        if cname.endswith("JOIN"):
            join_prefix = _align_clause_label(cname, base_indent)
            expr_str = _format_expr_nodes(cnodes, base_indent=base_indent)
            lines.append(f"{join_prefix} {expr_str}" if expr_str else join_prefix)
            continue

        # Demais cláusulas (INTO, USING, START WITH, CONNECT BY, FETCH FIRST/NEXT, OFFSET, LIMIT, FOR UPDATE)
        lbl = _align_clause_label(cname, base_indent)
        expr_str = _format_expr_nodes(cnodes, base_indent=base_indent)
        lines.append(f"{lbl} {expr_str}" if expr_str else lbl)

    return "\n".join(lines)


def _format_select_with_set_ops(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata consultas SELECT possivelmente combinadas com UNION / UNION ALL / INTERSECT / MINUS."""
    branches: List[Tuple[Optional[str], List[Node]]] = []
    cur: List[Node] = []
    cur_op: Optional[str] = None
    i = 0
    n = len(nodes)

    while i < n:
        matched_op: Optional[str] = None
        consumed = 0
        for seq, op_name in _SET_OP_SPECS:
            c = _match_multi_word(nodes, i, seq)
            if c > 0:
                matched_op = op_name
                consumed = c
                break
        if matched_op is not None:
            branches.append((cur_op, cur))
            cur = []
            cur_op = matched_op
            i += consumed
            continue
        cur.append(nodes[i])
        i += 1
    branches.append((cur_op, cur))

    pad = " " * base_indent
    out_parts: List[str] = []
    for op_name, branch_nodes in branches:
        if op_name is not None:
            out_parts.append(f"{pad}{op_name}")
        out_parts.append(_format_single_select(branch_nodes, base_indent=base_indent))
    return "\n".join(out_parts)


def _format_with_cte(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata consultas com CTE: WITH cte1 AS (SELECT ...), cte2 AS (SELECT ...) SELECT ..."""
    pad = " " * base_indent
    i = 0
    n = len(nodes)

    # Pula comentários iniciais e consome WITH [RECURSIVE]
    leading_comments: List[str] = []
    while i < n and _is_comment_node(nodes[i]):
        leading_comments.append(f"{pad}{nodes[i].value.rstrip()}")  # type: ignore[union-attr]
        i += 1

    if i >= n or not _is_word(nodes[i], "WITH"):
        return _format_select_with_set_ops(nodes, base_indent=base_indent)
    i += 1

    with_kw = "WITH"
    if i < n and _is_word(nodes[i], "RECURSIVE"):
        with_kw = "WITH RECURSIVE"
        i += 1

    cte_blocks: List[str] = []
    while i < n:
        # Coleta nome da CTE e eventual lista de colunas até AS
        header_nodes: List[Node] = []
        while i < n and not _is_word(nodes[i], "AS"):
            header_nodes.append(nodes[i])
            i += 1
        if i >= n or not _is_word(nodes[i], "AS"):
            # Estrutura inesperada: fallback seguro
            return _format_select_with_set_ops(nodes, base_indent=base_indent)
        i += 1  # consome AS

        if i >= n or not isinstance(nodes[i], ParenGroup):
            return _format_select_with_set_ops(nodes, base_indent=base_indent)
        cte_group = nodes[i]
        i += 1

        cte_name = _format_expr_nodes(header_nodes, base_indent=base_indent)
        sub_indent = base_indent + 5
        sub_sql = _format_statement_nodes(cte_group.children, base_indent=sub_indent)

        is_first = len(cte_blocks) == 0
        prefix = f"{pad}{with_kw} " if is_first else f"{pad}     "

        # Verifica se há outra CTE após vírgula
        has_more = i < n and isinstance(nodes[i], Token) and nodes[i].kind == "COMMA"
        if has_more:
            i += 1
            cte_blocks.append(f"{prefix}{cte_name} AS (\n{sub_sql}\n{pad}),")
        else:
            cte_blocks.append(f"{prefix}{cte_name} AS (\n{sub_sql}\n{pad})")
            break

    main_nodes = nodes[i:]
    main_sql = _format_statement_nodes(main_nodes, base_indent=base_indent) if main_nodes else ""

    lines = leading_comments + cte_blocks
    if main_sql:
        lines.append(main_sql)
    return "\n".join(lines)


def _format_update(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata comandos UPDATE ... SET ... WHERE ... no padrão River Alignment."""
    pad = " " * base_indent
    river_pad = " " * (base_indent + RIVER_WIDTH + 1)

    target_nodes: List[Node] = []
    set_nodes: List[Node] = []
    where_nodes: List[Node] = []
    returning_nodes: List[Node] = []
    leading_comments: List[str] = []

    section = "LEADING"
    i = 0
    n = len(nodes)
    while i < n:
        nd = nodes[i]
        if section == "LEADING" and _is_comment_node(nd):
            leading_comments.append(f"{pad}{nd.value.rstrip()}")  # type: ignore[union-attr]
            i += 1
            continue
        if section == "LEADING" and _is_word(nd, "UPDATE"):
            section = "TARGET"
            i += 1
            continue
        if section == "TARGET" and _is_word(nd, "SET"):
            section = "SET"
            i += 1
            continue
        if section in ("TARGET", "SET") and _is_word(nd, "WHERE"):
            section = "WHERE"
            i += 1
            continue
        if section in ("SET", "WHERE") and _is_word(nd, "RETURNING"):
            section = "RETURNING"
            i += 1
            continue

        if section == "TARGET":
            target_nodes.append(nd)
        elif section == "SET":
            set_nodes.append(nd)
        elif section == "WHERE":
            where_nodes.append(nd)
        elif section == "RETURNING":
            returning_nodes.append(nd)
        i += 1

    lines: List[str] = list(leading_comments)
    target_str = _format_expr_nodes(target_nodes, base_indent=base_indent)
    lines.append(f"{pad}UPDATE {target_str}".rstrip())

    if set_nodes:
        set_prefix = _align_clause_label("SET", base_indent)
        assignments = _attach_trailing_line_comments(_split_by_comma(set_nodes))
        total = len(assignments)
        for idx_a, a_nodes in enumerate(assignments):
            expr_str = _format_expr_nodes(a_nodes, base_indent=base_indent)
            comma = "," if idx_a < total - 1 else ""
            if idx_a == 0:
                lines.append(f"{set_prefix} {expr_str}{comma}")
            else:
                lines.append(f"{river_pad}{expr_str}{comma}")

    if where_nodes:
        lines.extend(_format_conditions_clause("WHERE", where_nodes, base_indent=base_indent))

    if returning_nodes:
        ret_str = _format_expr_nodes(returning_nodes, base_indent=base_indent)
        lines.append(f"{pad}RETURNING {ret_str}")

    return "\n".join(lines)


def _format_delete(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata comandos DELETE [FROM] ... WHERE ... no padrão River Alignment."""
    pad = " " * base_indent
    leading_comments: List[str] = []
    target_nodes: List[Node] = []
    where_nodes: List[Node] = []
    returning_nodes: List[Node] = []

    section = "LEADING"
    has_from = False
    i = 0
    n = len(nodes)
    while i < n:
        nd = nodes[i]
        if section == "LEADING" and _is_comment_node(nd):
            leading_comments.append(f"{pad}{nd.value.rstrip()}")  # type: ignore[union-attr]
            i += 1
            continue
        if section == "LEADING" and _is_word(nd, "DELETE"):
            section = "AFTER_DELETE"
            i += 1
            continue
        if section == "AFTER_DELETE":
            if _is_word(nd, "FROM"):
                has_from = True
                section = "TARGET"
                i += 1
                continue
            section = "TARGET"
        if section == "TARGET" and _is_word(nd, "WHERE"):
            section = "WHERE"
            i += 1
            continue
        if section in ("TARGET", "WHERE") and _is_word(nd, "RETURNING"):
            section = "RETURNING"
            i += 1
            continue

        if section == "TARGET":
            target_nodes.append(nd)
        elif section == "WHERE":
            where_nodes.append(nd)
        elif section == "RETURNING":
            returning_nodes.append(nd)
        i += 1

    lines: List[str] = list(leading_comments)
    target_str = _format_expr_nodes(target_nodes, base_indent=base_indent)
    kw = "DELETE FROM" if has_from else "DELETE"
    lines.append(f"{pad}{kw} {target_str}".rstrip())

    if where_nodes:
        lines.extend(_format_conditions_clause("WHERE", where_nodes, base_indent=base_indent))

    if returning_nodes:
        ret_str = _format_expr_nodes(returning_nodes, base_indent=base_indent)
        lines.append(f"{pad}RETURNING {ret_str}")

    return "\n".join(lines)


def _format_insert(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata comandos INSERT INTO tabela (cols...) VALUES (...) ou INSERT INTO ... SELECT ..."""
    pad = " " * base_indent
    river_pad = " " * (base_indent + RIVER_WIDTH + 1)
    leading_comments: List[str] = []

    i = 0
    n = len(nodes)
    while i < n and _is_comment_node(nodes[i]):
        leading_comments.append(f"{pad}{nodes[i].value.rstrip()}")  # type: ignore[union-attr]
        i += 1

    # Localiza VALUES ou SELECT no nível 0
    split_idx: Optional[int] = None
    split_kind: Optional[str] = None
    for j in range(i, n):
        if _is_word(nodes[j], "VALUES"):
            split_idx = j
            split_kind = "VALUES"
            break
        if _is_word(nodes[j], "SELECT") or _is_word(nodes[j], "WITH"):
            split_idx = j
            split_kind = "SELECT"
            break

    if split_idx is None:
        return "\n".join(leading_comments + [f"{pad}{_format_expr_nodes(nodes[i:], base_indent=base_indent)}"])

    head_nodes = list(nodes[i:split_idx])
    tail_nodes = list(nodes[split_idx:])
    lines: List[str] = list(leading_comments)

    # Formata cabeçalho INSERT INTO tabela (col1, col2, ...)
    col_group: Optional[ParenGroup] = None
    if head_nodes and isinstance(head_nodes[-1], ParenGroup):
        col_group = head_nodes.pop()

    head_str = _format_expr_nodes(head_nodes, base_indent=base_indent)
    if col_group is not None:
        cols = _attach_trailing_line_comments(_split_by_comma(col_group.children))
        if len(cols) >= 3:
            lines.append(f"{pad}{head_str} (")
            for idx_c, c_nodes in enumerate(cols):
                c_str = _format_expr_nodes(c_nodes, base_indent=base_indent)
                comma = "," if idx_c < len(cols) - 1 else ""
                lines.append(f"{river_pad}{c_str}{comma}")
            lines.append(f"{pad})")
        else:
            cols_str = _format_expr_nodes(col_group.children, base_indent=base_indent)
            lines.append(f"{pad}{head_str} ({cols_str})")
    else:
        lines.append(f"{pad}{head_str}")

    if split_kind == "SELECT":
        lines.append(_format_statement_nodes(tail_nodes, base_indent=base_indent))
    else:
        # VALUES (...)
        val_rest = tail_nodes[1:]
        if len(val_rest) == 1 and isinstance(val_rest[0], ParenGroup):
            vals = _attach_trailing_line_comments(_split_by_comma(val_rest[0].children))
            if len(vals) >= 3:
                lines.append(f"{pad}VALUES (")
                for idx_v, v_nodes in enumerate(vals):
                    v_str = _format_expr_nodes(v_nodes, base_indent=base_indent)
                    comma = "," if idx_v < len(vals) - 1 else ""
                    lines.append(f"{river_pad}{v_str}{comma}")
                lines.append(f"{pad})")
            else:
                v_str = _format_expr_nodes(val_rest[0].children, base_indent=base_indent)
                lines.append(f"{pad}VALUES ({v_str})")
        else:
            lines.append(f"{pad}VALUES {_format_expr_nodes(val_rest, base_indent=base_indent)}")

    return "\n".join(lines)


_MERGE_CLAUSE_SPECS: List[Tuple[Tuple[str, ...], str]] = [
    (("WHEN", "NOT", "MATCHED", "THEN"), "WHEN NOT MATCHED THEN"),
    (("WHEN", "MATCHED", "THEN"), "WHEN MATCHED THEN"),
    (("MERGE", "INTO"), "MERGE INTO"),
    (("USING",), "USING"),
    (("ON",), "ON"),
]


def _format_merge(nodes: Sequence[Node], base_indent: int) -> str:
    """Formata comandos Oracle MERGE INTO ... USING ... ON ... WHEN MATCHED / NOT MATCHED."""
    pad = " " * base_indent
    sub_indent = base_indent + 2
    clauses: List[Tuple[str, List[Node]]] = []
    cur_name: Optional[str] = None
    cur_nodes: List[Node] = []
    i = 0
    n = len(nodes)

    while i < n:
        matched: Optional[str] = None
        consumed = 0
        for seq, cname in _MERGE_CLAUSE_SPECS:
            c = _match_multi_word(nodes, i, seq)
            if c > 0:
                matched = cname
                consumed = c
                break
        if matched is not None:
            if cur_name is not None:
                clauses.append((cur_name, cur_nodes))
            elif cur_nodes:
                clauses.append(("_LEADING_", cur_nodes))
            cur_name = matched
            cur_nodes = []
            i += consumed
            continue
        cur_nodes.append(nodes[i])
        i += 1

    if cur_name is not None:
        clauses.append((cur_name, cur_nodes))
    elif cur_nodes:
        clauses.append(("_RAW_", cur_nodes))

    lines: List[str] = []
    for cname, cnodes in clauses:
        if cname == "_LEADING_":
            for c in cnodes:
                if isinstance(c, Token):
                    lines.append(f"{pad}{c.value.rstrip()}")
        elif cname in ("WHEN MATCHED THEN", "WHEN NOT MATCHED THEN"):
            lines.append(f"{pad}{cname}")
            if cnodes:
                first_sub = _first_significant_token(cnodes)
                if first_sub and first_sub.kind == "WORD" and first_sub.value.upper() == "UPDATE":
                    lines.append(_format_update(cnodes, base_indent=sub_indent))
                elif first_sub and first_sub.kind == "WORD" and first_sub.value.upper() == "INSERT":
                    lines.append(_format_insert(cnodes, base_indent=sub_indent))
                else:
                    lines.append(f"{' ' * sub_indent}{_format_expr_nodes(cnodes, base_indent=sub_indent)}")
        elif cname == "ON":
            lines.extend(_format_conditions_clause("ON", cnodes, base_indent=base_indent))
        else:
            lbl = _align_clause_label(cname, base_indent) if cname != "_RAW_" else pad
            expr = _format_expr_nodes(cnodes, base_indent=base_indent)
            lines.append(f"{lbl} {expr}".rstrip() if cname != "_RAW_" else f"{pad}{expr}")

    return "\n".join(lines)


def _format_statement_nodes(nodes: Sequence[Node], base_indent: int = 0) -> str:
    """Despacha a formatação conforme o tipo sintático real da instrução SQL."""
    first = _first_significant_token(nodes)
    if first is None:
        pad = " " * base_indent
        return "\n".join(
            f"{pad}{n.value.rstrip()}" for n in nodes if isinstance(n, Token)
        )

    kw = first.value.upper() if first.kind == "WORD" else ""
    if kw == "SELECT":
        return _format_select_with_set_ops(nodes, base_indent=base_indent)
    if kw == "WITH":
        return _format_with_cte(nodes, base_indent=base_indent)
    if kw == "UPDATE":
        return _format_update(nodes, base_indent=base_indent)
    if kw == "DELETE":
        return _format_delete(nodes, base_indent=base_indent)
    if kw == "INSERT":
        return _format_insert(nodes, base_indent=base_indent)
    if kw == "MERGE":
        return _format_merge(nodes, base_indent=base_indent)
    if kw in ("WHERE", "ON", "HAVING"):
        pad = " " * base_indent
        lead_comments: List[str] = []
        idx_first = 0
        for idx_n, nd in enumerate(nodes):
            if _is_comment_node(nd):
                lead_comments.append(f"{pad}{nd.value.rstrip()}")  # type: ignore[union-attr]
            else:
                idx_first = idx_n
                break
        cond_lines = _format_conditions_clause(kw, nodes[idx_first + 1 :], base_indent=base_indent)
        return "\n".join(lead_comments + cond_lines)

    # Fallback estruturado para outras instruções (ex.: ALTER, CREATE, etc.)
    pad = " " * base_indent
    return f"{pad}{_format_expr_nodes(nodes, base_indent=base_indent)}"


def _is_plsql_block(tokens: Sequence[Token]) -> bool:
    """Detecta blocos procedurais PL/SQL que não devem ser achatados como query única."""
    sig = [t for t in tokens if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")]
    if not sig:
        return False
    first_u = sig[0].value.upper() if sig[0].kind == "WORD" else ""
    if first_u in ("DECLARE", "BEGIN"):
        return True
    if first_u == "CREATE":
        head_words = {t.value.upper() for t in sig[:6] if t.kind == "WORD"}
        if head_words & {"PROCEDURE", "FUNCTION", "TRIGGER", "PACKAGE"}:
            return True
    return False


def _format_plsql_preserving_structure(raw_sql: str) -> str:
    """Padroniza keywords SQL em maiúsculas em blocos PL/SQL preservando estrutura, strings e comentários."""
    tokens = tokenize_sql(raw_sql)
    out: List[str] = []
    prev_was_dot = False
    for idx, tok in enumerate(tokens):
        if tok.kind == "WORD":
            next_sig = None
            for nxt in tokens[idx + 1 :]:
                if nxt.kind != "WS":
                    next_sig = nxt
                    break
            is_func = bool(
                next_sig
                and next_sig.kind == "LPAREN"
                and tok.value.upper() not in _KEYWORDS_WITH_SPACE_BEFORE_LPAREN
            )
            if prev_was_dot or is_func:
                out.append(tok.value)
            else:
                out.append(_normalize_word(tok.value, after_dot=False))
            prev_was_dot = False
        else:
            out.append(tok.value)
            if tok.kind != "WS":
                prev_was_dot = (tok.kind == "DOT")
    return "".join(out)


def format_sql_statement(raw_sql: str, base_indent: int = 0) -> str:
    """
    Formata uma ou mais instruções SQL separadas por ';' utilizando análise léxica e sintática real.
    Preserva integralmente a lógica, strings, comentários, parâmetros, aliases e funções Oracle.
    """
    if not raw_sql or not raw_sql.strip():
        return raw_sql

    tokens = tokenize_sql(raw_sql)
    if _is_plsql_block(tokens):
        return _format_plsql_preserving_structure(raw_sql)

    tree = _build_node_tree(tokens)
    statements = _split_top_level_statements(tree)
    if not statements:
        return raw_sql

    formatted_parts: List[str] = []
    for stmt_nodes, had_semi in statements:
        formatted = _format_statement_nodes(stmt_nodes, base_indent=base_indent)
        if had_semi:
            formatted = formatted.rstrip() + ";"
        formatted_parts.append(formatted)

    return "\n\n".join(formatted_parts)


# ==============================================================================
# 5. DETECÇÃO SELETIVA DE BLOCOS SQL DENTRO DE NOTAS MISTAS
# ==============================================================================


def _looks_like_sql_start_line(line: str) -> Optional[str]:
    """
    Verifica se a linha inicia um comando SQL real (SELECT, WITH, UPDATE, INSERT, DELETE, MERGE),
    ignorando linhas de listas multiníveis e frases comuns em português.
    """
    if not line or not line.strip():
        return None
    if _RE_LIST_PREFIX.match(line):
        return None

    toks = [
        t for t in tokenize_sql(line)
        if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")
    ]
    if not toks or toks[0].kind != "WORD":
        return None

    first = toks[0].value.upper()
    if first == "SELECT":
        # Evita falso positivo em frase iniciada por "Select ..." seguida apenas de pontuação de título
        if len(toks) >= 2 and not (toks[1].kind == "OP" and toks[1].value == ":"):
            return "SELECT"
    elif first == "WITH":
        if len(toks) >= 3 and any(t.kind == "WORD" and t.value.upper() == "AS" for t in toks[1:5]):
            return "WITH"
    elif first == "INSERT":
        if len(toks) >= 2 and toks[1].kind == "WORD" and toks[1].value.upper() == "INTO":
            return "INSERT"
    elif first == "DELETE":
        if len(toks) >= 2 and toks[1].kind == "WORD" and toks[1].value.upper() == "FROM":
            return "DELETE"
    elif first == "UPDATE":
        # Exige identificador de tabela logo após UPDATE (evita "Update: corrigido")
        if len(toks) >= 2 and toks[1].kind in ("WORD", "DQUOTED"):
            if len(toks) == 2 or not (toks[2].kind == "OP" and toks[2].value == ":"):
                return "UPDATE"
    elif first == "MERGE":
        if len(toks) >= 2 and toks[1].kind == "WORD" and toks[1].value.upper() == "INTO":
            return "MERGE"
    return None


def _is_valid_sql_block(block_text: str, start_kind: str) -> bool:
    """Confirma sintaticamente que o bloco candidato é de fato uma instrução SQL válida."""
    toks = [
        t for t in tokenize_sql(block_text)
        if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")
    ]
    if len(toks) < 3:
        return False

    words_upper = {t.value.upper() for t in toks if t.kind == "WORD"}
    if start_kind == "SELECT":
        return "FROM" in words_upper
    if start_kind == "WITH":
        return "SELECT" in words_upper and "FROM" in words_upper
    if start_kind == "UPDATE":
        return "SET" in words_upper
    if start_kind == "INSERT":
        return "INTO" in words_upper and ("VALUES" in words_upper or "SELECT" in words_upper)
    if start_kind == "DELETE":
        return "FROM" in words_upper
    if start_kind == "MERGE":
        return "INTO" in words_upper and "USING" in words_upper
    return False


def _line_ends_statement(line: str, paren_depth: int) -> Tuple[bool, int]:
    """
    Atualiza a profundidade de parênteses ao longo de uma linha e indica se a linha
    encerra uma instrução SQL com ';' no nível 0.
    """
    depth = paren_depth
    ended = False
    for tok in tokenize_sql(line):
        if tok.kind == "LPAREN":
            depth += 1
        elif tok.kind == "RPAREN":
            depth = max(0, depth - 1)
        elif tok.kind == "SEMI" and depth == 0:
            ended = True
    return ended, depth


_SQL_CONT_LEAD_WORDS = frozenset({
    "SELECT", "FROM", "WHERE", "AND", "OR", "INNER", "LEFT", "RIGHT", "FULL", "CROSS",
    "NATURAL", "JOIN", "ON", "USING", "GROUP", "ORDER", "HAVING", "UNION", "INTERSECT",
    "MINUS", "EXCEPT", "START", "CONNECT", "SET", "VALUES", "INTO", "FETCH", "OFFSET",
    "LIMIT", "FOR", "WHEN", "THEN", "ELSE", "END", "CASE", "RETURNING", "WITH",
})

_SQL_OPEN_TAIL_WORDS = frozenset({
    "SELECT", "DISTINCT", "ALL", "FROM", "WHERE", "AND", "OR", "NOT", "ON", "USING",
    "JOIN", "BY", "HAVING", "SET", "VALUES", "INTO", "IN", "EXISTS", "BETWEEN", "LIKE",
    "CASE", "WHEN", "THEN", "ELSE", "AS", "UNION", "INTERSECT", "MINUS", "EXCEPT",
})

_RE_PORTUGUESE_ACCENT = re.compile(r"[áàâãéêíóôõúüçÁÀÂÃÉÊÍÓÔÕÚÜÇ]")


def _prev_line_expects_continuation(prev_line: str) -> bool:
    """Retorna True se a linha anterior termina em vírgula, operador ou cláusula aberta."""
    toks = [
        t for t in tokenize_sql(prev_line)
        if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")
    ]
    if not toks:
        return False
    last = toks[-1]
    if last.kind in ("COMMA", "OP", "LPAREN", "DOT"):
        return True
    if last.kind == "WORD" and last.value.upper() in _SQL_OPEN_TAIL_WORDS:
        return True
    return False


def _line_looks_like_prose_break(line: str, prev_line: str = "") -> bool:
    """Detecta linha que claramente retornou a texto normal/lista fora do SQL."""
    stripped = line.strip()
    if not stripped:
        return True
    if _RE_LIST_PREFIX.match(line):
        return True
    # Rótulo de anotação em português (ex.: "Observação:", "Obs:", "Resultado:", "Nota:")
    if re.match(r"^(?:obs(?:erva[cç][aã]o)?|nota|resultado|erro|descri[cç][aã]o|passo)\s*:", stripped, re.IGNORECASE):
        return True

    if stripped.startswith(("--", "/*", "*/", "(", ")", ",")):
        return False

    toks = [
        t for t in tokenize_sql(stripped)
        if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")
    ]
    if not toks:
        return False

    first = toks[0]
    if first.kind == "WORD" and first.value.upper() in _SQL_CONT_LEAD_WORDS:
        return False

    if prev_line and _prev_line_expects_continuation(prev_line):
        return False

    # Se possui acento português em identificadores fora de strings/comentários, é prosa
    for t in toks:
        if t.kind == "WORD" and _RE_PORTUGUESE_ACCENT.search(t.value):
            return True

    # Frase comum terminada em ponto final sem operadores/estrutura SQL (ex.: "Sistema mostra erro.")
    has_sql_syntax = any(
        t.kind in ("OP", "COMMA", "LPAREN", "RPAREN", "SEMI", "PARAM", "ORACLE_JOIN", "STRING")
        for t in toks
    )
    word_count = sum(1 for t in toks if t.kind == "WORD")
    if not has_sql_syntax and word_count >= 3 and stripped.endswith("."):
        return True

    return False


def find_sql_line_blocks(
    lines: Sequence[str],
    skip_line_numbers: Optional[Sequence[int]] = None,
) -> List[Tuple[int, int, str]]:
    """
    Localiza blocos SQL reais em uma sequência de linhas (indexadas em 1..N) de uma
    anotação mista, retornando lista de `(start_line, end_line, block_text)` inclusivo.
    Linhas em `skip_line_numbers` (ex.: linhas contendo imagens inline) atuam como barreira.
    """
    skip_set = set(skip_line_numbers or ())
    blocks: List[Tuple[int, int, str]] = []
    n = len(lines)
    i = 0

    while i < n:
        line_no = i + 1
        if line_no in skip_set:
            i += 1
            continue

        start_kind = _looks_like_sql_start_line(lines[i])
        if start_kind is None:
            i += 1
            continue

        start_idx = i
        ended, paren_depth = _line_ends_statement(lines[i], 0)
        in_block_comment = ("/*" in lines[i] and "*/" not in lines[i][lines[i].find("/*") + 2 :])
        j = i + 1

        if not ended:
            while j < n:
                nxt_line_no = j + 1
                if nxt_line_no in skip_set:
                    break
                nxt_line = lines[j]
                if in_block_comment:
                    if "*/" in nxt_line:
                        in_block_comment = False
                    j += 1
                    continue
                if paren_depth == 0:
                    if _line_looks_like_prose_break(nxt_line, prev_line=lines[j - 1]):
                        break
                    # Se iniciar um novo comando SQL independente em outra linha sem ';', encerra o atual
                    if _looks_like_sql_start_line(nxt_line) is not None and not _is_continuation_select(lines[start_idx:j]):
                        break
                if "/*" in nxt_line and "*/" not in nxt_line[nxt_line.find("/*") + 2 :]:
                    in_block_comment = True
                ended_j, paren_depth = _line_ends_statement(nxt_line, paren_depth)
                j += 1
                if ended_j:
                    break

        candidate_lines = lines[start_idx:j]
        # Remove eventuais linhas vazias no fim do bloco
        while candidate_lines and not candidate_lines[-1].strip():
            candidate_lines = candidate_lines[:-1]
            j -= 1

        candidate_text = "\n".join(candidate_lines)
        if candidate_lines and _is_valid_sql_block(candidate_text, start_kind):
            blocks.append((start_idx + 1, j, candidate_text))
            i = j
        else:
            i += 1

    return blocks


def _is_continuation_select(prev_lines: Sequence[str]) -> bool:
    """Permite que SELECT continue após UNION / WITH / INSERT INTO na linha anterior."""
    for ln in reversed(prev_lines):
        s = ln.strip()
        if not s:
            continue
        toks = [t for t in tokenize_sql(s) if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")]
        if not toks:
            continue
        last = toks[-1]
        if last.kind == "WORD" and last.value.upper() in ("UNION", "ALL", "INTERSECT", "MINUS", "EXCEPT", "AS", "INTO"):
            return True
        if last.kind in ("RPAREN", "LPAREN"):
            # Ex.: fechamento de CTE `)` ou lista de colunas `INSERT INTO T (A, B)` antes de SELECT
            joined_upper = " ".join(t.value.upper() for t in toks if t.kind == "WORD")
            if "INSERT" in joined_upper or s.endswith(")"):
                return True
        return False
    return False


def format_sql_in_mixed_text(full_text: str) -> Tuple[str, int]:
    """
    Formata todos os blocos SQL presentes em um texto misto (sem alterar os demais textos).
    Retorna `(texto_resultante, quantidade_de_blocos_formatados)`.
    """
    if not full_text or not full_text.strip():
        return full_text, 0

    lines = full_text.split("\n")
    blocks = find_sql_line_blocks(lines)
    if not blocks:
        return full_text, 0

    # Substitui de trás para frente para preservar índices
    out_lines = list(lines)
    for start_ln, end_ln, block_text in reversed(blocks):
        # Preserva indentação base caso o bloco inteiro esteja recuado uniformemente
        first_non_empty = next((ln for ln in block_text.split("\n") if ln.strip()), "")
        base_spaces = len(first_non_empty) - len(first_non_empty.lstrip(" "))
        # Apenas preserva recuo base se não for o recuo interno "  FROM" / " WHERE"
        first_stripped = first_non_empty.lstrip(" ").upper()
        if first_stripped.startswith(("SELECT", "WITH", "UPDATE", "INSERT", "DELETE", "MERGE")):
            base_indent = base_spaces
        else:
            base_indent = 0
        formatted = format_sql_statement(block_text, base_indent=base_indent)
        out_lines[start_ln - 1 : end_ln] = formatted.split("\n")

    return "\n".join(out_lines), len(blocks)


# ==============================================================================
# 6. AUTO-IDENTAÇÃO SQL INTERATIVA AO PRESSIONAR ENTER
# ==============================================================================

_ENTER_CLAUSE_SPECS: List[Tuple[Tuple[str, ...], str]] = [
    (("LEFT", "OUTER", "JOIN"), "LEFT OUTER JOIN"),
    (("RIGHT", "OUTER", "JOIN"), "RIGHT OUTER JOIN"),
    (("FULL", "OUTER", "JOIN"), "FULL OUTER JOIN"),
    (("ORDER", "SIBLINGS", "BY"), "ORDER SIBLINGS BY"),
    (("CONNECT", "BY", "NOCYCLE"), "CONNECT BY NOCYCLE"),
    (("WHEN", "NOT", "MATCHED", "THEN"), "WHEN NOT MATCHED THEN"),
    (("WHEN", "MATCHED", "THEN"), "WHEN MATCHED THEN"),
    (("INNER", "JOIN"), "INNER JOIN"),
    (("LEFT", "JOIN"), "LEFT JOIN"),
    (("RIGHT", "JOIN"), "RIGHT JOIN"),
    (("FULL", "JOIN"), "FULL JOIN"),
    (("CROSS", "JOIN"), "CROSS JOIN"),
    (("NATURAL", "JOIN"), "NATURAL JOIN"),
    (("GROUP", "BY"), "GROUP BY"),
    (("ORDER", "BY"), "ORDER BY"),
    (("START", "WITH"), "START WITH"),
    (("CONNECT", "BY"), "CONNECT BY"),
    (("DELETE", "FROM"), "DELETE FROM"),
    (("INSERT", "INTO"), "INSERT INTO"),
    (("MERGE", "INTO"), "MERGE INTO"),
    (("UNION", "ALL"), "UNION ALL"),
    (("FOR", "UPDATE"), "FOR UPDATE"),
    (("FETCH", "FIRST"), "FETCH FIRST"),
    (("FETCH", "NEXT"), "FETCH NEXT"),
    (("SELECT",), "SELECT"),
    (("FROM",), "FROM"),
    (("WHERE",), "WHERE"),
    (("HAVING",), "HAVING"),
    (("JOIN",), "JOIN"),
    (("ON",), "ON"),
    (("USING",), "USING"),
    (("AND",), "AND"),
    (("OR",), "OR"),
    (("SET",), "SET"),
    (("VALUES",), "VALUES"),
    (("UPDATE",), "UPDATE"),
    (("DELETE",), "DELETE"),
    (("INSERT",), "INSERT"),
    (("WITH",), "WITH"),
    (("UNION",), "UNION"),
    (("INTERSECT",), "INTERSECT"),
    (("MINUS",), "MINUS"),
    (("EXCEPT",), "EXCEPT"),
    (("RETURNING",), "RETURNING"),
]

_SQL_ROOT_ANCHOR_CLAUSES = frozenset({
    "SELECT", "WITH", "UPDATE", "DELETE FROM", "DELETE", "INSERT INTO", "INSERT", "MERGE INTO",
})

_SQL_BLOCK_TRIGGER_CLAUSES = _SQL_ROOT_ANCHOR_CLAUSES | frozenset({
    "FROM", "WHERE", "HAVING", "GROUP BY", "ORDER BY", "ORDER SIBLINGS BY",
    "JOIN", "INNER JOIN", "LEFT JOIN", "LEFT OUTER JOIN", "RIGHT JOIN", "RIGHT OUTER JOIN",
    "FULL JOIN", "FULL OUTER JOIN", "CROSS JOIN", "NATURAL JOIN",
    "ON", "USING", "SET", "VALUES", "UNION", "UNION ALL", "INTERSECT", "MINUS", "EXCEPT",
    "START WITH", "CONNECT BY", "CONNECT BY NOCYCLE",
    "WHEN MATCHED THEN", "WHEN NOT MATCHED THEN",
})


def _leading_spaces(line: str) -> int:
    """Conta espaços à esquerda da linha (convertendo eventuais tabs em 4 espaços)."""
    count = 0
    for ch in line:
        if ch == " ":
            count += 1
        elif ch == "\t":
            count += 4
        else:
            break
    return count


def _significant_tokens(text: str) -> List[Token]:
    return [
        t for t in tokenize_sql(text)
        if t.kind not in ("WS", "LINE_COMMENT", "BLOCK_COMMENT")
    ]


def _match_leading_clause_tokens(sig_toks: Sequence[Token]) -> Tuple[Optional[str], int]:
    """Identifica se `sig_toks` inicia com uma cláusula SQL conhecida e quantos tokens ela consome."""
    n = len(sig_toks)
    if n == 0:
        return None, 0
    for seq, cname in _ENTER_CLAUSE_SPECS:
        k = len(seq)
        if k > n:
            continue
        matched = True
        for idx, expected in enumerate(seq):
            tok = sig_toks[idx]
            if tok.kind != "WORD" or tok.value.upper() != expected:
                matched = False
                break
        if matched:
            return cname, k
    return None, 0


def _line_looks_like_sql_clause_or_start(line: str) -> bool:
    """
    Detecta se uma linha inicia um comando ou cláusula SQL (inclusive durante digitação
    progressiva, como `SELECT C.PEDIDO_ID,` antes mesmo de digitar `FROM`), evitando
    falsos positivos em frases comuns em português.
    """
    if not line or not line.strip():
        return False
    if _RE_LIST_PREFIX.match(line):
        return False

    sig = _significant_tokens(line)
    if not sig:
        return False

    clause, consumed = _match_leading_clause_tokens(sig)
    if clause is None:
        return False

    # Rejeita rótulos/frases em português do tipo "Select:", "Update: corrigido" ou com acentos fora de string
    rest = sig[consumed:]
    if rest and rest[0].kind == "OP" and rest[0].value == ":":
        return False
    for tok in rest:
        if tok.kind == "WORD" and _RE_PORTUGUESE_ACCENT.search(tok.value):
            return False

    # Para cláusulas de 1 palavra comuns também em inglês/português (ON, OR, SET, WITH, UPDATE, DELETE),
    # exige evidência adicional quando não há outra linha SQL no bloco
    if clause in ("SELECT", "INSERT INTO", "DELETE FROM", "MERGE INTO", "GROUP BY", "ORDER BY",
                  "ORDER SIBLINGS BY", "INNER JOIN", "LEFT JOIN", "LEFT OUTER JOIN",
                  "RIGHT JOIN", "RIGHT OUTER JOIN", "FULL JOIN", "FULL OUTER JOIN",
                  "CROSS JOIN", "NATURAL JOIN", "START WITH", "CONNECT BY", "CONNECT BY NOCYCLE",
                  "UNION ALL", "WHEN MATCHED THEN", "WHEN NOT MATCHED THEN"):
        # Rejeita frase pura em português terminada em ponto final sem sintaxe SQL (ex.: "Select de pedidos ok.")
        stripped = line.strip()
        has_sql_punct = any(
            t.kind in ("OP", "COMMA", "LPAREN", "RPAREN", "DOT", "SEMI", "PARAM", "ORACLE_JOIN", "STRING")
            for t in rest
        )
        word_cnt = sum(1 for t in rest if t.kind == "WORD")
        if clause == "SELECT" and stripped.endswith(".") and not has_sql_punct and word_cnt >= 3:
            return False
        return True

    if clause == "WITH":
        return any(t.kind == "WORD" and t.value.upper() == "AS" for t in rest[:5])

    if clause in ("FROM", "WHERE", "HAVING", "JOIN", "UPDATE", "VALUES"):
        # Aceita sozinho (acabou de digitar "WHERE" e deu Enter) ou seguido de identificador/expressão SQL
        if not rest:
            return True
        if rest[0].kind in ("WORD", "DQUOTED", "LPAREN", "PARAM", "NUMBER", "STRING"):
            stripped = line.strip()
            has_sql_punct = any(
                t.kind in ("OP", "COMMA", "LPAREN", "RPAREN", "DOT", "SEMI", "PARAM", "ORACLE_JOIN", "STRING")
                for t in rest
            )
            word_cnt = sum(1 for t in rest if t.kind == "WORD")
            if stripped.endswith(".") and not has_sql_punct and word_cnt >= 3:
                return False
            return True

    return False


def _infer_query_base_indent(block_lines: Sequence[str], start_from_idx: int = 0) -> int:
    """
    Infere o recuo base da instrução/subconsulta SQL ativa analisando as cláusulas âncora
    mais recentes a partir de `start_from_idx`.
    """
    for ln in reversed(block_lines[start_from_idx:]):
        sig = _significant_tokens(ln)
        if not sig:
            continue
        clause, _ = _match_leading_clause_tokens(sig)
        if clause is None:
            continue
        lead = _leading_spaces(ln)
        if clause in _SQL_ROOT_ANCHOR_CLAUSES or clause == "HAVING":
            return lead
        if clause == "FROM" or clause.endswith("JOIN"):
            return max(0, lead - 2) if lead >= 2 else 0
        if clause in ("WHERE", "GROUP BY", "ORDER BY"):
            return max(0, lead - 1) if lead >= 1 else 0
        if clause in ("SET", "AND"):
            return max(0, lead - 3) if lead >= 3 else 0
        if clause in ("ON", "OR"):
            return max(0, lead - 4) if lead >= 4 else 0
    return 0


def _collect_contiguous_sql_block(
    lines_before_cursor: Sequence[str],
    cursor_line_before: str,
) -> Optional[List[str]]:
    """
    Coleta o bloco contíguo de linhas até o cursor (incluindo `cursor_line_before`)
    e verifica se o cursor está efetivamente dentro de um comando SQL ativo.
    Retorna `None` caso o contexto não seja SQL ou o comando anterior já tenha terminado com ';'.
    """
    # Sobe coletando linhas contíguas não-vazias (sem cruzar listas multiníveis ou linhas de prosa)
    above: List[str] = []
    for ln in reversed(lines_before_cursor):
        if not ln.strip():
            break
        if _RE_LIST_PREFIX.match(ln):
            break
        above.append(ln)
    above.reverse()

    # Se alguma linha acima encerrou um comando SQL com ';' no nível 0, corta o bloco após ela
    cut_idx = 0
    depth = 0
    for idx, ln in enumerate(above):
        ended, depth = _line_ends_statement(ln, depth)
        if ended and depth == 0:
            cut_idx = idx + 1
    above = above[cut_idx:]

    # Remove linhas iniciais do bloco contíguo que sejam prosa em português antes do SQL
    sql_start_idx: Optional[int] = None
    for idx, ln in enumerate(above):
        if _line_looks_like_sql_clause_or_start(ln):
            sql_start_idx = idx
            break

    cur_is_sql_start = _line_looks_like_sql_clause_or_start(cursor_line_before)

    if sql_start_idx is not None:
        block = above[sql_start_idx:] + [cursor_line_before]
        # Verifica se a própria linha atual já rompeu para prosa em português fora de parênteses
        if cursor_line_before.strip() and not cur_is_sql_start:
            # Calcula profundidade acumulada nas linhas acima
            acc_depth = 0
            for ln in above[sql_start_idx:]:
                _, acc_depth = _line_ends_statement(ln, acc_depth)
            prev_ln = above[-1] if above else ""
            if acc_depth == 0 and _line_looks_like_prose_break(cursor_line_before, prev_line=prev_ln):
                return None
        return block

    if cur_is_sql_start:
        return [cursor_line_before]

    return None


def _scan_parens_in_block(
    block_lines: Sequence[str],
) -> Tuple[List[Tuple[int, int, int, Optional[str]]], Optional[Tuple[int, int, int, Optional[str]]]]:
    """
    Percorre todas as linhas de `block_lines` com o lexer SQL rastreando a pilha de parênteses abertos.
    Retorna:
    - `open_stack`: pilha de `(line_idx, open_col, line_leading, line_clause)` ainda abertos ao fim.
    - `last_closed_from_prev_line`: último parêntese aberto em linha ANTERIOR que foi fechado na última linha.
    """
    open_stack: List[Tuple[int, int, int, Optional[str]]] = []
    last_closed_from_prev_line: Optional[Tuple[int, int, int, Optional[str]]] = None
    last_idx = len(block_lines) - 1

    for line_idx, ln in enumerate(block_lines):
        lead = _leading_spaces(ln)
        sig = _significant_tokens(ln)
        clause, _ = _match_leading_clause_tokens(sig)

        col = 0
        for tok in tokenize_sql(ln):
            if tok.kind == "LPAREN":
                open_stack.append((line_idx, col, lead, clause))
            elif tok.kind == "RPAREN":
                if open_stack:
                    opened = open_stack.pop()
                    if line_idx == last_idx and opened[0] < last_idx:
                        last_closed_from_prev_line = opened
            col += len(tok.value)

    return open_stack, last_closed_from_prev_line


def compute_sql_enter_indent(
    lines_before_cursor: Sequence[str],
    cursor_line_before: str,
    cursor_line_after: str = "",
    next_line: str = "",
) -> Optional[int]:
    """
    Calcula a quantidade exata de espaços de identação para a nova linha ao pressionar
    `Enter` dentro de um comando SQL.

    Retorna:
    - `None` quando o cursor NÃO está em contexto SQL ativo (ou quando o comando acabou de
      ser encerrado por `;` no nível 0), permitindo o comportamento padrão do editor.
    - `int >= 0` com o recuo exato em espaços quando o cursor está dentro de um comando SQL,
      respeitando River Alignment (SELECT, FROM, WHERE, JOIN, ON, AND, OR, GROUP BY, ORDER BY,
      HAVING, SET, UPDATE, DELETE), campos após vírgula, subconsultas e parênteses aninhados.
    """
    block = _collect_contiguous_sql_block(lines_before_cursor, cursor_line_before)
    if not block:
        return None

    stripped_cur = cursor_line_before.strip()
    leading = _leading_spaces(cursor_line_before)

    # Se a linha atual antes do cursor só tem espaços (ex.: usuário pressionou Enter em linha vazia
    # após uma linha SQL), retorna None para o controlador limpar/encerrar a identação naturalmente
    if not stripped_cur:
        return None

    sig = _significant_tokens(cursor_line_before)
    open_stack, closed_from_prev = _scan_parens_in_block(block)

    # Se a linha atual é apenas comentário dentro de um bloco SQL, preserva o recuo atual
    if not sig:
        return leading

    last_sig = sig[-1]

    # Comando finalizado com ';' no nível 0 de parênteses -> retorna ao nível base (ou 0)
    if last_sig.kind == "SEMI" and not open_stack:
        base_ind = _infer_query_base_indent(block, 0)
        return base_ind if base_ind > 0 else None

    # Determina início da query/subconsulta ativa (após o parêntese aberto mais interno, se houver)
    active_scope_start = (open_stack[-1][0] + 1) if open_stack else 0
    if active_scope_start < len(block):
        base_indent = _infer_query_base_indent(block, active_scope_start)
    else:
        base_indent = _infer_query_base_indent(block, 0)

    clause, consumed = _match_leading_clause_tokens(sig)
    rest_sig = sig[consumed:] if clause is not None else sig
    ends_with_comma = (last_sig.kind == "COMMA")

    # 1. Linha atual abriu um parêntese que permanece aberto no fim de `cursor_line_before`
    if open_stack and open_stack[-1][0] == len(block) - 1:
        _lidx, open_col, _olead, _oclause = open_stack[-1]
        if last_sig.kind == "LPAREN":
            # Abertura de subconsulta / CTE / lista de colunas ou valores (ex.: IN (, FROM (, WITH BASE AS ()
            if clause == "WITH":
                return base_indent + 5
            if leading < base_indent + RIVER_WIDTH + 1:
                return base_indent + RIVER_WIDTH + 1
            return leading + 4
        # Parêntese aberto com argumentos na mesma linha (ex.: DECODE(C.STATUS, ou NVL(X,)
        target_col = open_col + 1
        if target_col <= leading + 24:
            return target_col
        return leading + 4

    # 2. Linha atual fechou um parêntese aberto em linha anterior (ex.: fechou subconsulta ou DECODE multi-linha)
    if closed_from_prev is not None:
        outer_lidx, _ocol, outer_lead, outer_clause = closed_from_prev
        if outer_clause == "SELECT":
            return outer_lead + RIVER_WIDTH + 1
        if outer_clause in ("WHERE", "HAVING"):
            return outer_lead + 2
        if outer_clause in ("AND", "OR", "FROM", "WITH"):
            return outer_lead
        if outer_clause == "ON":
            outer_base = _infer_query_base_indent(block[: outer_lidx + 1], 0)
            return outer_base + 3 if outer_lead == outer_base + 4 else outer_lead
        return outer_lead

    # 3. Linha atual inicia com cláusula SQL conhecida
    if clause == "SELECT":
        # `SELECT` vazio ou terminando em vírgula (ex.: `SELECT C.PEDIDO_ID,`) -> alinha campos após `SELECT `
        if not rest_sig or ends_with_comma:
            return leading + RIVER_WIDTH + 1
        # Se a única coisa após SELECT são modificadores (DISTINCT / ALL / UNIQUE), alinha após `SELECT `
        if all(t.kind == "WORD" and t.value.upper() in ("DISTINCT", "ALL", "UNIQUE") for t in rest_sig):
            return leading + RIVER_WIDTH + 1
        # Se há texto após o cursor na mesma linha (quebra no meio do SELECT), alinha com os campos
        if cursor_line_after.strip():
            return leading + RIVER_WIDTH + 1
        # Se já existe uma cláusula FROM/WHERE na linha seguinte, o usuário está inserindo no SELECT
        nxt_sig = _significant_tokens(next_line)
        nxt_clause, _ = _match_leading_clause_tokens(nxt_sig)
        if nxt_clause in ("FROM", "WHERE", "GROUP BY", "ORDER BY"):
            return leading + RIVER_WIDTH + 1
        # Campo único completo digitado do zero (ex.: `SELECT *` + Enter) -> alinha para `  FROM`
        return leading + 2

    if clause == "FROM":
        if not rest_sig or ends_with_comma or cursor_line_after.strip():
            return leading + len("FROM ")
        return leading

    if clause in ("GROUP BY", "ORDER BY", "ORDER SIBLINGS BY"):
        if not rest_sig or ends_with_comma or cursor_line_after.strip():
            return leading + len(clause) + 1
        return leading

    if clause == "SET":
        if not rest_sig or ends_with_comma or cursor_line_after.strip():
            return leading + len("SET ")
        return leading

    if clause == "WHERE":
        if not rest_sig:
            return leading + len("WHERE ")
        return leading + 2

    if clause == "HAVING":
        if not rest_sig:
            return leading + len("HAVING ")
        return leading + 3

    if clause and clause.endswith("JOIN"):
        # Se o JOIN já contém ON na mesma linha, prepara para AND; senão, recua para ON
        has_inline_on = any(t.kind == "WORD" and t.value.upper() == "ON" for t in rest_sig)
        if has_inline_on:
            return base_indent + 3 if leading == base_indent + 2 else leading + 2
        return leading + 2

    if clause == "ON":
        if not rest_sig:
            return leading + len("ON ")
        if leading == base_indent + 4:
            return base_indent + 3
        return leading

    if clause == "UPDATE":
        return leading + 3

    if clause in ("DELETE FROM", "DELETE"):
        return leading + 1

    if clause in ("AND", "OR"):
        return leading

    if clause in ("UNION", "UNION ALL", "INTERSECT", "MINUS", "EXCEPT"):
        return leading

    if clause in ("WHEN MATCHED THEN", "WHEN NOT MATCHED THEN"):
        return leading + 2

    # 4. Linha de continuação dentro do bloco SQL (ex.: `       C.DT_EMISSAO,`, `       ROWID`, etc.)
    return leading
