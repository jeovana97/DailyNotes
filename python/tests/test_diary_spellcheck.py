import unittest
import tempfile
import os
import customtkinter as ctk
from database.migrations import init_db
from models.user import User
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.backup_service import BackupService
from services.spellcheck_service import WindowsSpellCheckService
from views.diary_view import DiaryView


class TestDiarySpellCheckIntegration(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        ctk.set_appearance_mode("Dark")
        cls.root = ctk.CTk()
        cls.root.withdraw()

    @classmethod
    def tearDownClass(cls):
        cls.root.destroy()

    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_spell_diary.db")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.backup_service = BackupService(db_path=self.db_path)
        self.spell_service = WindowsSpellCheckService()

        self.user, _ = self.auth_service.create_initial_admin("spell_tester", "Spell Tester", "pass1234")

        self.view = DiaryView(
            self.root,
            current_user=self.user,
            diary_service=self.diary_service,
            auth_service=self.auth_service,
            backup_service=self.backup_service,
            spell_service=self.spell_service,
        )
        self.view.pack()

    def tearDown(self):
        self.view.destroy()
        self.temp_dir.cleanup()

    def test_spellcheck_highlights_and_status(self):
        if not self.spell_service.is_available:
            self.skipTest("Windows Spell Checking API não disponível.")

        # Insere texto com erro
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Hoje fui ao mercadu comprar pao.")
        self.view._run_spellcheck()

        # Verifica se as tags foram aplicadas
        ranges = self.view.txt_content._textbox.tag_ranges("spelling_error")
        self.assertGreater(len(ranges), 0)

        # Status deve indicar erros encontrados
        status_text = self.view.btn_spell_status.cget("text")
        self.assertIn("erro", status_text)

    def test_word_replacement(self):
        if not self.spell_service.is_available:
            self.skipTest("Windows Spell Checking API não disponível.")

        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Eu comprei mercadu fresco.")
        self.view._run_spellcheck()

        # Localiza o range do erro 'mercadu'
        ranges = self.view.txt_content._textbox.tag_ranges("spelling_error")
        self.assertGreaterEqual(len(ranges), 2)
        start_idx, end_idx = ranges[0], ranges[1]
        err_word = self.view.txt_content._textbox.get(start_idx, end_idx)
        self.assertEqual(err_word, "mercadu")

        # Substitui pela sugestão
        self.view._replace_spelling_error(start_idx, end_idx, "mercado")

        conteudo_atual = self.view.txt_content.get("1.0", "end-1c")
        self.assertIn("mercado fresco", conteudo_atual)
        self.assertNotIn("mercadu", conteudo_atual)

    def test_toggle_spellcheck(self):
        if not self.spell_service.is_available:
            self.skipTest("Windows Spell Checking API não disponível.")

        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Texto com mercadu e cafeh.")
        self.view._run_spellcheck()

        self.assertTrue(self.view.spellcheck_enabled.get())
        self.assertGreater(len(self.view.txt_content._textbox.tag_ranges("spelling_error")), 0)

        # Desativa o corretor
        self.view._toggle_spellcheck()
        self.assertFalse(self.view.spellcheck_enabled.get())
        self.assertEqual(len(self.view.txt_content._textbox.tag_ranges("spelling_error")), 0)
        self.assertIn("Desativado", self.view.btn_spell_status.cget("text"))

        # Reativa o corretor
        self.view._toggle_spellcheck()
        self.assertTrue(self.view.spellcheck_enabled.get())
        self.assertGreater(len(self.view.txt_content._textbox.tag_ranges("spelling_error")), 0)

    def test_f5_inserts_current_datetime_and_supports_undo(self):
        import re
        from utils.syntax_highlighter import perform_undo, reset_undo_stack

        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Registro: ")
        self.view.txt_content._textbox.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        # Aciona F5
        self.view.editor_assist._on_f5()
        text_after = self.view.txt_content.get("1.0", "end-1c")
        self.assertRegex(text_after, r"^Registro: \d{2}/\d{2}/\d{4} \d{2}:\d{2}$")

        # Ctrl+Z desfaz a inserção de data/hora
        self.assertTrue(perform_undo(self.view.txt_content))
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Registro: ")

    def test_ctrl_space_shows_suggestions_popup_and_replaces_only_on_confirm(self):
        if not self.spell_service.is_available:
            self.skipTest("Windows Spell Checking API não disponível.")

        from utils.syntax_highlighter import perform_undo, reset_undo_stack
        from utils.rich_text import TAG_BOLD

        tb = self.view.txt_content._textbox
        assist = self.view.editor_assist

        # 1. Erro ortográfico sob o cursor: Ctrl+Space abre lista SEM substituir automaticamente
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Hoje fui ao mercadu")
        tb.tag_add("sel", "1.12", "1.19")
        self.view.rich_text.toggle_bold()
        tb.tag_remove("sel", "1.0", "end")
        tb.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        options = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertIsNotNone(options)
        self.assertTrue(assist.is_popup_open)
        self.assertIn("mercado", [o.lower() for o in options])
        # Texto original ainda NÃO foi substituído antes da confirmação do usuário
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Hoje fui ao mercadu")

        # Cancelar com Esc fecha a lista sem alterar o texto
        assist.close_popup()
        self.root.update()
        self.assertFalse(assist.is_popup_open)
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Hoje fui ao mercadu")
        self.assertFalse(bool(tb.tag_ranges(assist.TARGET_HIGHLIGHT_TAG)))

        # Reabre Ctrl+Space, seleciona 'mercado' e confirma (Enter) preservando negrito e Undo
        options = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertTrue(assist.is_popup_open)
        mercado_idx = [o.lower() for o in options].index("mercado")
        assist.select_option(mercado_idx)
        applied = assist.confirm_selection()
        self.root.update()

        self.assertFalse(assist.is_popup_open)
        self.assertEqual(applied, ("mercadu", "mercado"))
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Hoje fui ao mercado")
        self.assertIn(TAG_BOLD, tb.tag_names("1.13"))

        # Ctrl+Z desfaz a substituição confirmada
        self.assertTrue(perform_undo(self.view.txt_content))
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Hoje fui ao mercadu")

        # 2. Erro ortográfico imediatamente antes de ponto e espaço: exibe lista e preserva pontuação
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Favor revisar o relatorio. ")
        tb.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        options2 = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertTrue(assist.is_popup_open)
        self.assertIsNotNone(options2)
        self.assertIn("relatório", [o.lower() for o in options2])
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Favor revisar o relatorio. ")

        rel_idx = [o.lower() for o in options2].index("relatório")
        assist.select_option(rel_idx)
        assist.confirm_selection()
        self.root.update()
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), "Favor revisar o relatório. ")

        # 3. Seleção de opção alternativa na lista com ↑/↓ (ex.: escolher 2ª sugestão em vez da 1ª)
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Muito obrigad")
        tb.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        options3 = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertTrue(assist.is_popup_open)
        self.assertGreaterEqual(len(options3), 2)
        self.assertEqual(assist.get_selected_index(), 0)

        # Move seleção para o segundo item com seta para baixo e confirma com Enter
        assist.select_next_option()
        self.assertEqual(assist.get_selected_index(), 1)
        chosen_word = options3[1]
        assist.confirm_selection()
        self.root.update()
        self.assertEqual(self.view.txt_content.get("1.0", "end-1c"), f"Muito {chosen_word}")

        # 4. Cursor em linha válida NÃO captura erro distante em outro parágrafo
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert("1.0", "Linha antiga com mercadu.\nLinha atual pronta. ")
        tb.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        options_distant = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertIsNone(options_distant)
        self.assertFalse(assist.is_popup_open)
        self.assertEqual(
            self.view.txt_content.get("1.0", "end-1c"),
            "Linha antiga com mercadu.\nLinha atual pronta. ",
        )

        # 5. Completamento de frase já escrita na nota aparece como opção na lista para confirmar
        self.view.txt_content.delete("1.0", "end")
        self.view.txt_content.insert(
            "1.0",
            "Relatório de Emissão de Nota Fiscal\nRelatório de Em",
        )
        tb.mark_set("insert", "end-1c")
        reset_undo_stack(self.view.txt_content)

        options4 = assist.trigger_smart_complete_or_correct()
        self.root.update()
        self.assertTrue(assist.is_popup_open)
        self.assertIn("Relatório de Emissão de Nota Fiscal", options4)
        phrase_idx = options4.index("Relatório de Emissão de Nota Fiscal")
        assist.select_option(phrase_idx)
        assist.confirm_selection()
        self.root.update()
        self.assertEqual(
            self.view.txt_content.get("1.0", "end-1c"),
            "Relatório de Emissão de Nota Fiscal\nRelatório de Emissão de Nota Fiscal",
        )


if __name__ == "__main__":
    unittest.main()
