using DailyNotes.Application.RichEditor;
using FluentAssertions;
using Xunit;

namespace DailyNotes.Tests.RichEditor;

public sealed class OracleSqlAndXmlTests
{
    [Fact]
    public void OracleSqlFormatter_DeveFormatarRiverAlignmentEPreservarRecursosOracle()
    {
        const string input =
            "select /*+ INDEX(c idx_cli) */ c.id, nvl(c.nome, 'N/A'), decode(c.ativo, 1, 'S', 'N'), q'[texto com 'aspas']' " +
            "from clientes@dblink c left join pedidos p on p.cli_id(+) = c.id " +
            "where c.dt_cad between to_date('01/01/2026','DD/MM/YYYY') and trunc(sysdate) and c.status = :p_status " +
            "order by c.id desc;";

        var formatted = OracleSqlFormatter.FormatSql(input);

        formatted.Should().Contain("SELECT /*+ INDEX(c idx_cli) */");
        formatted.Should().Contain("\n  FROM clientes@dblink c");
        formatted.Should().Contain("\n  LEFT JOIN pedidos p");
        formatted.Should().Contain("\n    ON p.cli_id(+) = c.id");
        formatted.Should().Contain("\n WHERE c.dt_cad BETWEEN TO_DATE('01/01/2026', 'DD/MM/YYYY') AND TRUNC(SYSDATE)");
        formatted.Should().Contain("\n   AND c.status = :p_status");
        formatted.Should().Contain("\n ORDER BY c.id DESC;");
        formatted.Should().Contain("NVL(c.nome, 'N/A')");
        formatted.Should().Contain("DECODE(c.ativo, 1, 'S', 'N')");
        formatted.Should().Contain("q'[texto com 'aspas']'");
    }

    [Fact]
    public void OracleSqlFormatter_DevePreservarProsaELinhasDeImagemEmNotasMistas()
    {
        const string mixed = """
            Obs: Consulta usada na reunião de hoje:
            1. Verificar tabela de clientes

            select id, nome from clientes where ativo = 1

            Resultado: retornou 10 linhas.
            """;

        var (formatted, blocks) = OracleSqlFormatter.FormatMixedDocument(mixed);

        blocks.Should().HaveCount(1);
        formatted.Should().Contain("Obs: Consulta usada na reunião de hoje:");
        formatted.Should().Contain("1. Verificar tabela de clientes");
        formatted.Should().Contain("SELECT id,\n       nome\n  FROM clientes\n WHERE ativo = 1");
        formatted.Should().Contain("Resultado: retornou 10 linhas.");
    }

    [Fact]
    public void OracleSqlFormatter_DevePreservarEstruturaPlSqlECalcularAutoIndentEnter()
    {
        const string plsql = "declare\n  v_total number;\nbegin\n  select count(*) into v_total from dual;\nend;";
        var fmtPlsql = OracleSqlFormatter.FormatSql(plsql);
        fmtPlsql.Should().Contain("DECLARE\n  v_total number;\nBEGIN\n");

        var indentAfterSelect = OracleSqlFormatter.ComputeSqlEnterIndent(["SELECT id,"]);
        indentAfterSelect.Should().Be(new string(' ', 7));

        var indentAfterWhere = OracleSqlFormatter.ComputeSqlEnterIndent(["SELECT id", "  FROM clientes", " WHERE ativo = 1"]);
        indentAfterWhere.Should().Be(new string(' ', 3)); // alinha para "   AND"
    }

    [Fact]
    public void XmlFormatterEHighlighter_DeveFormatarXmlEDestacarXmlESqlSemSobreposicao()
    {
        const string rawXml = """<?xml version="1.0"?><nota id="10"><titulo>Teste</titulo><item>A</item></nota>""";
        var fmtXml = XmlSqlSyntaxHighlighter.FormatXml(rawXml);
        fmtXml.Should().Contain("  <titulo>Teste</titulo>");
        fmtXml.Should().Contain("  <item>A</item>");

        var xmlSpans = XmlSqlSyntaxHighlighter.ComputeHighlights(fmtXml, isDarkTheme: false);
        xmlSpans.Should().NotBeEmpty();
        xmlSpans.Should().Contain(s => s.ColorHex == "#1D4ED8"); // xml tag
        xmlSpans.Should().Contain(s => s.ColorHex == "#7C3AED"); // xml attr name
        xmlSpans.Should().Contain(s => s.ColorHex == "#15803D"); // xml attr value

        // Verifica keyword RECORD (bug corrigido do Python) + função Oracle NVL
        const string sql = "SELECT NVL(nome, 'X') FROM dual; -- comentario";
        var sqlSpans = XmlSqlSyntaxHighlighter.ComputeHighlights(sql, isDarkTheme: true);
        sqlSpans.Should().Contain(s => s.ColorHex == "#F472B6"); // keyword dark
        sqlSpans.Should().Contain(s => s.ColorHex == "#38BDF8"); // function dark (NVL)
        sqlSpans.Should().Contain(s => s.ColorHex == "#4ADE80"); // string dark
        sqlSpans.Should().Contain(s => s.ColorHex == "#94A3B8"); // comment dark
    }
}
