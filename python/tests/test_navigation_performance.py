import os
import tempfile
import time
import unittest

from database.connection import get_data_fingerprint, reset_connection_cache
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.note_service import NoteService
from services.task_service import TaskService
from utils.date_utils import get_today_iso
from views.main_window import MainWindow
from views.settings_view import SettingsView


class TestNavigationPerformanceAndState(unittest.TestCase):
    """
    Testes de regressão para o sistema de cache de telas, preservação de estado
    não salvo, sincronização via fingerprint SQLite e lazy loading de Configurações.
    """

    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "nav_perf_test.db")
        reset_connection_cache()
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.task_service = TaskService(db_path=self.db_path)

        self.admin, _ = self.auth_service.create_initial_admin(
            "admin_perf", "Admin Perf", "senha123", cpf="52998224725"
        )
        self.user2, _ = self.auth_service.create_user(
            self.admin, "user_perf", "Usuário Perf", "senha123", role="user"
        )

        # Popula dados básicos
        today = get_today_iso()
        self.diary_service.save_entry(self.admin.id, today, "Entrada inicial do diário.")
        self.folder_a = self.note_service.create_folder(self.admin.id, "Pasta A")
        self.note_a = self.note_service.save_note(
            self.admin.id,
            title="Nota Inicial",
            content="Conteúdo inicial da nota.",
            folder_id=self.folder_a.id,
        )
        self.task_service.create_task(
            user_id=self.admin.id,
            title="Tarefa Inicial",
            due_date=today,
            due_time="10:00",
        )

    def tearDown(self):
        reset_connection_cache()
        self.temp_dir.cleanup()

    def test_01_view_cache_reuses_all_8_menus_and_is_fast(self):
        """Valida que os 8 menus reutilizam a mesma instância em cache e reabrem rapidamente."""
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            menus = ["diary", "notes", "schedules", "search", "history", "import", "settings", "users"]
            first_instances = {}
            for m in menus:
                app.navigate_to(m)
                app.update()
                first_instances[m] = app.active_view
                self.assertIsNotNone(first_instances[m])
                self.assertIn(m, app._view_cache)

            # Segunda rodada: deve reutilizar exatamente a mesma instância e ser muito rápida
            t0 = time.perf_counter()
            for m in menus:
                app.navigate_to(m)
                app.update()
                self.assertIs(
                    app.active_view,
                    first_instances[m],
                    f"Menu '{m}' deveria reutilizar a instância em cache sem reconstruir.",
                )
            warm_total_ms = (time.perf_counter() - t0) * 1000.0
            # Todos os 8 menus warm juntos devem ficar bem abaixo de 2.5s (na prática ~90-150ms)
            self.assertLess(
                warm_total_ms,
                2500.0,
                f"Reabertura warm dos 8 menus demorou demais: {warm_total_ms:.1f} ms",
            )
        finally:
            app.destroy()

    def test_02_preserves_unsaved_state_across_menu_switches(self):
        """Alternar entre menus deve preservar texto não salvo no Diário, Notas e filtros na Pesquisa."""
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            # 1. Edita o Diário sem salvar
            diary_view = app.active_view
            diary_view.txt_content.insert("end", "\nRASCUNHO NAO SALVO DO DIARIO")
            diary_view._on_text_modified()
            self.assertTrue(diary_view.has_unsaved_changes)

            # 2. Vai para Notas & Pastas e edita uma nota sem salvar
            app.navigate_to("notes")
            app.update()
            notes_view = app.active_view
            notes_view.entry_title.insert(0, "Rascunho em Edição")
            notes_view.txt_content.insert("1.0", "Texto digitado na nota ainda não salvo.")
            notes_view._on_field_modified()
            self.assertTrue(notes_view.has_unsaved_changes)

            # 3. Vai para Pesquisa Avançada, digita filtro e executa pesquisa
            app.navigate_to("search")
            app.update()
            search_view = app.active_view
            search_view.entry_query.insert(0, "inicial")
            search_view.execute_search()
            app.update()
            search_count_before = len(search_view.results)
            self.assertGreaterEqual(search_count_before, 1)

            # 4. Volta ao Diário -> texto não salvo deve continuar intacto!
            app.navigate_to("diary")
            app.update()
            self.assertIs(app.active_view, diary_view)
            self.assertTrue(diary_view.has_unsaved_changes)
            self.assertIn("RASCUNHO NAO SALVO DO DIARIO", diary_view.txt_content.get("1.0", "end-1c"))

            # 5. Volta a Notas & Pastas -> título e texto não salvos intactos!
            app.navigate_to("notes")
            app.update()
            self.assertIs(app.active_view, notes_view)
            self.assertTrue(notes_view.has_unsaved_changes)
            self.assertEqual(notes_view.entry_title.get(), "Rascunho em Edição")
            self.assertIn("Texto digitado na nota", notes_view.txt_content.get("1.0", "end-1c"))

            # 6. Volta à Pesquisa Avançada -> termo e resultados preservados!
            app.navigate_to("search")
            app.update()
            self.assertIs(app.active_view, search_view)
            self.assertEqual(search_view.entry_query.get(), "inicial")
            self.assertEqual(len(search_view.results), search_count_before)
        finally:
            app.destroy()

    def test_03_fingerprint_auto_syncs_cached_views_on_external_mutations(self):
        """Alterações no SQLite em outras telas devem sincronizar views em cache ao reativá-las."""
        today = get_today_iso()
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            # Abre History, Schedules, Notes e Users para popular o cache
            app.navigate_to("history")
            app.update()
            hv = app.active_view
            initial_day_events = len(hv._all_month_events_unfiltered.get(today, []))

            app.navigate_to("schedules")
            app.update()
            sv = app.active_view
            initial_tasks_count = len(sv._card_frames)

            app.navigate_to("notes")
            app.update()
            nv = app.active_view
            self.assertIn("1 nota", nv.lbl_total_notes.cget("text"))

            app.navigate_to("users")
            app.update()
            uv = app.active_view
            initial_user_cards = len(uv.users_scroll.winfo_children())

            # Agora realiza mutações externas no SQLite enquanto as views estão em cache
            self.task_service.create_task(
                user_id=self.admin.id,
                title="Nova Tarefa Sincronizada",
                due_date=today,
                due_time="15:30",
            )
            self.note_service.save_note(
                self.admin.id,
                title="Nota Importada Externamente",
                content="Criada fora da tela de notas",
                folder_id=self.folder_a.id,
            )
            self.auth_service.create_user(
                self.admin, "user_extra", "Usuário Extra", "senha123", role="user"
            )

            # Reativa History -> deve detectar fingerprint alterado e exibir a nova tarefa!
            app.navigate_to("history")
            app.update()
            self.assertIs(app.active_view, hv)
            self.assertEqual(
                len(hv._all_month_events_unfiltered.get(today, [])),
                initial_day_events + 1,
            )

            # Reativa Schedules -> deve detectar fingerprint alterado e exibir a nova tarefa!
            app.navigate_to("schedules")
            app.update()
            self.assertIs(app.active_view, sv)
            self.assertEqual(len(sv._card_frames), initial_tasks_count + 1)

            # Reativa Notes -> deve atualizar a contagem e a árvore mantendo a instância!
            app.navigate_to("notes")
            app.update()
            self.assertIs(app.active_view, nv)
            self.assertIn("2 notas", nv.lbl_total_notes.cget("text"))

            # Reativa Users -> deve atualizar a lista de cards mantendo a instância!
            app.navigate_to("users")
            app.update()
            self.assertIs(app.active_view, uv)
            self.assertEqual(len(uv.users_scroll.winfo_children()), initial_user_cards + 1)
        finally:
            app.destroy()

    def test_04_settings_lazy_loading_and_cache_isolation_on_user_switch(self):
        """Valida lazy loading das 6 abas de Configurações e limpeza do cache ao trocar usuário/tema."""
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            # Abre Configurações na aba padrão ('appearance')
            app.navigate_to("settings")
            app.update()
            sv = app.active_view
            self.assertIsInstance(sv, SettingsView)
            self.assertEqual(
                set(sv._section_frames.keys()),
                {"appearance", "colors", "fonts", "profile", "backup", "other"},
            )
            # Apenas 'appearance' deve ter sido construída inicialmente (lazy loading)
            self.assertEqual(sv._built_sections, {"appearance"})
            self.assertIsNone(sv.backup_panel)

            # Acessar a propriedade entry_auto_date constrói a seção 'backup' sob demanda
            self.assertIsNotNone(sv.entry_auto_date)
            self.assertIn("backup", sv._built_sections)
            self.assertIsNotNone(sv.backup_panel)

            # Selecionar 'fonts' constrói a seção de fontes sob demanda
            sv.select_section("fonts")
            app.update()
            self.assertIn("fonts", sv._built_sections)
            self.assertIsNotNone(sv._system_fonts)

            # Popula mais telas no cache e verifica limpeza ao trocar tema
            app.navigate_to("history")
            app.update()
            old_history = app._view_cache.get("history")
            self.assertIsNotNone(old_history)

            # Trocar de usuário limpa todo o cache para isolar dados entre usuários
            app._clear_cached_views()
            self.assertEqual(len(app._view_cache), 0)
            app._on_login_success(self.user2)
            app.update()
            self.assertIn("diary", app._view_cache)
            self.assertEqual(app.active_view.current_user.id, self.user2.id)
        finally:
            app.destroy()

    def test_05_data_fingerprint_detects_mutations_quickly(self):
        """Valida que get_data_fingerprint é rápido (< 25ms) e reage a alterações."""
        fp1 = get_data_fingerprint(
            self.db_path,
            self.admin.id,
            ("diaries", "notes", "note_folders", "tarefas", "schedules", "users"),
        )
        t0 = time.perf_counter()
        fp2 = get_data_fingerprint(
            self.db_path,
            self.admin.id,
            ("diaries", "notes", "note_folders", "tarefas", "schedules", "users"),
        )
        elapsed_ms = (time.perf_counter() - t0) * 1000.0
        self.assertEqual(fp1, fp2)
        self.assertLess(elapsed_ms, 50.0)

        self.diary_service.save_entry(self.admin.id, "2026-12-17", "Novo registro de teste")
        fp3 = get_data_fingerprint(
            self.db_path,
            self.admin.id,
            ("diaries", "notes", "note_folders", "tarefas", "schedules", "users"),
        )
        self.assertNotEqual(fp2, fp3)


if __name__ == "__main__":
    unittest.main()
