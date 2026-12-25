import os
import tkinter as tk
from typing import Callable, Optional
import customtkinter as ctk
from PIL import Image

import config
from models.user import User
from database.connection import get_connection
from services.authentication_service import AuthenticationService
from services.diary_service import DiaryService
from services.note_service import NoteService
from services.search_service import SearchService
from services.import_service import ImportService
from services.backup_service import BackupService
from services.spellcheck_service import WindowsSpellCheckService
from services.update_service import UpdateService
from services.schedule_service import ScheduleService
from services.task_service import TaskService
from services.settings_service import SettingsService
from utils.notification_utils import consume_pending_toast_action

from views.login_view import LoginView
from views.diary_view import DiaryView
from views.notes_view import NotesView
from views.schedules_view import SchedulesView
from views.search_view import SearchView
from views.history_view import HistoryView
from views.import_view import ImportView
from views.backup_view import BackupView
from views.settings_view import SettingsView
from views.users_view import UsersView
from views.components.dialogs import show_message, ask_confirmation
from views.components.update_dialog import UpdateAvailableDialog
from views.components.changelog_dialog import WhatsNewDialog
from views.components.shortcuts_dialog import ShortcutsDialog
from views.components.responsive_toolbar import WidgetTooltip
from utils.input_masks import attach_cpf_mask
from utils.syntax_highlighter import configure_syntax_tags
from utils.theme_manager import (
    DEFAULT_VISUAL_SETTINGS,
    apply_global_fonts_to_tree,
    apply_visual_settings_globally,
    get_menu_font,
    get_theme_preset,
    get_ui_font,
    load_profile_avatar_ctk_image,
    resolve_appearance_mode,
    sanitize_visual_settings,
)
from utils.validators import normalize_cpf, validate_cpf
from utils.window_utils import center_window_on_primary_screen, get_display_monitors, center_modal_on_parent


class RegisterCpfDialog(ctk.CTkToplevel):
    """
    Modal para que usuários já cadastrados informem e validem seu próprio CPF
    no próximo acesso (ou a qualquer momento pelo perfil), habilitando a
    recuperação de senha via CPF na tela de login.
    """

    def __init__(
        self,
        parent,
        user: User,
        auth_service: AuthenticationService,
        wait: bool = True,
        on_saved: Optional[Callable[[User], None]] = None,
    ):
        super().__init__(parent)
        self.title("Cadastrar CPF para Recuperação de Senha")
        self.geometry("450x375")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.user = user
        self.auth_service = auth_service
        self.on_saved = on_saved
        self.updated_user: Optional[User] = None
        center_modal_on_parent(self, parent, 450, 375)

        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=15, pady=15)

        self.lbl_title = ctk.CTkLabel(
            self.container,
            text="🪪 Cadastre seu CPF",
            font=ctk.CTkFont(size=17, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(14, 4))

        desc_text = (
            f"Olá, {user.full_name}! Como Administrador (@{user.username}), o cadastro de um CPF válido é obrigatório.\n"
            "Informe e confirme seu CPF para habilitar a recuperação de senha na tela de login."
            if user.is_admin
            else (
                f"Olá, {user.full_name}! O CPF é opcional para sua conta (@{user.username}).\n"
                "Caso deseje, informe e confirme seu CPF para habilitar a recuperação de senha na tela de login."
            )
        )
        self.lbl_desc = ctk.CTkLabel(
            self.container,
            text=desc_text,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=390,
            justify="center",
        )
        self.lbl_desc.pack(fill="x", padx=20, pady=(0, 14))

        ctk.CTkLabel(
            self.container,
            text="CPF:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=24, pady=(0, 3))

        self.entry_cpf = ctk.CTkEntry(
            self.container,
            height=38,
            placeholder_text="000.000.000-00",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_cpf.pack(fill="x", padx=24, pady=(0, 10))
        self._cpf_mask = attach_cpf_mask(self.entry_cpf, allow_empty=False)
        self.entry_cpf.bind("<Return>", lambda _e: self.entry_cpf_confirm.focus_set())

        ctk.CTkLabel(
            self.container,
            text="Confirme seu CPF:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=24, pady=(0, 3))

        self.entry_cpf_confirm = ctk.CTkEntry(
            self.container,
            height=38,
            placeholder_text="Repita o CPF (000.000.000-00)",
            font=ctk.CTkFont(size=14),
            corner_radius=8,
        )
        self.entry_cpf_confirm.pack(fill="x", padx=24, pady=(0, 6))
        self._cpf_confirm_mask = attach_cpf_mask(self.entry_cpf_confirm, allow_empty=False)
        self.entry_cpf_confirm.bind("<Return>", lambda _e: self._on_save())

        self.lbl_error = ctk.CTkLabel(
            self.container,
            text="",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["danger"],
            wraplength=390,
            justify="center",
        )
        self.lbl_error.pack(fill="x", padx=20, pady=(2, 8))

        btn_row = ctk.CTkFrame(self.container, fg_color="transparent")
        btn_row.pack(side="bottom", fill="x", padx=24, pady=(0, 16))

        self.btn_save = ctk.CTkButton(
            btn_row,
            text="💾 Validar e Salvar CPF",
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["success"],
            hover_color=config.COLORS["success_hover"],
            text_color="#FFFFFF",
            command=self._on_save,
        )
        self.btn_save.pack(side="left", fill="x", expand=True, padx=(0, 8))

        self.btn_later = ctk.CTkButton(
            btn_row,
            text="Agora não",
            width=105,
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_later.pack(side="right")

        self.after(80, lambda: self.entry_cpf.focus_set() if self.winfo_exists() else None)
        self.lift()
        self.focus_force()
        if wait:
            self.wait_window(self)

    def _on_save(self):
        cpf = self.entry_cpf.get().strip()
        cpf_conf = self.entry_cpf_confirm.get().strip()

        ok_cpf, digits, msg_cpf = validate_cpf(cpf)
        if not ok_cpf:
            self._cpf_mask.set_error_state(True)
            self.lbl_error.configure(text=msg_cpf, text_color=config.COLORS["danger"])
            self.entry_cpf.focus_set()
            return

        if normalize_cpf(cpf_conf) != digits:
            self._cpf_confirm_mask.set_error_state(True)
            self.lbl_error.configure(
                text="Os CPFs informados não coincidem. Verifique os dígitos.",
                text_color=config.COLORS["danger"],
            )
            self.entry_cpf_confirm.focus_set()
            return

        updated, msg = self.auth_service.set_user_cpf(
            user_id=self.user.id,
            cpf=digits,
            requester=self.user,
        )
        if not updated:
            self.lbl_error.configure(text=msg, text_color=config.COLORS["danger"])
            return

        self.updated_user = updated
        cb = self.on_saved
        self.destroy()
        if cb is not None:
            try:
                cb(updated)
            except Exception:
                pass


class SelfPasswordChangeDialog(ctk.CTkToplevel):
    """Modal para o usuário conectado alterar sua própria senha."""
    def __init__(self, parent, user_id: int, auth_service: AuthenticationService):
        super().__init__(parent)
        self.title("Alterar Minha Senha")
        self.geometry("380x280")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.user_id = user_id
        self.auth_service = auth_service
        center_modal_on_parent(self, parent, 380, 280)

        self.container = ctk.CTkFrame(self, corner_radius=12, fg_color=config.COLORS["card_dark"])
        self.container.pack(fill="both", expand=True, padx=15, pady=15)

        self.lbl_title = ctk.CTkLabel(
            self.container,
            text="🔑 Alteração de Senha",
            font=ctk.CTkFont(size=15, weight="bold"),
        )
        self.lbl_title.pack(pady=(10, 12))

        self.entry_curr = ctk.CTkEntry(
            self.container, height=36, placeholder_text="Senha Atual", show="•", corner_radius=6
        )
        self.entry_curr.pack(fill="x", padx=20, pady=(0, 8))

        self.entry_new = ctk.CTkEntry(
            self.container, height=36, placeholder_text="Nova Senha (mínimo 4 caracteres)", show="•", corner_radius=6
        )
        self.entry_new.pack(fill="x", padx=20, pady=(0, 8))

        self.entry_confirm = ctk.CTkEntry(
            self.container, height=36, placeholder_text="Confirme a Nova Senha", show="•", corner_radius=6
        )
        self.entry_confirm.pack(fill="x", padx=20, pady=(0, 15))

        self.btn_save = ctk.CTkButton(
            self.container,
            text="Salvar Nova Senha",
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            command=self._on_save,
        )
        self.btn_save.pack(fill="x", padx=20, pady=(0, 10))

    def _on_save(self):
        curr = self.entry_curr.get()
        new_p = self.entry_new.get()
        conf = self.entry_confirm.get()

        if not curr:
            show_message(self, "Aviso", "Informe sua senha atual.", kind="warning")
            return

        if new_p != conf:
            show_message(self, "Aviso", "A nova senha e a confirmação não coincidem.", kind="warning")
            return

        ok, msg = self.auth_service.update_password(self.user_id, curr, new_p)
        if ok:
            show_message(self, "Sucesso", msg, kind="success")
            self.destroy()
        else:
            show_message(self, "Erro", msg, kind="danger")


class SwitchUserDialog(ctk.CTkToplevel):
    """Modal compacto para troca rápida de usuário sem sair para a tela de login."""
    def __init__(self, parent, current_user: User, auth_service: AuthenticationService):
        super().__init__(parent)
        self.title("Trocar Usuário")
        self.geometry("420x310")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.current_user = current_user
        self.auth_service = auth_service
        self.selected_user: Optional[User] = None
        center_modal_on_parent(self, parent, 420, 310)

        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=15, pady=15)

        self.lbl_title = ctk.CTkLabel(
            self.container,
            text="🔄 Troca Rápida de Usuário",
            font=ctk.CTkFont(size=16, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(14, 4))

        self.lbl_curr = ctk.CTkLabel(
            self.container,
            text=f"Conectado agora: {current_user.full_name} (@{current_user.username})",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_curr.pack(pady=(0, 12))

        # Lista de usuários ativos
        self._user_options = self.auth_service.list_active_login_options()
        self._label_to_username = {
            f"{full_name} (@{uname})": uname for uname, full_name in self._user_options
        }
        labels = list(self._label_to_username.keys())
        if not labels:
            labels = [f"{current_user.full_name} (@{current_user.username})"]
            self._label_to_username[labels[0]] = current_user.username

        lbl_u = ctk.CTkLabel(
            self.container,
            text="Selecione ou digite o usuário:",
            font=ctk.CTkFont(size=12, weight="bold"),
            anchor="w",
        )
        lbl_u.pack(fill="x", padx=20, pady=(0, 4))

        self.combo_user = ctk.CTkComboBox(
            self.container,
            values=labels,
            height=36,
            corner_radius=6,
        )
        # Pré-seleciona outro usuário diferente do atual se disponível
        other_label = next(
            (lbl for lbl, uname in self._label_to_username.items() if uname != current_user.username),
            labels[0],
        )
        self.combo_user.set(other_label)
        self.combo_user.pack(fill="x", padx=20, pady=(0, 10))

        lbl_p = ctk.CTkLabel(
            self.container,
            text="Senha do usuário:",
            font=ctk.CTkFont(size=12, weight="bold"),
            anchor="w",
        )
        lbl_p.pack(fill="x", padx=20, pady=(0, 4))

        pass_row = ctk.CTkFrame(self.container, fg_color="transparent")
        pass_row.pack(fill="x", padx=20, pady=(0, 6))

        self.entry_pass = ctk.CTkEntry(
            pass_row,
            height=36,
            placeholder_text="Digite a senha...",
            show="•",
            corner_radius=6,
        )
        self.entry_pass.pack(side="left", fill="x", expand=True, padx=(0, 6))
        self.entry_pass.bind("<Return>", lambda e: self._on_switch())

        self._show_pw = False
        self.btn_eye = ctk.CTkButton(
            pass_row,
            text="Ver",
            width=46,
            height=36,
            corner_radius=6,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self._toggle_pw,
        )
        self.btn_eye.pack(side="right")

        self.lbl_error = ctk.CTkLabel(
            self.container,
            text="",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["danger"],
        )
        self.lbl_error.pack(fill="x", padx=20, pady=(0, 8))

        btn_row = ctk.CTkFrame(self.container, fg_color="transparent")
        btn_row.pack(side="bottom", fill="x", padx=20, pady=(0, 14))

        self.btn_confirm = ctk.CTkButton(
            btn_row,
            text="🔄 Trocar Agora",
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_switch,
        )
        self.btn_confirm.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_cancel = ctk.CTkButton(
            btn_row,
            text="Cancelar",
            width=100,
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_cancel.pack(side="right")

        self.after(80, lambda: self.entry_pass.focus_set() if self.winfo_exists() else None)
        self.wait_window(self)

    def _toggle_pw(self):
        self._show_pw = not self._show_pw
        self.entry_pass.configure(show="" if self._show_pw else "•")
        self.btn_eye.configure(text="Ocultar" if self._show_pw else "Ver")

    def _on_switch(self):
        raw_val = self.combo_user.get().strip()
        username = self._label_to_username.get(raw_val, raw_val)
        password = self.entry_pass.get()

        if not username:
            self.lbl_error.configure(text="Selecione ou informe o usuário.")
            return
        if not password:
            self.lbl_error.configure(text="Informe a senha do usuário.")
            return

        user, msg = self.auth_service.authenticate(username, password)
        if user is None:
            self.lbl_error.configure(text=msg or "Usuário ou senha inválidos.")
            self.entry_pass.delete(0, "end")
            self.entry_pass.focus_set()
            return

        self.selected_user = user
        self.destroy()


class MainWindow(ctk.CTk):
    """
    Janela principal da aplicação desktop Anotações Inteligente.
    Gerencia a navegação entre telas, autenticação, tema e proteção contra perda de dados.
    """

    def __init__(self, db_path: Optional[str] = None):
        super().__init__()

        self.db_path = db_path or config.DB_PATH
        self.auth_service = AuthenticationService(db_path=self.db_path)
        self.settings_service = SettingsService(db_path=self.db_path)

        ctk.set_default_color_theme(config.DEFAULT_COLOR_THEME)

        # Carrega automaticamente as preferências visuais salvas na inicialização do aplicativo
        last_saved_cfg = self.settings_service.get_last_saved_settings()
        if last_saved_cfg is not None:
            self.visual_settings = apply_visual_settings_globally(
                last_saved_cfg.to_dict(), apply_ctk_mode=True
            )
        else:
            initial_theme = self.auth_service.get_last_theme_preference() or config.APPEARANCE_MODE
            fallback_key = "claro" if str(initial_theme).lower() == "light" else "escuro"
            preset = get_theme_preset(fallback_key)
            base_cfg = dict(DEFAULT_VISUAL_SETTINGS)
            base_cfg["tema"] = fallback_key
            base_cfg.update({k: v for k, v in preset.items() if k.startswith("cor_")})
            self.visual_settings = apply_visual_settings_globally(base_cfg, apply_ctk_mode=True)

        self.configure(fg_color=config.COLORS["bg_dark"])

        self.is_dev_mode = config.is_dev_mode()
        window_title = (
            f"{config.APP_NAME} — {config.DEV_ENV_LABEL}"
            if self.is_dev_mode
            else config.APP_NAME
        )
        self.title(window_title)
        self.minsize(1050, 680)
        self._apply_centered_geometry()
        # Reaplica após 60ms e 200ms para garantir centralização exata na tela principal após cálculo de DPI
        self.after(60, self._apply_centered_geometry)
        self.after(200, self._apply_centered_geometry)

        self._icon_photo = None
        self._brand_ctk_image = None
        self._apply_window_icon()
        # Reaplica após 250ms pois o CustomTkinter redefine o ícone padrão da janela aos 200ms no Windows
        self.after(250, self._apply_window_icon)

        # Inicializa Serviços
        self.diary_service = DiaryService(db_path=self.db_path)
        self.note_service = NoteService(db_path=self.db_path)
        self.search_service = SearchService(db_path=self.db_path)
        self.import_service = ImportService(
            diary_service=self.diary_service,
            note_service=self.note_service,
            db_path=self.db_path,
        )
        self.backup_service = BackupService(db_path=self.db_path)
        self.spell_service = WindowsSpellCheckService(db_path=self.db_path)
        self.update_service = UpdateService(current_version=config.APP_VERSION)
        self.schedule_service = ScheduleService(db_path=self.db_path)
        self.task_service = TaskService(db_path=self.db_path)
        self.task_reminder_service = self.task_service.reminder_service

        self.current_user: Optional[User] = None
        self.active_view = None
        self._current_view_name: str = ""
        self._view_cache: dict = {}
        self._user_avatar_expanded_img: Optional[ctk.CTkImage] = None
        self._user_avatar_collapsed_img: Optional[ctk.CTkImage] = None
        self.nav_buttons = {}
        self._nav_items_meta = {}
        self._nav_items_order = []
        self.sidebar_collapsed: bool = bool(
            getattr(last_saved_cfg, "menu_recolhido", False)
        )
        self._sidebar_tooltips = []
        self._auto_backup_timer_id = None
        self._reminder_timer_id = None
        self._toast_poll_timer_id = None
        self._cpf_prompt_job = None
        self._shortcuts_dialog: Optional[ShortcutsDialog] = None
        self._pending_toast_open: bool = False
        self._pending_schedule_open_id: Optional[int] = None
        self._update_checked = False
        self._checking_updates = False

        # Intercepta evento de fechar janela
        self.protocol("WM_DELETE_WINDOW", self._on_close_window)

        # Despacho centralizado dos atalhos de pesquisa dentro da nota (Ctrl+F, F3, Shift+F3, Esc)
        self._handles_global_find_shortcuts = True
        self.bind("<Control-f>", self._on_global_ctrl_f)
        self.bind("<Control-F>", self._on_global_ctrl_f)
        self.bind("<F3>", self._on_global_f3_next)
        self.bind("<Shift-F3>", self._on_global_f3_prev)
        self.bind("<Escape>", self._on_global_escape)

        self._show_login_screen()
        self._schedule_auto_backup_check(delay_ms=4000)
        self._schedule_reminder_check(delay_ms=3000)
        self._schedule_toast_action_poll(delay_ms=800)
        # Verifica atualizações silenciosamente em segundo plano após 2.5 segundos
        self.after(2500, self._start_background_update_check)

    def _on_global_ctrl_f(self, _event=None):
        """Abre a pesquisa rápida dentro da nota (Ctrl+F) na tela ativa, sem afetar a Busca Avançada."""
        try:
            view = self.active_view
            if (
                view is not None
                and view.winfo_exists()
                and bool(view.winfo_manager())
                and hasattr(view, "open_find_bar")
            ):
                view.open_find_bar()
                return "break"
        except Exception:
            pass
        return None

    def _on_global_f3_next(self, _event=None):
        try:
            view = self.active_view
            if view is not None and view.winfo_exists() and bool(view.winfo_manager()):
                if hasattr(view, "find_bar") and view.find_bar.is_open:
                    view.find_bar.next_match()
                    return "break"
                if hasattr(view, "_next_search_match") and getattr(view, "highlight_query", ""):
                    view._next_search_match()
                    return "break"
        except Exception:
            pass
        return None

    def _on_global_f3_prev(self, _event=None):
        try:
            view = self.active_view
            if view is not None and view.winfo_exists() and bool(view.winfo_manager()):
                if hasattr(view, "find_bar") and view.find_bar.is_open:
                    view.find_bar.prev_match()
                    return "break"
                if hasattr(view, "_prev_search_match") and getattr(view, "highlight_query", ""):
                    view._prev_search_match()
                    return "break"
        except Exception:
            pass
        return None

    def _on_global_escape(self, _event=None):
        try:
            view = self.active_view
            if (
                view is not None
                and view.winfo_exists()
                and bool(view.winfo_manager())
                and hasattr(view, "find_bar")
                and view.find_bar.is_open
            ):
                view.find_bar.close(restore_focus=True)
                return "break"
        except Exception:
            pass
        return None

    def _apply_centered_geometry(self):
        """
        Centraliza a janela principal na TELA PRINCIPAL (Primary Monitor).
        Detecta e trata múltiplos monitores de forma que a aplicação nunca abra fora da tela.
        """
        try:
            if not self.winfo_exists():
                return
            center_window_on_primary_screen(
                self,
                desired_width=1240,
                desired_height=780,
                min_width=1050,
                min_height=680,
            )
        except Exception:
            pass

    def _apply_window_icon(self):
        """Aplica o ícone personalizado do aplicativo na barra de título e barra de tarefas do Windows."""
        try:
            if not self.winfo_exists():
                return
            if os.path.isfile(config.ICON_ICO_PATH):
                self.iconbitmap(config.ICON_ICO_PATH)
                self.wm_iconbitmap(config.ICON_ICO_PATH)
            if os.path.isfile(config.ICON_PNG_PATH):
                self._icon_photo = tk.PhotoImage(file=config.ICON_PNG_PATH)
                self.wm_iconphoto(True, self._icon_photo)
        except Exception:
            pass

    @property
    def _cached_diary_view(self) -> Optional[DiaryView]:
        """Compatibilidade retroativa com referências ao cache do Diário."""
        return self._view_cache.get("diary")

    @_cached_diary_view.setter
    def _cached_diary_view(self, value: Optional[DiaryView]):
        if value is None:
            self._view_cache.pop("diary", None)
        else:
            self._view_cache["diary"] = value

    def _clear_cached_views(self):
        """Descarta todas as instâncias de telas em cache (logout, troca de usuário, tema ou restore)."""
        for view in list(self._view_cache.values()):
            try:
                if view is not None and view.winfo_exists():
                    if hasattr(view, "pause_background_tasks"):
                        view.pause_background_tasks()
                    view.destroy()
            except Exception:
                pass
        self._view_cache.clear()

    def _clear_cached_diary_view(self):
        """Descarta a instância em cache do Diário (alias retrocompatível)."""
        view = self._view_cache.pop("diary", None)
        if view is not None:
            try:
                if view.winfo_exists():
                    view.destroy()
            except Exception:
                pass

    def _confirm_discard_all_cached_views(self) -> bool:
        """Verifica alterações não salvas na tela ativa e em todas as telas mantidas em cache."""
        checked = set()
        candidates = []
        if self.active_view is not None:
            candidates.append(self.active_view)
        candidates.extend(self._view_cache.values())
        for view in candidates:
            if view is None or id(view) in checked:
                continue
            checked.add(id(view))
            try:
                if not view.winfo_exists():
                    continue
            except Exception:
                continue
            if hasattr(view, "confirm_discard_if_unsaved"):
                if not view.confirm_discard_if_unsaved():
                    return False
        return True

    def _show_login_screen(self):
        """Exibe a tela de login ou configuração inicial."""
        if getattr(self, "_cpf_prompt_job", None) is not None:
            try:
                self.after_cancel(self._cpf_prompt_job)
            except Exception:
                pass
            self._cpf_prompt_job = None
        self.current_user = None
        self.active_view = None
        self._current_view_name = ""
        self._clear_cached_views()

        # Limpa todos os widgets
        for widget in self.winfo_children():
            widget.destroy()

        self.configure(fg_color=config.COLORS["bg_dark"])
        self.login_view = LoginView(
            self,
            auth_service=self.auth_service,
            on_login_success=lambda u: self._on_login_success(u, prompt_cpf=True),
        )
        self.login_view.pack(fill="both", expand=True)
        apply_global_fonts_to_tree(self.login_view, self.visual_settings)

    def _on_login_success(self, user: User, prompt_cpf: bool = False):
        """Invocado após autenticação com sucesso."""
        self.current_user = user
        user_cfg = self.settings_service.get_settings(
            user.id,
            fallback_theme_preference=getattr(user, "theme_preference", None),
        )
        self.visual_settings = apply_visual_settings_globally(
            user_cfg.to_dict(), apply_ctk_mode=True
        )
        # Restaura a preferência individual do menu lateral ANTES de construir o layout
        # (evita que o menu apareça expandido antes de carregar a preferência)
        self.sidebar_collapsed = bool(user_cfg.menu_recolhido)
        self.configure(fg_color=config.COLORS["bg_dark"])
        self._build_main_layout()
        # Verifica se há solicitação pendente para abrir uma tarefa/agendamento via notificação
        pending_action = consume_pending_toast_action()
        if pending_action and pending_action.get("action") in ("open_schedule", "open_task"):
            self._pending_toast_open = True
            self._pending_schedule_open_id = pending_action.get("task_id") or pending_action.get("schedule_id")

        if self._pending_toast_open:
            sched_id = self._pending_schedule_open_id
            self._pending_toast_open = False
            self._pending_schedule_open_id = None
            self.navigate_to("schedules")
            if hasattr(self.active_view, "open_task_by_id"):
                self.active_view.open_task_by_id(sched_id)
            elif hasattr(self.active_view, "open_schedule_by_id"):
                self.active_view.open_schedule_by_id(sched_id)
        else:
            self.navigate_to("diary")

        # Somente Administradores sem CPF recebem solicitação automática de preenchimento ao logar;
        # usuários comuns podem acessar e usar o sistema livremente sem CPF.
        if getattr(self, "_cpf_prompt_job", None) is not None:
            try:
                self.after_cancel(self._cpf_prompt_job)
            except Exception:
                pass
            self._cpf_prompt_job = None
        if prompt_cpf and self.current_user and self.current_user.is_admin and not self.current_user.has_cpf:
            self._cpf_prompt_job = self.after(220, self._prompt_missing_cpf_if_needed)

    def _build_main_layout(self):
        """Monta a barra lateral de navegação e o container de conteúdo principal."""
        self.active_view = None
        self._current_view_name = ""
        self._clear_cached_views()
        for widget in self.winfo_children():
            widget.destroy()

        # Layout com grid de 2 colunas: Menu Lateral (col 0) | Conteúdo (col 1)
        self.configure(fg_color=config.COLORS["bg_dark"])
        self.grid_columnconfigure(0, weight=0)
        self.grid_columnconfigure(1, weight=1)
        self.grid_rowconfigure(0, weight=1)

        # 1. Barra Lateral (Sidebar)
        sidebar_width = 76 if self.sidebar_collapsed else 240
        self.sidebar = ctk.CTkFrame(
            self,
            width=sidebar_width,
            corner_radius=0,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.sidebar.grid(row=0, column=0, sticky="nsew")
        self.sidebar.grid_propagate(False)
        self.sidebar.pack_propagate(False)

        # Cabeçalho da Marca + Botão de Recolher/Expandir Menu Lateral
        self.brand_frame = ctk.CTkFrame(self.sidebar, fg_color="transparent")
        self.brand_frame.pack(fill="x", padx=8, pady=(14, 10))

        if os.path.isfile(config.ICON_PNG_PATH):
            try:
                pil_logo = Image.open(config.ICON_PNG_PATH)
                self._brand_ctk_image = ctk.CTkImage(
                    light_image=pil_logo,
                    dark_image=pil_logo,
                    size=(34, 34),
                )
            except Exception:
                self._brand_ctk_image = None

        if self._brand_ctk_image is not None:
            self.lbl_logo = ctk.CTkLabel(
                self.brand_frame,
                text="",
                image=self._brand_ctk_image,
            )
        else:
            self.lbl_logo = ctk.CTkLabel(
                self.brand_frame,
                text="📓",
                font=ctk.CTkFont(size=28),
            )
        self.lbl_logo.pack(side="left", padx=(4, 8))

        self.brand_text_frame = ctk.CTkFrame(self.brand_frame, fg_color="transparent")
        self.brand_text_frame.pack(side="left", fill="x", expand=True)

        self.lbl_app = ctk.CTkLabel(
            self.brand_text_frame,
            text="Anotações\nInteligente",
            font=ctk.CTkFont(size=15, weight="bold"),
            text_color=config.COLORS["text_dark"],
            justify="left",
            anchor="w",
        )
        self.lbl_app.pack(fill="x", anchor="w")

        self.lbl_dev_badge = None
        if self.is_dev_mode:
            self.lbl_dev_badge = ctk.CTkLabel(
                self.brand_text_frame,
                text=f"🧪 {config.DEV_ENV_LABEL}",
                font=ctk.CTkFont(size=10, weight="bold"),
                fg_color=config.COLORS["warning"],
                text_color="#FFFFFF",
                corner_radius=5,
                padx=6,
                pady=1,
                anchor="w",
            )
            self.lbl_dev_badge.pack(anchor="w", pady=(3, 0))

        self.btn_toggle_sidebar = ctk.CTkButton(
            self.brand_frame,
            text="▶" if self.sidebar_collapsed else "◀",
            width=28,
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._toggle_sidebar,
        )
        self.btn_toggle_sidebar.pack(side="right", padx=(2, 0))
        self._sidebar_tooltips = [
            WidgetTooltip(self.btn_toggle_sidebar, "Expandir / Recolher menu lateral")
        ]

        # Área Rolável do Menu Lateral (para suportar janelas menores sem cortar opções)
        self.sidebar_scroll = ctk.CTkScrollableFrame(
            self.sidebar,
            width=54 if self.sidebar_collapsed else 218,
            fg_color="transparent",
            corner_radius=0,
            scrollbar_button_color=("#CBD5E1", "#334155"),
            scrollbar_button_hover_color=("#94A3B8", "#475569"),
        )
        try:
            self.sidebar_scroll._scrollbar.configure(width=6)
        except Exception:
            pass
        self.sidebar_scroll.pack(fill="both", expand=True, padx=2, pady=(0, 6))
        try:
            self.sidebar_scroll._parent_canvas.bind("<Configure>", lambda _e: self.after(10, self._update_sidebar_scrollbar), add="+")
            self.sidebar_scroll.bind("<Configure>", lambda _e: self.after(10, self._update_sidebar_scrollbar), add="+")
        except Exception:
            pass

        # Card do Usuário Logado (com Foto de Perfil / Avatar Padrão)
        self.user_card = ctk.CTkFrame(
            self.sidebar_scroll,
            corner_radius=10,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.user_card.pack(fill="x", padx=6, pady=(0, 14))

        self.user_identity_frame = ctk.CTkFrame(self.user_card, fg_color="transparent")
        self.user_identity_frame.pack(fill="x", padx=10, pady=(10, 4))

        self.lbl_user_avatar = ctk.CTkLabel(
            self.user_identity_frame,
            text="",
            cursor="hand2",
        )
        self.lbl_user_avatar.pack(side="left", padx=(0, 8))
        self.lbl_user_avatar.bind(
            "<Button-1>",
            lambda _e: self.navigate_to("settings", section="profile"),
        )

        self.user_text_box = ctk.CTkFrame(self.user_identity_frame, fg_color="transparent")
        self.user_text_box.pack(side="left", fill="x", expand=True)

        self.lbl_user_name = ctk.CTkLabel(
            self.user_text_box,
            text=self.current_user.full_name,
            font=get_ui_font(weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_user_name.pack(fill="x")

        role_label = "🛡️ Administrador" if self.current_user.is_admin else "👤 Usuário"
        self.lbl_role = ctk.CTkLabel(
            self.user_text_box,
            text=role_label,
            font=get_ui_font(size_delta=-2),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        self.lbl_role.pack(fill="x")

        self._refresh_user_avatar()

        is_admin_missing_cpf = self.current_user.is_admin and not self.current_user.has_cpf
        if self.current_user.has_cpf:
            cpf_status_text = f"🪪 CPF: {self.current_user.masked_cpf}"
            cpf_status_color = config.COLORS["text_muted"]
        elif is_admin_missing_cpf:
            cpf_status_text = "⚠️ CPF obrigatório pendente"
            cpf_status_color = config.COLORS["warning"]
        else:
            cpf_status_text = "🪪 CPF: Não informado"
            cpf_status_color = config.COLORS["text_muted"]

        self.lbl_cpf_status = ctk.CTkLabel(
            self.user_card,
            text=cpf_status_text,
            font=ctk.CTkFont(size=10, weight="bold" if is_admin_missing_cpf else "normal"),
            text_color=cpf_status_color,
            anchor="w",
        )
        self.lbl_cpf_status.pack(fill="x", padx=12, pady=(0, 6))

        self.btn_register_cpf = ctk.CTkButton(
            self.user_card,
            text="🪪 Cadastrar CPF" if is_admin_missing_cpf else "🪪 Informar CPF (opcional)",
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold" if is_admin_missing_cpf else "normal"),
            fg_color=config.COLORS["warning"] if is_admin_missing_cpf else config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["warning_hover"] if is_admin_missing_cpf else config.COLORS["primary"],
            text_color="#FFFFFF" if is_admin_missing_cpf else config.COLORS["button_text"],
            command=self._open_register_cpf_dialog,
        )
        if not self.current_user.has_cpf:
            self.btn_register_cpf.pack(fill="x", padx=10, pady=(0, 6))

        # Botões de perfil (Trocar senha e Sair)
        self.user_actions = ctk.CTkFrame(self.user_card, fg_color="transparent")
        self.user_actions.pack(fill="x", padx=10, pady=(0, 6))

        self.btn_pass = ctk.CTkButton(
            self.user_actions,
            text="🔑 Senha",
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._open_change_password_dialog,
        )
        self.btn_pass.pack(side="left", fill="x", expand=True, padx=(0, 4))

        self.btn_logout = ctk.CTkButton(
            self.user_actions,
            text="🚪 Sair",
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._handle_logout,
        )
        self.btn_logout.pack(side="right", fill="x", expand=True, padx=(4, 0))

        self.btn_switch_user = ctk.CTkButton(
            self.user_card,
            text="🔄 Trocar Usuário",
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._open_switch_user_dialog,
        )
        self.btn_switch_user.pack(fill="x", padx=10, pady=(0, 10))

        self._sidebar_tooltips.extend([
            WidgetTooltip(self.lbl_user_avatar, "Foto de perfil — clique para personalizar"),
            WidgetTooltip(self.btn_register_cpf, "Cadastrar CPF para habilitar a recuperação de senha"),
            WidgetTooltip(self.btn_pass, "Alterar Minha Senha"),
            WidgetTooltip(self.btn_logout, "Sair do Sistema"),
            WidgetTooltip(self.btn_switch_user, "Trocar Usuário"),
        ])

        # Itens do Menu de Navegação
        self.nav_menu_frame = ctk.CTkFrame(self.sidebar_scroll, fg_color="transparent")
        self.nav_menu_frame.pack(fill="x", padx=6, pady=0)

        nav_items = [
            ("diary", "📝", "📝 Diário do Dia"),
            ("notes", "📁", "📁 Notas & Pastas"),
            ("schedules", "⏰", "⏰ Agendamentos"),
            ("search", "🔍", "🔍 Pesquisa Avançada"),
            ("history", "📅", "📅 Histórico & Calendário"),
            ("import", "📥", "📥 Importar"),
            ("settings", "⚙", "⚙ Configurações"),
        ]

        if self.current_user.is_admin:
            nav_items.append(("users", "👥", "👥 Gerenciar Usuários"))

        self.nav_buttons.clear()
        self._nav_items_meta.clear()
        self._nav_items_order = []
        for key, icon, label in nav_items:
            btn = ctk.CTkButton(
                self.nav_menu_frame,
                text=label,
                height=42,
                corner_radius=8,
                anchor="w",
                font=get_menu_font(),
                fg_color="transparent",
                text_color=config.COLORS["text_dark"],
                hover_color=config.COLORS["card_dark_alt"],
                command=lambda k=key: self.navigate_to(k),
            )
            btn.pack(fill="x", pady=3)
            self.nav_buttons[key] = btn
            self._nav_items_meta[key] = (icon, label)
            self._nav_items_order.append(key)
            self._sidebar_tooltips.append(WidgetTooltip(btn, label))

        # Rodapé da Barra Lateral: Versão, Atalhos, Novidades e Atualização
        self.sidebar_footer = ctk.CTkFrame(self.sidebar_scroll, fg_color="transparent")
        self.sidebar_footer.pack(fill="x", padx=6, pady=(14, 10))

        self.lbl_ver = ctk.CTkLabel(
            self.sidebar_footer,
            text=f"v{config.APP_VERSION} • Windows",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_ver.pack(anchor="w", pady=(0, 4))

        self.btn_shortcuts = ctk.CTkButton(
            self.sidebar_footer,
            text="⌨ Atalhos",
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            anchor="w",
            command=self._open_shortcuts_dialog,
        )
        self.btn_shortcuts.pack(fill="x", pady=(0, 2))

        self.btn_whats_new = ctk.CTkButton(
            self.sidebar_footer,
            text="✨ Novidades",
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["primary"],
            anchor="w",
            command=self._open_whats_new_dialog,
        )
        self.btn_whats_new.pack(fill="x", pady=(0, 2))

        self.btn_check_updates = ctk.CTkButton(
            self.sidebar_footer,
            text="🔄 Verificar Atualização",
            height=28,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_muted"],
            anchor="w",
            command=lambda: self._check_updates_manually(),
        )
        self.btn_check_updates.pack(fill="x", pady=(0, 2))
        self._sidebar_tooltips.extend([
            WidgetTooltip(self.btn_shortcuts, "Ver Atalhos de Teclado do Sistema"),
            WidgetTooltip(self.btn_whats_new, "Ver Novidades e Histórico de Versões"),
            WidgetTooltip(self.btn_check_updates, "Verificar Atualização"),
        ])

        # Aplica fontes globais primeiro e depois fixa alinhamento/ordem do modo recolhido ou expandido
        apply_global_fonts_to_tree(self.sidebar, self.visual_settings)
        self._apply_sidebar_mode()

        # 2. Container de Conteúdo Principal
        self.content_frame = ctk.CTkFrame(
            self,
            corner_radius=0,
            fg_color=config.COLORS["bg_dark"],
        )
        self.content_frame.grid(row=0, column=1, sticky="nsew")

    def _refresh_user_avatar(self):
        """Atualiza a foto de perfil (ou avatar padrão) exibida no card do usuário."""
        if not self.current_user or not hasattr(self, "lbl_user_avatar"):
            return
        try:
            if not self.lbl_user_avatar.winfo_exists():
                return
            photo_path = str(self.visual_settings.get("foto_perfil", "") or "")
            accent = str(self.visual_settings.get("cor_destaque", "#2563EB") or "#2563EB")
            img_exp, _ = load_profile_avatar_ctk_image(
                photo_path,
                full_name=self.current_user.full_name,
                size=42,
                accent_hex=accent,
            )
            img_col, _ = load_profile_avatar_ctk_image(
                photo_path,
                full_name=self.current_user.full_name,
                size=36,
                accent_hex=accent,
            )
            self._user_avatar_expanded_img = img_exp
            self._user_avatar_collapsed_img = img_col
            target_img = img_col if self.sidebar_collapsed else img_exp
            self.lbl_user_avatar.configure(image=target_img, text="")
        except Exception:
            pass

    def _update_sidebar_scrollbar(self):
        """Mostra a barra de rolagem fina apenas quando o conteúdo não couber na altura da tela."""
        try:
            if not hasattr(self, "sidebar_scroll") or not self.sidebar_scroll.winfo_exists():
                return
            canvas = self.sidebar_scroll._parent_canvas
            sb = self.sidebar_scroll._scrollbar
            req_h = self.sidebar_scroll.winfo_reqheight()
            vis_h = canvas.winfo_height()
            if vis_h > 10 and req_h <= vis_h + 2:
                sb.grid_remove()
            else:
                sb.grid()
        except Exception:
            pass

    def _toggle_sidebar(self):
        """Alterna o menu lateral entre modo completo (240px) e apenas ícones (76px) e persiste a preferência."""
        self.sidebar_collapsed = not self.sidebar_collapsed
        self._apply_sidebar_mode()
        if self.current_user:
            self.settings_service.save_sidebar_collapsed(
                self.current_user.id,
                self.sidebar_collapsed,
                fallback_theme_preference=getattr(self.current_user, "theme_preference", None),
            )
            self.visual_settings["menu_recolhido"] = self.sidebar_collapsed

    def _apply_sidebar_mode(self):
        """Atualiza os widgets do menu lateral conforme o estado recolhido/expandido."""
        if not hasattr(self, "sidebar") or not self.sidebar.winfo_exists():
            return

        collapsed = self.sidebar_collapsed
        self.sidebar.configure(width=76 if collapsed else 240)
        if hasattr(self, "sidebar_scroll"):
            self.sidebar_scroll.configure(width=54 if collapsed else 218)

        # Cabeçalho
        self.btn_toggle_sidebar.pack_forget()
        if collapsed:
            self.lbl_logo.pack_forget()
            self.brand_text_frame.pack_forget()
            self.btn_toggle_sidebar.configure(text="▶", width=44)
            self.btn_toggle_sidebar.pack(anchor="center")
        else:
            self.lbl_logo.pack_forget()
            self.brand_text_frame.pack_forget()
            self.lbl_logo.pack(side="left", padx=(4, 8))
            self.brand_text_frame.pack(side="left", fill="x", expand=True)
            self.btn_toggle_sidebar.configure(text="◀", width=28)
            self.btn_toggle_sidebar.pack(side="right", padx=(2, 0))

        # Card do usuário
        has_cpf = bool(self.current_user and self.current_user.has_cpf)
        is_admin_missing_cpf = bool(self.current_user and self.current_user.is_admin and not has_cpf)
        if collapsed:
            self.user_identity_frame.pack_forget()
            self.lbl_user_avatar.pack_forget()
            self.user_text_box.pack_forget()
            self.lbl_cpf_status.pack_forget()
            self.btn_register_cpf.pack_forget()
            self.user_actions.pack_forget()
            self.btn_switch_user.pack_forget()

            if self._user_avatar_collapsed_img is not None:
                self.lbl_user_avatar.configure(image=self._user_avatar_collapsed_img, text="")
            self.lbl_user_avatar.pack(anchor="center", pady=(4, 0))
            self.user_identity_frame.pack(fill="x", padx=2, pady=(4, 2))

            if is_admin_missing_cpf:
                self.btn_register_cpf.configure(text="🪪", width=44, anchor="center")
                self.btn_register_cpf.pack(anchor="center", padx=4, pady=(4, 2))

            self.btn_pass.pack_forget()
            self.btn_logout.pack_forget()
            self.btn_pass.configure(text="🔑", width=44, anchor="center")
            self.btn_logout.configure(text="🚪", width=44, anchor="center")
            self.btn_pass.pack(anchor="center", pady=(4, 2))
            self.btn_logout.pack(anchor="center", pady=(0, 2))
            self.user_actions.pack(fill="x", padx=4, pady=(4, 4))

            self.btn_switch_user.configure(text="🔄", width=44, anchor="center")
            self.btn_switch_user.pack(anchor="center", padx=4, pady=(0, 6))
        else:
            self.user_identity_frame.pack_forget()
            self.lbl_user_avatar.pack_forget()
            self.user_text_box.pack_forget()
            self.lbl_cpf_status.pack_forget()
            self.btn_register_cpf.pack_forget()
            self.user_actions.pack_forget()
            self.btn_switch_user.pack_forget()

            if self._user_avatar_expanded_img is not None:
                self.lbl_user_avatar.configure(image=self._user_avatar_expanded_img, text="")
            self.lbl_user_avatar.pack(side="left", padx=(0, 8))
            self.user_text_box.pack(side="left", fill="x", expand=True)
            self.user_identity_frame.pack(fill="x", padx=10, pady=(10, 4))

            self.lbl_cpf_status.pack(fill="x", padx=12, pady=(0, 6))
            if not has_cpf:
                self.btn_register_cpf.configure(
                    text="🪪 Cadastrar CPF" if is_admin_missing_cpf else "🪪 Informar CPF (opcional)",
                    width=180,
                    anchor="center",
                )
                self.btn_register_cpf.pack(fill="x", padx=10, pady=(0, 6))

            self.btn_pass.pack_forget()
            self.btn_logout.pack_forget()
            self.btn_pass.configure(text="🔑 Senha", width=80, anchor="center")
            self.btn_logout.configure(text="🚪 Sair", width=80, anchor="center")
            self.btn_pass.pack(side="left", fill="x", expand=True, padx=(0, 4))
            self.btn_logout.pack(side="right", fill="x", expand=True, padx=(4, 0))
            self.user_actions.pack(fill="x", padx=10, pady=(0, 6))

            self.btn_switch_user.configure(text="🔄 Trocar Usuário", width=180, anchor="center")
            self.btn_switch_user.pack(fill="x", padx=10, pady=(0, 10))

        # Botões do menu de navegação (reempacotados sempre na ordem fixa definida)
        ordered_keys = [k for k in self._nav_items_order if k in self.nav_buttons] or list(self.nav_buttons.keys())
        for key in ordered_keys:
            self.nav_buttons[key].pack_forget()

        nav_icon_font = ctk.CTkFont(family="Segoe UI", size=16, weight="normal")
        nav_menu_font = get_menu_font()
        for key in ordered_keys:
            btn = self.nav_buttons[key]
            icon, label = self._nav_items_meta.get(key, ("•", key))
            if collapsed:
                btn.configure(text=icon, width=44, height=42, anchor="center", font=nav_icon_font)
                btn.pack(fill="none", anchor="center", pady=3)
            else:
                btn.configure(text=label, width=180, height=42, anchor="w", font=nav_menu_font)
                btn.pack(fill="x", anchor="w", pady=3)

        # Rodapé (sempre reempacotado em ordem fixa: Versão -> Atalhos -> Novidades -> Atualização)
        for footer_w in (self.lbl_ver, self.btn_shortcuts, self.btn_whats_new, self.btn_check_updates):
            footer_w.pack_forget()

        if collapsed:
            footer_icon_font = ctk.CTkFont(family="Segoe UI", size=15, weight="normal")
            self.lbl_ver.configure(text=f"v{config.APP_VERSION}", anchor="center")
            self.lbl_ver.pack(anchor="center", pady=(0, 6))

            self.btn_shortcuts.configure(
                text="⌨", width=44, height=34, corner_radius=8, anchor="center", font=footer_icon_font
            )
            self.btn_shortcuts.pack(fill="none", anchor="center", pady=2)

            self.btn_whats_new.configure(
                text="✨", width=44, height=34, corner_radius=8, anchor="center", font=footer_icon_font
            )
            self.btn_whats_new.pack(fill="none", anchor="center", pady=2)

            self.btn_check_updates.configure(
                width=44, height=34, corner_radius=8, anchor="center", font=footer_icon_font
            )
            self._refresh_update_button_visual()
            self.btn_check_updates.pack(fill="none", anchor="center", pady=2)
        else:
            footer_bold_font = get_ui_font(size_delta=-2, weight="bold")
            footer_norm_font = get_ui_font(size_delta=-2, weight="normal")
            self.lbl_ver.configure(text=f"v{config.APP_VERSION} • Windows", anchor="w")
            self.lbl_ver.pack(fill="x", anchor="w", pady=(0, 4))

            self.btn_shortcuts.configure(
                text="⌨ Atalhos", width=180, height=28, corner_radius=6, anchor="w", font=footer_bold_font
            )
            self.btn_shortcuts.pack(fill="x", anchor="w", pady=(0, 2))

            self.btn_whats_new.configure(
                text="✨ Novidades", width=180, height=28, corner_radius=6, anchor="w", font=footer_bold_font
            )
            self.btn_whats_new.pack(fill="x", anchor="w", pady=(0, 2))

            self.btn_check_updates.configure(
                width=180, height=28, corner_radius=6, anchor="w", font=footer_norm_font
            )
            self._refresh_update_button_visual()
            self.btn_check_updates.pack(fill="x", anchor="w", pady=(0, 2))

        self.update_idletasks()
        self.after(20, self._update_sidebar_scrollbar)

    def _refresh_update_button_visual(self):
        """Mantém texto, largura e alinhamento do botão de atualização consistentes com o modo da sidebar."""
        if not hasattr(self, "btn_check_updates"):
            return
        try:
            if not self.btn_check_updates.winfo_exists():
                return
            if self.sidebar_collapsed:
                txt = "⏳" if self._checking_updates else "🔄"
                self.btn_check_updates.configure(
                    text=txt,
                    width=44,
                    anchor="center",
                    state="disabled" if self._checking_updates else "normal",
                )
            else:
                txt = "🔄 Verificando..." if self._checking_updates else "🔄 Verificar Atualização"
                self.btn_check_updates.configure(
                    text=txt,
                    width=180,
                    anchor="w",
                    state="disabled" if self._checking_updates else "normal",
                )
        except Exception:
            pass

    def _open_shortcuts_dialog(self):
        """Abre a janela informativa centralizada com todos os atalhos de teclado do sistema."""
        try:
            if self._shortcuts_dialog is not None and self._shortcuts_dialog.winfo_exists():
                self._shortcuts_dialog.lift()
                self._shortcuts_dialog.focus_force()
                return self._shortcuts_dialog
        except Exception:
            self._shortcuts_dialog = None
        self._shortcuts_dialog = ShortcutsDialog(self)
        return self._shortcuts_dialog

    def _open_whats_new_dialog(self):
        """Abre a janela dedicada com as novidades e histórico de versões (CHANGELOG.md)."""
        WhatsNewDialog(self)

    def apply_visual_settings(self, settings_dict: dict, persisted: bool = False):
        """
        Aplica tema, cores, fontes e foto de perfil imediatamente em toda a janela principal
        e na tela ativa, preservando a categoria aberta em Configurações sem perder dados.
        """
        self.visual_settings = apply_visual_settings_globally(settings_dict, apply_ctk_mode=True)
        if persisted and self.current_user:
            self.current_user.theme_preference = resolve_appearance_mode(self.visual_settings)

        # Preserva o estado da tela de Configurações ou Calendário caso seja a tela ativa
        settings_state = None
        history_state = None
        if isinstance(self.active_view, SettingsView):
            settings_state = {
                "section": self.active_view.active_section,
                "draft_override": dict(self.active_view.draft_settings),
                "saved_snapshot_override": dict(self.active_view._saved_snapshot),
                "preview_active": bool(self.active_view._preview_applied_to_window),
            }
            # Evita disparar confirmação de descarte durante a reconstrução controlada
            self.active_view._preview_applied_to_window = False
            self.active_view._saved_snapshot = dict(self.active_view.draft_settings)
        elif isinstance(self.active_view, HistoryView):
            history_state = {
                "initial_date": self.active_view.selected_date_iso,
                "event_filter": getattr(self.active_view, "event_filter", "all"),
                "showing_single_day": getattr(self.active_view, "_showing_single_day", False),
            }

        target_view = self._current_view_name or "diary"
        self._build_main_layout()

        if settings_state is not None:
            self.navigate_to("settings", **settings_state)
        elif history_state is not None:
            self.navigate_to("history", **history_state)
        else:
            self.navigate_to(target_view)

    def _on_backup_data_restored(self):
        """Recarrega as configurações visuais e o Diário após restaurar um backup SQLite."""
        self._clear_cached_views()
        if self.current_user:
            restored_cfg = self.settings_service.get_settings(
                self.current_user.id,
                fallback_theme_preference=getattr(self.current_user, "theme_preference", None),
            )
            self.visual_settings = apply_visual_settings_globally(
                restored_cfg.to_dict(), apply_ctk_mode=True
            )
            self.sidebar_collapsed = bool(restored_cfg.menu_recolhido)
            self._build_main_layout()
        self.navigate_to("diary")

    def _prompt_missing_cpf_if_needed(self, force: bool = False):
        """Solicita o cadastro de CPF no acesso apenas para Administradores que ainda não possuem CPF."""
        self._cpf_prompt_job = None
        try:
            if (
                not self.winfo_exists()
                or not self.current_user
                or not self.current_user.is_admin
                or self.current_user.has_cpf
            ):
                return
            if not force and not self.winfo_ismapped():
                return
        except Exception:
            return
        self._open_register_cpf_dialog(wait=False)

    def _on_cpf_registered(self, updated_user: User, show_confirmation: bool = True):
        """Callback chamado após o usuário cadastrar e validar seu CPF."""
        self.current_user = updated_user
        self._refresh_user_cpf_ui()
        if show_confirmation:
            show_message(
                self,
                "CPF Cadastrado",
                "Seu CPF foi validado e vinculado à sua conta!\n\n"
                "A opção 'Esqueci minha senha' na tela de login agora está habilitada para você.",
                kind="success",
            )

    def _open_register_cpf_dialog(self, wait: bool = False):
        """Abre o modal para o usuário logado cadastrar e validar seu CPF."""
        if not self.current_user:
            return
        self._active_cpf_dialog = RegisterCpfDialog(
            self,
            self.current_user,
            self.auth_service,
            wait=wait,
            on_saved=self._on_cpf_registered,
        )

    def _refresh_user_cpf_ui(self):
        """Atualiza o status visual de CPF no card do usuário na barra lateral."""
        if not self.current_user:
            return
        try:
            if hasattr(self, "lbl_cpf_status") and self.lbl_cpf_status.winfo_exists():
                is_admin_missing_cpf = self.current_user.is_admin and not self.current_user.has_cpf
                if self.current_user.has_cpf:
                    self.lbl_cpf_status.configure(
                        text=f"🪪 CPF: {self.current_user.masked_cpf}",
                        font=ctk.CTkFont(size=10, weight="normal"),
                        text_color=config.COLORS["text_muted"],
                    )
                elif is_admin_missing_cpf:
                    self.lbl_cpf_status.configure(
                        text="⚠️ CPF obrigatório pendente",
                        font=ctk.CTkFont(size=10, weight="bold"),
                        text_color=config.COLORS["warning"],
                    )
                else:
                    self.lbl_cpf_status.configure(
                        text="🪪 CPF: Não informado",
                        font=ctk.CTkFont(size=10, weight="normal"),
                        text_color=config.COLORS["text_muted"],
                    )
            if hasattr(self, "btn_register_cpf") and self.btn_register_cpf.winfo_exists():
                is_admin_missing_cpf = self.current_user.is_admin and not self.current_user.has_cpf
                self.btn_register_cpf.configure(
                    font=ctk.CTkFont(size=11, weight="bold" if is_admin_missing_cpf else "normal"),
                    fg_color=config.COLORS["warning"] if is_admin_missing_cpf else config.COLORS["card_dark_alt"],
                    hover_color=config.COLORS["warning_hover"] if is_admin_missing_cpf else config.COLORS["primary"],
                    text_color="#FFFFFF" if is_admin_missing_cpf else config.COLORS["button_text"],
                )
            self._apply_sidebar_mode()
        except Exception:
            pass

    def _open_change_password_dialog(self):
        SelfPasswordChangeDialog(self, self.current_user.id, self.auth_service)

    def _open_switch_user_dialog(self):
        """Permite trocar rapidamente para outro usuário ativo sem voltar à tela de login."""
        if not self.current_user:
            return
        if not self._confirm_discard_all_cached_views():
            return

        diag = SwitchUserDialog(self, self.current_user, self.auth_service)
        if diag.selected_user is not None:
            self._on_login_success(diag.selected_user, prompt_cpf=True)

    def _handle_logout(self):
        """Verifica alterações não salvas antes de efetuar logout."""
        if not self._confirm_discard_all_cached_views():
            return

        confirmed = ask_confirmation(
            self, "Sair da Conta", "Deseja realmente sair da sua conta e bloquear o acesso?", kind="warning"
        )
        if confirmed:
            self._show_login_screen()

    def _on_close_window(self):
        """Verifica alterações não salvas antes de fechar o aplicativo."""
        if not self._confirm_discard_all_cached_views():
            return
        if self._auto_backup_timer_id is not None:
            try:
                self.after_cancel(self._auto_backup_timer_id)
            except Exception:
                pass
            self._auto_backup_timer_id = None
        if self._reminder_timer_id is not None:
            try:
                self.after_cancel(self._reminder_timer_id)
            except Exception:
                pass
            self._reminder_timer_id = None
        if self._toast_poll_timer_id is not None:
            try:
                self.after_cancel(self._toast_poll_timer_id)
            except Exception:
                pass
            self._toast_poll_timer_id = None
        if getattr(self, "_cpf_prompt_job", None) is not None:
            try:
                self.after_cancel(self._cpf_prompt_job)
            except Exception:
                pass
            self._cpf_prompt_job = None
        self.destroy()

    def _schedule_reminder_check(self, delay_ms: int = 25000):
        """Agenda verificação periódica de lembretes e agendamentos pendentes."""
        try:
            if not self.winfo_exists():
                return
            if self._reminder_timer_id is not None:
                try:
                    self.after_cancel(self._reminder_timer_id)
                except Exception:
                    pass
            self._reminder_timer_id = self.after(delay_ms, self._run_reminder_check)
        except Exception:
            pass

    def _run_reminder_check(self):
        """Verifica se há tarefas/lembretes que atingiram a data/horário e dispara notificações do Windows."""
        self._reminder_timer_id = None
        try:
            if not self.winfo_exists():
                return
            if self.current_user:
                notified_tasks = self.task_reminder_service.check_and_notify_due_reminders(
                    user_id=self.current_user.id
                )
                if notified_tasks and hasattr(self.active_view, "refresh"):
                    self.active_view.refresh()
        except Exception:
            pass
        finally:
            self._schedule_reminder_check(delay_ms=25000)

    def _schedule_toast_action_poll(self, delay_ms: int = 800):
        """Verifica periodicamente se houve clique em botões de notificações do Windows."""
        try:
            if not self.winfo_exists():
                return
            if self._toast_poll_timer_id is not None:
                try:
                    self.after_cancel(self._toast_poll_timer_id)
                except Exception:
                    pass
            self._toast_poll_timer_id = self.after(delay_ms, self._poll_toast_actions)
        except Exception:
            pass

    def _poll_toast_actions(self):
        self._toast_poll_timer_id = None
        try:
            if not self.winfo_exists():
                return
            action_data = consume_pending_toast_action()
            if action_data:
                act = action_data.get("action")
                target_id = action_data.get("task_id") or action_data.get("schedule_id")
                if act in ("open_schedule", "open_task"):
                    # Traz a janela para o primeiro plano
                    try:
                        self.deiconify()
                        self.lift()
                        self.attributes("-topmost", True)
                        self.after(200, lambda: self.attributes("-topmost", False) if self.winfo_exists() else None)
                        self.focus_force()
                    except Exception:
                        pass

                    if self.current_user:
                        self.navigate_to("schedules")
                        if hasattr(self.active_view, "open_task_by_id"):
                            self.active_view.open_task_by_id(target_id)
                        elif hasattr(self.active_view, "open_schedule_by_id"):
                            self.active_view.open_schedule_by_id(target_id)
                    else:
                        self._pending_toast_open = True
                        self._pending_schedule_open_id = target_id
                elif act == "snooze_refresh":
                    if self.current_user and hasattr(self.active_view, "refresh"):
                        self.active_view.refresh()
        except Exception:
            pass
        finally:
            self._schedule_toast_action_poll(delay_ms=800)

    def _schedule_auto_backup_check(self, delay_ms: int = 15000):
        """Agenda verificação periódica do backup automático agendado."""
        try:
            if not self.winfo_exists():
                return
            if self._auto_backup_timer_id is not None:
                try:
                    self.after_cancel(self._auto_backup_timer_id)
                except Exception:
                    pass
            self._auto_backup_timer_id = self.after(delay_ms, self._run_auto_backup_check)
        except Exception:
            pass

    def _start_background_update_check(self):
        """Dispara verificação de versão em segundo plano sem bloquear a inicialização."""
        if self._update_checked:
            return
        import threading
        t = threading.Thread(target=self._run_background_update_check, daemon=True)
        t.start()

    def _run_background_update_check(self):
        try:
            res = self.update_service.check_for_updates(timeout_sec=5)
            self._update_checked = True
            if res.get("has_update"):
                self.after(0, lambda: self._prompt_update_dialog(res))
        except Exception:
            pass

    def _check_updates_manually(self):
        """Acionado manualmente pelo usuário no rodapé da barra lateral."""
        self._checking_updates = True
        self._refresh_update_button_visual()
        import threading

        def _worker():
            res = self.update_service.check_for_updates(timeout_sec=8)

            def _on_finish():
                self._checking_updates = False
                self._refresh_update_button_visual()
                if res.get("has_update"):
                    self._prompt_update_dialog(res)
                elif res.get("error"):
                    show_message(
                        self,
                        "Verificação de Atualizações",
                        f"Não foi possível verificar no momento:\n{res['error']}",
                        kind="info",
                    )
                else:
                    show_message(
                        self,
                        f"{config.APP_NAME} Atualizado",
                        f"Você já está utilizando a versão mais recente ({config.APP_VERSION})!",
                        kind="success",
                    )

            self.after(0, _on_finish)

        threading.Thread(target=_worker, daemon=True).start()

    def _prompt_update_dialog(self, update_info: dict):
        """Abre o diálogo de nova versão se a janela ainda existir."""
        try:
            if not self.winfo_exists():
                return
            UpdateAvailableDialog(self, update_info, self.update_service)
        except Exception:
            pass

    def _run_auto_backup_check(self):
        """Verifica se há backup automático agendado para o horário atual e o executa."""
        self._auto_backup_timer_id = None
        try:
            if not self.winfo_exists():
                return
            ran, _ = self.backup_service.check_and_run_due_auto_backup()
            if ran and hasattr(self.active_view, "refresh_auto_backup_status"):
                self.active_view.refresh_auto_backup_status()
        except Exception:
            pass
        finally:
            self._schedule_auto_backup_check(delay_ms=15000)

    def _update_nav_button_highlight(self, previous_key: str, target_key: str):
        """Atualiza o destaque somente dos botões afetados na barra lateral (evita redraw de todos)."""
        if not previous_key:
            for key, btn in self.nav_buttons.items():
                if key == target_key:
                    btn.configure(
                        fg_color=config.COLORS["primary"],
                        hover_color=config.COLORS["primary_hover"],
                        text_color="#FFFFFF",
                    )
                else:
                    btn.configure(
                        fg_color="transparent",
                        hover_color=config.COLORS["card_dark_alt"],
                        text_color=config.COLORS["text_dark"],
                    )
            return

        if previous_key != target_key:
            prev_btn = self.nav_buttons.get(previous_key)
            if prev_btn is not None and prev_btn.winfo_exists():
                prev_btn.configure(
                    fg_color="transparent",
                    hover_color=config.COLORS["card_dark_alt"],
                    text_color=config.COLORS["text_dark"],
                )
        curr_btn = self.nav_buttons.get(target_key)
        if curr_btn is not None and curr_btn.winfo_exists():
            curr_btn.configure(
                fg_color=config.COLORS["primary"],
                hover_color=config.COLORS["primary_hover"],
                text_color="#FFFFFF",
            )

    def navigate_to(self, view_name: str, **kwargs):
        """
        Alterna entre as telas principais reutilizando instâncias em cache por usuário:
        - Evita reconstrução completa e bloqueio de UI ao trocar de menu
        - Preserva estado e textos em edição ao alternar entre telas
        - Atualiza apenas dados modificados via fingerprint leve ao reabrir a tela.
        """
        # Compatibilidade: 'backup' abre diretamente a seção 'Backup e Restauração' em Configurações
        resolved_nav_key = "settings" if view_name in ("settings", "backup") else view_name

        # Permissão de administrador para gerenciamento de usuários
        if resolved_nav_key == "users" and not self.current_user.is_admin:
            show_message(self, "Acesso Negado", "Apenas administradores podem gerenciar usuários.", kind="danger")
            self.navigate_to("diary")
            return

        # Se já estamos na tela solicitada sem parâmetros extras, nada a fazer (0 ms)
        if (
            self.active_view is not None
            and self.active_view.winfo_exists()
            and self._current_view_name == resolved_nav_key
            and not kwargs
            and view_name != "backup"
        ):
            return

        # Em Configurações, se houver pré-visualização visual não salva ao sair, pergunta antes
        if (
            self.active_view is not None
            and self._current_view_name != resolved_nav_key
            and isinstance(self.active_view, SettingsView)
            and hasattr(self.active_view, "confirm_discard_if_unsaved")
        ):
            if not self.active_view.confirm_discard_if_unsaved():
                return

        previous_nav_key = self._current_view_name
        self._current_view_name = resolved_nav_key
        self._update_nav_button_highlight(previous_nav_key, resolved_nav_key)

        # Oculta a tela anterior mantendo-a em cache (preserva widgets e estado sem destruir!)
        if self.active_view is not None:
            if hasattr(self.active_view, "pause_background_tasks"):
                try:
                    self.active_view.pause_background_tasks()
                except Exception:
                    pass
            try:
                if self.active_view.winfo_exists():
                    if previous_nav_key and self._view_cache.get(previous_nav_key) is self.active_view:
                        self.active_view.pack_forget()
                    else:
                        self.active_view.destroy()
            except Exception:
                pass
            self.active_view = None

        # Verifica se há instância reutilizável em cache para o usuário atual
        cached_view = self._view_cache.get(resolved_nav_key)
        force_recreate_settings = (
            resolved_nav_key == "settings"
            and (
                kwargs.get("draft_override") is not None
                or kwargs.get("saved_snapshot_override") is not None
            )
        )
        reuse_cache = (
            cached_view is not None
            and not force_recreate_settings
            and cached_view.winfo_exists()
            and getattr(cached_view, "current_user", None) is not None
            and cached_view.current_user.id == self.current_user.id
        )

        created_now = False
        if reuse_cache:
            self.active_view = cached_view
            self.active_view.pack(fill="both", expand=True)
        else:
            if cached_view is not None:
                try:
                    if cached_view.winfo_exists():
                        cached_view.destroy()
                except Exception:
                    pass
                self._view_cache.pop(resolved_nav_key, None)

            created_now = True
            if resolved_nav_key == "diary":
                self.active_view = DiaryView(
                    self.content_frame,
                    current_user=self.current_user,
                    diary_service=self.diary_service,
                    auth_service=self.auth_service,
                    backup_service=self.backup_service,
                    spell_service=self.spell_service,
                    on_navigate_to_search=lambda: self.navigate_to("search"),
                    on_navigate_to_history=lambda d: self.navigate_to("history", initial_date=d),
                    on_navigate_to_import=lambda: self.navigate_to("import"),
                )
            elif resolved_nav_key == "notes":
                self.active_view = NotesView(
                    self.content_frame,
                    current_user=self.current_user,
                    note_service=self.note_service,
                    spell_service=self.spell_service,
                    import_service=self.import_service,
                    initial_folder_id=kwargs.get("folder_id"),
                    initial_note_id=kwargs.get("note_id"),
                    highlight_query=kwargs.get("highlight_query"),
                )
            elif resolved_nav_key == "schedules":
                self.active_view = SchedulesView(
                    self.content_frame,
                    current_user=self.current_user,
                    schedule_service=self.schedule_service,
                    task_service=self.task_service,
                    on_open_diary_date=self._open_diary_from_search,
                )
            elif resolved_nav_key == "search":
                self.active_view = SearchView(
                    self.content_frame,
                    current_user=self.current_user,
                    search_service=self.search_service,
                    auth_service=self.auth_service,
                    backup_service=self.backup_service,
                    on_open_diary_date=self._open_diary_from_search,
                    diary_service=self.diary_service,
                    on_open_folder_note=self._open_note_from_import,
                    note_service=self.note_service,
                )
            elif resolved_nav_key == "history":
                self.active_view = HistoryView(
                    self.content_frame,
                    current_user=self.current_user,
                    diary_service=self.diary_service,
                    on_open_diary_date=self._open_diary_from_history,
                    initial_date_iso=kwargs.get("initial_date"),
                    schedule_service=self.schedule_service,
                    task_service=self.task_service,
                    initial_filter=kwargs.get("event_filter", "all"),
                    initial_showing_single_day=bool(kwargs.get("showing_single_day", False)),
                )
            elif resolved_nav_key == "import":
                self.active_view = ImportView(
                    self.content_frame,
                    current_user=self.current_user,
                    import_service=self.import_service,
                    note_service=self.note_service,
                    on_import_completed=self._on_import_finished,
                    on_open_diary_date=self._open_diary_from_search,
                    on_open_imported_note=self._open_note_from_import,
                )
            elif resolved_nav_key == "settings":
                initial_sec = kwargs.get("section") or ("backup" if view_name == "backup" else "appearance")
                self.active_view = SettingsView(
                    self.content_frame,
                    current_user=self.current_user,
                    settings_service=self.settings_service,
                    backup_service=self.backup_service,
                    diary_service=self.diary_service,
                    spell_service=self.spell_service,
                    on_apply_settings=self.apply_visual_settings,
                    on_data_restored=self._on_backup_data_restored,
                    on_open_change_password=self._open_change_password_dialog,
                    on_open_register_cpf=self._open_register_cpf_dialog,
                    on_open_shortcuts=self._open_shortcuts_dialog,
                    on_open_whats_new=self._open_whats_new_dialog,
                    on_check_updates=self._check_updates_manually,
                    initial_section=initial_sec,
                    draft_override=kwargs.get("draft_override"),
                    saved_snapshot_override=kwargs.get("saved_snapshot_override"),
                    preview_active=bool(kwargs.get("preview_active", False)),
                )
            elif resolved_nav_key == "users":
                self.active_view = UsersView(
                    self.content_frame,
                    current_user=self.current_user,
                    auth_service=self.auth_service,
                )

            if self.active_view is not None:
                self._view_cache[resolved_nav_key] = self.active_view
                self.active_view.pack(fill="both", expand=True)

        # Ativação / parâmetros pós-exibição da tela
        if self.active_view is not None:
            if resolved_nav_key == "diary":
                if reuse_cache:
                    try:
                        self.bind("<Control-s>", self.active_view._on_toplevel_ctrl_s)
                        self.bind("<Control-S>", self.active_view._on_toplevel_ctrl_s)
                    except Exception:
                        pass
                target_date = kwargs.get("date_iso")
                target_user_id = kwargs.get("user_id")
                if target_user_id and self.current_user.can_view_other_diaries:
                    all_u = self.auth_service.list_users(self.current_user)
                    for u in all_u:
                        if u.id == target_user_id:
                            self.active_view.target_user = u
                            break
                if target_date:
                    self.active_view.set_date(target_date)
                elif reuse_cache:
                    self.active_view.reload_on_reopen()
            elif reuse_cache:
                if resolved_nav_key == "notes":
                    try:
                        self.bind("<Control-s>", self.active_view._on_toplevel_ctrl_s)
                        self.bind("<Control-S>", self.active_view._on_toplevel_ctrl_s)
                    except Exception:
                        pass
                if resolved_nav_key == "settings":
                    target_sec = kwargs.get("section") or ("backup" if view_name == "backup" else None)
                    if target_sec and hasattr(self.active_view, "select_section"):
                        self.active_view.select_section(target_sec)
                if hasattr(self.active_view, "on_view_activated"):
                    try:
                        self.active_view.on_view_activated(**kwargs)
                    except Exception:
                        pass

            # Aplica fontes globais apenas quando ainda não aplicadas nesta assinatura visual;
            # NÃO chama refresh_theme() redundantemente logo após __init__ (a tela já nasce com o tema ativo).
            try:
                vis_sig = tuple(sorted(self.visual_settings.items()))
                if getattr(self.active_view, "_applied_visual_sig", None) != vis_sig:
                    apply_global_fonts_to_tree(self.active_view, self.visual_settings)
                    if not created_now and hasattr(self.active_view, "refresh_theme"):
                        self.active_view.refresh_theme()
                    self.active_view._applied_visual_sig = vis_sig
            except Exception:
                pass

    def _open_diary_from_search(self, date_iso: str, user_id: Optional[int] = None):
        self.navigate_to("diary", date_iso=date_iso, user_id=user_id)

    def _open_diary_from_history(self, date_iso: str, user_id: Optional[int] = None):
        self.navigate_to("diary", date_iso=date_iso, user_id=user_id)

    def _open_note_from_import(
        self,
        folder_id: Optional[int] = None,
        note_id: Optional[int] = None,
        highlight_query: Optional[str] = None,
    ):
        self.navigate_to("notes", folder_id=folder_id, note_id=note_id, highlight_query=highlight_query)

    def _on_import_finished(self):
        # Callback opcional após importação
        pass
