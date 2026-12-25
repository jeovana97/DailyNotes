import os
import tempfile
import unittest
import customtkinter as ctk

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.image_service import ImageService
from services.note_service import NoteService
from utils.multilevel_list import (
    TAG_LIST_LEVEL_PREFIX,
    compute_renumbered_prefixes,
    format_list_prefix,
    parse_list_line,
)
from utils.rich_clipboard import segments_to_html_fragment, segments_to_rtf
from utils.rich_text import (
    RichTextController,
    TAG_BOLD,
    TAG_ITALIC,
    TAG_OVERSTRIKE,
    TAG_UNDERLINE,
)
from utils.syntax_highlighter import enable_undo_redo, perform_redo, perform_undo
from views.components.dialogs import DiaryNoteReaderDialog
from views.components.note_images import EditorImageManager


class TestMultilevelLists(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_lists.db")
        self.images_dir = os.path.join(self.temp_dir.name, "images")
        init_db(self.db_path)
        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.image_service = ImageService(db_path=self.db_path, images_dir=self.images_dir)
        self.user, _ = self.auth_service.create_initial_admin(
            "list_tester", "Usuário Listas", "senha1234"
        )

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_parser_and_renumbering_pure_logic(self):
        # 1. Reconhece lista numerada com e sem ponto final em subníveis (exemplo real do usuário)
        p0 = parse_list_line("1. FINANCEIRO | CONTAS A RECEBER")
        self.assertIsNotNone(p0)
        self.assertEqual((p0.kind, p0.level, p0.body), ("numbered", 0, "FINANCEIRO | CONTAS A RECEBER"))

        p1 = parse_list_line("   1.1 Selecione a situação dos documentos: BAIXADOS.")
        self.assertIsNotNone(p1)
        self.assertEqual((p1.kind, p1.level), ("numbered", 1))

        p2 = parse_list_line("       1.2.1 Informe o período de vencimento: 01/10/2026 a 30/10/2026.")
        self.assertIsNotNone(p2)
        self.assertEqual((p2.kind, p2.level), ("numbered", 2))

        # 2. Não gera falso positivo para anos, datas ou valores decimais
        for non_list in (
            "2026 foi um ano produtivo",
            "01/10/2026 reunião de equipe",
            "0.5 kg de café",
            "01.10.2026 relatório",
            "Observação sem marcador",
            "",
        ):
            self.assertIsNone(parse_list_line(non_list), f"Falso positivo em: {non_list!r}")

        # 3. Marcadores multiníveis
        b0 = parse_list_line("• Item principal")
        b1 = parse_list_line("   ◦ Subitem")
        b2 = parse_list_line("      ▪ Detalhe")
        self.assertEqual((b0.kind, b0.level), ("bullet", 0))
        self.assertEqual((b1.kind, b1.level), ("bullet", 1))
        self.assertEqual((b2.kind, b2.level), ("bullet", 2))

        # 4. Renumeração hierárquica preservando parágrafos/observações no meio e reiniciando após '---'
        lines = [
            "1. Primeiro",
            "   1.9. Sub A",
            "      1.9.5. Detalhe A1",
            "   Observação intercalada entre itens",
            "   1.9. Sub B",
            "      1.9.8. Detalhe B1",
            "   1.9. Sub C",
            "9. Segundo",
            "   9.4. Sub 2A",
            "---",
            "5. Nova lista independente",
        ]
        plan = compute_renumbered_prefixes(lines)
        computed = [(ln, new_p.strip()) for ln, _old, new_p, _lvl, _k in plan]
        self.assertEqual(
            computed,
            [
                (1, "1."),
                (2, "1.1."),
                (3, "1.1.1."),
                (5, "1.2."),
                (6, "1.2.1."),
                (7, "1.3."),
                (8, "2."),
                (9, "2.1."),
                (11, "1."),
            ],
        )

    def test_interactive_multilevel_workflow_tab_shift_tab_enter_delete_and_undo(self):
        """
        Reproduz interativamente o exemplo completo de lista multinível do usuário
        usando Enter, Tab, Shift+Tab, Shift+Enter, Backspace, formatação B/I/U/S,
        conversão Numerada <-> Marcadores e Undo/Redo (Ctrl+Z / Ctrl+Y).
        """
        root = ctk.CTk()
        root.withdraw()
        try:
            box = ctk.CTkTextbox(root, width=680, height=340)
            box.pack()
            tb = box._textbox
            enable_undo_redo(box)
            rt = RichTextController(box)
            lc = rt.list_controller
            root.update()

            # 1. Inicia lista numerada e constrói exatamente o procedimento hierárquico
            rt.toggle_numbered_list()
            self.assertEqual(tb.get("1.0", "end-1c"), "1. ")
            tb.insert("insert", "FINANCEIRO | CONTAS A RECEBER")

            # Enter -> 2., Tab -> 1.1.
            self.assertEqual(lc._on_return_key(), "break")
            self.assertEqual(tb.get("2.0", "2.end"), "2. ")
            self.assertEqual(lc._on_tab_key(), "break")
            self.assertEqual(tb.get("2.0", "2.end"), "   1.1. ")
            tb.insert("insert", "Selecione a situação: BAIXADOS.")

            # Enter -> 1.2.
            lc._on_return_key()
            self.assertEqual(tb.get("3.0", "3.end"), "   1.2. ")
            tb.insert("insert", "Selecione o tipo: SIMPLIFICADO.")

            # Enter -> 1.3., Tab -> 1.2.1.
            lc._on_return_key()
            lc._on_tab_key()
            self.assertEqual(tb.get("4.0", "4.end"), "      1.2.1. ")
            tb.insert("insert", "Informe o período: 01/10/2026 a 30/10/2026.")

            # Enter -> 1.2.2., Shift+Tab -> 1.3.
            lc._on_return_key()
            self.assertEqual(tb.get("5.0", "5.end"), "      1.2.2. ")
            self.assertEqual(lc._on_shift_tab_key(), "break")
            self.assertEqual(tb.get("5.0", "5.end"), "   1.3. ")
            tb.insert("insert", "Selecione a ordenação: DATA DE EMISSÃO.")

            # Enter -> 1.4., Shift+Tab -> 2.
            lc._on_return_key()
            lc._on_shift_tab_key()
            self.assertEqual(tb.get("6.0", "6.end"), "2. ")
            tb.insert("insert", "Sistema apresenta data desordenada.")

            expected_lines = [
                "1. FINANCEIRO | CONTAS A RECEBER",
                "   1.1. Selecione a situação: BAIXADOS.",
                "   1.2. Selecione o tipo: SIMPLIFICADO.",
                "      1.2.1. Informe o período: 01/10/2026 a 30/10/2026.",
                "   1.3. Selecione a ordenação: DATA DE EMISSÃO.",
                "2. Sistema apresenta data desordenada.",
            ]
            self.assertEqual(tb.get("1.0", "end-1c").split("\n"), expected_lines)

            # Verifica tags visuais de recuo aplicadas por nível
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}0", tb.tag_names("1.0"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}1", tb.tag_names("2.0"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}2", tb.tag_names("4.0"))

            # 2. Aplica Negrito, Itálico, Sublinhado e Riscado dentro de itens da lista
            tb.tag_remove("sel", "1.0", "end")
            tb.tag_add("sel", "2.8", "2.17")  # "Selecione" em 1.1.
            rt.toggle_bold()
            rt.toggle_italic()
            rt.toggle_underline()
            rt.toggle_overstrike()
            for tag in (TAG_BOLD, TAG_ITALIC, TAG_UNDERLINE, TAG_OVERSTRIKE):
                self.assertIn(tag, tb.tag_names("2.10"))

            # 3. Inserir item no meio (após 1.1.) renumera 1.2., 1.2.1., 1.3. preservando B/I/U/S!
            tb.tag_remove("sel", "1.0", "end")
            tb.mark_set("insert", "2.end")
            lc._on_return_key()
            tb.insert("insert", "Item intermediário inserido.")
            lines_after_insert = tb.get("1.0", "end-1c").split("\n")
            self.assertEqual(lines_after_insert[2], "   1.2. Item intermediário inserido.")
            self.assertEqual(lines_after_insert[3], "   1.3. Selecione o tipo: SIMPLIFICADO.")
            self.assertEqual(lines_after_insert[4], "      1.3.1. Informe o período: 01/10/2026 a 30/10/2026.")
            self.assertEqual(lines_after_insert[5], "   1.4. Selecione a ordenação: DATA DE EMISSÃO.")
            self.assertEqual(lines_after_insert[6], "2. Sistema apresenta data desordenada.")
            # Formatação em 1.1. permaneceu intacta
            for tag in (TAG_BOLD, TAG_ITALIC, TAG_UNDERLINE, TAG_OVERSTRIKE):
                self.assertIn(tag, tb.tag_names("2.10"))

            # 4. Inserir parágrafo/observação no meio com Shift+Enter e continuar lista após observação
            tb.mark_set("insert", "3.end")
            self.assertEqual(lc._on_shift_return_key(), "break")
            tb.insert("insert", "Observação: este campo é obrigatório.")
            lines_with_obs = tb.get("1.0", "end-1c").split("\n")
            self.assertEqual(lines_with_obs[3], "Observação: este campo é obrigatório.")
            self.assertEqual(lines_with_obs[4], "   1.3. Selecione o tipo: SIMPLIFICADO.")

            # Continua a lista na linha logo após a observação clicando em Lista Numerada
            tb.insert("4.end", "\n")
            tb.mark_set("insert", "5.0")
            rt.toggle_numbered_list()
            tb.insert("insert", "Passo continuado após observação.")
            lines_continued = tb.get("1.0", "end-1c").split("\n")
            self.assertEqual(lines_continued[4], "   1.3. Passo continuado após observação.")
            self.assertEqual(lines_continued[5], "   1.4. Selecione o tipo: SIMPLIFICADO.")

            # 5. Backspace logo após o prefixo recua nível (1.3. -> 2.) e depois remove prefixo em nível 0
            tb.mark_set("insert", "5.8")  # logo após "   1.3. "
            self.assertEqual(lc._on_backspace_key(), "break")
            self.assertTrue(tb.get("5.0", "5.end").startswith("2. Passo continuado"))
            tb.mark_set("insert", "5.3")  # logo após "2. "
            self.assertEqual(lc._on_backspace_key(), "break")
            self.assertEqual(tb.get("5.0", "5.end"), "Passo continuado após observação.")
            # Item seguinte voltou para 1.3. automaticamente
            self.assertEqual(tb.get("6.0", "6.end"), "   1.3. Selecione o tipo: SIMPLIFICADO.")

            # 6. Enter em item vazio de subnível recua para nível 0; Enter novamente encerra lista
            tb.mark_set("insert", "6.end")
            lc._on_return_key()  # cria "   1.4. " vazio na linha 7
            self.assertEqual(tb.get("7.0", "7.end"), "   1.4. ")
            lc._on_return_key()  # recua para "2. "
            self.assertEqual(tb.get("7.0", "7.end"), "2. ")
            lc._on_return_key()  # encerra a lista deixando linha vazia
            self.assertEqual(tb.get("7.0", "7.end"), "")

            # 7. Converter seleção de lista numerada para marcadores preservando níveis e voltar
            tb.tag_remove("sel", "1.0", "end")
            tb.tag_add("sel", "1.0", "2.end")
            rt.toggle_bullet_list()
            self.assertTrue(tb.get("1.0", "1.end").startswith("• "))
            self.assertTrue(tb.get("2.0", "2.end").startswith("   ◦ "))

            # Converte de volta para numerada preservando níveis
            tb.tag_remove("sel", "1.0", "end")
            tb.tag_add("sel", "1.0", "2.end")
            rt.toggle_numbered_list()
            self.assertTrue(tb.get("1.0", "1.end").startswith("1. "))
            self.assertTrue(tb.get("2.0", "2.end").startswith("   1.1. "))

            # 8. Undo/Redo (Ctrl+Z / Ctrl+Y) desfaz e refaz atomicamente
            before_undo = tb.get("1.0", "end-1c")
            perform_undo(box)
            self.assertTrue(tb.get("1.0", "1.end").startswith("• "))
            perform_redo(box)
            self.assertEqual(tb.get("1.0", "end-1c"), before_undo)
        finally:
            EditorImageManager.clear_rich_clipboard()
            root.destroy()

    def test_persistence_copy_paste_html_rtf_and_reader_dialog_controls(self):
        """
        Valida:
        - Persistência completa (salvar no SQLite e reabrir no editor / leitor) preservando
          hierarquia, numeração, B/I/U/S e tags de recuo;
        - Copiar e colar lista multinível formatada entre notas + geração HTML/RTF;
        - Controles visuais na barra de formatação desabilitados em Somente Leitura e
          habilitados ao entrar em Modo Edição.
        """
        root = ctk.CTk()
        root.withdraw()
        try:
            # Editor de origem
            src_box = ctk.CTkTextbox(root, width=620, height=280)
            src_box.pack()
            src_tb = src_box._textbox
            enable_undo_redo(src_box)
            src_img_mgr = EditorImageManager(src_box, image_service=self.image_service, read_only=False)
            src_rt = RichTextController(src_box)

            sample_doc = (
                "1. FINANCEIRO | CONTAS A RECEBER\n"
                "   1.1. Selecione a situação: BAIXADOS.\n"
                "   1.2. Selecione o tipo: SIMPLIFICADO.\n"
                "      1.2.1. Informe o período de vencimento.\n"
                "2. Sistema apresenta data desordenada."
            )
            src_tb.insert("1.0", sample_doc)
            src_rt.list_controller.apply_visual_indents()

            # Aplica Negrito na linha 1 e Sublinhado em 1.2.1.
            src_tb.tag_add("sel", "1.3", "1.13")
            src_rt.toggle_bold()
            src_tb.tag_remove("sel", "1.0", "end")
            src_tb.tag_add("sel", "4.13", "4.20")
            src_rt.toggle_underline()
            src_tb.tag_remove("sel", "1.0", "end")

            saved_text = src_tb.get("1.0", "end-1c")
            saved_fmt = src_rt.serialize()

            # 1. Salva no SQLite (Diário) e recarrega em um editor novo
            self.diary_service.save_entry(
                self.user.id, "2026-12-09", saved_text, formatting_json=saved_fmt
            )
            reloaded = self.diary_service.get_entry_by_date(self.user.id, "2026-12-09")
            self.assertEqual(reloaded.content, sample_doc)

            dst_box = ctk.CTkTextbox(root, width=620, height=280)
            dst_box.pack()
            dst_tb = dst_box._textbox
            enable_undo_redo(dst_box)
            dst_img_mgr = EditorImageManager(dst_box, image_service=self.image_service, read_only=False)
            dst_rt = RichTextController(dst_box)

            dst_tb.insert("1.0", reloaded.content)
            dst_rt.load(reloaded.formatting_json)

            self.assertEqual(dst_tb.get("1.0", "end-1c"), sample_doc)
            self.assertIn(TAG_BOLD, dst_tb.tag_names("1.5"))
            self.assertIn(TAG_UNDERLINE, dst_tb.tag_names("4.15"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}0", dst_tb.tag_names("1.0"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}1", dst_tb.tag_names("2.0"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}2", dst_tb.tag_names("4.0"))

            # 2. Copiar e colar lista multinível preservando hierarquia e formatação (interno + HTML/RTF)
            self.assertTrue(src_img_mgr.copy_range("1.0", "end-1c"))
            rich_clip = EditorImageManager._RICH_CLIPBOARD
            self.assertIsNotNone(rich_clip)
            segments = rich_clip["segments"]

            # Valida geração HTML e RTF preservando espaços e tags
            html_out = segments_to_html_fragment(segments)
            rtf_out = segments_to_rtf(segments).decode("ascii", errors="ignore")
            self.assertIn("<strong>FINANCEIRO</strong>", html_out)
            self.assertIn("1.2.1.", html_out)
            self.assertIn("&nbsp;", html_out)
            self.assertIn("\\b", rtf_out)
            self.assertIn("1.2.1.", rtf_out)

            # Cola em um terceiro editor limpo
            paste_box = ctk.CTkTextbox(root, width=620, height=280)
            paste_box.pack()
            paste_tb = paste_box._textbox
            enable_undo_redo(paste_box)
            paste_img_mgr = EditorImageManager(paste_box, image_service=self.image_service, read_only=False)
            paste_rt = RichTextController(paste_box)
            self.assertTrue(paste_img_mgr.paste_rich_segments(segments))
            self.assertEqual(paste_tb.get("1.0", "end-1c"), sample_doc)
            self.assertIn(TAG_BOLD, paste_tb.tag_names("1.5"))
            self.assertIn(TAG_UNDERLINE, paste_tb.tag_names("4.15"))
            self.assertIn(f"{TAG_LIST_LEVEL_PREFIX}2", paste_tb.tag_names("4.0"))

            # 3. Verifica controles visuais no leitor modal (desabilitados em Somente Leitura, ativos em Edição)
            dlg = DiaryNoteReaderDialog(
                parent=root,
                diary_service=self.diary_service,
                user_id=self.user.id,
                date_iso="2026-12-09",
            )
            root.update()
            for btn_name in ("btn_list_numbered", "btn_list_bullet", "btn_list_outdent", "btn_list_indent"):
                self.assertTrue(hasattr(dlg, btn_name), f"Botão {btn_name} ausente no leitor")
                self.assertEqual(getattr(dlg, btn_name).cget("state"), "disabled")

            dlg._enable_edit_mode()
            root.update()
            for btn_name in ("btn_list_numbered", "btn_list_bullet", "btn_list_outdent", "btn_list_indent"):
                self.assertEqual(getattr(dlg, btn_name).cget("state"), "normal")
            dlg.destroy()
        finally:
            EditorImageManager.clear_rich_clipboard()
            root.destroy()


if __name__ == "__main__":
    unittest.main()
