import os
import sqlite3
import tempfile
import unittest

from PIL import Image

import config
from database.migrations import init_db
from services.authentication_service import AuthenticationService
from services.backup_service import BackupService
from services.diary_service import DiaryService
from services.note_service import NoteService
from services.settings_service import SettingsService
from utils.theme_manager import (
    DEFAULT_VISUAL_SETTINGS,
    THEME_KEYS_ORDER,
    THEME_PRESETS,
    apply_visual_settings_globally,
    create_profile_avatar_pil,
    get_system_font_families,
    validate_profile_photo_path,
)
from views.main_window import MainWindow
from views.settings_view import SettingsView


class TestSettingsAndPersonalization(unittest.TestCase):
    """
    Valida todos os critérios de conclusão da tela de Configurações e Personalização:
    1. Todos os 11 temas
    2. Personalização individual das 7 cores
    3. Personalização de fontes (Windows, tamanhos, normal/negrito, menus e anotações)
    4. Inclusão, substituição, remoção e fallback de foto de perfil (JPG/JPEG/PNG)
    5. Persistência na tabela CONFIGURACOES (sem duplicação) ao fechar e reabrir o app
    6. Backup e restauração preservando dados e recarregando configurações
    7. Restaurar padrão sem apagar anotações ou dados do usuário
    8. Renomeação do menu para 'Configurações' e compatibilidade com todas as telas.
    """

    def setUp(self):
        self.temp_dir = tempfile.TemporaryDirectory()
        self.db_path = os.path.join(self.temp_dir.name, "settings_test.db")
        init_db(self.db_path)

        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.settings_service = SettingsService(db_path=self.db_path)
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.backup_service = BackupService(
            db_path=self.db_path,
            images_dir=os.path.join(self.temp_dir.name, "images"),
        )

        self.admin, _ = self.auth_service.create_initial_admin(
            "admin_cfg", "Admin Personalização", "senha123"
        )

        # Restaura estado visual global limpo antes de cada teste
        apply_visual_settings_globally(DEFAULT_VISUAL_SETTINGS, apply_ctk_mode=False)

    def tearDown(self):
        # Restaura paleta global padrão para não interferir em outros testes da suíte
        apply_visual_settings_globally(DEFAULT_VISUAL_SETTINGS, apply_ctk_mode=False)
        self.temp_dir.cleanup()

    def test_01_table_configuracoes_schema_and_no_duplicates(self):
        """Valida existência da tabela CONFIGURACOES com todas as colunas exigidas e unicidade por usuário."""
        conn = sqlite3.connect(self.db_path)
        try:
            cols = {
                row[1].upper()
                for row in conn.execute("PRAGMA table_info(CONFIGURACOES)").fetchall()
            }
        finally:
            conn.close()

        required_cols = {
            "ID",
            "USER_ID",
            "TEMA",
            "COR_FUNDO",
            "COR_PAINEL",
            "COR_MENU",
            "COR_BOTAO",
            "COR_TEXTO",
            "COR_DESTAQUE",
            "COR_BORDA",
            "FONTE_GERAL",
            "TAMANHO_FONTE",
            "ESTILO_FONTE_GERAL",
            "FONTE_ANOTACAO",
            "TAMANHO_FONTE_ANOTACAO",
            "ESTILO_FONTE_ANOTACAO",
            "TAMANHO_FONTE_MENU",
            "FOTO_PERFIL",
            "DATA_ALTERACAO",
        }
        self.assertTrue(required_cols.issubset(cols), f"Colunas faltando: {required_cols - cols}")

        # Salvar repetidas vezes para o mesmo usuário nunca cria registros duplicados
        for theme_key in THEME_KEYS_ORDER:
            preset = THEME_PRESETS[theme_key]
            ok, msg, saved = self.settings_service.save_settings(
                self.admin.id,
                {
                    "tema": theme_key,
                    "cor_fundo": preset["cor_fundo"],
                    "cor_painel": preset["cor_painel"],
                    "cor_menu": preset["cor_menu"],
                    "cor_botao": preset["cor_botao"],
                    "cor_texto": preset["cor_texto"],
                    "cor_destaque": preset["cor_destaque"],
                    "cor_borda": preset["cor_borda"],
                },
            )
            self.assertTrue(ok, msg)
            self.assertEqual(saved.tema, theme_key)
            self.assertEqual(self.settings_service.count_records_for_user(self.admin.id), 1)

    def test_02_all_11_themes_and_individual_colors_and_fonts_in_ui(self):
        """Testa todos os 11 temas, cores personalizadas, fontes, Aplicar, Cancelar e Salvar na MainWindow."""
        self.assertEqual(len(THEME_PRESETS), 11)
        expected_themes = {
            "claro", "escuro", "azul", "roxo", "lilas",
            "rosa", "vermelho", "amarelo", "laranja", "verde", "personalizado",
        }
        self.assertEqual(set(THEME_PRESETS.keys()), expected_themes)

        # Cria anotações reais antes das mudanças para garantir que nunca sejam afetadas
        self.diary_service.save_entry(self.admin.id, "2026-12-11", "Anotação do diário preservada.")
        saved_note = self.note_service.save_note(
            self.admin.id, title="Nota Preservada", content="Conteúdo da nota intacto."
        )

        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            # 1. Menu principal renomeado para '⚙️ Configurações'
            self.assertIn("settings", app.nav_buttons)
            self.assertNotIn("backup", app.nav_buttons)
            self.assertIn("Configurações", app.nav_buttons["settings"].cget("text"))

            # Abre Configurações
            app.navigate_to("settings")
            app.update()
            sv = app.active_view
            self.assertIsInstance(sv, SettingsView)

            # Verifica as 6 categorias presentes
            self.assertEqual(
                set(sv._section_frames.keys()),
                {"appearance", "colors", "fonts", "profile", "backup", "other"},
            )
            for sec_key in ("appearance", "colors", "fonts", "profile", "backup", "other"):
                sv.select_section(sec_key)
                app.update()
                self.assertEqual(sv.active_section, sec_key)

            # 2. Testa seleção de TODOS os 11 temas na UI
            sv.select_section("appearance")
            for theme_key in THEME_KEYS_ORDER:
                sv.select_theme(theme_key)
                self.assertEqual(sv.draft_settings["tema"], theme_key)
                if theme_key != "personalizado":
                    self.assertEqual(
                        sv.draft_settings["cor_destaque"],
                        THEME_PRESETS[theme_key]["cor_destaque"],
                    )

            # 3. Testa alteração individual das 7 cores (ativa 'personalizado')
            sv.select_section("colors")
            custom_colors = {
                "cor_fundo": "#101828",
                "cor_painel": "#1D2939",
                "cor_menu": "#0C111D",
                "cor_botao": "#344054",
                "cor_texto": "#F2F4F7",
                "cor_destaque": "#E11D48",
                "cor_borda": "#475467",
            }
            for ck, hex_v in custom_colors.items():
                sv.set_custom_color(ck, hex_v)
            self.assertEqual(sv.draft_settings["tema"], "personalizado")

            # 4. Testa personalização de fontes (Windows + tamanhos + negrito)
            sys_fonts = get_system_font_families(app)
            self.assertTrue(len(sys_fonts) >= 5)
            chosen_ui_font = "Calibri" if "Calibri" in sys_fonts else sys_fonts[0]
            chosen_note_font = "Verdana" if "Verdana" in sys_fonts else sys_fonts[-1]

            sv.select_section("fonts")
            sv._on_font_field_changed("fonte_geral", chosen_ui_font)
            sv._on_font_field_changed("tamanho_fonte", 14)
            sv._on_font_field_changed("estilo_fonte_geral", "bold")
            sv._on_font_field_changed("fonte_anotacao", chosen_note_font)
            sv._on_font_field_changed("tamanho_fonte_anotacao", 17)
            sv._on_font_field_changed("estilo_fonte_anotacao", "bold")
            sv._on_font_field_changed("tamanho_fonte_menu", 15)

            # Clica em "Aplicar" -> aplica imediatamente na janela sem gravar ainda
            sv._handle_apply()
            app.update()
            self.assertEqual(config.COLORS["bg_dark"], ("#101828", "#101828"))
            self.assertEqual(config.COLORS["primary"], ("#E11D48", "#E11D48"))
            self.assertEqual(app.visual_settings["fonte_anotacao"], chosen_note_font)
            self.assertEqual(app.visual_settings["tamanho_fonte_anotacao"], 17)

            # Clica em "Cancelar" -> reverte pré-visualização/aplicação não salva
            sv = app.active_view
            self.assertIsInstance(sv, SettingsView)
            sv._handle_cancel()
            app.update()
            self.assertNotEqual(app.visual_settings["cor_destaque"], "#E11D48")

            # Reaplica e SALVA permanentemente na tabela CONFIGURACOES
            sv = app.active_view
            for ck, hex_v in custom_colors.items():
                sv.set_custom_color(ck, hex_v)
            sv._on_font_field_changed("fonte_geral", chosen_ui_font)
            sv._on_font_field_changed("tamanho_fonte", 14)
            sv._on_font_field_changed("estilo_fonte_geral", "bold")
            sv._on_font_field_changed("fonte_anotacao", chosen_note_font)
            sv._on_font_field_changed("tamanho_fonte_anotacao", 17)
            sv._on_font_field_changed("estilo_fonte_anotacao", "bold")
            sv._on_font_field_changed("tamanho_fonte_menu", 15)
            self.assertTrue(sv._handle_save(silent=True))
            app.update()

            # Navega para o Diário e verifica que a fonte da área de anotações e cores foram aplicadas
            app.navigate_to("diary", date_iso="2026-12-11")
            app.update()
            diary_v = app.active_view
            self.assertEqual(diary_v.rich_text.default_family, chosen_note_font)
            self.assertEqual(diary_v.rich_text.default_size, 17)
            self.assertEqual(diary_v.rich_text.default_weight, "bold")
            self.assertEqual(diary_v.txt_content._textbox.cget("selectbackground"), "#E11D48")
            self.assertIn("Anotação do diário preservada.", diary_v.txt_content.get("1.0", "end-1c"))
        finally:
            app.destroy()

        # 5. Fecha e REABRE o aplicativo -> valida carregamento automático das configurações salvas
        app2 = MainWindow(db_path=self.db_path)
        try:
            app2.withdraw()
            app2.update()
            # Mesmo antes do login, carregou a última configuração salva!
            self.assertEqual(app2.visual_settings["tema"], "personalizado")
            self.assertEqual(app2.visual_settings["cor_fundo"], "#101828")
            self.assertEqual(app2.visual_settings["cor_destaque"], "#E11D48")

            app2._on_login_success(self.admin)
            app2.update()
            self.assertEqual(app2.visual_settings["fonte_geral"], chosen_ui_font)
            self.assertEqual(app2.visual_settings["fonte_anotacao"], chosen_note_font)
            self.assertEqual(app2.visual_settings["tamanho_fonte_anotacao"], 17)
            self.assertEqual(app2.visual_settings["tamanho_fonte_menu"], 15)

            # 6. Testa "Restaurar padrão" -> volta somente visual ao padrão sem apagar dados!
            app2.navigate_to("settings")
            app2.update()
            sv2 = app2.active_view
            self.assertTrue(sv2._handle_restore_defaults(skip_confirm=True))
            app2.update()

            self.assertEqual(app2.visual_settings["tema"], "claro")
            self.assertEqual(app2.visual_settings["cor_fundo"], THEME_PRESETS["claro"]["cor_fundo"])
            self.assertEqual(app2.visual_settings["fonte_geral"], "Segoe UI")
            self.assertEqual(app2.visual_settings["tamanho_fonte_anotacao"], 15)

            # Confirma integridade total das anotações após restaurar padrão
            entry = self.diary_service.get_entry_by_date(self.admin.id, "2026-12-11")
            self.assertIsNotNone(entry)
            self.assertEqual(entry.content, "Anotação do diário preservada.")
            reloaded_note = self.note_service.get_note(self.admin.id, saved_note.id)
            self.assertIsNotNone(reloaded_note)
            self.assertEqual(reloaded_note.content, "Conteúdo da nota intacto.")
        finally:
            app2.destroy()

    def test_03_profile_photo_add_replace_remove_and_missing_file_fallback(self):
        """Valida inclusão, substituição, remoção, formatos aceitos e fallback seguro de foto de perfil."""
        photo_png = os.path.join(self.temp_dir.name, "avatar_1.png")
        photo_jpg = os.path.join(self.temp_dir.name, "avatar_2.jpg")
        bad_txt = os.path.join(self.temp_dir.name, "not_an_image.txt")
        corrupt_png = os.path.join(self.temp_dir.name, "corrupt.png")

        Image.new("RGB", (120, 120), color=(37, 99, 235)).save(photo_png, format="PNG")
        Image.new("RGB", (160, 120), color=(22, 163, 74)).save(photo_jpg, format="JPEG")
        with open(bad_txt, "w", encoding="utf-8") as f:
            f.write("nao sou imagem")
        with open(corrupt_png, "wb") as f:
            f.write(b"not valid png bytes")

        # Validação de formatos e integridade
        self.assertTrue(validate_profile_photo_path(photo_png)[0])
        self.assertTrue(validate_profile_photo_path(photo_jpg)[0])
        self.assertFalse(validate_profile_photo_path(bad_txt)[0])
        self.assertFalse(validate_profile_photo_path(corrupt_png)[0])

        app = MainWindow(db_path=self.db_path)
        try:
            app.withdraw()
            app.update()
            app._on_login_success(self.admin)
            app.update()

            # 1. Adicionar foto PNG
            app.navigate_to("settings", section="profile")
            app.update()
            sv = app.active_view
            ok_set, _ = sv.set_profile_photo_path(photo_png)
            self.assertTrue(ok_set)
            self.assertTrue(sv._handle_save(silent=True))
            app.update()

            # Caminho original salvo sem duplicação de arquivo
            saved_cfg = self.settings_service.get_settings(self.admin.id)
            self.assertEqual(os.path.normpath(saved_cfg.foto_perfil), os.path.normpath(photo_png))
            self.assertIsNotNone(app._user_avatar_expanded_img)
            self.assertIsNotNone(app._user_avatar_collapsed_img)

            # Testa sidebar recolhida e expandida com foto
            app._toggle_sidebar()
            app.update()
            app._toggle_sidebar()
            app.update()

            # 2. Substituir por foto JPG
            sv = app.active_view
            ok_rep, _ = sv.set_profile_photo_path(photo_jpg)
            self.assertTrue(ok_rep)
            self.assertTrue(sv._handle_save(silent=True))
            app.update()
            saved_cfg2 = self.settings_service.get_settings(self.admin.id)
            self.assertEqual(os.path.normpath(saved_cfg2.foto_perfil), os.path.normpath(photo_jpg))

            # 3. Remover foto -> retorna ao avatar padrão
            sv = app.active_view
            sv._handle_remove_profile_photo()
            self.assertTrue(sv._handle_save(silent=True))
            app.update()
            saved_cfg3 = self.settings_service.get_settings(self.admin.id)
            self.assertEqual(saved_cfg3.foto_perfil, "")
        finally:
            app.destroy()

        # 4. Fallback seguro se arquivo salvo for apagado do disco
        img_missing, from_photo = create_profile_avatar_pil(
            os.path.join(self.temp_dir.name, "apagada.png"),
            full_name=self.admin.full_name,
            size=48,
        )
        self.assertEqual(img_missing.size, (48, 48))
        self.assertFalse(from_photo)

    def test_04_backup_and_restore_preserves_settings_and_notes(self):
        """Valida que backup e restauração preservam tanto as anotações quanto a tabela CONFIGURACOES."""
        self.diary_service.save_entry(self.admin.id, "2026-12-10", "Diário antes do backup.")
        ok_s, _, _ = self.settings_service.save_settings(
            self.admin.id,
            {
                "tema": "verde",
                "cor_fundo": THEME_PRESETS["verde"]["cor_fundo"],
                "cor_painel": THEME_PRESETS["verde"]["cor_painel"],
                "cor_menu": THEME_PRESETS["verde"]["cor_menu"],
                "cor_botao": THEME_PRESETS["verde"]["cor_botao"],
                "cor_texto": THEME_PRESETS["verde"]["cor_texto"],
                "cor_destaque": THEME_PRESETS["verde"]["cor_destaque"],
                "cor_borda": THEME_PRESETS["verde"]["cor_borda"],
                "fonte_geral": "Arial",
                "tamanho_fonte": 14,
            },
        )
        self.assertTrue(ok_s)

        backup_file = os.path.join(self.temp_dir.name, "backup_com_config.db")
        ok_bkp, msg_bkp = self.backup_service.create_database_backup(backup_file)
        self.assertTrue(ok_bkp, msg_bkp)

        # Altera configurações e anotações após o backup
        self.settings_service.save_settings(self.admin.id, {"tema": "vermelho", "fonte_geral": "Georgia"})
        self.diary_service.save_entry(self.admin.id, "2026-12-10", "Diário alterado depois.")

        # Restaura o backup
        ok_rest, msg_rest = self.backup_service.restore_database_backup(backup_file)
        self.assertTrue(ok_rest, msg_rest)

        restored_cfg = self.settings_service.get_settings(self.admin.id)
        self.assertEqual(restored_cfg.tema, "verde")
        self.assertEqual(restored_cfg.fonte_geral, "Arial")
        self.assertEqual(restored_cfg.tamanho_fonte, 14)
        restored_entry = self.diary_service.get_entry_by_date(self.admin.id, "2026-12-10")
        self.assertEqual(restored_entry.content, "Diário antes do backup.")

    def test_05_sidebar_collapsed_persistence_per_user_and_restart(self):
        """
        Valida a persistência individual por usuário do estado recolhido/expandido do menu lateral:
        - Recolher e expandir salvam automaticamente na tabela CONFIGURACOES (sem duplicação)
        - Salvar temas ou restaurar padrão visual preserva a preferência do menu lateral
        - Reiniciar o aplicativo restaura o estado diretamente na inicialização (sem abrir expandido)
        - Usuários diferentes mantêm preferências independentes.
        """
        user_b, msg_b = self.auth_service.create_user(
            creator=self.admin,
            username="usuario_b",
            full_name="Usuário B",
            password="UserB@1234",
            role="user",
        )
        self.assertIsNotNone(user_b, msg_b)

        # 1. Sessão inicial do admin: começa expandido -> recolhe -> salva automaticamente
        app1 = MainWindow(db_path=self.db_path)
        try:
            app1.withdraw()
            app1._on_login_success(self.admin)
            app1.update()

            self.assertFalse(app1.sidebar_collapsed)
            self.assertEqual(int(app1.sidebar.cget("width")), 240)

            app1._toggle_sidebar()
            app1.update()
            self.assertTrue(app1.sidebar_collapsed)
            self.assertEqual(int(app1.sidebar.cget("width")), 76)
            self.assertEqual(self.settings_service.count_records_for_user(self.admin.id), 1)
            self.assertTrue(self.settings_service.get_settings(self.admin.id).menu_recolhido)

            # Alterar tema ou restaurar padrão visual não deve perder o recolhimento do menu
            ok_theme, _, _ = self.settings_service.save_settings(
                self.admin.id, {"tema": "azul"}
            )
            self.assertTrue(ok_theme)
            self.assertTrue(self.settings_service.get_settings(self.admin.id).menu_recolhido)

            ok_reset, _, _ = self.settings_service.reset_to_defaults(self.admin.id)
            self.assertTrue(ok_reset)
            self.assertTrue(self.settings_service.get_settings(self.admin.id).menu_recolhido)
        finally:
            app1.destroy()

        # 2. Reinicia o aplicativo: deve abrir já recolhido para o admin desde a inicialização
        app2 = MainWindow(db_path=self.db_path)
        try:
            app2.withdraw()
            self.assertTrue(app2.sidebar_collapsed)
            app2._on_login_success(self.admin)
            app2.update()

            self.assertTrue(app2.sidebar_collapsed)
            self.assertEqual(int(app2.sidebar.cget("width")), 76)
            self.assertEqual(app2.btn_toggle_sidebar.cget("text"), "▶")
            self.assertEqual(app2.brand_text_frame.winfo_manager(), "")

            # 3. Troca para Usuário B: deve manter preferência individual (expandido)
            app2._on_login_success(user_b)
            app2.update()
            self.assertFalse(app2.sidebar_collapsed)
            self.assertEqual(int(app2.sidebar.cget("width")), 240)
            self.assertEqual(app2.btn_toggle_sidebar.cget("text"), "◀")

            # 4. Volta para Admin: continua recolhido; expande e verifica persistência do estado expandido
            app2._on_login_success(self.admin)
            app2.update()
            self.assertTrue(app2.sidebar_collapsed)
            self.assertEqual(int(app2.sidebar.cget("width")), 76)

            app2._toggle_sidebar()
            app2.update()
            self.assertFalse(app2.sidebar_collapsed)
            self.assertEqual(int(app2.sidebar.cget("width")), 240)
            self.assertFalse(self.settings_service.get_settings(self.admin.id).menu_recolhido)
        finally:
            app2.destroy()

        # 5. Terceira inicialização: confirma que o estado expandido também foi persistido
        app3 = MainWindow(db_path=self.db_path)
        try:
            app3.withdraw()
            app3._on_login_success(self.admin)
            app3.update()
            self.assertFalse(app3.sidebar_collapsed)
            self.assertEqual(int(app3.sidebar.cget("width")), 240)
        finally:
            app3.destroy()


if __name__ == "__main__":
    unittest.main()
