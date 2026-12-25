import os
import re
import tempfile
import unittest

from database.migrations import init_db
from services.authentication_service import AuthenticationService
from utils.shortcuts_registry import (
    ShortcutEntry,
    filter_shortcuts,
    get_registered_shortcuts,
    group_shortcuts_by_category,
)
from views.main_window import MainWindow


PROJECT_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))


class TestSystemShortcuts(unittest.TestCase):
    def test_registry_integrity_all_listed_shortcuts_exist_in_source(self):
        """
        Garante que TODOS os atalhos listados na legenda realmente estão implementados
        no código-fonte (nenhum atalho fictício ou ainda não implementado).
        """
        shortcuts = get_registered_shortcuts()
        self.assertGreaterEqual(len(shortcuts), 15)

        for entry in shortcuts:
            self.assertTrue(entry.keys.strip())
            self.assertTrue(entry.description.strip())
            self.assertTrue(entry.category.strip())
            self.assertTrue(entry.binding_markers, f"Atalho sem binding_markers: {entry.keys}")
            self.assertTrue(entry.source_files, f"Atalho sem source_files: {entry.keys}")

            combined_source = ""
            for rel_path in entry.source_files:
                abs_path = os.path.join(PROJECT_ROOT, rel_path)
                self.assertTrue(
                    os.path.isfile(abs_path),
                    f"Arquivo de origem não encontrado para atalho '{entry.keys}': {rel_path}",
                )
                with open(abs_path, "r", encoding="utf-8") as f:
                    combined_source += f.read()

            found_marker = any(marker in combined_source for marker in entry.binding_markers)
            self.assertTrue(
                found_marker,
                f"Nenhum binding {entry.binding_markers} encontrado no código para '{entry.keys}'",
            )

    def test_all_implemented_keyboard_bindings_are_documented_in_registry(self):
        """
        Audita os bindings de teclas de atalho reais (Ctrl+*, F*, Shift+F*) em views/ e utils/
        para garantir que todos os atalhos implementados estejam incluídos na legenda.
        """
        shortcuts = get_registered_shortcuts()
        registered_markers_lower = {
            marker.lower()
            for entry in shortcuts
            for marker in entry.binding_markers
        }

        binding_re = re.compile(
            r'\.bind\(\s*["\'](<(?:Control|Shift|Alt|F\d)[^"\']*>)["\']'
        )
        scan_dirs = [
            os.path.join(PROJECT_ROOT, "views"),
            os.path.join(PROJECT_ROOT, "utils"),
        ]

        missing = []
        for base_dir in scan_dirs:
            for root_dir, _dirs, files in os.walk(base_dir):
                for fname in files:
                    if not fname.endswith(".py"):
                        continue
                    fpath = os.path.join(root_dir, fname)
                    with open(fpath, "r", encoding="utf-8") as f:
                        content = f.read()
                    for match in binding_re.finditer(content):
                        seq = match.group(1)
                        # Normaliza variantes maiúsculas/minúsculas (ex.: <Control-S> -> <Control-s>)
                        if seq.lower() not in registered_markers_lower:
                            rel = os.path.relpath(fpath, PROJECT_ROOT)
                            missing.append((rel, seq))

        self.assertEqual(
            missing,
            [],
            f"Bindings de teclado implementados mas ausentes no shortcuts_registry.py: {missing}",
        )

    def test_filter_shortcuts_by_keys_description_accents_and_grouping(self):
        all_items = get_registered_shortcuts()
        grouped = group_shortcuts_by_category(all_items)
        self.assertGreaterEqual(len(grouped), 4)

        # Pesquisa por combinação de teclas (com e sem espaços ao redor do '+')
        for q in ("Ctrl + F", "ctrl+f", "ctrl f", "CTRL+F"):
            res = filter_shortcuts(q)
            self.assertTrue(
                any(item.keys == "Ctrl + F" for item in res),
                f"Busca '{q}' deveria encontrar Ctrl + F",
            )

        # Pesquisa por Ctrl + Espaço (com e sem acento)
        for q in ("Ctrl + Espaço", "ctrl+espaco", "dicionario", "sugestões"):
            res = filter_shortcuts(q)
            self.assertTrue(
                any(item.keys == "Ctrl + Espaço" for item in res),
                f"Busca '{q}' deveria encontrar Ctrl + Espaço",
            )

        # Pesquisa por funcionalidade (Ctrl + A / selecionar tudo, Negrito, F5)
        res_sel = filter_shortcuts("selecionar todo")
        self.assertTrue(any(item.keys == "Ctrl + A" for item in res_sel))

        res_bold = filter_shortcuts("negrito")
        self.assertEqual([item.keys for item in res_bold], ["Ctrl + B"])

        res_f5 = filter_shortcuts("data e o horario")
        self.assertTrue(any(item.keys == "F5" for item in res_f5))

        # Pesquisa sem correspondência
        self.assertEqual(filter_shortcuts("atalho_inexistente_xyz_123"), [])

        # Limpar pesquisa retorna todos os itens
        self.assertEqual(len(filter_shortcuts("")), len(all_items))

    def test_shortcuts_button_above_whats_new_and_dialog_search_flow(self):
        """
        Valida na interface real:
        - Botão 'Atalhos' posicionado acima do botão 'Novidades' no menu lateral;
        - Abertura centralizada da janela 'Atalhos do Sistema' sem interferir na nota em edição;
        - Pesquisa em tempo real por teclas e funcionalidades;
        - Mensagem exata 'Nenhum atalho encontrado' quando sem resultados;
        - Limpeza da pesquisa restaurando todos os atalhos e fechamento limpo.
        """
        temp_dir = tempfile.TemporaryDirectory()
        db_path = os.path.join(temp_dir.name, "shortcuts_ui.db")
        init_db(db_path)
        auth_service = AuthenticationService(db_path=db_path)
        admin, _ = auth_service.create_initial_admin("admin_sc", "Admin Atalhos", "admin1234")

        app = MainWindow(db_path=db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(admin)
            app.update()

            # 1. Botão "Atalhos" existe e está imediatamente acima de "Novidades" no sidebar_footer
            self.assertTrue(hasattr(app, "btn_shortcuts"))
            self.assertIn("Atalhos", app.btn_shortcuts.cget("text"))
            footer_children = list(app.sidebar_footer.winfo_children())
            idx_shortcuts = footer_children.index(app.btn_shortcuts)
            idx_whats_new = footer_children.index(app.btn_whats_new)
            self.assertEqual(idx_shortcuts + 1, idx_whats_new)

            # Suporte ao modo recolhido/expandido do menu lateral + alinhamento e ordem fixa
            app._toggle_sidebar()
            app.update()
            self.assertEqual(app.btn_shortcuts.cget("text"), "⌨")
            self.assertEqual(app.btn_whats_new.cget("text"), "✨")
            self.assertEqual(app.btn_check_updates.cget("text"), "🔄")

            # Ordem fixa do rodapé deve ser preservada após recolher
            footer_slaves = list(app.sidebar_footer.pack_slaves())
            self.assertEqual(
                footer_slaves,
                [app.lbl_ver, app.btn_shortcuts, app.btn_whats_new, app.btn_check_updates],
            )

            # Simula verificação de atualização no modo recolhido: não pode alargar nem desordenar
            app._checking_updates = True
            app._refresh_update_button_visual()
            app.update()
            self.assertEqual(app.btn_check_updates.cget("text"), "⏳")
            self.assertEqual(app.btn_check_updates.cget("width"), 44)
            app._checking_updates = False
            app._refresh_update_button_visual()
            app.update()
            self.assertEqual(app.btn_check_updates.cget("text"), "🔄")
            self.assertEqual(app.btn_check_updates.cget("width"), 44)

            # Verifica alinhamento geométrico horizontal uniforme dos 3 botões do rodapé (recolhido)
            centers = [
                w.winfo_rootx() + w.winfo_width() / 2.0
                for w in (app.btn_shortcuts, app.btn_whats_new, app.btn_check_updates)
            ]
            self.assertLessEqual(max(centers) - min(centers), 1.5)
            label_centers = [
                w._text_label.winfo_rootx() + w._text_label.winfo_width() / 2.0
                for w in (app.btn_shortcuts, app.btn_whats_new, app.btn_check_updates)
            ]
            self.assertLessEqual(max(label_centers) - min(label_centers), 1.5)

            app._toggle_sidebar()
            app.update()
            self.assertIn("Atalhos", app.btn_shortcuts.cget("text"))
            self.assertEqual(
                list(app.sidebar_footer.pack_slaves()),
                [app.lbl_ver, app.btn_shortcuts, app.btn_whats_new, app.btn_check_updates],
            )

            # 2. Edita texto no Diário do Dia e abre a janela de Atalhos sem interferir na edição
            app.navigate_to("diary")
            app.update()
            diary_view = app.active_view
            sample_text = "Anotação em andamento que não deve ser alterada."
            diary_view.txt_content.delete("1.0", "end")
            diary_view.txt_content.insert("1.0", sample_text)
            app.update()

            dlg = app._open_shortcuts_dialog()
            app.update()

            self.assertEqual(dlg.title(), "Atalhos do Sistema")
            total_shortcuts = len(get_registered_shortcuts())
            self.assertEqual(len(dlg._filtered_shortcuts), total_shortcuts)
            self.assertEqual(dlg.btn_clear_search.cget("state"), "disabled")

            # 3. Pesquisa em tempo real por combinação de teclas ("Ctrl + F")
            dlg.set_search_query("Ctrl + F")
            app.update()
            self.assertEqual(dlg.btn_clear_search.cget("state"), "normal")
            self.assertTrue(any(e.keys == "Ctrl + F" for e in dlg._filtered_shortcuts))
            self.assertLess(len(dlg._filtered_shortcuts), total_shortcuts)

            # 4. Pesquisa por funcionalidade ("dicionario")
            dlg.set_search_query("dicionario")
            app.update()
            self.assertTrue(any(e.keys == "Ctrl + Espaço" for e in dlg._filtered_shortcuts))

            # 5. Pesquisa sem correspondência exibe "Nenhum atalho encontrado"
            dlg.set_search_query("nao_existe_atalho_999")
            app.update()
            self.assertEqual(len(dlg._filtered_shortcuts), 0)
            self.assertIsNotNone(dlg._empty_label)
            self.assertEqual(dlg._empty_label.cget("text"), "Nenhum atalho encontrado")

            # 6. Limpar pesquisa restaura todos os atalhos
            dlg.clear_search()
            app.update()
            self.assertEqual(dlg.get_search_query(), "")
            self.assertEqual(dlg.btn_clear_search.cget("state"), "disabled")
            self.assertEqual(len(dlg._filtered_shortcuts), total_shortcuts)

            # 7. Fecha a janela facilmente e confirma que a edição da nota permanece intacta
            dlg.destroy()
            app.update()
            self.assertIs(app.active_view, diary_view)
            self.assertEqual(diary_view.txt_content.get("1.0", "end-1c"), sample_text)
        finally:
            app.destroy()
            temp_dir.cleanup()


if __name__ == "__main__":
    unittest.main()
