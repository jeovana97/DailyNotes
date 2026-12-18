"""
Testes automatizados para a funcionalidade "Ignorar na Pesquisa" nas pastas:
1. Bloqueio automático na Pesquisa Avançada (FTS5 trigram, termos curtos, busca vazia, todos os escopos).
2. Acesso normal, leitura e edição preservados nas pastas ignoradas.
3. Regras de hierarquia e subpastas (somente pasta principal, pasta + todas as subpastas,
   alteração independente em cada nível).
4. Persistência por ID da pasta (pastas com nomes iguais sem conflito, renomear/mover, reiniciar).
5. Preservação completa em backups e restaurações.
6. Menu de contexto, selo visual (🚫) e diálogo de escopo de subpastas em `NotesView`.
"""

import os
import tempfile
import unittest

import customtkinter as ctk

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.backup_service import BackupService
from services.diary_service import DiaryService
from services.note_service import NoteService
from services.search_service import SearchService
from views.notes_view import IgnoreSearchScopeDialog, NotesView


class TestFolderIgnoreInSearch(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_ignore_search.db")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.search_service = SearchService(db_path=self.db_path)
        self.backup_service = BackupService(db_path=self.db_path)

        self.user, _ = self.auth_service.create_initial_admin(
            username="folder_admin",
            full_name="Admin Pastas",
            password="Password@123",
            cpf="52998224725",
        )
        self.assertIsNotNone(self.user)

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_01_ignore_folder_blocks_advanced_search_without_blocking_normal_access(self):
        folder_priv = self.note_service.create_folder(self.user.id, "Privado")
        folder_pub = self.note_service.create_folder(self.user.id, "Trabalho")

        note_priv = self.note_service.save_note(
            self.user.id, "Senha Banco", "palavra_chave_unica acesso confidencial xyz", folder_id=folder_priv.id
        )
        note_pub = self.note_service.save_note(
            self.user.id, "Manual ERP", "palavra_chave_unica procedimento padrao xyz", folder_id=folder_pub.id
        )
        note_root = self.note_service.save_note(
            self.user.id, "Nota Raiz", "palavra_chave_unica solta na raiz xyz", folder_id=None
        )
        self.diary_service.save_entry(
            self.user.id, "2026-12-16", "Registro diario com palavra_chave_unica xyz"
        )

        # Antes de ignorar: todas as 3 notas e o diário aparecem
        res_all_before = self.search_service.search_all(
            self.user, query="palavra_chave_unica", scope="all"
        )
        note_ids_before = {r["note_id"] for r in res_all_before if r["source_type"] == "note"}
        self.assertEqual(note_ids_before, {note_priv.id, note_pub.id, note_root.id})

        # Marca a pasta 'Privado' como Ignorar na Pesquisa
        updated, affected = self.note_service.set_folder_ignore_in_search(
            self.user.id, folder_priv.id, True, include_subfolders=False
        )
        self.assertTrue(updated.ignore_in_search)
        self.assertEqual(affected, [folder_priv.id])

        # 1) Pesquisa com termo longo (FTS5 trigram) em todos os escopos bloqueia automaticamente
        for scope in ("all", "notes"):
            res = self.search_service.search_all(
                self.user, query="palavra_chave_unica", scope=scope
            )
            found_note_ids = {r["note_id"] for r in res if r["source_type"] == "note"}
            self.assertNotIn(note_priv.id, found_note_ids)
            self.assertIn(note_pub.id, found_note_ids)
            self.assertIn(note_root.id, found_note_ids)

        # 2) Pesquisa com termo curto (< 3 chars, sem FTS5 trigram) também bloqueia
        res_short = self.search_service.search_notes(self.user, query="xy")
        self.assertNotIn(note_priv.id, {r["note_id"] for r in res_short})
        self.assertIn(note_pub.id, {r["note_id"] for r in res_short})

        # 3) Pesquisa sem termo (listagem geral na Pesquisa Avançada) também bloqueia
        res_empty = self.search_service.search_notes(self.user, query="")
        self.assertNotIn(note_priv.id, {r["note_id"] for r in res_empty})
        self.assertIn(note_pub.id, {r["note_id"] for r in res_empty})

        # 4) Diário continua aparecendo normalmente
        res_diary = self.search_service.search_all(
            self.user, query="palavra_chave_unica", scope="all"
        )
        self.assertTrue(any(r["source_type"] == "diary" for r in res_diary))

        # 5) Acesso normal, listagem, visualização e edição em Notas & Pastas permanecem intactos
        loaded = self.note_service.get_note(self.user.id, note_priv.id)
        self.assertIsNotNone(loaded)
        self.assertIn("confidencial", loaded.content)
        edited = self.note_service.save_note(
            self.user.id, "Senha Banco Editada", "palavra_chave_unica editada normalmente", folder_id=folder_priv.id, note_id=note_priv.id
        )
        self.assertEqual(edited.title, "Senha Banco Editada")
        listed_in_folder = self.note_service.list_notes(self.user.id, folder_id=folder_priv.id, all_notes=False)
        self.assertEqual([n.id for n in listed_in_folder], [note_priv.id])

        # Ao desativar, volta a aparecer imediatamente na Pesquisa Avançada
        self.note_service.set_folder_ignore_in_search(self.user.id, folder_priv.id, False)
        res_restored = self.search_service.search_notes(self.user, query="palavra_chave_unica")
        self.assertIn(note_priv.id, {r["note_id"] for r in res_restored})

    def test_02_subfolder_hierarchy_rules_independent_and_recursive(self):
        root_f = self.note_service.create_folder(self.user.id, "Projetos")
        sub_f = self.note_service.create_folder(self.user.id, "2026", parent_id=root_f.id)
        grand_f = self.note_service.create_folder(self.user.id, "Rascunhos", parent_id=sub_f.id)

        n_root = self.note_service.save_note(
            self.user.id, "Nota Pai", "termo_hierarquia no nivel pai", folder_id=root_f.id
        )
        n_sub = self.note_service.save_note(
            self.user.id, "Nota Filho", "termo_hierarquia no nivel filho", folder_id=sub_f.id
        )
        n_grand = self.note_service.save_note(
            self.user.id, "Nota Neto", "termo_hierarquia no nivel neto", folder_id=grand_f.id
        )

        # 1. Marca APENAS a pasta principal -> respeita a configuração individual de cada subpasta
        self.note_service.set_folder_ignore_in_search(
            self.user.id, root_f.id, True, include_subfolders=False
        )
        self.assertTrue(self.note_service.get_folder(self.user.id, root_f.id).ignore_in_search)
        self.assertFalse(self.note_service.get_folder(self.user.id, sub_f.id).ignore_in_search)
        self.assertFalse(self.note_service.get_folder(self.user.id, grand_f.id).ignore_in_search)

        res1 = self.search_service.search_notes(self.user, query="termo_hierarquia")
        self.assertEqual({r["note_id"] for r in res1}, {n_sub.id, n_grand.id})

        # 2. Aplica também a todas as subpastas descendentes
        _, affected = self.note_service.set_folder_ignore_in_search(
            self.user.id, root_f.id, True, include_subfolders=True
        )
        self.assertEqual(set(affected), {root_f.id, sub_f.id, grand_f.id})
        res2 = self.search_service.search_notes(self.user, query="termo_hierarquia")
        self.assertEqual(res2, [])

        # 3. Altera a subpasta neta de forma independente (desmarca só ela)
        self.note_service.set_folder_ignore_in_search(
            self.user.id, grand_f.id, False, include_subfolders=False
        )
        self.assertTrue(self.note_service.get_folder(self.user.id, root_f.id).ignore_in_search)
        self.assertTrue(self.note_service.get_folder(self.user.id, sub_f.id).ignore_in_search)
        self.assertFalse(self.note_service.get_folder(self.user.id, grand_f.id).ignore_in_search)

        res3 = self.search_service.search_notes(self.user, query="termo_hierarquia")
        self.assertEqual({r["note_id"] for r in res3}, {n_grand.id})

    def test_03_same_name_folders_identified_by_id_persistence_and_backup_restore(self):
        clientes = self.note_service.create_folder(self.user.id, "Clientes")
        interno = self.note_service.create_folder(self.user.id, "Interno")
        fiscal_a = self.note_service.create_folder(self.user.id, "Fiscal", parent_id=clientes.id)
        fiscal_b = self.note_service.create_folder(self.user.id, "Fiscal", parent_id=interno.id)

        note_a = self.note_service.save_note(
            self.user.id, "Guia A", "termo_homonimo cliente A", folder_id=fiscal_a.id
        )
        note_b = self.note_service.save_note(
            self.user.id, "Guia B", "termo_homonimo interno B", folder_id=fiscal_b.id
        )

        # Marca somente `Clientes / Fiscal` (pelo ID)
        self.note_service.set_folder_ignore_in_search(
            self.user.id, fiscal_a.id, True, include_subfolders=False
        )

        # `Interno / Fiscal` (mesmo nome, outro ID) não pode ser afetada
        self.assertTrue(self.note_service.get_folder(self.user.id, fiscal_a.id).ignore_in_search)
        self.assertFalse(self.note_service.get_folder(self.user.id, fiscal_b.id).ignore_in_search)
        res = self.search_service.search_notes(self.user, query="termo_homonimo")
        self.assertEqual({r["note_id"] for r in res}, {note_b.id})

        # Renomear e mover preserva a preferência vinculada ao ID
        self.note_service.rename_folder(self.user.id, fiscal_a.id, "Fiscal Renomeada")
        self.assertTrue(self.note_service.get_folder(self.user.id, fiscal_a.id).ignore_in_search)

        # Persistência em nova instância de serviço (simula fechar e abrir o app)
        fresh_note_svc = NoteService(db_path=self.db_path)
        fresh_search_svc = SearchService(db_path=self.db_path)
        self.assertTrue(fresh_note_svc.get_folder(self.user.id, fiscal_a.id).ignore_in_search)
        self.assertFalse(fresh_note_svc.get_folder(self.user.id, fiscal_b.id).ignore_in_search)
        res_reopen = fresh_search_svc.search_notes(self.user, query="termo_homonimo")
        self.assertEqual({r["note_id"] for r in res_reopen}, {note_b.id})

        # Preservação em backup e restauração
        bkp_path = os.path.join(self.temp_dir.name, "backup_folders.db")
        ok_bkp, msg_bkp = self.backup_service.create_database_backup(bkp_path)
        self.assertTrue(ok_bkp, msg_bkp)

        # Inverte as configurações depois do backup
        self.note_service.set_folder_ignore_in_search(self.user.id, fiscal_a.id, False)
        self.note_service.set_folder_ignore_in_search(self.user.id, fiscal_b.id, True)
        self.assertFalse(self.note_service.get_folder(self.user.id, fiscal_a.id).ignore_in_search)
        self.assertTrue(self.note_service.get_folder(self.user.id, fiscal_b.id).ignore_in_search)

        # Restaura o backup e confirma que o estado original das pastas voltou intacto
        ok_rest, msg_rest = self.backup_service.restore_database_backup(bkp_path)
        self.assertTrue(ok_rest, msg_rest)

        restored_note_svc = NoteService(db_path=self.db_path)
        restored_search_svc = SearchService(db_path=self.db_path)
        self.assertTrue(restored_note_svc.get_folder(self.user.id, fiscal_a.id).ignore_in_search)
        self.assertFalse(restored_note_svc.get_folder(self.user.id, fiscal_b.id).ignore_in_search)
        res_restored = restored_search_svc.search_notes(self.user, query="termo_homonimo")
        self.assertEqual({r["note_id"] for r in res_restored}, {note_b.id})

    def test_04_notes_view_context_menu_visual_badge_and_scope_dialog(self):
        parent_f = self.note_service.create_folder(self.user.id, "Arquivo Morto")
        sub_f = self.note_service.create_folder(self.user.id, "2024", parent_id=parent_f.id)

        root = ctk.CTk()
        root.withdraw()
        try:
            view = NotesView(
                root,
                current_user=self.user,
                note_service=self.note_service,
            )
            view.pack(fill="both", expand=True)
            view.expanded_folders.add(parent_f.id)
            view._refresh_tree()
            root.update()

            # Inicialmente sem selo de ignorada e menu mostrando opção desmarcada
            self.assertIsNone(view._folder_row_widgets[parent_f.id]["badge_ignored"])
            menu_before = view._build_folder_context_menu(parent_f)
            labels_before = [
                menu_before.entrycget(i, "label")
                for i in range((menu_before.index("end") or -1) + 1)
                if menu_before.type(i) == "command"
            ]
            self.assertIn("☐ Ignorar na Pesquisa", labels_before)
            menu_before.destroy()

            # Ativa somente na pasta pai (subpasta permanece não ignorada)
            view._on_toggle_folder_ignore_in_search(parent_f, include_subfolders=False)
            root.update()

            self.assertIsNotNone(view._folder_row_widgets[parent_f.id]["badge_ignored"])
            self.assertEqual(view._folder_row_widgets[parent_f.id]["badge_ignored"].cget("text"), "🚫")
            self.assertIsNone(view._folder_row_widgets[sub_f.id]["badge_ignored"])

            # Menu da pasta pai agora mostra marcada + opção de aplicar às subpastas pendentes
            menu_after = view._build_folder_context_menu(parent_f)
            labels_after = [
                menu_after.entrycget(i, "label")
                for i in range((menu_after.index("end") or -1) + 1)
                if menu_after.type(i) == "command"
            ]
            self.assertIn("✔ Ignorar na Pesquisa", labels_after)
            self.assertIn("📂 Aplicar 'Ignorar na Pesquisa' às subpastas", labels_after)
            menu_after.destroy()

            # Aplica às subpastas e valida que ambas exibem o selo visual
            view._apply_ignore_to_all_subfolders(parent_f, True)
            root.update()
            self.assertIsNotNone(view._folder_row_widgets[sub_f.id]["badge_ignored"])

            # Valida o diálogo de escopo de subpastas (sem bloquear com wait_window)
            dlg_only = IgnoreSearchScopeDialog(
                view, folder_name=parent_f.name, target_ignore=True, subfolders_count=1, auto_wait=False
            )
            dlg_only._select("only_folder")
            self.assertEqual(dlg_only.choice, "only_folder")

            dlg_all = IgnoreSearchScopeDialog(
                view, folder_name=parent_f.name, target_ignore=True, subfolders_count=1, auto_wait=False
            )
            dlg_all._select("with_subfolders")
            self.assertEqual(dlg_all.choice, "with_subfolders")

            dlg_cancel = IgnoreSearchScopeDialog(
                view, folder_name=parent_f.name, target_ignore=False, subfolders_count=1, auto_wait=False
            )
            dlg_cancel._cancel()
            self.assertIsNone(dlg_cancel.choice)
        finally:
            root.destroy()


if __name__ == "__main__":
    unittest.main()
