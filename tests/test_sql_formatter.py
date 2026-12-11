import os
import tempfile
import unittest

import customtkinter as ctk
from PIL import Image

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.image_service import ImageService
from services.note_service import NoteService
from utils.rich_text import (
    RichTextController,
    TAG_BOLD,
    TAG_ITALIC,
    TAG_UNDERLINE,
    TAG_OVERSTRIKE,
    TAG_FAMILY_PREFIX,
)
from utils.sql_formatter import (
    format_sql_statement,
    format_sql_in_mixed_text,
    find_sql_line_blocks,
    compute_sql_enter_indent,
    tokenize_sql,
)
from utils.syntax_highlighter import (
    format_sql_string,
    format_and_highlight_sql,
    auto_highlight_content,
    enable_undo_redo,
    reset_undo_stack,
    perform_undo,
    perform_redo,
)
from views.components.note_images import EditorImageManager


def _semantic_tokens(sql: str):
    """Extrai a sequência canônica de tokens (ignorando espaços) para validar preservação lógica."""
    out = []
    for tok in tokenize_sql(sql):
        if tok.kind == "WS":
            continue
        val = tok.value.upper() if tok.kind == "WORD" else tok.value.rstrip()
        out.append((tok.kind, val))
    return out


class TestSqlFormatterEngine(unittest.TestCase):
    """Testes do motor léxico e sintático de formatação SQL (foco em Oracle SQL)."""

    def test_exact_user_specification_example(self):
        raw = "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536"
        expected = (
            "SELECT C.PEDIDO_ID,\n"
            "       C.DT_EMISSAO,\n"
            "       ROWID\n"
            "  FROM CAPA_MOVIMENTO C\n"
            " WHERE C.PEDIDO_ID = 2536"
        )
        formatted = format_sql_statement(raw)
        self.assertEqual(formatted, expected)
        # Idempotência e preservação via format_sql_string
        self.assertEqual(format_sql_string(raw), expected)
        self.assertEqual(format_sql_statement(formatted), expected)
        self.assertEqual(_semantic_tokens(raw), _semantic_tokens(formatted))

    def test_joins_between_group_having_order_and_subqueries(self):
        raw = (
            "select distinct c.pedido_id, c.dt_emissao, sum(i.valor) as total "
            "from capa_movimento c "
            "inner join item_movimento i on i.pedido_id = c.pedido_id and i.ativo = 'S' "
            "left join cliente cli on cli.id = c.cliente_id "
            "where c.pedido_id = :p_pedido "
            "and c.dt_emissao between to_date('01/10/2026', 'DD/MM/YYYY') and to_date('30/10/2026', 'DD/MM/YYYY') "
            "and c.filial_id in (select f.id from filial f where f.ativa = 'S' and f.tipo <> 'X') "
            "group by c.pedido_id, c.dt_emissao "
            "having sum(i.valor) > 100 "
            "order by c.dt_emissao desc, c.pedido_id asc;"
        )
        formatted = format_sql_statement(raw)
        self.assertEqual(format_sql_statement(formatted), formatted)
        self.assertEqual(_semantic_tokens(raw), _semantic_tokens(formatted))

        # Verifica alinhamentos e estrutura esperados
        lines = formatted.splitlines()
        self.assertEqual(lines[0], "SELECT DISTINCT c.pedido_id,")
        self.assertEqual(lines[1], "       c.dt_emissao,")
        self.assertEqual(lines[2], "       sum(i.valor) AS total")
        self.assertEqual(lines[3], "  FROM capa_movimento c")
        self.assertEqual(lines[4], "  INNER JOIN item_movimento i")
        self.assertEqual(lines[5], "    ON i.pedido_id = c.pedido_id")
        self.assertEqual(lines[6], "   AND i.ativo = 'S'")
        self.assertEqual(lines[7], "  LEFT JOIN cliente cli")
        self.assertEqual(lines[8], "    ON cli.id = c.cliente_id")
        self.assertEqual(lines[9], " WHERE c.pedido_id = :p_pedido")
        # BETWEEN ... AND ... não deve ser quebrado no AND interno
        self.assertIn(
            "   AND c.dt_emissao BETWEEN to_date('01/10/2026', 'DD/MM/YYYY') AND to_date('30/10/2026', 'DD/MM/YYYY')",
            lines,
        )
        # Subconsulta indentada
        self.assertIn("       SELECT f.id", lines)
        self.assertIn("         FROM filial f", lines)
        self.assertIn("        WHERE f.ativa = 'S'", lines)
        self.assertIn("          AND f.tipo <> 'X'", lines)
        self.assertIn(" GROUP BY c.pedido_id,", lines)
        self.assertIn("          c.dt_emissao", lines)
        self.assertIn("HAVING sum(i.valor) > 100", lines)
        self.assertIn(" ORDER BY c.dt_emissao DESC,", lines)
        self.assertIn("          c.pedido_id ASC;", lines)

    def test_oracle_functions_hints_outer_join_qquote_comments_and_params(self):
        raw = (
            "SELECT /*+ INDEX(C IDX_PED) */ "
            "C.ID, "
            "DECODE(C.STATUS, 'B', 'Baixado', 'A', 'Aberto', 'Outros') AS DESC_STATUS, "
            "NVL(C.VALOR, 0) VAL_LIQ, "
            "NVL2(C.DT_CANC, 'C', 'A') SIT, "
            "TO_DATE('01/10/2026', 'DD/MM/YYYY') DT_REF, "
            "TRUNC(SYSDATE - 30) DT_LIMITE, "
            "NVL(C.SALDO, -1) SALDO_DEF, "
            "OWNER.PKG.CALC(P_ID => C.ID, P_DT => TRUNC(C.DT_EMISSAO)) CALC_RES "
            "FROM OWNER.CAPA@DBLINK C, CLIENTE CL "
            "WHERE C.CLI_ID = CL.ID(+) "
            "AND C.OBS = q'[SELECT FROM WHERE nao deve mudar]' "
            "AND C.NOME = 'O''Connor SELECT FROM' "
            "AND C.FILIAL = &V_FILIAL "
            "AND C.USER_ID = :P_USER /* filtro de usuario */"
        )
        formatted = format_sql_statement(raw)
        self.assertEqual(format_sql_statement(formatted), formatted)
        self.assertEqual(_semantic_tokens(raw), _semantic_tokens(formatted))

        # Preserva integralmente funções Oracle, hints, (+), q-quote, strings, binds, subtração e unário
        self.assertIn("/*+ INDEX(C IDX_PED) */", formatted)
        self.assertIn("DECODE(C.STATUS, 'B', 'Baixado', 'A', 'Aberto', 'Outros') AS DESC_STATUS,", formatted)
        self.assertIn("NVL(C.VALOR, 0) VAL_LIQ,", formatted)
        self.assertIn("NVL2(C.DT_CANC, 'C', 'A') SIT,", formatted)
        self.assertIn("TO_DATE('01/10/2026', 'DD/MM/YYYY') DT_REF,", formatted)
        self.assertIn("TRUNC(SYSDATE - 30) DT_LIMITE,", formatted)
        self.assertIn("NVL(C.SALDO, -1) SALDO_DEF,", formatted)
        self.assertIn("OWNER.PKG.CALC(P_ID => C.ID, P_DT => TRUNC(C.DT_EMISSAO)) CALC_RES", formatted)
        self.assertIn("  FROM OWNER.CAPA@DBLINK C,", formatted)
        self.assertIn("       CLIENTE CL", formatted)
        self.assertIn(" WHERE C.CLI_ID = CL.ID(+)", formatted)
        self.assertIn("   AND C.OBS = q'[SELECT FROM WHERE nao deve mudar]'", formatted)
        self.assertIn("   AND C.NOME = 'O''Connor SELECT FROM'", formatted)
        self.assertIn("   AND C.FILIAL = &V_FILIAL", formatted)
        self.assertIn("   AND C.USER_ID = :P_USER /* filtro de usuario */", formatted)

    def test_with_cte_dml_merge_union_and_inline_view(self):
        # CTE + UNION
        cte_sql = (
            "WITH BASE AS (SELECT ID, VALOR FROM MOV WHERE STATUS = 'A') "
            "SELECT B.ID FROM BASE B UNION ALL SELECT C.ID FROM MOV_HIST C ORDER BY 1"
        )
        f_cte = format_sql_statement(cte_sql)
        self.assertEqual(_semantic_tokens(cte_sql), _semantic_tokens(f_cte))
        self.assertEqual(format_sql_statement(f_cte), f_cte)
        self.assertIn("WITH BASE AS (", f_cte)
        self.assertIn("UNION ALL", f_cte)

        # Inline view no FROM
        sub_from = "SELECT A.ID, A.NOME FROM (SELECT ID, NOME FROM CLIENTE WHERE ATIVO = 'S') A WHERE A.ID > 10"
        f_sub = format_sql_statement(sub_from)
        self.assertEqual(_semantic_tokens(sub_from), _semantic_tokens(f_sub))
        self.assertEqual(format_sql_statement(f_sub), f_sub)
        self.assertIn("  FROM (\n       SELECT ID,\n              NOME\n         FROM CLIENTE\n        WHERE ATIVO = 'S'\n       ) A", f_sub)

        # UPDATE / DELETE / INSERT / MERGE
        upd = "UPDATE CAPA C SET C.STATUS = 'B', C.DT_BAIXA = TRUNC(SYSDATE) WHERE C.PEDIDO_ID = 1 AND C.FILIAL = 2"
        f_upd = format_sql_statement(upd)
        self.assertEqual(_semantic_tokens(upd), _semantic_tokens(f_upd))
        self.assertIn("UPDATE CAPA C\n   SET C.STATUS = 'B',\n       C.DT_BAIXA = TRUNC(SYSDATE)\n WHERE C.PEDIDO_ID = 1\n   AND C.FILIAL = 2", f_upd)

        dlt = "DELETE FROM ITEM WHERE PEDIDO_ID = 1 AND SEQ > 5"
        f_dlt = format_sql_statement(dlt)
        self.assertEqual(f_dlt, "DELETE FROM ITEM\n WHERE PEDIDO_ID = 1\n   AND SEQ > 5")

        ins = "INSERT INTO LOG_MOV (ID, MSG, DT_LOG) VALUES (SEQ_LOG.NEXTVAL, 'OK', SYSDATE)"
        f_ins = format_sql_statement(ins)
        self.assertEqual(_semantic_tokens(ins), _semantic_tokens(f_ins))
        self.assertIn("INSERT INTO LOG_MOV (\n       ID,\n       MSG,\n       DT_LOG\n)", f_ins)

        mrg = (
            "MERGE INTO DEST D USING (SELECT ID, VAL FROM ORIG) O ON (D.ID = O.ID) "
            "WHEN MATCHED THEN UPDATE SET D.VAL = O.VAL "
            "WHEN NOT MATCHED THEN INSERT (ID, VAL) VALUES (O.ID, O.VAL)"
        )
        f_mrg = format_sql_statement(mrg)
        self.assertEqual(_semantic_tokens(mrg), _semantic_tokens(f_mrg))
        self.assertEqual(format_sql_statement(f_mrg), f_mrg)
        self.assertIn("MERGE INTO DEST D", f_mrg)
        self.assertIn("WHEN MATCHED THEN", f_mrg)
        self.assertIn("WHEN NOT MATCHED THEN", f_mrg)

    def test_mixed_text_formats_only_sql_blocks(self):
        mixed = (
            "1. FINANCEIRO | CONTAS A RECEBER\n"
            "   1.1 Execute o select abaixo no banco Oracle:\n"
            "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536\n"
            "Sistema apresenta os dados corretos após a validação.\n"
            "\n"
            "2. Conferência final: o update não deve alterar textos comuns."
        )
        result, count = format_sql_in_mixed_text(mixed)
        self.assertEqual(count, 1)
        expected = (
            "1. FINANCEIRO | CONTAS A RECEBER\n"
            "   1.1 Execute o select abaixo no banco Oracle:\n"
            "SELECT C.PEDIDO_ID,\n"
            "       C.DT_EMISSAO,\n"
            "       ROWID\n"
            "  FROM CAPA_MOVIMENTO C\n"
            " WHERE C.PEDIDO_ID = 2536\n"
            "Sistema apresenta os dados corretos após a validação.\n"
            "\n"
            "2. Conferência final: o update não deve alterar textos comuns."
        )
        self.assertEqual(result, expected)

    def test_plain_text_without_sql_is_untouched(self):
        plain = (
            "Observação: o cliente informou que precisa selecionar os pedidos.\n"
            "1. Abrir tela de pedidos\n"
            "   1.1 Conferir update do cadastro e order de emissão."
        )
        blocks = find_sql_line_blocks(plain.split("\n"))
        self.assertEqual(blocks, [])
        out, count = format_sql_in_mixed_text(plain)
        self.assertEqual(count, 0)
        self.assertEqual(out, plain)


class TestSqlFormatterEditorIntegration(unittest.TestCase):
    """Testes de integração com CTkTextbox, RichText, Undo/Redo, Imagens e Persistência SQLite."""

    @classmethod
    def setUpClass(cls):
        cls.root = ctk.CTk()
        cls.root.withdraw()

    @classmethod
    def tearDownClass(cls):
        try:
            cls.root.destroy()
        except Exception:
            pass

    def setUp(self):
        self.tmp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.tmp_dir.name, "test_sql.db")
        init_db(self.db_path)
        self.images_dir = os.path.join(self.tmp_dir.name, "images")
        self.auth = AuthenticationService(db_path=self.db_path)
        self.user, _ = self.auth.create_initial_admin("tester_sql", "Tester SQL", "Senha@1234")
        self.note_service = NoteService(db_path=self.db_path)
        self.image_service = ImageService(db_path=self.db_path, images_dir=self.images_dir)

        self.textbox = ctk.CTkTextbox(self.root, width=760, height=400)
        self.textbox.pack()
        self.rich_text = RichTextController(self.textbox)
        enable_undo_redo(self.textbox)
        self.root.update_idletasks()

    def tearDown(self):
        try:
            self.textbox.destroy()
        except Exception:
            pass
        self.tmp_dir.cleanup()

    def test_format_selected_sql_preserves_surrounding_text_and_rich_formatting(self):
        tb = self.textbox._textbox
        content = (
            "Título importante em negrito\n"
            "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536\n"
            "Rodapé sublinhado e riscado"
        )
        tb.insert("1.0", content)

        # Aplica Negrito na linha 1 e Sublinhado+Riscado na linha 3
        tb.tag_add("sel", "1.0", "1.end")
        self.rich_text.toggle_bold()
        tb.tag_remove("sel", "1.0", "end")

        tb.tag_add("sel", "3.0", "3.end")
        self.rich_text.toggle_underline()
        self.rich_text.toggle_overstrike()
        tb.tag_remove("sel", "1.0", "end")

        reset_undo_stack(self.textbox)

        # Seleciona APENAS a linha 2 (SQL) e clica no botão SQL
        tb.tag_add("sel", "2.0", "2.end")
        self.assertTrue(format_and_highlight_sql(self.textbox, format_keywords=True))

        lines = tb.get("1.0", "end-1c").split("\n")
        self.assertEqual(lines[0], "Título importante em negrito")
        self.assertEqual(lines[1], "SELECT C.PEDIDO_ID,")
        self.assertEqual(lines[2], "       C.DT_EMISSAO,")
        self.assertEqual(lines[3], "       ROWID")
        self.assertEqual(lines[4], "  FROM CAPA_MOVIMENTO C")
        self.assertEqual(lines[5], " WHERE C.PEDIDO_ID = 2536")
        self.assertEqual(lines[6], "Rodapé sublinhado e riscado")

        # Formatação fora do SQL 100% preservada
        self.assertIn(TAG_BOLD, tb.tag_names("1.2"))
        self.assertNotIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("1.2"))
        self.assertIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("2.0"))
        self.assertIn("syntax_sql_keyword", tb.tag_names("2.0"))
        self.assertIn(TAG_UNDERLINE, tb.tag_names("7.2"))
        self.assertIn(TAG_OVERSTRIKE, tb.tag_names("7.2"))
        self.assertNotIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("7.2"))

        # Ctrl+Z desfaz tudo em um passo (texto + Consolas + cores) e mantém B/U/S originais
        self.assertTrue(perform_undo(self.textbox))
        self.assertEqual(tb.get("1.0", "end-1c"), content)
        self.assertIn(TAG_BOLD, tb.tag_names("1.2"))
        self.assertIn(TAG_UNDERLINE, tb.tag_names("3.2"))
        self.assertNotIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("2.0"))

        # Ctrl+Y refaz a formatação SQL
        self.assertTrue(perform_redo(self.textbox))
        self.assertEqual(tb.get("2.0", "6.end"), (
            "SELECT C.PEDIDO_ID,\n"
            "       C.DT_EMISSAO,\n"
            "       ROWID\n"
            "  FROM CAPA_MOVIMENTO C\n"
            " WHERE C.PEDIDO_ID = 2536"
        ))
        self.assertIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("2.0"))

    def test_format_whole_mixed_note_without_selection_preserves_lists_styles_and_inline_image(self):
        tb = self.textbox._textbox
        img_mgr = EditorImageManager(self.textbox, self.image_service)

        # Cria imagem real de teste
        img_path = os.path.join(self.tmp_dir.name, "sample.png")
        Image.new("RGB", (64, 40), color=(30, 120, 200)).save(img_path, format="PNG")

        tb.insert(
            "1.0",
            "1. Passo inicial do atendimento\n"
            "   1.1 Conferir print abaixo:\n"
            "\n"
            "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536\n"
            "\n"
            "2. Finalizar chamado com o cliente."
        )
        # Negrito na linha 1 e Itálico na linha 2
        tb.tag_add("sel", "1.0", "1.end")
        self.rich_text.toggle_bold()
        tb.tag_remove("sel", "1.0", "end")
        tb.tag_add("sel", "2.0", "2.end")
        self.rich_text.toggle_italic()
        tb.tag_remove("sel", "1.0", "end")

        # Insere imagem inline na linha 3
        tb.mark_set("insert", "3.0")
        inserted_meta = img_mgr.insert_image_from_file(img_path)
        self.assertTrue(bool(inserted_meta))
        self.root.update_idletasks()
        self.assertEqual(len(img_mgr.serialize_images()), 1)

        reset_undo_stack(self.textbox)

        # Clica no botão SQL SEM seleção
        self.assertTrue(format_and_highlight_sql(self.textbox, format_keywords=True))
        self.root.update_idletasks()

        full_text = tb.get("1.0", "end-1c")
        self.assertIn("1. Passo inicial do atendimento", full_text)
        self.assertIn("   1.1 Conferir print abaixo:", full_text)
        self.assertIn(
            "SELECT C.PEDIDO_ID,\n"
            "       C.DT_EMISSAO,\n"
            "       ROWID\n"
            "  FROM CAPA_MOVIMENTO C\n"
            " WHERE C.PEDIDO_ID = 2536",
            full_text,
        )
        self.assertIn("2. Finalizar chamado com o cliente.", full_text)
        # Imagem preservada integralmente
        self.assertEqual(len(img_mgr.serialize_images()), 1)
        # Negrito e Itálico preservados fora do SQL
        self.assertIn(TAG_BOLD, tb.tag_names("1.4"))
        self.assertIn(TAG_ITALIC, tb.tag_names("2.6"))

    def test_no_sql_in_note_returns_false_and_keeps_content(self):
        tb = self.textbox._textbox
        plain = "Anotação comum sobre o procedimento de conferência mensal."
        tb.insert("1.0", plain)
        reset_undo_stack(self.textbox)

        self.assertFalse(format_and_highlight_sql(self.textbox, format_keywords=True))
        self.assertEqual(tb.get("1.0", "end-1c"), plain)

    def test_persistence_save_and_reopen_keeps_sql_indentation_and_monospace_priority(self):
        tb = self.textbox._textbox
        tb.insert(
            "1.0",
            "Consulta Oracle:\n"
            "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536",
        )
        self.assertTrue(format_and_highlight_sql(self.textbox, format_keywords=True))

        saved_content = tb.get("1.0", "end-1c")
        saved_fmt = self.rich_text.serialize()
        self.assertIn("family:Consolas", saved_fmt)

        saved_note = self.note_service.save_note(
            self.user.id,
            title="Consulta Pedido",
            content=saved_content,
            formatting_json=saved_fmt,
        )

        # Recarrega em um novo editor (simulando fechar e reabrir o aplicativo)
        reloaded_note = self.note_service.get_note(self.user.id, saved_note.id)
        reopen_box = ctk.CTkTextbox(self.root, width=760, height=400)
        reopen_box.pack()
        try:
            reopen_rt = RichTextController(reopen_box)
            reopen_tb = reopen_box._textbox
            reopen_tb.insert("1.0", reloaded_note.content)
            auto_highlight_content(reopen_box, content=reloaded_note.content)
            reopen_rt.load(reloaded_note.formatting_json)
            self.root.update_idletasks()

            self.assertEqual(reopen_tb.get("1.0", "end-1c"), saved_content)
            self.assertIn(f"{TAG_FAMILY_PREFIX}Consolas", reopen_tb.tag_names("2.0"))
            self.assertIn("syntax_sql_keyword", reopen_tb.tag_names("2.0"))

            # Garante que a tag composta Consolas permanece acima de syntax_sql_keyword
            all_tags = list(reopen_tb.tag_names())
            comp_tags = [t for t in reopen_tb.tag_names("2.0") if t.startswith("rt_comp::Consolas::")]
            self.assertTrue(comp_tags)
            self.assertGreater(all_tags.index(comp_tags[0]), all_tags.index("syntax_sql_keyword"))
        finally:
            reopen_box.destroy()

    def _press_enter(self):
        """Aciona o handler real de Enter acoplado ao editor."""
        return self.rich_text.list_controller._on_return_key()

    def _type_interactive(self, text: str):
        """Simula digitação interativa passando pelo hook Tcl do RichTextController."""
        tb = self.textbox._textbox
        for ch in text:
            tb.tk.call(tb._w, "insert", "insert", ch)

    def test_enter_after_comma_in_select_aligns_next_field_and_preserves_monospace(self):
        tb = self.textbox._textbox
        tb.insert(
            "1.0",
            "SELECT C.PEDIDO_ID, C.DT_EMISSAO, ROWID FROM CAPA_MOVIMENTO C WHERE C.PEDIDO_ID = 2536",
        )
        self.assertTrue(format_and_highlight_sql(self.textbox, format_keywords=True))
        reset_undo_stack(self.textbox)

        # Posiciona cursor logo após a vírgula da linha 2 ("       C.DT_EMISSAO,|")
        tb.mark_set("insert", "2.end")
        res = self._press_enter()
        self.assertEqual(res, "break")
        self.assertEqual(tb.index("insert"), "3.7")
        self.assertEqual(tb.get("3.0", "3.end"), "       ")

        # Continua digitando normalmente sem ajustar espaços manualmente
        self._type_interactive("C.VALOR,")
        self.assertEqual(tb.get("3.0", "3.end"), "       C.VALOR,")
        self.assertIn(f"{TAG_FAMILY_PREFIX}Consolas", tb.tag_names("3.7"))
        self.assertTrue(
            any(t.startswith("rt_comp::Consolas::") for t in tb.tag_names("3.7"))
        )

        # Ctrl+Z desfaz digitação e, em seguida, o Enter com identação
        self.assertTrue(perform_undo(self.textbox))
        self.assertEqual(tb.get("3.0", "3.end"), "       ")
        self.assertTrue(perform_undo(self.textbox))
        self.assertEqual(tb.get("3.0", "3.end"), "       ROWID")

    def test_enter_progressively_typing_sql_and_all_clauses_with_subquery(self):
        tb = self.textbox._textbox

        # 1. Digitação progressiva do zero: SELECT C.PEDIDO_ID, + Enter -> coluna 7
        tb.insert("1.0", "SELECT C.PEDIDO_ID,")
        tb.mark_set("insert", "1.end")
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.index("insert"), "2.7")
        self._type_interactive("C.DT_EMISSAO,")
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.index("insert"), "3.7")
        self._type_interactive("ROWID")
        self.assertEqual(
            tb.get("1.0", "end-1c"),
            "SELECT C.PEDIDO_ID,\n       C.DT_EMISSAO,\n       ROWID",
        )

        # 2. Cláusulas FROM, JOIN, ON, WHERE, GROUP BY, ORDER BY e subconsulta aninhada
        cases = [
            (["SELECT C.ID"], "  FROM CAPA C", 2),
            (["SELECT C.ID"], "  FROM CAPA C,", 7),
            (["SELECT C.ID", "  FROM CAPA C"], "  LEFT JOIN CLIENTE CL", 4),
            (["SELECT C.ID", "  FROM CAPA C", "  LEFT JOIN CLIENTE CL"], "    ON CL.ID = C.CLI_ID", 3),
            (["SELECT C.ID", "  FROM CAPA C"], " WHERE C.PEDIDO_ID = 2536", 3),
            (["SELECT C.ID", "  FROM CAPA C", " WHERE C.PEDIDO_ID = 2536"], "   AND C.STATUS = 'B'", 3),
            (["SELECT C.ID", "  FROM CAPA C"], " GROUP BY C.ID,", 10),
            (["SELECT C.ID", "  FROM CAPA C"], " ORDER BY C.DT_EMISSAO DESC,", 10),
            (["SELECT C.ID", "  FROM CAPA C"], " WHERE C.FILIAL_ID IN (", 7),
            (["SELECT C.ID", "  FROM CAPA C", " WHERE C.FILIAL_ID IN ("], "       SELECT F.ID,", 14),
            (
                ["SELECT C.ID", "  FROM CAPA C", " WHERE C.FILIAL_ID IN (", "       SELECT F.ID", "         FROM FILIAL F"],
                "        WHERE F.ATIVA = 'S'",
                10,
            ),
            (
                ["SELECT C.ID", "  FROM CAPA C", " WHERE C.FILIAL_ID IN (", "       SELECT F.ID", "         FROM FILIAL F"],
                "       )",
                3,
            ),
            (["SELECT C.ID,"], "       DECODE(C.STATUS,", 14),
            (["SELECT C.ID,", "       DECODE(C.STATUS,", "              'B', 'Baixado',"], "              'A', 'Aberto'),", 7),
        ]
        for before, cur_line, expected_col in cases:
            self.assertEqual(
                compute_sql_enter_indent(before, cur_line),
                expected_col,
                f"Falha em {cur_line!r}",
            )

    def test_enter_splitting_select_line_in_middle_aligns_moved_field(self):
        tb = self.textbox._textbox
        tb.insert("1.0", "SELECT C.PEDIDO_ID, C.DT_EMISSAO")
        # Cursor exatamente após a vírgula (antes de ' C.DT_EMISSAO')
        tb.mark_set("insert", "1.19")
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.get("1.0", "end-1c"), "SELECT C.PEDIDO_ID,\n       C.DT_EMISSAO")
        self.assertEqual(tb.index("insert"), "2.7")

    def test_second_enter_on_blank_indented_sql_line_and_semicolon_exit_cleanly(self):
        tb = self.textbox._textbox
        tb.insert("1.0", "SELECT C.PEDIDO_ID\n  FROM CAPA_MOVIMENTO C\n WHERE C.PEDIDO_ID = 2536")
        tb.mark_set("insert", "3.end")

        # 1º Enter prepara linha para AND (3 espaços)
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.index("insert"), "4.3")
        self.assertEqual(tb.get("4.0", "4.end"), "   ")

        # 2º Enter sem digitar nada limpa os espaços e sai da identação na coluna 0
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.get("4.0", "4.end"), "")
        self.assertEqual(tb.index("insert"), "5.0")

        # Comando encerrado com ';' retorna None (volta normalmente ao início da linha)
        tb.delete("1.0", "end")
        tb.insert("1.0", "SELECT C.PEDIDO_ID\n  FROM CAPA C\n WHERE C.PEDIDO_ID = 2536;")
        tb.mark_set("insert", "3.end")
        self.assertIsNone(self._press_enter())

    def test_enter_does_not_affect_plain_portuguese_text_or_multilevel_lists(self):
        tb = self.textbox._textbox

        # Texto normal em português
        tb.insert("1.0", "Select de pedidos não trouxe resultado esperado.")
        tb.mark_set("insert", "1.end")
        self.assertIsNone(self._press_enter())

        # Lista multinível mantém prioridade total
        tb.delete("1.0", "end")
        tb.insert("1.0", "1. Executar consulta no Oracle")
        tb.mark_set("insert", "1.end")
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.get("2.0", "2.end"), "2. ")

    def _press_backspace_real(self):
        """
        Dispara o handler de Backspace e, caso retorne None (como esperado em SQL),
        executa exatamente a ação nativa do Tk Text (apagar 1 caractere antes de 'insert').
        """
        tb = self.textbox._textbox
        res = self.rich_text.list_controller._on_backspace_key()
        if res != "break":
            if tb.tag_ranges("sel"):
                tb.delete("sel.first", "sel.last")
            elif tb.compare("insert", ">", "1.0"):
                tb.delete("insert-1c", "insert")
        return res

    def test_backspace_inside_multiline_sql_only_deletes_char_never_triggers_enter_indent(self):
        tb = self.textbox._textbox
        sql = (
            "SELECT C.PEDIDO_ID,\n"
            "       C.DT_EMISSAO,\n"
            "       ROWID\n"
            "  FROM CAPA_MOVIMENTO C\n"
            " WHERE C.PEDIDO_ID = 2536\n"
            "   AND C.FILIAL_ID IN (\n"
            "       SELECT F.ID,\n"
            "              F.NOME\n"
            "         FROM FILIAL F\n"
            "       )"
        )
        tb.insert("1.0", sql)
        self.assertTrue(format_and_highlight_sql(self.textbox, format_keywords=True))
        original_line_count = len(tb.get("1.0", "end-1c").split("\n"))

        # 1. Backspace após vírgula no SELECT (linha 1): apaga apenas ',', sem quebra de linha
        tb.mark_set("insert", "1.end")
        col_before = int(tb.index("insert").split(".")[1])
        self.assertIsNone(self._press_backspace_real())
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), original_line_count)
        self.assertEqual(tb.get("1.0", "1.end"), "SELECT C.PEDIDO_ID")
        self.assertEqual(tb.index("insert"), f"1.{col_before - 1}")

        # 2. Backspace após vírgula no 2º campo do SELECT (linha 2)
        tb.mark_set("insert", "2.end")
        col_before_2 = int(tb.index("insert").split(".")[1])
        self.assertIsNone(self._press_backspace_real())
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), original_line_count)
        self.assertEqual(tb.get("2.0", "2.end"), "       C.DT_EMISSAO")
        self.assertEqual(tb.index("insert"), f"2.{col_before_2 - 1}")

        # 3. Backspace em espaços de identação dentro de subconsulta (linha 8, col 14 -> col 13)
        tb.mark_set("insert", "8.14")
        self.assertIsNone(self._press_backspace_real())
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), original_line_count)
        self.assertEqual(tb.get("8.0", "8.end"), "             F.NOME")
        self.assertEqual(tb.index("insert"), "8.13")

        # 4. Backspace no WHERE (linha 5): apaga apenas o último dígito '6'
        tb.mark_set("insert", "5.end")
        self.assertIsNone(self._press_backspace_real())
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), original_line_count)
        self.assertEqual(tb.get("5.0", "5.end"), " WHERE C.PEDIDO_ID = 253")
        self.assertEqual(tb.index("insert"), "5.24")

        # 5. Backspace logo após Enter em linha SQL indentada vazia: apaga só 1 espaço (não vira 2º Enter)
        tb.mark_set("insert", "1.end")
        tb.insert("insert", ",")
        self.assertEqual(self._press_enter(), "break")
        self.assertEqual(tb.index("insert"), "2.7")
        lines_after_enter = len(tb.get("1.0", "end-1c").split("\n"))
        self.assertEqual(lines_after_enter, original_line_count + 1)

        self.assertIsNone(self._press_backspace_real())
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), lines_after_enter)
        self.assertEqual(tb.get("2.0", "2.end"), "      ")
        self.assertEqual(tb.index("insert"), "2.6")

        # 6. Guarda explícita: _on_return_key rejeita evento com keysym BackSpace
        fake_bs_event = type("Ev", (), {"keysym": "BackSpace"})()
        self.assertIsNone(self.rich_text.list_controller._on_return_key(fake_bs_event))
        self.assertEqual(len(tb.get("1.0", "end-1c").split("\n")), lines_after_enter)


if __name__ == "__main__":
    unittest.main()
