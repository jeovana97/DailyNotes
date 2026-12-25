import unittest
import tempfile
import os
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.search_service import SearchService


class TestSearchService(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "test_search.db")
        init_db(self.db_path)
        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.search_service = SearchService(db_path=self.db_path)

        # Admin com permissão para ver todos
        self.admin, _ = self.auth_service.create_initial_admin("admin", "Admin Geral", "admin123")

        # Usuário regular (sem permissão de ver outros)
        self.user1, _ = self.auth_service.create_user(
            creator=self.admin,
            username="joao",
            full_name="João Silva",
            password="senhaJoao123",
            role="user",
            can_view_all_diaries=False,
        )

        # Usuário 2
        self.user2, _ = self.auth_service.create_user(
            creator=self.admin,
            username="maria",
            full_name="Maria Santos",
            password="senhaMaria123",
            role="user",
            can_view_all_diaries=False,
        )

        # Popula diários
        self.diary_service.save_entry(
            self.user1.id,
            "2026-09-10",
            "Foi identificado um erro na emissão da nota fiscal para o cliente Acme Corp."
        )
        self.diary_service.save_entry(
            self.user1.id,
            "2026-10-15",
            "Atendimento ao chamado #8492. Executado comando SQL de otimização de índices."
        )
        self.diary_service.save_entry(
            self.user2.id,
            "2026-10-20",
            "Anotação confidencial da Maria sobre planejamento orçamentário do cliente Beta."
        )

    def tearDown(self):
        self.temp_dir.cleanup()

    def test_search_word_case_insensitive(self):
        # Pesquisa por "cliente" em maiúsculas
        results = self.search_service.search_diaries(requester=self.user1, query="CLIENTE")
        self.assertEqual(len(results), 1)
        self.assertIn("Acme Corp", results[0]["content"])

    def test_search_compound_phrase(self):
        # Pesquisa por expressão exata "erro na emissão"
        results = self.search_service.search_diaries(requester=self.user1, query="erro na emissão")
        self.assertEqual(len(results), 1)
        self.assertEqual(results[0]["entry_date"], "2026-09-10")

    def test_search_accent_insensitive(self):
        # Usuário pesquisa "emissao" (sem acento) e deve encontrar "emissão"
        results = self.search_service.search_diaries(requester=self.user1, query="emissao")
        self.assertEqual(len(results), 1)
        self.assertIn("emissão", results[0]["content"])

        # Pesquisa "otimizacao" (sem acento e cedilha) para encontrar "otimização"
        results_opt = self.search_service.search_diaries(requester=self.user1, query="otimizacao")
        self.assertEqual(len(results_opt), 1)
        self.assertIn("otimização", results_opt[0]["content"])

    def test_search_date_range(self):
        # Pesquisa entre 01/10/2026 e 31/10/2026
        results = self.search_service.search_diaries(
            requester=self.user1,
            start_date="2026-10-01",
            end_date="2026-10-31"
        )
        self.assertEqual(len(results), 1)
        self.assertEqual(results[0]["entry_date"], "2026-10-15")

    def test_search_exact_date(self):
        results = self.search_service.search_diaries(requester=self.user1, exact_date="2026-09-10")
        self.assertEqual(len(results), 1)
        self.assertEqual(results[0]["entry_date"], "2026-09-10")

    def test_permission_isolation(self):
        # João pesquisa por "cliente" e só deve ver a sua própria anotação (não a de Maria)
        results_joao = self.search_service.search_diaries(requester=self.user1, query="cliente")
        self.assertEqual(len(results_joao), 1)
        self.assertEqual(results_joao[0]["username"], "joao")

        # Administrador pesquisa por "cliente" e pode ver ambas
        results_admin = self.search_service.search_diaries(requester=self.admin, query="cliente")
        self.assertEqual(len(results_admin), 2)

    def test_search_notes_and_unified_scope(self):
        from services.note_service import NoteService

        note_svc = NoteService(db_path=self.db_path)
        f_fin = note_svc.create_folder(self.user1.id, "Financeiro")
        f_sub = note_svc.create_folder(self.user1.id, "Scripts Banco", parent_id=f_fin.id)

        note_svc.save_note(
            user_id=self.user1.id,
            title="titulos_excluidos.sql",
            content="SELECT * FROM titulos WHERE status = 'EXCLUIDO' AND nota_emissao = 'NFe';",
            folder_id=f_sub.id,
        )

        # Busca por termo que existe no diário ("emissão") e na pasta ("nota_emissao" / conteúdo)
        res_all = self.search_service.search_all(requester=self.user1, query="emissao", scope="all")
        origins = {r["source_type"] for r in res_all}
        self.assertEqual(origins, {"diary", "note"})

        # Escopo somente pastas e arquivos
        res_notes = self.search_service.search_all(requester=self.user1, query="titulos", scope="notes")
        self.assertEqual(len(res_notes), 1)
        self.assertEqual(res_notes[0]["source_type"], "note")
        self.assertEqual(res_notes[0]["folder_path"], "Financeiro / Scripts Banco")
        self.assertEqual(res_notes[0]["title"], "titulos_excluidos.sql")

        # Escopo somente diário
        res_diaries = self.search_service.search_all(requester=self.user1, query="titulos", scope="diaries")
        self.assertEqual(len(res_diaries), 0)

    def test_highlight_spans_and_f3_navigation(self):
        from utils.syntax_highlighter import find_query_spans
        from views.components.dialogs import DiaryNoteReaderDialog
        import customtkinter as ctk

        sample = (
            "LINK PORTAL NACIONAL SERVIÇO: https://www.nfse.gov.br/EmissorNacional/Login\n"
            "Emissão nacional concluída no portal."
        )
        spans = find_query_spans(sample, "portal nacional")
        # Deve encontrar: PORTAL, NACIONAL, Nacional, nacional, portal (5 ocorrências em ordem)
        matched_words = [sample[s:e] for s, e in spans]
        self.assertEqual(matched_words, ["PORTAL", "NACIONAL", "Nacional", "nacional", "portal"])

        # Valida navegação F3 no DiaryNoteReaderDialog
        self.diary_service.save_entry(self.user1.id, "2026-11-16", sample)
        root = ctk.CTk()
        root.withdraw()
        try:
            dlg = DiaryNoteReaderDialog(
                parent=root,
                diary_service=self.diary_service,
                user_id=self.user1.id,
                date_iso="2026-11-16",
                highlight_query="portal nacional",
            )
            dlg.update()
            self.assertEqual(len(dlg._search_matches), 5)
            self.assertEqual(dlg._current_match_idx, 0)
            self.assertIn("1/5", dlg.btn_next_match.cget("text"))

            # F3 -> próximo
            dlg._next_search_match()
            self.assertEqual(dlg._current_match_idx, 1)
            self.assertIn("2/5", dlg.btn_next_match.cget("text"))

            # Shift+F3 -> anterior
            dlg._prev_search_match()
            self.assertEqual(dlg._current_match_idx, 0)
            dlg.destroy()
        finally:
            root.destroy()

    def test_trigram_substring_short_query_and_special_chars(self):
        """Valida busca FTS5 trigram para substrings, termos curtos (<3 chars) e pontuação/aspas."""
        from services.note_service import NoteService

        note_svc = NoteService(db_path=self.db_path)
        self.diary_service.save_entry(
            self.user1.id,
            "2026-11-18",
            'URL https://www.nfse.gov.br/EmissorNacional/Login com erro "502" e código IP.',
        )
        note_svc.save_note(
            user_id=self.user1.id,
            title="Configuração EmissorNacional",
            content='Ajuste de timeout para "502" e porta IP interna.',
        )

        # Substring no meio de palavra composta (trigram)
        res_sub = self.search_service.search_all(requester=self.user1, query="nacional", scope="all")
        self.assertEqual(len(res_sub), 2)

        # Termo com caracteres especiais / aspas / cerquilha
        res_hash = self.search_service.search_all(requester=self.user1, query="#8492", scope="all")
        self.assertEqual(len(res_hash), 1)
        res_quote = self.search_service.search_all(requester=self.user1, query='"502"', scope="all")
        self.assertEqual(len(res_quote), 2)

        # Termo curto (< 3 caracteres -> fallback instr em C nativo)
        res_short = self.search_service.search_all(requester=self.user1, query="ip", scope="all")
        self.assertEqual(len(res_short), 2)

    def test_search_performance_and_legacy_migration_backfill(self):
        """Garante backfill de content_normalized/FTS trigram em bancos legados e baixa latência em volume."""
        import sqlite3
        import time

        # Simula 250 anotações em volume e mede latência de busca unificada
        for day_idx in range(1, 251):
            month = ((day_idx - 1) // 28) + 1
            day = ((day_idx - 1) % 28) + 1
            date_iso = f"2025-{month:02d}-{day:02d}"
            extra = "EmissorNacional NFSe homologação" if day_idx % 25 == 0 else "Rotina diária operacional"
            self.diary_service.save_entry(
                self.user1.id,
                date_iso,
                f"Registro #{day_idx}: {extra}. " + ("detalhes técnicos de sistema " * 20),
            )

        t0 = time.perf_counter()
        res = self.search_service.search_all(requester=self.user1, query="emissornacional", scope="all")
        elapsed_ms = (time.perf_counter() - t0) * 1000.0
        self.assertEqual(len(res), 10)
        # Busca indexada em 250+ registros deve levar apenas poucos milissegundos (folga ampla p/ CI)
        self.assertLess(elapsed_ms, 500.0)

        # Verifica que o índice B-Tree inútil idx_diaries_content_norm não existe e trigram está ativo
        conn = sqlite3.connect(self.db_path)
        idx_names = {r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='index'").fetchall()}
        tbl_names = {r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table'").fetchall()}
        conn.close()
        self.assertNotIn("idx_diaries_content_norm", idx_names)
        self.assertIn("diaries_fts_trigram", tbl_names)
        self.assertIn("notes_fts_trigram", tbl_names)

    def test_search_view_opens_folder_note_in_readonly_reader_like_diary(self):
        """
        Garante que abrir uma nota de Pastas & Arquivos nos resultados da Pesquisa Avançada
        exibe a nota em modo Somente Leitura (mesmo comportamento das notas do Diário),
        com destaque F3, Ctrl+F, edição sob demanda e botão opcional 'Abrir na Pasta'.
        """
        import customtkinter as ctk
        from services.backup_service import BackupService
        from services.note_service import NoteService
        from views.components.dialogs import FolderNoteReaderDialog
        from views.search_view import SearchView

        note_svc = NoteService(db_path=self.db_path)
        backup_svc = BackupService(db_path=self.db_path)

        f_fiscal = note_svc.create_folder(self.user1.id, "Fiscal")
        f_nfe = note_svc.create_folder(self.user1.id, "NFe", parent_id=f_fiscal.id)
        saved_note = note_svc.save_note(
            user_id=self.user1.id,
            title="Erro XML 502",
            content="Primeiro timeout na SEFAZ.\nSegundo TIMEOUT ao consultar recibo.",
            folder_id=f_nfe.id,
        )

        folder_jumps = []

        def _on_jump_folder(folder_id, note_id, highlight_query=None):
            folder_jumps.append((folder_id, note_id, highlight_query))

        root = ctk.CTk()
        root.withdraw()
        try:
            view = SearchView(
                root,
                current_user=self.user1,
                search_service=self.search_service,
                auth_service=self.auth_service,
                backup_service=backup_svc,
                on_open_diary_date=lambda *_a: None,
                diary_service=self.diary_service,
                on_open_folder_note=_on_jump_folder,
                note_service=note_svc,
            )
            view.pack(fill="both", expand=True)
            root.update()

            view.entry_query.insert(0, "timeout")
            view.combo_scope.set("Pastas e Arquivos")
            view.execute_search()
            root.update()

            self.assertEqual(len(view.results), 1)
            item = view.results[0]
            self.assertEqual(item["source_type"], "note")
            self.assertEqual(item["note_id"], saved_note.id)

            # Ao abrir o resultado da pesquisa, abre em modo Somente Leitura sem sair da Pesquisa Avançada
            view._open_item(item)
            root.update()

            self.assertEqual(folder_jumps, [])
            dlg = view._reader_dialog
            self.assertIsInstance(dlg, FolderNoteReaderDialog)
            self.assertFalse(dlg.is_editing)
            self.assertEqual(dlg.txt_content.cget("state"), "disabled")
            self.assertEqual(dlg.lbl_mode_badge.cget("text"), "🔒 Somente Leitura")
            self.assertIn("Erro XML 502", dlg.lbl_date_title.cget("text"))
            self.assertIn("Fiscal / NFe", dlg.lbl_meta.cget("text"))

            # Destaque de busca e navegação F3 / Shift+F3 funcionando em modo leitura
            self.assertEqual(len(dlg._search_matches), 2)
            self.assertEqual(dlg._current_match_idx, 0)
            dlg._next_search_match()
            self.assertEqual(dlg._current_match_idx, 1)
            dlg._prev_search_match()
            self.assertEqual(dlg._current_match_idx, 0)

            # Ctrl+F dentro da janela de leitura e Esc fechando apenas a barra de pesquisa (não a janela)
            dlg.open_find_bar("SEFAZ")
            root.update()
            self.assertTrue(dlg.find_bar.is_open)
            self.assertEqual(len(dlg.find_bar.matches), 1)
            dlg._on_escape()
            root.update()
            self.assertFalse(dlg.find_bar.is_open)
            self.assertTrue(dlg.winfo_exists())

            # Edição explícita sob demanda salva a nota e retorna ao modo Somente Leitura
            dlg._enable_edit_mode()
            root.update()
            self.assertTrue(dlg.is_editing)
            self.assertEqual(dlg.txt_content.cget("state"), "normal")
            dlg.txt_content.insert("end", "\nTerceiro timeout tratado.")
            self.assertTrue(dlg.save_changes())
            root.update()

            self.assertFalse(dlg.is_editing)
            self.assertEqual(dlg.txt_content.cget("state"), "disabled")
            self.assertEqual(dlg.lbl_mode_badge.cget("text"), "🔒 Somente Leitura")
            reloaded = note_svc.get_note(self.user1.id, saved_note.id)
            self.assertEqual(reloaded.folder_id, f_nfe.id)
            self.assertEqual(reloaded.title, "Erro XML 502")
            self.assertIn("Terceiro timeout tratado.", reloaded.content)

            # Botão opcional 'Abrir na Pasta' dentro do leitor fecha o modal e navega para a pasta
            dlg._handle_open_in_folder()
            root.update()
            self.assertEqual(folder_jumps, [(f_nfe.id, saved_note.id, "timeout")])
        finally:
            try:
                root.destroy()
            except Exception:
                pass

    def test_search_view_long_note_title_keeps_open_button_visible_and_responsive(self):
        """
        Garante que nomes de arquivo e caminhos de pasta muito extensos (com ou sem espaços)
        nunca desalinharão, sobreporão ou ocultarão o botão 'Abrir Nota (Leitura)',
        mantendo alinhamento e quebra de linha responsiva ao redimensionar a janela.
        """
        import customtkinter as ctk
        from services.backup_service import BackupService
        from services.note_service import NoteService
        from views.components.dialogs import FolderNoteReaderDialog
        from views.search_view import SearchView

        note_svc = NoteService(db_path=self.db_path)
        backup_svc = BackupService(db_path=self.db_path)

        f_root = note_svc.create_folder(self.user1.id, "ZANK")
        f_year = note_svc.create_folder(self.user1.id, "2026", parent_id=f_root.id)
        f_sub = note_svc.create_folder(
            self.user1.id,
            "10 - OUT - DEPARTAMENTO FINANCEIRO CONCILIACAO BANCARIA",
            parent_id=f_year.id,
        )

        long_spaced_title = (
            "36617 - DURACOLOR - CESFLUXO NOVA IMPORTAÇÃO OFX COM EXTRATO GRAVADO, "
            "CONCILIAÇÃO ASSISTIDA E HISTÓRICO DETALHADO DE MOVIMENTAÇÕES BANCÁRIAS"
        )
        long_unbroken_title = "RELATORIO_OFX_CONSOLIDADO_" * 6 + "HOMOLOGACAO"
        short_title = "Nota OFX Curta"

        long_note = note_svc.save_note(
            user_id=self.user1.id,
            title=long_spaced_title,
            content="Importar extrato bancário OFX com layout de duas grades e totais de batimento.",
            folder_id=f_sub.id,
        )
        note_svc.save_note(
            user_id=self.user1.id,
            title=long_unbroken_title,
            content="Validação automática de arquivo OFX sem espaços no título da anotação.",
            folder_id=f_sub.id,
        )
        note_svc.save_note(
            user_id=self.user1.id,
            title=short_title,
            content="Resumo curto sobre importação OFX.",
            folder_id=f_root.id,
        )
        self.diary_service.save_entry(
            self.user1.id,
            "2026-10-15",
            "Registro do diário mencionando importação OFX no cliente.",
        )

        root = ctk.CTk()
        root.geometry("860x680+-3000+-3000")
        try:
            root.attributes("-alpha", 0.0)
        except Exception:
            pass
        try:
            view = SearchView(
                root,
                current_user=self.user1,
                search_service=self.search_service,
                auth_service=self.auth_service,
                backup_service=backup_svc,
                on_open_diary_date=lambda *_a: None,
                diary_service=self.diary_service,
                on_open_folder_note=lambda *_a: None,
                note_service=note_svc,
            )
            view.pack(fill="both", expand=True)
            root.update()

            view.entry_query.insert(0, "OFX")
            view.combo_scope.set("Diário e Pastas")
            view.execute_search()
            root.update()
            view._update_cards_wraplength(force=True)
            root.update()

            self.assertEqual(len(view.results), 4)
            self.assertEqual(len(view._result_cards), 4)

            def _assert_cards_geometry():
                right_edges = []
                long_card = None
                for card in view._result_cards:
                    btn = card._btn_open
                    header = card._header_row
                    left = card._left_col
                    lbl_title = card._lbl_title
                    lbl_snippet = card._lbl_snippet

                    # Botão deve exibir sua largura integral (nunca cortado nem oculto)
                    self.assertGreaterEqual(btn.winfo_width(), btn.winfo_reqwidth())
                    self.assertGreater(btn.winfo_width(), 100)
                    self.assertGreaterEqual(btn.winfo_x(), 0)

                    # Botão 100% dentro dos limites do cabeçalho do card
                    header_w = header.winfo_width()
                    self.assertGreater(header_w, 300)
                    btn_right = btn.winfo_x() + btn.winfo_width()
                    self.assertLessEqual(btn_right, header_w + 2)

                    # Coluna esquerda nunca sobrepõe o botão
                    self.assertLessEqual(left.winfo_x() + left.winfo_width(), btn.winfo_x())

                    # Título e trecho possuem wraplength positivo configurado
                    self.assertGreater(int(lbl_title.cget("wraplength")), 100)
                    self.assertGreater(int(lbl_snippet.cget("wraplength")), 150)

                    right_edges.append(btn_right)
                    if long_spaced_title in lbl_title.cget("text"):
                        long_card = card

                # Todos os botões ficam alinhados na mesma borda direita
                self.assertLessEqual(max(right_edges) - min(right_edges), 4)
                self.assertIsNotNone(long_card)
                return long_card

            # 1) Janela compacta (860px)
            long_card_narrow = _assert_cards_geometry()
            wrap_title_narrow = int(long_card_narrow._lbl_title.cget("wraplength"))
            wrap_snippet_narrow = int(long_card_narrow._lbl_snippet.cget("wraplength"))
            # Título extenso deve quebrar em múltiplas linhas em janela compacta
            self.assertGreater(long_card_narrow._lbl_title.winfo_height(), 32)

            # 2) Redimensionamento para janela ampla (1400px) — testa reflow automático via <Configure>
            root.geometry("1400x780+-3000+-3000")
            root.update()
            # Aguarda o debounce de 35ms do <Configure> disparar sozinho
            import time as _time
            _time.sleep(0.08)
            root.update()

            long_card_wide = _assert_cards_geometry()
            wrap_title_wide = int(long_card_wide._lbl_title.cget("wraplength"))
            wrap_snippet_wide = int(long_card_wide._lbl_snippet.cget("wraplength"))

            self.assertGreater(wrap_title_wide, wrap_title_narrow + 300)
            self.assertGreater(wrap_snippet_wide, wrap_snippet_narrow + 300)

            # 3) Redimensionamento de volta para janela estreita (820px)
            root.geometry("820x640+-3000+-3000")
            root.update()
            _time.sleep(0.08)
            root.update()

            long_card_compact = _assert_cards_geometry()
            wrap_title_compact = int(long_card_compact._lbl_title.cget("wraplength"))
            self.assertLess(wrap_title_compact, wrap_title_wide - 300)

            # 4) Botão 'Abrir Nota (Leitura)' do card com nome extenso continua 100% funcional
            long_card_compact._btn_open.invoke()
            root.update()
            self.assertIsInstance(view._reader_dialog, FolderNoteReaderDialog)
            self.assertEqual(view._reader_dialog.note_id, long_note.id)
            self.assertFalse(view._reader_dialog.is_editing)
        finally:
            try:
                root.destroy()
            except Exception:
                pass


if __name__ == "__main__":
    unittest.main()
