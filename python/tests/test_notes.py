import os
import tempfile
import unittest

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.note_service import NoteService
from services.search_service import SearchService


class TestNotesAndFolders(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "notes_test.db")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.search_service = SearchService(db_path=self.db_path)

        self.user, _ = self.auth_service.create_initial_admin(
            "admin_notes", "Admin Notas", "senha123"
        )

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_create_folders_and_subfolders_hierarchy(self):
        # Cria pasta raiz e subpastas em múltiplos níveis
        root_folder = self.note_service.create_folder(self.user.id, "Banco de Dados")
        sub_folder = self.note_service.create_folder(
            self.user.id, "Oracle PL/SQL", parent_id=root_folder.id
        )
        deep_folder = self.note_service.create_folder(
            self.user.id, "Scripts de Produção", parent_id=sub_folder.id
        )

        path_map = self.note_service.get_folder_path_map(self.user.id)
        self.assertEqual(path_map[root_folder.id], "Banco de Dados")
        self.assertEqual(path_map[sub_folder.id], "Banco de Dados / Oracle PL/SQL")
        self.assertEqual(
            path_map[deep_folder.id],
            "Banco de Dados / Oracle PL/SQL / Scripts de Produção",
        )

        # Impede ciclo ao tentar mover pasta pai para dentro de subpasta descendente
        with self.assertRaises(ValueError):
            self.note_service.move_folder(
                self.user.id, root_folder.id, new_parent_id=deep_folder.id
            )

    def test_save_notes_and_search_by_title_only(self):
        f_fiscal = self.note_service.create_folder(self.user.id, "Fiscal")
        f_nfe = self.note_service.create_folder(
            self.user.id, "NFe", parent_id=f_fiscal.id
        )

        n1 = self.note_service.save_note(
            self.user.id,
            title="erro VALOR DA NF DEFERE DO RECEBIMENTO",
            content="Verificar divergência nos centavos dos itens.",
            folder_id=f_nfe.id,
        )
        n2 = self.note_service.save_note(
            self.user.id,
            title="SENHAS CIS",
            content="Acesso restrito ao ambiente homologação.",
            folder_id=None,
        )
        n3 = self.note_service.save_note(
            self.user.id,
            title="SESSÇÃO PRESA NO BANCO",
            content="ALTER SYSTEM KILL SESSION 'sid,serial#';",
            folder_id=f_fiscal.id,
        )

        # Pesquisa pelo nome da nota (insensível a maiúsculas e acentos)
        res_nf = self.note_service.search_notes_by_title(self.user.id, "valor da nf")
        self.assertEqual(len(res_nf), 1)
        self.assertEqual(res_nf[0].id, n1.id)

        res_sessao = self.note_service.search_notes_by_title(self.user.id, "sesscao presa")
        self.assertEqual(len(res_sessao), 1)
        self.assertEqual(res_sessao[0].id, n3.id)

        # Palavra que existe apenas no conteúdo (e não no nome da nota) não deve retornar na busca por nome
        res_content_only = self.note_service.search_notes_by_title(self.user.id, "homologacao")
        self.assertEqual(len(res_content_only), 0)

    def test_notes_excluded_from_advanced_diary_search(self):
        # Salva nota no novo menu de notas
        self.note_service.save_note(
            self.user.id,
            title="leiaute plsql exclusivo",
            content="Bloco PLSQL de teste isolado da pesquisa avançada.",
        )

        # Salva anotação comum no diário
        self.diary_service.save_entry(
            self.user.id,
            "2026-11-04",
            "Anotação normal do diário sobre atendimento.",
        )

        # A Pesquisa Avançada NÃO deve retornar notas do menu Notas & Pastas
        adv_results_title = self.search_service.search_diaries(
            requester=self.user, query="leiaute plsql"
        )
        self.assertEqual(len(adv_results_title), 0)

        adv_results_body = self.search_service.search_diaries(
            requester=self.user, query="isolado da pesquisa"
        )
        self.assertEqual(len(adv_results_body), 0)

        # Mas continua encontrando normalmente o diário por data
        adv_diary = self.search_service.search_diaries(
            requester=self.user, query="atendimento"
        )
        self.assertEqual(len(adv_diary), 1)

    def test_delete_folder_cascades_subfolders_and_notes(self):
        parent = self.note_service.create_folder(self.user.id, "Projetos")
        sub = self.note_service.create_folder(self.user.id, "Subprojeto", parent_id=parent.id)
        note = self.note_service.save_note(
            self.user.id, title="KEYGEN", content="Chave de teste", folder_id=sub.id
        )

        self.assertTrue(self.note_service.delete_folder(self.user.id, parent.id))
        self.assertIsNone(self.note_service.get_folder(self.user.id, sub.id))
        self.assertIsNone(self.note_service.get_note(self.user.id, note.id))

    def test_move_note_between_folders_and_root(self):
        f_admin = self.note_service.create_folder(self.user.id, "Administrativo")
        f_scripts = self.note_service.create_folder(self.user.id, "Scripts")

        # Cria nota na Raiz (sem pasta)
        note = self.note_service.save_note(
            self.user.id,
            title="ANALYZE",
            content="EXEC DBMS_STATS.GATHER_SCHEMA_STATS;",
            folder_id=None,
        )
        self.assertIsNone(note.folder_id)

        # Move para a pasta Scripts
        moved_to_scripts = self.note_service.move_note(
            self.user.id, note.id, target_folder_id=f_scripts.id
        )
        self.assertEqual(moved_to_scripts.folder_id, f_scripts.id)
        self.assertEqual(moved_to_scripts.folder_name, "Scripts")

        # Move para a pasta Administrativo
        moved_to_admin = self.note_service.move_note(
            self.user.id, note.id, target_folder_id=f_admin.id
        )
        self.assertEqual(moved_to_admin.folder_id, f_admin.id)
        self.assertEqual(moved_to_admin.folder_name, "Administrativo")

        # Move de volta para a Raiz (Sem pasta)
        moved_to_root = self.note_service.move_note(
            self.user.id, note.id, target_folder_id=None
        )
        self.assertIsNone(moved_to_root.folder_id)

    def test_xml_and_sql_formatting(self):
        from utils.syntax_highlighter import format_xml_string, format_sql_string

        raw_xml = '<nfeProc versao="4.00"><NFe><infNFe Id="NFe123"><ide><cUF>35</cUF></ide></infNFe></NFe></nfeProc>'
        formatted_xml = format_xml_string(raw_xml)
        self.assertIn("  <NFe>", formatted_xml)
        self.assertIn("    <infNFe Id=\"NFe123\">", formatted_xml)
        self.assertIn("        <cUF>35</cUF>", formatted_xml)

        raw_sql = "select id, nome, count(*) from clientes where status = 'ativo' and valor >= 100 group by id, nome order by nome asc;"
        formatted_sql = format_sql_string(raw_sql)
        self.assertEqual(
            formatted_sql,
            "SELECT id,\n"
            "       nome,\n"
            "       count(*)\n"
            "  FROM clientes\n"
            " WHERE status = 'ativo'\n"
            "   AND valor >= 100\n"
            " GROUP BY id,\n"
            "          nome\n"
            " ORDER BY nome ASC;",
        )

    def test_move_folder_into_same_name_folder_preserves_hierarchy_and_notes(self):
        # Cria duas pastas de mesmo nome ('Fiscal') em locais distintos, ambas com subpastas e notas
        f_root_fiscal = self.note_service.create_folder(self.user.id, "Fiscal")
        f_nfe = self.note_service.create_folder(
            self.user.id, "NFe", parent_id=f_root_fiscal.id
        )
        note_a = self.note_service.save_note(
            self.user.id, title="Nota Fiscal Raiz", content="Conteúdo A", folder_id=f_root_fiscal.id
        )
        note_a1 = self.note_service.save_note(
            self.user.id, title="Nota NFe", content="Conteúdo A1", folder_id=f_nfe.id
        )

        f_clientes = self.note_service.create_folder(self.user.id, "Clientes")
        f_cli_fiscal = self.note_service.create_folder(
            self.user.id, "Fiscal", parent_id=f_clientes.id
        )
        f_cte = self.note_service.create_folder(
            self.user.id, "CTe", parent_id=f_cli_fiscal.id
        )
        note_b = self.note_service.save_note(
            self.user.id, title="Nota Fiscal Cliente", content="Conteúdo B", folder_id=f_cli_fiscal.id
        )
        note_b1 = self.note_service.save_note(
            self.user.id, title="Nota CTe", content="Conteúdo B1", folder_id=f_cte.id
        )

        # Move 'Fiscal' (Raiz) para dentro de 'Clientes / Fiscal' (mesmo nome)
        moved = self.note_service.move_folder(
            self.user.id, f_root_fiscal.id, new_parent_id=f_cli_fiscal.id
        )
        self.assertEqual(moved.id, f_root_fiscal.id)
        self.assertEqual(moved.parent_id, f_cli_fiscal.id)

        # A hierarquia completa deve ser preservada com ambas as pastas distintas por ID
        path_map = self.note_service.get_folder_path_map(self.user.id)
        self.assertEqual(path_map[f_cli_fiscal.id], "Clientes / Fiscal")
        self.assertEqual(path_map[f_root_fiscal.id], "Clientes / Fiscal / Fiscal")
        self.assertEqual(path_map[f_nfe.id], "Clientes / Fiscal / Fiscal / NFe")
        self.assertEqual(path_map[f_cte.id], "Clientes / Fiscal / CTe")

        # Nenhuma nota deve ter sido transferida entre as pastas de mesmo nome
        self.assertEqual(self.note_service.get_note(self.user.id, note_a.id).folder_id, f_root_fiscal.id)
        self.assertEqual(self.note_service.get_note(self.user.id, note_a1.id).folder_id, f_nfe.id)
        self.assertEqual(self.note_service.get_note(self.user.id, note_b.id).folder_id, f_cli_fiscal.id)
        self.assertEqual(self.note_service.get_note(self.user.id, note_b1.id).folder_id, f_cte.id)

        notes_in_parent_fiscal = self.note_service.list_notes(
            self.user.id, folder_id=f_cli_fiscal.id, all_notes=False
        )
        notes_in_child_fiscal = self.note_service.list_notes(
            self.user.id, folder_id=f_root_fiscal.id, all_notes=False
        )
        self.assertEqual([n.id for n in notes_in_parent_fiscal], [note_b.id])
        self.assertEqual([n.id for n in notes_in_child_fiscal], [note_a.id])

        # Impede ciclo mesmo quando pai e filho possuem o mesmo nome
        with self.assertRaises(ValueError):
            self.note_service.move_folder(
                self.user.id, f_cli_fiscal.id, new_parent_id=f_root_fiscal.id
            )

        # Impede criar duas irmãs com o mesmo nome sob o mesmo pai (sem mesclar notas)
        f_forn = self.note_service.create_folder(self.user.id, "Fornecedores")
        f_forn_fiscal = self.note_service.create_folder(
            self.user.id, "Fiscal", parent_id=f_forn.id
        )
        note_c = self.note_service.save_note(
            self.user.id, title="Nota Fornecedor", content="Conteúdo C", folder_id=f_forn_fiscal.id
        )
        with self.assertRaises(ValueError):
            self.note_service.move_folder(
                self.user.id, f_forn_fiscal.id, new_parent_id=f_clientes.id
            )
        # Após falha esperada, pasta e nota permanecem intactas
        self.assertEqual(self.note_service.get_folder(self.user.id, f_forn_fiscal.id).parent_id, f_forn.id)
        self.assertEqual(self.note_service.get_note(self.user.id, note_c.id).folder_id, f_forn_fiscal.id)

    def test_update_folder_atomic_rename_and_move(self):
        f_a = self.note_service.create_folder(self.user.id, "Pasta A")
        self.note_service.create_folder(self.user.id, "Pasta B")
        f_proj = self.note_service.create_folder(self.user.id, "Projetos")
        note_a = self.note_service.save_note(
            self.user.id, title="Nota A", content="Teste", folder_id=f_a.id
        )

        # Renomeia 'Pasta A' para 'Pasta B' e move para 'Projetos' em operação única atômica
        updated = self.note_service.update_folder(
            self.user.id, folder_id=f_a.id, new_name="Pasta B", new_parent_id=f_proj.id
        )
        self.assertEqual(updated.name, "Pasta B")
        self.assertEqual(updated.parent_id, f_proj.id)
        self.assertEqual(self.note_service.get_note(self.user.id, note_a.id).folder_id, f_a.id)

        # Conflito ao mover de volta para a Raiz (onde já existe outra 'Pasta B') não deve alterar nada
        with self.assertRaises(ValueError):
            self.note_service.update_folder(
                self.user.id, folder_id=f_a.id, new_name="Pasta B", new_parent_id=None
            )
        unchanged = self.note_service.get_folder(self.user.id, f_a.id)
        self.assertEqual(unchanged.name, "Pasta B")
        self.assertEqual(unchanged.parent_id, f_proj.id)

    def test_folder_tree_options_unique_and_distinguish_homonyms(self):
        f_root_fiscal = self.note_service.create_folder(self.user.id, "Fiscal")
        f_clientes = self.note_service.create_folder(self.user.id, "Clientes")
        f_cli_fiscal = self.note_service.create_folder(
            self.user.id, "Fiscal", parent_id=f_clientes.id
        )
        f_nested_fiscal = self.note_service.create_folder(
            self.user.id, "Fiscal", parent_id=f_cli_fiscal.id
        )
        f_forn = self.note_service.create_folder(self.user.id, "Fornecedores")
        f_forn_fiscal = self.note_service.create_folder(
            self.user.id, "Fiscal", parent_id=f_forn.id
        )
        # Caso extremo: pasta com nome literal igual ao texto da opção Raiz
        f_literal = self.note_service.create_folder(self.user.id, "Sem pasta (Raiz)")

        options = self.note_service.get_folder_tree_options(self.user.id)
        ids = [fid for fid, _ in options]
        labels = [lbl for _, lbl in options]

        # Todos os rótulos e IDs devem ser 100% únicos
        self.assertEqual(len(labels), len(set(labels)))
        self.assertEqual(len(ids), len(set(ids)))

        by_id = dict(options)
        self.assertIn("Raiz", by_id[f_root_fiscal.id])
        self.assertIn("Clientes / Fiscal", by_id[f_cli_fiscal.id])
        self.assertIn("Clientes / Fiscal / Fiscal", by_id[f_nested_fiscal.id])
        self.assertIn("Fornecedores / Fiscal", by_id[f_forn_fiscal.id])
        self.assertNotEqual(by_id[None], by_id[f_literal.id])

        # Exclusão por ID remove apenas a pasta e seus descendentes, mantendo homônimos de outros ramos
        filtered = self.note_service.get_folder_tree_options(
            self.user.id, exclude_folder_id=f_cli_fiscal.id
        )
        filtered_ids = {fid for fid, _ in filtered}
        self.assertNotIn(f_cli_fiscal.id, filtered_ids)
        self.assertNotIn(f_nested_fiscal.id, filtered_ids)
        self.assertIn(f_root_fiscal.id, filtered_ids)
        self.assertIn(f_forn_fiscal.id, filtered_ids)

    def test_ui_move_homonymous_folder_preserves_open_note_and_selects_by_id(self):
        import customtkinter as ctk
        from views.notes_view import NotesView, FolderDialog, MoveNoteDialog

        f_emp_a = self.note_service.create_folder(self.user.id, "Empresa A")
        f_a_docs = self.note_service.create_folder(self.user.id, "Docs", parent_id=f_emp_a.id)
        f_emp_b = self.note_service.create_folder(self.user.id, "Empresa B")
        f_b_docs = self.note_service.create_folder(self.user.id, "Docs", parent_id=f_emp_b.id)
        f_b_sub = self.note_service.create_folder(self.user.id, "Modelos", parent_id=f_b_docs.id)
        f_emp_c = self.note_service.create_folder(self.user.id, "Empresa C")
        f_c_docs = self.note_service.create_folder(self.user.id, "Docs", parent_id=f_emp_c.id)

        note_a = self.note_service.save_note(
            self.user.id, title="Nota A", content="Texto A", folder_id=f_a_docs.id
        )
        note_b = self.note_service.save_note(
            self.user.id, title="Nota B", content="Texto B", folder_id=f_b_docs.id
        )
        note_b_sub = self.note_service.save_note(
            self.user.id, title="Nota B Sub", content="Texto B Sub", folder_id=f_b_sub.id
        )
        note_c = self.note_service.save_note(
            self.user.id, title="Nota C", content="Texto C", folder_id=f_c_docs.id
        )

        root = ctk.CTk()
        root.withdraw()
        try:
            view = NotesView(
                root,
                current_user=self.user,
                note_service=self.note_service,
                initial_note_id=note_b.id,
            )
            view.pack(fill="both", expand=True)
            root.update()

            # A nota aberta em 'Empresa B / Docs' deve apontar exatamente para f_b_docs.id
            self.assertEqual(view._get_editor_selected_folder_id(), f_b_docs.id)

            # Salvar a nota ativa NÃO deve transferi-la para 'Empresa A / Docs'
            view.txt_content.insert("end", " editado")
            self.assertTrue(view.save_current_note(silent=True))
            self.assertEqual(
                self.note_service.get_note(self.user.id, note_b.id).folder_id,
                f_b_docs.id,
            )

            # Move 'Empresa B / Docs' para dentro de 'Empresa C / Docs' via FolderDialog
            diag = FolderDialog(
                view,
                note_service=self.note_service,
                user_id=self.user.id,
                folder=f_b_docs,
                auto_wait=False,
            )
            root.update()
            dest_label = dict(diag.folder_options)[f_c_docs.id]
            diag.combo_parent.set(dest_label)
            diag._on_parent_selected(dest_label)
            self.assertEqual(diag._get_selected_parent_id(), f_c_docs.id)
            diag._on_save()
            root.update()

            self.assertIsNotNone(diag.result_folder)
            self.assertEqual(diag.result_folder.id, f_b_docs.id)
            self.assertEqual(diag.result_folder.parent_id, f_c_docs.id)

            view._apply_folder_moved_or_updated(diag.result_folder)
            root.update()

            # A hierarquia e o combo do editor devem manter exatamente f_b_docs.id
            path_map = self.note_service.get_folder_path_map(self.user.id)
            self.assertEqual(path_map[f_c_docs.id], "Empresa C / Docs")
            self.assertEqual(path_map[f_b_docs.id], "Empresa C / Docs / Docs")
            self.assertEqual(path_map[f_b_sub.id], "Empresa C / Docs / Docs / Modelos")
            self.assertEqual(view._get_editor_selected_folder_id(), f_b_docs.id)

            # Novo salvamento da nota ativa continua vinculando-a a f_b_docs.id (jamais a f_c_docs.id)
            view.txt_content.insert("end", " pos-movimento")
            self.assertTrue(view.save_current_note(silent=True))
            self.assertEqual(self.note_service.get_note(self.user.id, note_b.id).folder_id, f_b_docs.id)
            self.assertEqual(self.note_service.get_note(self.user.id, note_b_sub.id).folder_id, f_b_sub.id)
            self.assertEqual(self.note_service.get_note(self.user.id, note_c.id).folder_id, f_c_docs.id)
            self.assertEqual(self.note_service.get_note(self.user.id, note_a.id).folder_id, f_a_docs.id)

            # MoveNoteDialog distingue 'Empresa C / Docs' de 'Empresa C / Docs / Docs' pelo ID
            move_diag = MoveNoteDialog(
                view,
                note_service=self.note_service,
                user_id=self.user.id,
                note=note_a,
                auto_wait=False,
            )
            root.update()
            target_nested_label = dict(move_diag.folder_options)[f_b_docs.id]
            move_diag.combo_dest.set(target_nested_label)
            move_diag._on_dest_selected(target_nested_label)
            self.assertEqual(move_diag._get_selected_folder_id(), f_b_docs.id)
            move_diag._on_confirm_move()
            root.update()

            self.assertEqual(self.note_service.get_note(self.user.id, note_a.id).folder_id, f_b_docs.id)
            self.assertEqual(self.note_service.get_note(self.user.id, note_c.id).folder_id, f_c_docs.id)
        finally:
            try:
                root.destroy()
            except Exception:
                pass


if __name__ == "__main__":
    unittest.main()

