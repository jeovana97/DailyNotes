import os
import tempfile
import unittest
import customtkinter as ctk

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.backup_service import BackupService
from services.diary_service import DiaryService
from services.note_service import NoteService
from utils.date_utils import get_today_iso, add_days_to_iso
from utils.syntax_highlighter import find_query_spans
from views.diary_view import DiaryView
from views.notes_view import NotesView
from views.main_window import MainWindow


class TestInNoteFindCtrlF(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "find_in_note_test.db")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.backup_service = BackupService(db_path=self.db_path)

        self.user, _ = self.auth_service.create_initial_admin(
            "admin_find", "Admin Find", "senha123"
        )

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_find_query_spans_exact_phrase_vs_advanced_search(self):
        text = (
            "Emitir Nota Fiscal hoje.\n"
            "Apenas nota isolada e fiscal isolado.\n"
            "Validar NOTA FISCAL e nóta fiscál no XML @sistema."
        )

        # Modo Ctrl+F (exact_phrase=True): localiza exatamente o trecho inteiro
        exact_spans = find_query_spans(text, "nota fiscal", exact_phrase=True)
        self.assertEqual(len(exact_spans), 3)
        matched_texts = [text[s:e] for s, e in exact_spans]
        self.assertEqual(matched_texts, ["Nota Fiscal", "NOTA FISCAL", "nóta fiscál"])

        # Permite localizar caractere único / símbolo no modo Ctrl+F
        single_spans = find_query_spans(text, "@", exact_phrase=True)
        self.assertEqual(len(single_spans), 1)
        self.assertEqual(text[single_spans[0][0]:single_spans[0][1]], "@")

        # Modo Pesquisa Avançada (exact_phrase=False, padrão): mantém busca por palavras separadas
        word_spans = find_query_spans(text, "nota fiscal", exact_phrase=False)
        self.assertGreater(len(word_spans), 3)

    def test_diary_view_ctrl_f_open_search_navigate_edit_and_close(self):
        today = get_today_iso()
        yesterday = add_days_to_iso(today, -1)
        self.diary_service.save_entry(
            self.user.id,
            today,
            "Linha 1: Erro na Nota Fiscal.\n"
            "Linha 2: Conferir nota e fiscal separados.\n"
            "Linha 3: Reenvio de NOTA FISCAL concluído.\n"
            "Linha 4: Protocolo de nóta fiscál aprovado.",
        )
        self.diary_service.save_entry(
            self.user.id,
            yesterday,
            "Ontem tivemos apenas uma Nota Fiscal pendente.",
        )

        root = ctk.CTk()
        root.withdraw()
        try:
            view = DiaryView(
                root,
                current_user=self.user,
                diary_service=self.diary_service,
                auth_service=self.auth_service,
                backup_service=self.backup_service,
            )
            view.pack(fill="both", expand=True)
            root.update()

            # Barra inicia fechada
            self.assertFalse(view.find_bar.is_open)

            # Ctrl+F abre a barra de pesquisa
            res = view._on_ctrl_f()
            root.update()
            self.assertEqual(res, "break")
            self.assertTrue(view.find_bar.is_open)

            # Pesquisa trecho "nota fiscal" -> 3 ocorrências destacadas
            view.find_bar.set_query("nota fiscal")
            root.update()
            self.assertEqual(len(view.find_bar.matches), 3)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 3")
            self.assertEqual(view.find_bar.btn_next.cget("state"), "normal")
            self.assertEqual(view.find_bar.btn_prev.cget("state"), "normal")

            tb = view.txt_content._textbox
            self.assertTrue(bool(tb.tag_ranges("search_highlight")))
            self.assertTrue(bool(tb.tag_ranges("search_highlight_current")))

            # Navega para próxima (wrap-around) e anterior
            self.assertEqual(view.find_bar.next_match(), 1)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "2 de 3")
            self.assertEqual(view.find_bar.next_match(), 2)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "3 de 3")
            self.assertEqual(view.find_bar.next_match(), 0)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 3")
            self.assertEqual(view.find_bar.prev_match(), 2)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "3 de 3")

            # Troca de dia atualiza automaticamente os resultados para o dia anterior (1 ocorrência)
            view._on_prev_day()
            root.update()
            self.assertTrue(view.find_bar.is_open)
            self.assertEqual(len(view.find_bar.matches), 1)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 1")

            # Pesquisa sem resultados exibe "0 resultados" e desabilita navegação
            view.find_bar.set_query("termo_inexistente_xyz")
            root.update()
            self.assertEqual(len(view.find_bar.matches), 0)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "0 resultados")
            self.assertEqual(view.find_bar.btn_next.cget("state"), "disabled")
            self.assertEqual(view.find_bar.btn_prev.cget("state"), "disabled")
            self.assertFalse(bool(tb.tag_ranges("search_highlight")))

            # Pesquisar/navegar nunca marca a nota como alterada
            self.assertFalse(view.has_unsaved_changes)

            # Fechar com Esc limpa destaques e volta à edição normal
            esc_res = view._on_escape_key()
            root.update()
            self.assertEqual(esc_res, "break")
            self.assertFalse(view.find_bar.is_open)
            self.assertFalse(bool(tb.tag_ranges("search_highlight")))
            self.assertFalse(bool(tb.tag_ranges("search_highlight_current")))

            # Pré-preenchimento ao abrir Ctrl+F com palavra selecionada no editor
            tb.tag_remove("sel", "1.0", "end")
            tb.tag_add("sel", "1.0", "1.5")  # "Ontem"
            view.open_find_bar()
            root.update()
            self.assertEqual(view.find_bar.query, "Ontem")
            self.assertEqual(len(view.find_bar.matches), 1)

            # Edição no texto enquanto a barra está aberta atualiza a contagem sem perder a edição
            tb.insert("end", " Ontem novamente.")
            view._on_text_modified()
            root.update()
            self.assertEqual(len(view.find_bar.matches), 2)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 2")

            view.find_bar.close()
            self.assertFalse(view.find_bar.is_open)
        finally:
            try:
                root.destroy()
            except Exception:
                pass

    def test_notes_view_ctrl_f_and_advanced_search_compatibility(self):
        n1 = self.note_service.save_note(
            self.user.id,
            title="Script SQL",
            content="SELECT * FROM clientes;\nSELECT id FROM clientes WHERE ativo = 1;",
        )
        n2 = self.note_service.save_note(
            self.user.id,
            title="Resumo Geral",
            content="Apenas um lembrete de clientes ativos.",
        )

        root = ctk.CTk()
        root.withdraw()
        try:
            view = NotesView(
                root,
                current_user=self.user,
                note_service=self.note_service,
                initial_note_id=n1.id,
            )
            view.pack(fill="both", expand=True)
            root.update()

            # Abre Ctrl+F e localiza "FROM clientes" na Nota 1
            view.open_find_bar()
            view.find_bar.set_query("FROM clientes")
            root.update()
            self.assertTrue(view.find_bar.is_open)
            self.assertEqual(len(view.find_bar.matches), 2)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 2")

            # F3 e Shift+F3 navegam na find_bar aberta
            view._next_search_match()
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "2 de 2")
            view._prev_search_match()
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 2")

            # Ao carregar Nota 2 com a barra aberta, atualiza a busca automaticamente
            view.load_note(n2.id)
            root.update()
            self.assertTrue(view.find_bar.is_open)
            self.assertEqual(len(view.find_bar.matches), 0)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "0 resultados")

            view.find_bar.set_query("clientes")
            root.update()
            self.assertEqual(len(view.find_bar.matches), 1)
            self.assertEqual(view.find_bar.lbl_count.cget("text"), "1 de 1")

            # Fechar barra limpa destaques sem alterar status de salvamento
            view.close_find_bar()
            root.update()
            self.assertFalse(view.find_bar.is_open)
            self.assertFalse(view.has_unsaved_changes)
            self.assertFalse(bool(view.txt_content._textbox.tag_ranges("search_highlight")))

            # Continua compatível com destaque da Pesquisa Avançada (highlight_query + F3)
            view.highlight_query = "SELECT"
            view.load_note(n1.id, preserve_highlight=True)
            root.update()
            self.assertFalse(view.find_bar.is_open)
            self.assertEqual(len(view._search_matches), 2)
            view._next_search_match()
            self.assertEqual(view._current_match_idx, 1)
        finally:
            try:
                root.destroy()
            except Exception:
                pass

    def test_main_window_ctrl_f_dispatches_only_to_note_views(self):
        app = MainWindow(db_path=self.db_path)
        app.withdraw()
        try:
            app.update()
            app._on_login_success(self.user)
            app.update()

            # 1. Diário do Dia (tela inicial): Ctrl+F abre find_bar do Diário
            self.assertEqual(app._on_global_ctrl_f(), "break")
            self.assertTrue(app.active_view.find_bar.is_open)
            self.assertEqual(app._on_global_escape(), "break")
            self.assertFalse(app.active_view.find_bar.is_open)

            # 2. Notas & Pastas: Ctrl+F abre find_bar de Notas & Pastas
            app.navigate_to("notes")
            app.update()
            self.assertEqual(app._on_global_ctrl_f(), "break")
            self.assertTrue(app.active_view.find_bar.is_open)
            self.assertEqual(app._on_global_escape(), "break")
            self.assertFalse(app.active_view.find_bar.is_open)

            # 3. Pesquisa Avançada: Ctrl+F NÃO interfere na busca avançada
            app.navigate_to("search")
            app.update()
            self.assertIsNone(app._on_global_ctrl_f())
        finally:
            try:
                app.destroy()
            except Exception:
                pass


if __name__ == "__main__":
    unittest.main()
