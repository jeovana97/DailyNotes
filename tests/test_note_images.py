"""
Suíte completa de testes para suporte a imagens nas notas, backup incremental
com sincronização segura em duas fases e restauração completa.
"""

import json
import os
import shutil
import tempfile
import unittest
from unittest.mock import patch

from PIL import Image

from database.connection import get_connection
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.backup_service import BackupService
from services.diary_service import DiaryService
from services.image_service import (
    ImageService,
    extract_image_paths_from_formatting,
    normalize_relative_image_path,
)
from services.note_service import NoteService
from utils.syntax_highlighter import perform_redo, perform_undo
from views.components.dialogs import FolderNoteReaderDialog
from views.main_window import MainWindow


def _create_sample_image(path: str, color=(40, 120, 220), size=(120, 80), fmt="PNG"):
    img = Image.new("RGB", size, color=color)
    # Adiciona um detalhe determinístico para garantir hashes distintos entre cores/tamanhos
    for x in range(min(20, size[0])):
        img.putpixel((x, 0), (255 - color[0], 255 - color[1], 255 - color[2]))
    img.save(path, format=fmt)
    return path


def _make_formatting_with_images(images_specs):
    payload = {
        "font_family": "Segoe UI",
        "font_size": 15,
        "spans": [],
        "images": images_specs,
    }
    return json.dumps(payload, ensure_ascii=False, separators=(",", ":"))


class TestNoteImagesAndIncrementalBackup(unittest.TestCase):
    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.app_root = os.path.join(self.temp_dir.name, "app_root")
        self.data_dir = os.path.join(self.app_root, "data")
        os.makedirs(self.data_dir, exist_ok=True)
        self.db_path = os.path.join(self.data_dir, "diario.db")
        self.images_dir = os.path.join(self.app_root, "images")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.user, _ = self.auth_service.create_initial_admin(
            "img_tester", "Usuário Imagens", "senha123"
        )
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.image_service = ImageService(db_path=self.db_path)
        self.backup_service = BackupService(db_path=self.db_path)

        # Diretório de amostras externas (como se fossem fotos no computador do usuário)
        self.samples_dir = os.path.join(self.temp_dir.name, "samples")
        os.makedirs(self.samples_dir, exist_ok=True)
        self.img1_src = _create_sample_image(
            os.path.join(self.samples_dir, "print_azul.png"), color=(30, 100, 210), size=(160, 100)
        )
        self.img1_dup_src = _create_sample_image(
            os.path.join(self.samples_dir, "copia_igual.png"), color=(30, 100, 210), size=(160, 100)
        )
        self.img2_src = _create_sample_image(
            os.path.join(self.samples_dir, "foto_verde.jpg"), color=(40, 180, 90), size=(200, 120), fmt="JPEG"
        )
        self.img3_src = _create_sample_image(
            os.path.join(self.samples_dir, "tela_roxa.png"), color=(140, 50, 190), size=(180, 90)
        )

    def tearDown(self):
        self.temp_dir.cleanup()

    # ------------------------------------------------------------------
    # 1. Armazenamento separado do SQLite, caminhos relativos e deduplicação
    # ------------------------------------------------------------------
    def test_01_storage_relative_paths_deduplication_and_lightweight_sqlite(self):
        # Pasta de imagens fica na raiz do aplicativo, separada de data/diario.db
        self.assertEqual(os.path.abspath(self.image_service.images_dir), os.path.abspath(self.images_dir))
        self.assertNotEqual(os.path.dirname(self.db_path), self.image_service.images_dir)

        meta1 = self.image_service.import_image_file(self.img1_src)
        self.assertFalse(meta1["deduplicated"])
        self.assertTrue(meta1["relative_path"].startswith("images/"))
        self.assertNotIn(":", meta1["relative_path"])
        self.assertNotIn("\\", meta1["relative_path"])
        self.assertTrue(os.path.isfile(meta1["abs_path"]))

        # Importar arquivo duplicado (mesmos bytes, nome diferente) reutiliza o mesmo arquivo
        meta1_dup = self.image_service.import_image_file(self.img1_dup_src)
        self.assertTrue(meta1_dup["deduplicated"])
        self.assertEqual(meta1_dup["relative_path"], meta1["relative_path"])
        self.assertEqual(meta1_dup["id"], meta1["id"])

        # Rejeita path traversal em caminhos relativos
        self.assertEqual(normalize_relative_image_path("../secreto.png"), "")
        self.assertEqual(normalize_relative_image_path("C:\\Windows\\win.ini"), "")
        self.assertIsNone(self.image_service.resolve_absolute_path("../../etc/passwd"))

        # Verifica que o SQLite guarda apenas a referência relativa (sem blobs)
        conn = get_connection(self.db_path)
        try:
            rows = conn.execute("SELECT * FROM note_images").fetchall()
            self.assertEqual(len(rows), 1)
            self.assertEqual(rows[0]["relative_path"], meta1["relative_path"])
        finally:
            conn.close()

    # ------------------------------------------------------------------
    # 2. Vínculos, movimentação de notas/pastas, compartilhamento e limpeza órfã
    # ------------------------------------------------------------------
    def test_02_links_preserved_on_move_shared_images_and_orphan_cleanup(self):
        m1 = self.image_service.import_image_file(self.img1_src)
        m2 = self.image_service.import_image_file(self.img2_src)

        f1 = self.note_service.create_folder(self.user.id, "Projetos")
        f2 = self.note_service.create_folder(self.user.id, "Arquivo")

        # Nota A usa m1 (compartilhada) e m2 (exclusiva); Nota B usa m1 (compartilhada)
        fmt_a = _make_formatting_with_images(
            [
                {"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"},
                {"path": m2["relative_path"], "index": "4.0", "name": "foto_verde.jpg"},
            ]
        )
        fmt_b = _make_formatting_with_images(
            [{"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"}]
        )
        note_a = self.note_service.save_note(
            self.user.id, "Nota A", "Linha 1\n\nMeio\n\nFim", folder_id=f1.id, formatting_json=fmt_a
        )
        note_b = self.note_service.save_note(
            self.user.id, "Nota B", "Texto B\n\nFim B", folder_id=f1.id, formatting_json=fmt_b
        )
        # Libera pendências da sessão
        self.image_service.unregister_pending_paths({m1["relative_path"], m2["relative_path"]})

        # Move Nota A para outra pasta e move a pasta f2: imagens permanecem intactas
        moved_a = self.note_service.move_note(self.user.id, note_a.id, f2.id)
        self.assertEqual(moved_a.folder_id, f2.id)
        self.assertEqual(
            set(extract_image_paths_from_formatting(moved_a.formatting_json)),
            {m1["relative_path"], m2["relative_path"]},
        )
        self.assertTrue(os.path.isfile(m1["abs_path"]))
        self.assertTrue(os.path.isfile(m2["abs_path"]))

        # Excluir Nota A remove m2 (exclusiva), mas PRESERVA m1 (ainda usada por Nota B)
        self.note_service.delete_note(self.user.id, note_a.id)
        self.assertFalse(os.path.isfile(m2["abs_path"]))
        self.assertTrue(os.path.isfile(m1["abs_path"]))
        self.assertEqual(self.image_service.get_owner_image_paths("note", note_b.id), [m1["relative_path"]])

        # Cria arquivo órfão solto no disco sem vínculo e valida limpeza
        orphan_disk = os.path.join(self.images_dir, "2026", "12", "solto_sem_vinculo.png")
        os.makedirs(os.path.dirname(orphan_disk), exist_ok=True)
        shutil.copy2(self.img3_src, orphan_disk)
        self.assertTrue(os.path.isfile(orphan_disk))

        res = self.image_service.cleanup_unlinked_images(clean_orphan_files=True)
        self.assertGreaterEqual(res["removed_files"], 1)
        self.assertFalse(os.path.isfile(orphan_disk))
        self.assertTrue(os.path.isfile(m1["abs_path"]))

        # Excluir pasta f1 (que contém Nota B) em cascata remove m1 do disco e do banco
        self.note_service.delete_folder(self.user.id, f1.id)
        self.assertFalse(os.path.isfile(m1["abs_path"]))
        self.assertEqual(self.image_service.list_linked_images(), [])

    # ------------------------------------------------------------------
    # 3. Portabilidade total ao mover o aplicativo para outro diretório/PC
    # ------------------------------------------------------------------
    def test_03_portability_when_app_moved_to_another_directory(self):
        m1 = self.image_service.import_image_file(self.img1_src)
        fmt = _make_formatting_with_images(
            [{"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"}]
        )
        self.diary_service.save_entry(
            self.user.id, "2026-12-04", "Anotação com imagem\n\nDepois", formatting_json=fmt
        )
        self.image_service.unregister_pending_paths({m1["relative_path"]})

        # Simula mover todo o aplicativo para outro diretório/computador
        moved_root = os.path.join(self.temp_dir.name, "outro_pc_diretorio")
        shutil.copytree(self.app_root, moved_root)
        shutil.rmtree(self.app_root)

        moved_db = os.path.join(moved_root, "data", "diario.db")
        moved_img_svc = ImageService(db_path=moved_db)
        moved_diary_svc = DiaryService(db_path=moved_db)

        entry = moved_diary_svc.get_entry_by_date(self.user.id, "2026-12-04")
        self.assertIsNotNone(entry)
        paths = extract_image_paths_from_formatting(entry.formatting_json)
        self.assertEqual(paths, [m1["relative_path"]])

        resolved = moved_img_svc.resolve_absolute_path(paths[0])
        self.assertIsNotNone(resolved)
        self.assertTrue(resolved.startswith(os.path.join(moved_root, "images")))
        self.assertTrue(os.path.isfile(resolved))

        all_ok, missing = moved_img_svc.verify_all_linked_images_present()
        self.assertTrue(all_ok)
        self.assertEqual(missing, [])

    # ------------------------------------------------------------------
    # 4. Backup incremental: novas, modificadas, inalteradas (sem recópia) e excluídas
    # ------------------------------------------------------------------
    def test_04_incremental_backup_copies_only_new_or_modified_and_syncs_deletions(self):
        m1 = self.image_service.import_image_file(self.img1_src)
        m2 = self.image_service.import_image_file(self.img2_src)

        fmt_d = _make_formatting_with_images(
            [
                {"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"},
                {"path": m2["relative_path"], "index": "4.0", "name": "foto_verde.jpg"},
            ]
        )
        self.diary_service.save_entry(
            self.user.id, "2026-12-04", "Topo\n\nMeio\n\nFim", formatting_json=fmt_d
        )
        self.image_service.unregister_pending_paths({m1["relative_path"], m2["relative_path"]})

        bkp_dir = os.path.join(self.temp_dir.name, "backups_inc")
        bkp1_file = os.path.join(bkp_dir, "backup_diario_20261204_100000.db")

        # --- Backup 1: copia as 2 imagens novas preservando subpastas YYYY/MM ---
        ok1, msg1 = self.backup_service.create_database_backup(bkp1_file)
        self.assertTrue(ok1, msg1)
        st1 = self.backup_service.last_backup_stats
        self.assertEqual(st1["copied_new"], 2)
        self.assertEqual(st1["copied_modified"], 0)
        self.assertEqual(st1["skipped_unchanged"], 0)
        self.assertEqual(st1["removed_deleted"], 0)

        bkp_images_dir = os.path.join(bkp_dir, "images")
        bkp_m1 = self.backup_service._resolve_under_dir(bkp_images_dir, m1["relative_path"])
        bkp_m2 = self.backup_service._resolve_under_dir(bkp_images_dir, m2["relative_path"])
        self.assertTrue(os.path.isfile(bkp_m1))
        self.assertTrue(os.path.isfile(bkp_m2))

        # --- Backup 2 (sem alterações): NÃO deve copiar nenhum arquivo novamente ---
        bkp2_file = os.path.join(bkp_dir, "backup_diario_20261204_110000.db")
        with patch.object(
            BackupService, "_copy_file_atomic", wraps=BackupService._copy_file_atomic
        ) as spy_copy:
            ok2, msg2 = self.backup_service.create_database_backup(bkp2_file)
            self.assertTrue(ok2, msg2)
            self.assertEqual(spy_copy.call_count, 0)

        st2 = self.backup_service.last_backup_stats
        self.assertEqual(st2["copied_new"], 0)
        self.assertEqual(st2["copied_modified"], 0)
        self.assertEqual(st2["skipped_unchanged"], 2)
        self.assertEqual(st2["removed_deleted"], 0)

        # --- Backup 3: adiciona m3 (nova), modifica m1 no disco, exclui m2 da nota ---
        m3 = self.image_service.import_image_file(self.img3_src)
        # Simula alteração de conteúdo no arquivo m1 na origem
        _create_sample_image(m1["abs_path"], color=(250, 10, 10), size=(220, 140))

        fmt_d3 = _make_formatting_with_images(
            [
                {"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"},
                {"path": m3["relative_path"], "index": "4.0", "name": "tela_roxa.png"},
            ]
        )
        self.diary_service.save_entry(
            self.user.id, "2026-12-04", "Topo\n\nMeio\n\nFim", formatting_json=fmt_d3
        )
        self.image_service.unregister_pending_paths({m3["relative_path"]})
        self.assertFalse(os.path.isfile(m2["abs_path"]))  # m2 excluída no app

        bkp3_file = os.path.join(bkp_dir, "backup_diario_20261204_120000.db")
        ok3, msg3 = self.backup_service.create_database_backup(bkp3_file)
        self.assertTrue(ok3, msg3)
        st3 = self.backup_service.last_backup_stats
        self.assertEqual(st3["copied_new"], 1)       # m3 nova
        self.assertEqual(st3["copied_modified"], 1)  # m1 modificada
        self.assertEqual(st3["skipped_unchanged"], 0)
        self.assertEqual(st3["removed_deleted"], 1)  # m2 removida do backup

        bkp_m3 = self.backup_service._resolve_under_dir(bkp_images_dir, m3["relative_path"])
        self.assertTrue(os.path.isfile(bkp_m1))
        self.assertTrue(os.path.isfile(bkp_m3))
        self.assertFalse(os.path.isfile(bkp_m2))  # Sincronizada: removida do backup!
        # Conteúdo de m1 no backup reflete a modificação
        self.assertEqual(os.path.getsize(bkp_m1), os.path.getsize(m1["abs_path"]))

    # ------------------------------------------------------------------
    # 5. Segurança contra interrupção: falha no backup NÃO apaga imagens antigas do backup
    # ------------------------------------------------------------------
    def test_05_interrupted_backup_never_deletes_existing_backup_images(self):
        m1 = self.image_service.import_image_file(self.img1_src)
        m2 = self.image_service.import_image_file(self.img2_src)
        fmt_12 = _make_formatting_with_images(
            [
                {"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"},
                {"path": m2["relative_path"], "index": "4.0", "name": "foto_verde.jpg"},
            ]
        )
        self.diary_service.save_entry(self.user.id, "2026-12-04", "A\n\nB\n\nC", formatting_json=fmt_12)
        self.image_service.unregister_pending_paths({m1["relative_path"], m2["relative_path"]})

        bkp_dir = os.path.join(self.temp_dir.name, "backups_safe")
        bkp_file = os.path.join(bkp_dir, "backup_seguro.db")
        ok1, _ = self.backup_service.create_database_backup(bkp_file)
        self.assertTrue(ok1)

        bkp_images_dir = os.path.join(bkp_dir, "images")
        bkp_m1 = self.backup_service._resolve_under_dir(bkp_images_dir, m1["relative_path"])
        bkp_m2 = self.backup_service._resolve_under_dir(bkp_images_dir, m2["relative_path"])
        self.assertTrue(os.path.isfile(bkp_m1))
        self.assertTrue(os.path.isfile(bkp_m2))

        # No app, exclui m2 e adiciona m3
        m3 = self.image_service.import_image_file(self.img3_src)
        fmt_13 = _make_formatting_with_images(
            [
                {"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"},
                {"path": m3["relative_path"], "index": "4.0", "name": "tela_roxa.png"},
            ]
        )
        self.diary_service.save_entry(self.user.id, "2026-12-04", "A\n\nB\n\nC", formatting_json=fmt_13)
        self.image_service.unregister_pending_paths({m3["relative_path"]})

        # Simula interrupção/erro durante a cópia de m3 no segundo backup
        with patch.object(
            BackupService, "_copy_file_atomic", side_effect=OSError("Interrupção simulada no backup")
        ):
            ok2, msg2 = self.backup_service.create_database_backup(bkp_file)
            self.assertFalse(ok2)
            self.assertIn("Interrupção simulada", msg2)

        # CRÍTICO: m2 (excluída no app) NÃO foi apagada do backup porque o backup foi interrompido!
        self.assertTrue(os.path.isfile(bkp_m1))
        self.assertTrue(os.path.isfile(bkp_m2))
        # Banco anterior no backup continua íntegro
        self.assertTrue(os.path.isfile(bkp_file))

    # ------------------------------------------------------------------
    # 6. Restauração completa do banco + imagens + vínculos + validação de ausência
    # ------------------------------------------------------------------
    def test_06_restore_recovers_database_images_and_links_completely(self):
        m1 = self.image_service.import_image_file(self.img1_src)
        m2 = self.image_service.import_image_file(self.img2_src)

        fmt_diary = _make_formatting_with_images(
            [{"path": m1["relative_path"], "index": "2.0", "name": "print_azul.png"}]
        )
        fmt_note = _make_formatting_with_images(
            [{"path": m2["relative_path"], "index": "2.0", "name": "foto_verde.jpg"}]
        )
        self.diary_service.save_entry(
            self.user.id, "2026-12-04", "Diário com print\n\nFim", formatting_json=fmt_diary
        )
        folder = self.note_service.create_folder(self.user.id, "Manuais")
        saved_note = self.note_service.save_note(
            self.user.id, "Manual Visual", "Passo 1\n\nPasso 2", folder_id=folder.id, formatting_json=fmt_note
        )
        self.image_service.unregister_pending_paths({m1["relative_path"], m2["relative_path"]})

        # Gera backup completo
        bkp_dir = os.path.join(self.temp_dir.name, "backup_restore_src")
        bkp_file = os.path.join(bkp_dir, "backup_diario_full.db")
        ok_bkp, msg_bkp = self.backup_service.create_database_backup(bkp_file)
        self.assertTrue(ok_bkp, msg_bkp)

        # Simula perda total local (exclui registros e apaga toda a pasta images/)
        self.diary_service.delete_entry(self.user.id, "2026-12-04")
        self.note_service.delete_note(self.user.id, saved_note.id)
        if os.path.isdir(self.images_dir):
            shutil.rmtree(self.images_dir)
        self.assertFalse(os.path.exists(self.images_dir))

        # Restaura o backup
        ok_res, msg_res = self.backup_service.restore_database_backup(bkp_file)
        self.assertTrue(ok_res, msg_res)
        self.assertEqual(self.backup_service.last_restore_stats["restored_images"], 2)
        self.assertEqual(self.backup_service.last_restore_stats["missing_images"], [])

        # Verifica banco, arquivos físicos e vínculos 100% recuperados
        all_present, missing = self.image_service.verify_all_linked_images_present()
        self.assertTrue(all_present)
        self.assertEqual(missing, [])

        restored_entry = self.diary_service.get_entry_by_date(self.user.id, "2026-12-04")
        self.assertIsNotNone(restored_entry)
        self.assertEqual(
            extract_image_paths_from_formatting(restored_entry.formatting_json),
            [m1["relative_path"]],
        )
        self.assertEqual(
            self.image_service.get_owner_image_paths("diary", restored_entry.id),
            [m1["relative_path"]],
        )

        restored_note = self.note_service.get_note(self.user.id, saved_note.id)
        self.assertIsNotNone(restored_note)
        self.assertEqual(
            extract_image_paths_from_formatting(restored_note.formatting_json),
            [m2["relative_path"]],
        )
        self.assertEqual(
            self.image_service.get_owner_image_paths("note", restored_note.id),
            [m2["relative_path"]],
        )

        # Se a pasta images/ do backup estiver faltando, bloqueia restauração com erro claro
        broken_bkp_dir = os.path.join(self.temp_dir.name, "backup_sem_images")
        os.makedirs(broken_bkp_dir, exist_ok=True)
        broken_db = os.path.join(broken_bkp_dir, "backup_incompleto.db")
        shutil.copy2(bkp_file, broken_db)
        ok_broken, msg_broken = self.backup_service.restore_database_backup(broken_db)
        self.assertFalse(ok_broken)
        self.assertIn("ausentes", msg_broken.lower())

    # ------------------------------------------------------------------
    # 7. UI ponta a ponta: Diário, Notas & Pastas, Undo/Redo, Reabertura e Leitores
    # ------------------------------------------------------------------
    def test_07_ui_inline_images_persistence_undo_redo_delete_and_readers(self):
        app = MainWindow(db_path=self.db_path)
        diary_date = ""
        saved_note_id = None
        rel_diary_img = ""
        rel_note_img = ""
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.user)
            app.update()

            # --- A) Diário do Dia: inserir imagem no meio do texto, Undo/Redo e salvar ---
            diary_view = app.active_view
            diary_date = diary_view.current_date_iso
            diary_view.txt_content.insert("1.0", "Texto antes da imagem.\nTexto depois da imagem.")
            diary_view.txt_content._textbox.mark_set("insert", "1.end")
            app.update()

            meta_d = diary_view.image_manager.insert_image_from_file(self.img1_src)
            rel_diary_img = meta_d["relative_path"]
            app.update()

            cards = diary_view.image_manager.get_cards()
            self.assertEqual(len(cards), 1)
            self.assertTrue(cards[0].image_loaded)
            self.assertEqual(cards[0].relative_path, rel_diary_img)
            self.assertTrue(diary_view.has_unsaved_changes)
            # Posição respeitada: imagem ficou na linha 2 (entre linha 1 e linha 3)
            img_idx = diary_view.txt_content._textbox.index(cards[0])
            self.assertTrue(img_idx.startswith("2."))

            # Ctrl+Z (Undo) remove a imagem; Ctrl+Y (Redo) traz a imagem de volta na mesma posição
            self.assertTrue(perform_undo(diary_view.txt_content, on_change_callback=diary_view._on_text_modified))
            app.update()
            self.assertEqual(diary_view.image_manager.get_image_count(), 0)

            self.assertTrue(perform_redo(diary_view.txt_content, on_change_callback=diary_view._on_text_modified))
            app.update()
            self.assertEqual(diary_view.image_manager.get_image_count(), 1)

            self.assertTrue(diary_view.save_current_entry(silent=True))
            app.update()

            # --- B) Notas & Pastas: inserir imagem, salvar e mover nota ---
            app.navigate_to("notes")
            app.update()
            notes_view = app.active_view
            notes_view.entry_title.insert(0, "Nota com Print")
            notes_view.txt_content.insert("1.0", "Evidência técnica:")
            notes_view.txt_content._textbox.mark_set("insert", "1.end")
            meta_n = notes_view.image_manager.insert_image_from_file(self.img2_src)
            rel_note_img = meta_n["relative_path"]
            app.update()

            self.assertEqual(notes_view.image_manager.get_image_count(), 1)
            self.assertTrue(notes_view.save_current_note(silent=True))
            saved_note_id = notes_view.active_note.id
            app.update()
        finally:
            app.destroy()

        # --- C) Simula fechar e abrir o aplicativo novamente ---
        app2 = MainWindow(db_path=self.db_path)
        try:
            app2.withdraw()
            app2.update()
            app2._on_login_success(self.user)
            app2.update()

            # Diário reaberto mantém imagem na posição exata
            diary_view2 = app2.active_view
            diary_view2.set_date(diary_date)
            app2.update()
            reloaded_cards = diary_view2.image_manager.get_cards()
            self.assertEqual(len(reloaded_cards), 1)
            self.assertEqual(reloaded_cards[0].relative_path, rel_diary_img)
            self.assertTrue(reloaded_cards[0].image_loaded)

            # Histórico & Calendário renderiza pré-visualização com imagem
            app2.navigate_to("history")
            app2.update()
            hist_view = app2.active_view
            hist_view._on_calendar_date_selected(diary_date)
            app2.update()
            self.assertEqual(hist_view._preview_image_manager.get_image_count(), 1)

            # FolderNoteReaderDialog abre em modo somente leitura com imagem visível,
            # habilita edição, exclui a imagem e salva -> limpa arquivo órfão do disco!
            reader = FolderNoteReaderDialog(
                parent=app2,
                note_service=app2.note_service,
                user_id=self.user.id,
                note_id=saved_note_id,
                folder_path="Raiz",
            )
            try:
                app2.update()
                reader.update()
                self.assertFalse(reader.is_editing)
                r_cards = reader.image_manager.get_cards()
                self.assertEqual(len(r_cards), 1)
                self.assertEqual(r_cards[0].relative_path, rel_note_img)
                self.assertFalse(r_cards[0]._editable)

                # Habilita edição e exclui a imagem diretamente pelo card
                reader._enable_edit_mode()
                reader.update()
                self.assertTrue(r_cards[0]._editable)
                self.assertTrue(reader.image_manager.delete_card(r_cards[0]))
                reader.update()
                self.assertEqual(reader.image_manager.get_image_count(), 0)

                self.assertTrue(reader.save_changes())
                reader.update()
            finally:
                if reader.winfo_exists():
                    reader.destroy()

            # Após salvar sem a imagem, o arquivo físico exclusivo da nota foi removido do disco
            note_img_abs = self.image_service.resolve_absolute_path(rel_note_img)
            self.assertFalse(os.path.isfile(note_img_abs))
            # Já a imagem do Diário permanece intacta!
            diary_img_abs = self.image_service.resolve_absolute_path(rel_diary_img)
            self.assertTrue(os.path.isfile(diary_img_abs))
        finally:
            app2.destroy()

    # ------------------------------------------------------------------
    # 8. Copiar, recortar e colar imagem junto com texto (Ctrl+C / Ctrl+X / Ctrl+V)
    # ------------------------------------------------------------------
    def test_08_copy_and_paste_image_with_text_ctrl_c_ctrl_x_ctrl_v(self):
        from PIL import ImageGrab
        from utils.rich_text import TAG_BOLD
        from views.components.note_images import EditorImageManager

        EditorImageManager.clear_rich_clipboard()
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.user)
            app.update()

            diary_view = app.active_view
            day1_iso = "2026-12-04"
            day2_iso = "2026-12-05"
            diary_view.set_date(day1_iso)
            app.update()

            # --- A) Monta nota com texto negrito + imagem 1 + texto intermediário + imagem 2 + rodapé ---
            tb_d = diary_view.txt_content._textbox
            diary_view.txt_content.insert("1.0", "Cabeçalho importante")
            tb_d.tag_add("sel", "1.0", "1.9")  # Seleciona "Cabeçalho"
            diary_view.rich_text.toggle_bold()
            tb_d.tag_remove("sel", "1.0", "end")
            tb_d.mark_set("insert", "1.end")

            meta1 = diary_view.image_manager.insert_image_from_file(self.img1_src)
            tb_d.insert("insert", "Texto no meio das imagens")
            meta2 = diary_view.image_manager.insert_image_from_file(self.img2_src)
            tb_d.insert("insert", "Rodapé final")
            app.update()

            self.assertEqual(diary_view.image_manager.get_image_count(), 2)
            self.assertTrue(diary_view.save_current_entry(silent=True))

            # Seleciona tudo (texto + 2 imagens) e dispara <<Copy>> (equivalente a Ctrl+C)
            tb_d.tag_add("sel", "1.0", "end-1c")
            tb_d.event_generate("<<Copy>>")
            app.update()

            # Vai para outro dia do Diário e cola com <<Paste>> (equivalente a Ctrl+V)
            diary_view.set_date(day2_iso)
            app.update()
            self.assertEqual(diary_view.image_manager.get_image_count(), 0)

            tb_d.mark_set("insert", "1.0")
            tb_d.event_generate("<<Paste>>")
            app.update()

            pasted_text = diary_view.txt_content.get("1.0", "end-1c")
            self.assertIn("Cabeçalho importante", pasted_text)
            self.assertIn("Texto no meio das imagens", pasted_text)
            self.assertIn("Rodapé final", pasted_text)
            # Formatação negrito preservada junto com o texto e as imagens
            self.assertIn(TAG_BOLD, tb_d.tag_names("1.0"))

            pasted_cards = diary_view.image_manager.get_cards()
            self.assertEqual(len(pasted_cards), 2)
            self.assertEqual(pasted_cards[0].relative_path, meta1["relative_path"])
            self.assertEqual(pasted_cards[1].relative_path, meta2["relative_path"])
            # Ordem exata respeitada: linha 1 = Cabeçalho, linha 2 = img1, linha 3 = meio, linha 4 = img2, linha 5 = Rodapé
            self.assertTrue(tb_d.index(pasted_cards[0]).startswith("2."))
            self.assertTrue(tb_d.index(pasted_cards[1]).startswith("4."))
            self.assertEqual(tb_d.get("1.0", "1.end"), "Cabeçalho importante")
            self.assertEqual(tb_d.get("3.0", "3.end"), "Texto no meio das imagens")
            self.assertEqual(tb_d.get("5.0", "5.end"), "Rodapé final")

            # 1 único Ctrl+Z desfaz toda a colagem mista (texto + 2 imagens); Ctrl+Y refaz tudo
            self.assertTrue(perform_undo(diary_view.txt_content, on_change_callback=diary_view._on_text_modified))
            app.update()
            self.assertEqual(diary_view.image_manager.get_image_count(), 0)
            self.assertEqual(diary_view.txt_content.get("1.0", "end-1c"), "")

            self.assertTrue(perform_redo(diary_view.txt_content, on_change_callback=diary_view._on_text_modified))
            app.update()
            self.assertEqual(diary_view.image_manager.get_image_count(), 2)
            self.assertTrue(diary_view.save_current_entry(silent=True))

            # --- B) Cola o mesmo trecho (Ctrl+V) em uma nota de Notas & Pastas ---
            app.navigate_to("notes")
            app.update()
            notes_view = app.active_view
            notes_view.entry_title.insert(0, "Nota Colada do Diário")
            tb_n = notes_view.txt_content._textbox
            tb_n.insert("1.0", "Prefixo: ")
            tb_n.mark_set("insert", "1.end")
            tb_n.event_generate("<<Paste>>")
            app.update()

            n_cards = notes_view.image_manager.get_cards()
            self.assertEqual(len(n_cards), 2)
            self.assertEqual(n_cards[0].relative_path, meta1["relative_path"])
            self.assertEqual(n_cards[1].relative_path, meta2["relative_path"])
            self.assertIn("Prefixo: Cabeçalho importante", notes_view.txt_content.get("1.0", "end-1c"))
            self.assertTrue(notes_view.save_current_note(silent=True))
            pasted_note_id = notes_view.active_note.id

            # Deduplicação preservada: mesma referência vinculada à nova nota sem duplicar arquivo
            self.assertEqual(
                set(self.image_service.get_owner_image_paths("note", pasted_note_id)),
                {meta1["relative_path"], meta2["relative_path"]},
            )

            # --- C) Recortar (Ctrl+X) trecho com imagem exclusiva, salvar origem (limpando órfã) e colar em outra nota ---
            notes_view._prepare_blank_note()
            app.update()
            notes_view.entry_title.insert(0, "Nota Origem Recorte")
            tb_n.insert("1.0", "Antes do recorte")
            tb_n.mark_set("insert", "1.end")
            meta3 = notes_view.image_manager.insert_image_from_file(self.img3_src)
            tb_n.insert("insert", "Depois do recorte")
            app.update()
            self.assertTrue(notes_view.save_current_note(silent=True))

            # Seleciona tudo e executa <<Cut>> (Ctrl+X)
            tb_n.tag_add("sel", "1.0", "end-1c")
            tb_n.event_generate("<<Cut>>")
            app.update()
            self.assertEqual(notes_view.image_manager.get_image_count(), 0)
            self.assertEqual(notes_view.txt_content.get("1.0", "end-1c"), "")

            # Salva a nota origem agora vazia -> arquivo exclusivo meta3 sai do disco
            self.assertTrue(notes_view.save_current_note(silent=True))
            self.assertFalse(os.path.isfile(meta3["abs_path"]))

            # Cria nota destino e cola com <<Paste>> (Ctrl+V): bytes do clipboard restauram a imagem!
            notes_view._prepare_blank_note()
            app.update()
            notes_view.entry_title.insert(0, "Nota Destino Recorte")
            tb_n.event_generate("<<Paste>>")
            app.update()
            cut_cards = notes_view.image_manager.get_cards()
            self.assertEqual(len(cut_cards), 1)
            self.assertTrue(cut_cards[0].image_loaded)
            self.assertIn("Antes do recorte", notes_view.txt_content.get("1.0", "end-1c"))
            self.assertIn("Depois do recorte", notes_view.txt_content.get("1.0", "end-1c"))
            self.assertTrue(notes_view.save_current_note(silent=True))
            self.assertTrue(os.path.isfile(cut_cards[0].abs_path))

            # --- D) Copiar imagem individual pelo card (CF_DIB no Windows + Ctrl+V em outra nota) ---
            self.assertTrue(notes_view.image_manager.copy_card(cut_cards[0]))
            app.update()
            if os.name == "nt":
                dib_clip = ImageGrab.grabclipboard()
                self.assertIsInstance(dib_clip, Image.Image)
                self.assertEqual(dib_clip.size, (180, 90))

            notes_view._prepare_blank_note()
            app.update()
            notes_view.entry_title.insert(0, "Nota Imagem Individual")
            tb_n.insert("1.0", "Linha com print:")
            tb_n.mark_set("insert", "1.end")
            tb_n.event_generate("<<Paste>>")
            app.update()
            single_cards = notes_view.image_manager.get_cards()
            self.assertEqual(len(single_cards), 1)
            self.assertEqual(single_cards[0].relative_path, cut_cards[0].relative_path)
            self.assertEqual(single_cards[0].display_name, cut_cards[0].display_name)
            self.assertTrue(notes_view.save_current_note(silent=True))

            # --- E) Sobrescrever clipboard com texto puro NÃO deve vazar imagem antiga ---
            notes_view._prepare_blank_note()
            app.update()
            notes_view.entry_title.insert(0, "Nota Texto Puro")
            app.clipboard_clear()
            app.clipboard_append("Apenas texto simples externo")
            app.update()
            tb_n.event_generate("<<Paste>>")
            app.update()
            self.assertEqual(notes_view.txt_content.get("1.0", "end-1c"), "Apenas texto simples externo")
            self.assertEqual(notes_view.image_manager.get_image_count(), 0)

            # --- F) Botão Copiar do FolderNoteReaderDialog (somente leitura) copia texto + imagens ---
            reader = FolderNoteReaderDialog(
                parent=app,
                note_service=app.note_service,
                user_id=self.user.id,
                note_id=pasted_note_id,
                folder_path="Raiz",
            )
            try:
                app.update()
                reader.update()
                self.assertEqual(reader.image_manager.get_image_count(), 2)
                reader._copy_to_clipboard()
                reader.update()
            finally:
                if reader.winfo_exists():
                    reader.destroy()

            notes_view._prepare_blank_note()
            app.update()
            notes_view.entry_title.insert(0, "Nota Copiada do Leitor")
            tb_n.event_generate("<<Paste>>")
            app.update()
            self.assertEqual(notes_view.image_manager.get_image_count(), 2)
            self.assertIn("Prefixo: Cabeçalho importante", notes_view.txt_content.get("1.0", "end-1c"))
            self.assertIn("Rodapé final", notes_view.txt_content.get("1.0", "end-1c"))
        finally:
            EditorImageManager.clear_rich_clipboard()
            app.destroy()

    # ------------------------------------------------------------------
    # 9. Transferência externa (Microsoft Word via CF_RTF + Navegadores via CF_HTML + PNG/DIB)
    # ------------------------------------------------------------------
    def test_09_external_clipboard_html_rtf_and_single_image_formats(self):
        import base64
        import io
        import re
        from utils.rich_clipboard import (
            CF_DIB,
            CF_UNICODETEXT,
            FORMAT_HTML,
            FORMAT_PNG,
            FORMAT_RTF,
            build_cf_html,
            has_windows_clipboard_format,
            read_windows_clipboard_format,
            segments_to_html_fragment,
            segments_to_rtf,
        )
        from views.components.note_images import EditorImageManager

        # --- A) Testes unitários de CF_HTML e CF_RTF com imagem larga (>600px), JPEG, estilos e alinhamento ---
        wide_png = _create_sample_image(
            os.path.join(self.samples_dir, "print_largo.png"), color=(20, 90, 180), size=(1200, 600)
        )
        with open(wide_png, "rb") as f:
            wide_bytes = f.read()
        with open(self.img2_src, "rb") as f:
            jpg_bytes = f.read()

        sample_segments = [
            {
                "type": "text",
                "text": "Atenção: ",
                "tags": ("rt_bold", "rt_italic"),
                "align": "center",
            },
            {
                "type": "text",
                "text": "coração & código 🚀\n",
                "tags": ("rt_underline", "rt_overstrike", "rt_family::Consolas", "rt_size::20"),
                "align": "center",
            },
            {
                "type": "image",
                "path": "images/2026/12/print_largo.png",
                "name": "print_largo.png",
                "abs_path": wide_png,
                "raw_bytes": wide_bytes,
                "align": "center",
            },
            {
                "type": "text",
                "text": "\nLegenda à direita\n",
                "tags": (),
                "align": "right",
            },
            {
                "type": "image",
                "path": "images/2026/12/foto_verde.jpg",
                "name": "foto_verde.jpg",
                "abs_path": self.img2_src,
                "raw_bytes": jpg_bytes,
                "align": "left",
            },
        ]

        html_frag = segments_to_html_fragment(sample_segments, base_family="Segoe UI", base_size=15)
        cf_html = build_cf_html(html_frag)

        # Valida offsets exatos em BYTES UTF-8 no cabeçalho CF_HTML
        hdr_text = cf_html[:256].decode("ascii", errors="ignore")
        m_sh = re.search(r"StartHTML:(\d{10})", hdr_text)
        m_eh = re.search(r"EndHTML:(\d{10})", hdr_text)
        m_sf = re.search(r"StartFragment:(\d{10})", hdr_text)
        m_ef = re.search(r"EndFragment:(\d{10})", hdr_text)
        self.assertIsNotNone(m_sh)
        self.assertIsNotNone(m_eh)
        self.assertIsNotNone(m_sf)
        self.assertIsNotNone(m_ef)

        sh, eh = int(m_sh.group(1)), int(m_eh.group(1))
        sf, ef = int(m_sf.group(1)), int(m_ef.group(1))
        self.assertEqual(eh, len(cf_html))
        self.assertTrue(cf_html[sh:eh].startswith(b"<!DOCTYPE html>"))
        self.assertTrue(cf_html[sh:eh].rstrip().endswith(b"</html>"))
        self.assertEqual(cf_html[sf:ef], html_frag.encode("utf-8"))

        # Valida formatação, alinhamento, redimensionamento proporcional e ausência de caminhos locais no HTML
        self.assertIn("<strong><em>Atenção: </em></strong>", html_frag)
        self.assertIn("<u><s>coração &amp; código 🚀</s></u>", html_frag)
        self.assertIn("font-family:'Consolas'", html_frag)
        self.assertIn("font-size:20px", html_frag)
        self.assertIn("text-align:center", html_frag)
        self.assertIn("text-align:right", html_frag)
        self.assertIn('width="600" height="300"', html_frag)  # 1200x600 escalado proporcionalmente
        self.assertNotIn("file://", html_frag.lower())
        self.assertNotIn(self.samples_dir.lower(), html_frag.lower())

        # Decodifica as 2 imagens embutidas via Data URI e confirma ordem e integridade
        data_uris = re.findall(r'src="(data:image/(png|jpeg);base64,([^"]+))"', html_frag)
        self.assertEqual(len(data_uris), 2)
        self.assertEqual(data_uris[0][1], "png")
        self.assertEqual(data_uris[1][1], "jpeg")
        with Image.open(io.BytesIO(base64.b64decode(data_uris[0][2]))) as im_p:
            self.assertEqual(im_p.size, (1200, 600))
        with Image.open(io.BytesIO(base64.b64decode(data_uris[1][2]))) as im_j:
            self.assertEqual(im_j.size, (200, 120))

        # Valida CF_RTF para Microsoft Word (estilos, fontes, Unicode, alinhamento e \pngblip / \jpegblip)
        rtf_bytes = segments_to_rtf(sample_segments, base_family="Segoe UI", base_size=15)
        rtf_str = rtf_bytes.decode("ascii")
        self.assertTrue(rtf_str.startswith("{\\rtf1\\ansi"))
        self.assertIn("Segoe UI;", rtf_str)
        self.assertIn("Consolas;", rtf_str)
        self.assertIn("\\b\\i ", rtf_str)
        self.assertIn("\\ul\\strike ", rtf_str)
        self.assertIn("\\qc", rtf_str)
        self.assertIn("\\qr", rtf_str)
        self.assertIn("\\u231?", rtf_str)  # 'ç' em Unicode RTF
        self.assertIn("\\pngblip\\picw1200\\pich600\\picwgoal9000\\pichgoal4500", rtf_str)
        self.assertIn("\\jpegblip\\picw200\\pich120\\picwgoal3000\\pichgoal1800", rtf_str)

        pict_matches = re.findall(
            r"\\pict\\(pngblip|jpegblip)[^ \r\n]*[ \r\n]+([0-9a-f\r\n]+)\}",
            rtf_str,
        )
        self.assertEqual(len(pict_matches), 2)
        self.assertEqual(pict_matches[0][0], "pngblip")
        self.assertEqual(pict_matches[1][0], "jpegblip")
        with Image.open(io.BytesIO(bytes.fromhex(re.sub(r"\s+", "", pict_matches[0][1])))) as r_im1:
            self.assertEqual(r_im1.size, (1200, 600))
        with Image.open(io.BytesIO(bytes.fromhex(re.sub(r"\s+", "", pict_matches[1][1])))) as r_im2:
            self.assertEqual(r_im2.size, (200, 120))

        # --- B) Teste ponta a ponta na UI gravando no Windows Clipboard real ---
        EditorImageManager.clear_rich_clipboard()
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.user)
            app.update()

            diary_view = app.active_view
            diary_view.set_date("2026-12-07")
            app.update()
            tb_d = diary_view.txt_content._textbox

            diary_view.txt_content.insert("1.0", "Relatório Técnico")
            tb_d.tag_add("sel", "1.0", "1.9")  # "Relatório"
            diary_view.rich_text.toggle_bold()
            diary_view.rich_text.toggle_italic()
            tb_d.tag_remove("sel", "1.0", "end")
            tb_d.tag_add("sel", "1.10", "1.end")  # "Técnico"
            diary_view.rich_text.toggle_underline()
            diary_view.rich_text.toggle_overstrike()
            tb_d.tag_remove("sel", "1.0", "end")
            tb_d.mark_set("insert", "1.end")

            diary_view.image_manager.insert_image_from_file(self.img1_src)
            tb_d.insert("insert", "Seção intermediária: ação & revisão")
            diary_view.image_manager.insert_image_from_file(self.img2_src)
            tb_d.insert("insert", "Conclusão final")
            app.update()

            # Simula Ctrl+A (1.0..end incluindo sentinela final) + Ctrl+C (<<Copy>>)
            tb_d.tag_add("sel", "1.0", "end")
            tb_d.event_generate("<<Copy>>")
            app.update()

            if os.name == "nt":
                self.assertTrue(has_windows_clipboard_format(FORMAT_RTF))
                self.assertTrue(has_windows_clipboard_format(FORMAT_HTML))
                self.assertTrue(has_windows_clipboard_format(CF_UNICODETEXT))

                # Confirma texto puro sem newline sentinela extra no final
                plain_clip = app.clipboard_get().replace("\r\n", "\n")
                self.assertIn("Relatório Técnico", plain_clip)
                self.assertIn("Seção intermediária: ação & revisão", plain_clip)
                self.assertTrue(plain_clip.endswith("Conclusão final"))

                # Confirma HTML Format real no Windows Clipboard (navegadores / web)
                win_html_raw = read_windows_clipboard_format(FORMAT_HTML)
                self.assertIsNotNone(win_html_raw)
                win_html = win_html_raw.split(b"\x00", 1)[0].decode("utf-8")
                self.assertIn("<strong><em>Relatório</em></strong>", win_html)
                self.assertIn("<u><s>Técnico</s></u>", win_html)
                self.assertNotIn("file://", win_html.lower())
                self.assertNotIn("images/", win_html.lower())

                win_imgs_html = re.findall(r'src="data:image/(png|jpeg);base64,([^"]+)"', win_html)
                self.assertEqual(len(win_imgs_html), 2)
                # Verifica ordem exata: Relatório -> img1 -> Seção intermediária -> img2 -> Conclusão
                pos_t1 = win_html.index("Relatório")
                pos_i1 = win_html.index("data:image/png;base64,")
                pos_t2 = win_html.index("Seção intermediária")
                pos_i2 = win_html.index("data:image/jpeg;base64,")
                pos_t3 = win_html.index("Conclusão final")
                self.assertTrue(pos_t1 < pos_i1 < pos_t2 < pos_i2 < pos_t3)

                with Image.open(io.BytesIO(base64.b64decode(win_imgs_html[0][1]))) as im1:
                    self.assertEqual(im1.size, (160, 100))
                with Image.open(io.BytesIO(base64.b64decode(win_imgs_html[1][1]))) as im2:
                    self.assertEqual(im2.size, (200, 120))

                # Confirma Rich Text Format real no Windows Clipboard (Microsoft Word / Office)
                win_rtf_raw = read_windows_clipboard_format(FORMAT_RTF)
                self.assertIsNotNone(win_rtf_raw)
                win_rtf = win_rtf_raw.split(b"\x00", 1)[0].decode("ascii")
                self.assertIn("\\b\\i ", win_rtf)
                self.assertIn("\\ul\\strike ", win_rtf)
                win_picts = re.findall(
                    r"\\pict\\(pngblip|jpegblip)[^ \r\n]*[ \r\n]+([0-9a-f\r\n]+)\}",
                    win_rtf,
                )
                self.assertEqual(len(win_picts), 2)
                with Image.open(io.BytesIO(bytes.fromhex(re.sub(r"\s+", "", win_picts[0][1])))) as r1:
                    self.assertEqual(r1.size, (160, 100))
                with Image.open(io.BytesIO(bytes.fromhex(re.sub(r"\s+", "", win_picts[1][1])))) as r2:
                    self.assertEqual(r2.size, (200, 120))

                # --- C) Selecionar SOMENTE 1 imagem (linha 2 inteira incluindo \n vazio) + Ctrl+C ---
                tb_d.tag_remove("sel", "1.0", "end")
                tb_d.tag_add("sel", "2.0", "3.0")
                tb_d.event_generate("<<Copy>>")
                app.update()

                self.assertTrue(has_windows_clipboard_format(CF_DIB))
                self.assertTrue(has_windows_clipboard_format(FORMAT_PNG))
                self.assertTrue(has_windows_clipboard_format(FORMAT_RTF))
                self.assertTrue(has_windows_clipboard_format(FORMAT_HTML))
                self.assertFalse(has_windows_clipboard_format(CF_UNICODETEXT))

                png_raw = read_windows_clipboard_format(FORMAT_PNG)
                self.assertIsNotNone(png_raw)
                with Image.open(io.BytesIO(png_raw)) as png_im:
                    self.assertEqual(png_im.size, (160, 100))

                # --- D) Botão Copiar no FolderNoteReaderDialog também popula RTF + HTML com imagem ---
                self.assertTrue(diary_view.save_current_entry(silent=True))
                app.navigate_to("notes")
                app.update()
                notes_view = app.active_view
                notes_view.entry_title.insert(0, "Nota Leitor Externo")
                notes_view.txt_content.insert("1.0", "Texto do leitor")
                notes_view.txt_content._textbox.mark_set("insert", "1.end")
                notes_view.image_manager.insert_image_from_file(self.img1_src)
                self.assertTrue(notes_view.save_current_note(silent=True))
                nid = notes_view.active_note.id

                reader = FolderNoteReaderDialog(
                    parent=app,
                    note_service=app.note_service,
                    user_id=self.user.id,
                    note_id=nid,
                    folder_path="Raiz",
                )
                try:
                    app.update()
                    reader.update()
                    reader._copy_to_clipboard()
                    reader.update()
                    self.assertTrue(has_windows_clipboard_format(FORMAT_RTF))
                    self.assertTrue(has_windows_clipboard_format(FORMAT_HTML))
                    r_html = read_windows_clipboard_format(FORMAT_HTML).split(b"\x00", 1)[0].decode("utf-8")
                    self.assertIn("Texto do leitor", r_html)
                    self.assertIn("data:image/png;base64,", r_html)
                finally:
                    if reader.winfo_exists():
                        reader.destroy()
        finally:
            EditorImageManager.clear_rich_clipboard()
            app.destroy()

    # ------------------------------------------------------------------
    # 10. Colar no DailyNotes conteúdo HTML externo contendo texto + imagem data-URI
    # ------------------------------------------------------------------
    def test_10_paste_external_cf_html_with_embedded_data_uri_images(self):
        if os.name != "nt":
            self.skipTest("Teste de CF_HTML no Windows Clipboard requer Windows.")

        import base64
        from utils.rich_clipboard import (
            CF_UNICODETEXT,
            FORMAT_HTML,
            build_cf_html,
            write_windows_clipboard_formats,
        )
        from utils.rich_text import TAG_BOLD
        from views.components.note_images import EditorImageManager

        with open(self.img3_src, "rb") as f:
            b64_img = base64.b64encode(f.read()).decode("ascii")

        external_frag = (
            f"<p><strong>Texto copiado da web</strong></p>\r\n"
            f"<p><img src=\"data:image/png;base64,{b64_img}\" alt=\"print_web.png\" /></p>\r\n"
            f"<p>Parágrafo final web</p>"
        )
        cf_html_bytes = build_cf_html(external_frag)
        plain_web = "Texto copiado da web\r\nParágrafo final web"

        EditorImageManager.clear_rich_clipboard()
        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.user)
            app.update()

            diary_view = app.active_view
            diary_view.set_date("2026-12-08")
            app.update()

            # Grava apenas HTML Format + CF_UNICODETEXT simulando cópia vinda de um navegador externo
            ok = write_windows_clipboard_formats(
                [
                    (FORMAT_HTML, cf_html_bytes + b"\x00"),
                    (CF_UNICODETEXT, plain_web.encode("utf-16-le") + b"\x00\x00"),
                ]
            )
            self.assertTrue(ok)

            tb_d = diary_view.txt_content._textbox
            diary_view._on_paste()
            app.update()

            cards = diary_view.image_manager.get_cards()
            self.assertEqual(len(cards), 1)
            self.assertTrue(cards[0].image_loaded)
            self.assertEqual(cards[0].display_name, "print_web.png")
            content = diary_view.txt_content.get("1.0", "end-1c")
            self.assertIn("Texto copiado da web", content)
            self.assertIn("Parágrafo final web", content)
            self.assertIn(TAG_BOLD, tb_d.tag_names("1.0"))
            self.assertTrue(diary_view.save_current_entry(silent=True))

            # Confirma vínculo persistido no SQLite e arquivo físico salvo em images/
            entry = self.diary_service.get_entry_by_date(self.user.id, "2026-12-08")
            linked = self.image_service.get_owner_image_paths("diary", entry.id)
            self.assertEqual(len(linked), 1)
            self.assertTrue(os.path.isfile(self.image_service.resolve_absolute_path(linked[0])))
        finally:
            EditorImageManager.clear_rich_clipboard()
            app.destroy()


if __name__ == "__main__":
    unittest.main()
