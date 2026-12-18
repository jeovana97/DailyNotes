import os
import tkinter as tk
from tkinter import filedialog
from typing import Optional, Callable, List
import customtkinter as ctk

import config
from database.connection import get_data_fingerprint
from models.user import User
from models.diary import DiaryEntry
from services.diary_service import DiaryService
from services.authentication_service import AuthenticationService
from services.backup_service import BackupService
from services.image_service import ImageService
from utils.date_utils import (
    get_today_iso,
    format_date_br,
    format_date_long_br,
    add_days_to_iso,
    parse_date_input,
)
from views.components.dialogs import UnsavedChangesDialog, show_message
from views.components.in_note_find_bar import InNoteFindBar
from views.components.note_images import EditorImageManager
from views.components.responsive_toolbar import ResponsiveToolbar
from utils.rich_text import (
    RichTextController,
    AVAILABLE_FONTS,
    AVAILABLE_FONT_SIZES,
    DEFAULT_FONT_FAMILY,
    DEFAULT_FONT_SIZE,
)
from utils.editor_history import (
    commit_history_before_action,
    record_history_after_action,
)
from utils.editor_shortcuts import EditorAssistController
from utils.theme_manager import apply_theme_to_textbox, get_note_font_defaults
from services.spellcheck_service import WindowsSpellCheckService, SpellingError
from utils.syntax_highlighter import (
    ALL_SYNTAX_TAGS,
    OffsetMapper,
    _apply_tag_batches,
    convert_selection_case,
    format_and_highlight_xml,
    format_and_highlight_sql,
    clear_syntax_tags,
    auto_highlight_content,
    auto_highlight_range,
    configure_syntax_tags,
    enable_undo_redo,
    perform_undo,
    perform_redo,
    reset_undo_stack,
)


class DiaryView(ctk.CTkFrame):
    """
    Tela principal de edição e registro do diário diário.
    - Área ampla e confortável para textos longos
    - Salvamento manual (botão e Ctrl+S) e salvamento automático opcional
    - Indicador visual em tempo real de alterações não salvas
    - Navegação rápida entre datas (anterior, hoje, próxima)
    - Suporte a seleção de usuário para perfis com permissão
    - Corretor ortográfico nativo do Windows integrado com sugestões no botão direito
    """

    def __init__(
        self,
        master,
        current_user: User,
        diary_service: DiaryService,
        auth_service: AuthenticationService,
        backup_service: BackupService,
        spell_service: Optional[WindowsSpellCheckService] = None,
        on_navigate_to_search: Optional[Callable[[], None]] = None,
        on_navigate_to_history: Optional[Callable[[str], None]] = None,
        on_navigate_to_import: Optional[Callable[[], None]] = None,
    ):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.diary_service = diary_service
        self.auth_service = auth_service
        self.backup_service = backup_service
        self.spell_service = spell_service or WindowsSpellCheckService()
        self.image_service = ImageService(db_path=self.diary_service.db_path)

        self.on_navigate_to_search = on_navigate_to_search
        self.on_navigate_to_history = on_navigate_to_history
        self.on_navigate_to_import = on_navigate_to_import

        # O usuário cujas anotações estão sendo exibidas (pode ser outro usuário se admin autorizado)
        self.target_user = current_user
        self.current_date_iso = get_today_iso()
        self.active_entry: Optional[DiaryEntry] = None

        self.has_unsaved_changes = False
        self.autosave_timer_id = None
        self.autosave_enabled = tk.BooleanVar(value=True)
        self._counts_timer_id = None

        # Controle do corretor ortográfico nativo do Windows (assíncrono sem travar a UI)
        self.spellcheck_timer_id = None
        self._spellcheck_gen = 0
        self._spell_tag_mode: Optional[str] = None
        self.spellcheck_enabled = tk.BooleanVar(value=self.spell_service.is_available)
        self._last_data_fingerprint = None
        self._last_loaded_key = None

        self._build_ui()
        self._load_entry_for_current_date()

        # Vincula atalhos Ctrl+S, Ctrl+F, F3/Shift+F3 e Esc (somente quando a tela está visível)
        self.txt_content.bind("<Control-s>", lambda e: (self.save_current_entry(), "break")[1])
        self.txt_content.bind("<Control-S>", lambda e: (self.save_current_entry(), "break")[1])
        self.txt_content.bind("<Control-f>", self._on_ctrl_f)
        self.txt_content.bind("<Control-F>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<Control-f>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<Control-F>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<F3>", self._on_f3_next)
        self.txt_content._textbox.bind("<Shift-F3>", self._on_f3_prev)
        self.txt_content._textbox.bind("<Escape>", self._on_escape_key, add="+")
        try:
            top = self.winfo_toplevel()
            top.bind("<Control-s>", self._on_toplevel_ctrl_s)
            top.bind("<Control-S>", self._on_toplevel_ctrl_s)
            if not getattr(top, "_handles_global_find_shortcuts", False):
                top.bind("<Control-f>", self._on_toplevel_ctrl_f, add="+")
                top.bind("<Control-F>", self._on_toplevel_ctrl_f, add="+")
                top.bind("<F3>", self._on_toplevel_f3_next, add="+")
                top.bind("<Shift-F3>", self._on_toplevel_f3_prev, add="+")
                top.bind("<Escape>", self._on_toplevel_escape, add="+")
        except Exception:
            pass

    def _on_toplevel_ctrl_s(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped():
                self.save_current_entry()
                return "break"
        except Exception:
            pass
        return None

    def open_find_bar(self, initial_query: Optional[str] = None):
        """Abre a barra de pesquisa rápida (Ctrl + F) dentro da nota do dia."""
        if hasattr(self, "find_bar") and self.find_bar.winfo_exists():
            self.find_bar.open(initial_query=initial_query)

    def close_find_bar(self, restore_focus: bool = True):
        """Fecha a barra de pesquisa rápida dentro da nota do dia."""
        if hasattr(self, "find_bar") and self.find_bar.winfo_exists() and self.find_bar.is_open:
            self.find_bar.close(restore_focus=restore_focus)

    def _on_ctrl_f(self, _event=None):
        self.open_find_bar()
        return "break"

    def _on_f3_next(self, _event=None):
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.next_match()
            return "break"
        return None

    def _on_f3_prev(self, _event=None):
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.prev_match()
            return "break"
        return None

    def _on_escape_key(self, _event=None):
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.close(restore_focus=True)
            return "break"
        return None

    def _on_toplevel_ctrl_f(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped():
                self.open_find_bar()
                return "break"
        except Exception:
            pass
        return None

    def _on_toplevel_f3_next(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped() and hasattr(self, "find_bar") and self.find_bar.is_open:
                self.find_bar.next_match()
                return "break"
        except Exception:
            pass
        return None

    def _on_toplevel_f3_prev(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped() and hasattr(self, "find_bar") and self.find_bar.is_open:
                self.find_bar.prev_match()
                return "break"
        except Exception:
            pass
        return None

    def _on_toplevel_escape(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped() and hasattr(self, "find_bar") and self.find_bar.is_open:
                self.find_bar.close(restore_focus=True)
                return "break"
        except Exception:
            pass
        return None

    def pause_background_tasks(self):
        """Suspende timers secundários quando o Diário é ocultado no cache de navegação."""
        self._spellcheck_gen += 1
        if hasattr(self, "find_bar"):
            self.find_bar._cancel_debounce()
        for attr in ("spellcheck_timer_id", "_counts_timer_id"):
            tid = getattr(self, attr, None)
            if tid is not None:
                try:
                    self.after_cancel(tid)
                except Exception:
                    pass
                setattr(self, attr, None)

    def _build_ui(self):
        # 1. Barra Superior com Navegação de Data e Usuário
        self.top_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.pack(fill="x", padx=20, pady=(15, 10))

        # Seletor de data e botões
        self.date_nav_frame = ctk.CTkFrame(self.top_bar, fg_color="transparent")
        self.date_nav_frame.pack(side="left", padx=15, pady=12)

        self.btn_prev_day = ctk.CTkButton(
            self.date_nav_frame,
            text="◀ Anterior",
            width=90,
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_prev_day,
        )
        self.btn_prev_day.pack(side="left", padx=(0, 6))

        self.btn_today = ctk.CTkButton(
            self.date_nav_frame,
            text="📅 Hoje",
            width=75,
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_go_today,
        )
        self.btn_today.pack(side="left", padx=(0, 6))

        self.btn_next_day = ctk.CTkButton(
            self.date_nav_frame,
            text="Próximo ▶",
            width=90,
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_next_day,
        )
        self.btn_next_day.pack(side="left", padx=(0, 15))

        # Data atual por extenso em destaque
        self.lbl_current_date = ctk.CTkLabel(
            self.top_bar,
            text="",
            font=ctk.CTkFont(size=18, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_current_date.pack(side="left", padx=10)

        # Seletor de Usuário (Apenas para perfis autorizados)
        if self.current_user.can_view_other_diaries:
            self.user_select_frame = ctk.CTkFrame(self.top_bar, fg_color="transparent")
            self.user_select_frame.pack(side="right", padx=15, pady=12)

            self.lbl_viewing_user = ctk.CTkLabel(
                self.user_select_frame,
                text="Diário de:",
                font=ctk.CTkFont(size=13, weight="bold"),
                text_color=config.COLORS["text_muted"],
            )
            self.lbl_viewing_user.pack(side="left", padx=(0, 6))

            self.all_users = self.auth_service.list_users(self.current_user)
            user_options = [f"{u.full_name} ({u.username})" for u in self.all_users]
            current_idx = 0
            for idx, u in enumerate(self.all_users):
                if u.id == self.current_user.id:
                    current_idx = idx
                    break

            self.combo_users = ctk.CTkComboBox(
                self.user_select_frame,
                values=user_options,
                width=220,
                height=34,
                corner_radius=8,
                fg_color=config.COLORS["card_dark_alt"],
                text_color=config.COLORS["text_dark"],
                button_color=config.COLORS["card_dark_alt"],
                button_hover_color=config.COLORS["primary"],
                dropdown_fg_color=config.COLORS["card_dark"],
                dropdown_text_color=config.COLORS["text_dark"],
                dropdown_hover_color=config.COLORS["primary"],
                command=self._on_user_changed,
            )
            self.combo_users.set(user_options[current_idx] if user_options else "")
            self.combo_users.pack(side="left")

        # 2. Barra de Ações (Botões Principais com Suporte a Overflow '»')
        self.action_toolbar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.action_toolbar.pack(fill="x", padx=20, pady=(0, 10))

        # Switch de Salvamento Automático fixado à direita
        self.switch_autosave = ctk.CTkSwitch(
            self.action_toolbar,
            text="Salvar automaticamente",
            variable=self.autosave_enabled,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_dark"],
            progress_color=config.COLORS["primary"],
        )
        self.switch_autosave.pack(side="right", padx=15, pady=8)

        # Barra responsiva de botões de ação (esquerda)
        self.responsive_action_bar = ResponsiveToolbar(
            self.action_toolbar,
            height=36,
            item_spacing=4,
        )
        self.responsive_action_bar.pack(side="left", fill="x", expand=True, padx=(10, 8), pady=6)

        self.btn_save = self.responsive_action_bar.add_button(
            key="save",
            symbol_text="💾 Salvar",
            full_label="💾 Salvar Anotação (Ctrl+S)",
            command=self.save_current_entry,
            width=88,
            height=32,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
        )

        self.btn_new = self.responsive_action_bar.add_button(
            key="new",
            symbol_text="➕ Nova",
            full_label="➕ Nova Anotação em Branco",
            command=self._on_new_note,
            width=78,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_search = self.responsive_action_bar.add_button(
            key="search",
            symbol_text="🔍 Buscar",
            full_label="🔍 Pesquisa Avançada no Diário",
            command=self._on_search_clicked,
            width=82,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_import = self.responsive_action_bar.add_button(
            key="import",
            symbol_text="📥 Importar",
            full_label="📥 Importar Arquivos (TXT, DOC, DOCX, XML, BAT, SQL)",
            command=self._on_import_clicked,
            width=90,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_history = self.responsive_action_bar.add_button(
            key="history",
            symbol_text="📅 Histórico",
            full_label="📅 Histórico & Calendário",
            command=self._on_history_clicked,
            width=90,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_export = self.responsive_action_bar.add_button(
            key="export",
            symbol_text="📤 Exportar",
            full_label="📤 Exportar Anotação para TXT",
            command=self._on_export_clicked,
            width=88,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_print = self.responsive_action_bar.add_button(
            key="print",
            symbol_text="🖨️ Imprimir",
            full_label="🖨️ Imprimir Anotação do Dia",
            command=self._on_print_clicked,
            width=88,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        # 3. Área de Edição do Diário (Confortável e Ampla)
        self.editor_container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.editor_container.pack(fill="both", expand=True, padx=20, pady=(0, 10))

        # 3.1 Barra de Formatação de Texto Responsiva (Desfazer, Refazer, Recortar, Imprimir, MAIÚSCULO, minúsculo, XML, SQL)
        self.responsive_format_bar = ResponsiveToolbar(
            self.editor_container,
            height=36,
            fg_color=config.COLORS["card_dark_alt"],
            corner_radius=8,
            item_spacing=3,
        )
        self.responsive_format_bar.pack(fill="x", padx=12, pady=(8, 0))

        self.btn_undo = self.responsive_format_bar.add_button(
            key="undo",
            symbol_text="↩️",
            full_label="↩️ Desfazer (Ctrl+Z)",
            command=self._on_undo_clicked,
            width=36,
            height=28,
        )

        self.btn_redo = self.responsive_format_bar.add_button(
            key="redo",
            symbol_text="↪️",
            full_label="↪️ Refazer (Ctrl+Y)",
            command=self._on_redo_clicked,
            width=36,
            height=28,
        )

        self.btn_cut = self.responsive_format_bar.add_button(
            key="cut",
            symbol_text="✂️",
            full_label="✂️ Recortar Seleção (Ctrl+X)",
            command=self._on_cut_clicked,
            width=36,
            height=28,
        )

        self.btn_fmt_print = self.responsive_format_bar.add_button(
            key="print_fmt",
            symbol_text="🖨️",
            full_label="🖨️ Imprimir / Visualizar Impressão",
            command=self._on_print_clicked,
            width=36,
            height=28,
        )

        self.responsive_format_bar.add_separator(key="sep1", width=10)

        self.combo_font_family = ctk.CTkComboBox(
            self.responsive_format_bar,
            values=AVAILABLE_FONTS,
            width=124,
            height=28,
            corner_radius=6,
            state="readonly",
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark"],
            border_color=config.COLORS["border_dark"],
            border_width=1,
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["border_dark"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=lambda fam: self.rich_text.apply_font_family(fam) if hasattr(self, "rich_text") else None,
        )
        self.combo_font_family.set(DEFAULT_FONT_FAMILY)
        self.responsive_format_bar.add_widget(
            key="font_family",
            widget=self.combo_font_family,
            width=124,
            tooltip_text="Selecionar Fonte",
        )

        self.combo_font_size = ctk.CTkComboBox(
            self.responsive_format_bar,
            values=AVAILABLE_FONT_SIZES,
            width=62,
            height=28,
            corner_radius=6,
            state="readonly",
            font=ctk.CTkFont(size=12),
            fg_color=config.COLORS["card_dark"],
            border_color=config.COLORS["border_dark"],
            border_width=1,
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["border_dark"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=lambda sz: self.rich_text.apply_font_size(sz) if hasattr(self, "rich_text") else None,
        )
        self.combo_font_size.set(str(DEFAULT_FONT_SIZE))
        self.responsive_format_bar.add_widget(
            key="font_size",
            widget=self.combo_font_size,
            width=62,
            tooltip_text="Tamanho da Fonte",
        )

        self.btn_bold = self.responsive_format_bar.add_button(
            key="bold",
            symbol_text="B",
            full_label="Negrito (Ctrl+B)",
            command=lambda: self.rich_text.toggle_bold() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
        )

        self.btn_italic = self.responsive_format_bar.add_button(
            key="italic",
            symbol_text="I",
            full_label="Itálico (Ctrl+I)",
            command=lambda: self.rich_text.toggle_italic() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
            font_slant="italic",
        )

        self.btn_underline = self.responsive_format_bar.add_button(
            key="underline",
            symbol_text="U",
            full_label="Sublinhado (Ctrl+U)",
            command=lambda: self.rich_text.toggle_underline() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
            font_underline=True,
        )

        self.btn_overstrike = self.responsive_format_bar.add_button(
            key="overstrike",
            symbol_text="S",
            full_label="Riscado",
            command=lambda: self.rich_text.toggle_overstrike() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
            font_overstrike=True,
        )

        self.responsive_format_bar.add_separator(key="sep_list", width=10)

        self.btn_list_numbered = self.responsive_format_bar.add_button(
            key="list_numbered",
            symbol_text="1.",
            full_label="1. Lista Numerada Multinível",
            command=lambda: self.rich_text.toggle_numbered_list() if hasattr(self, "rich_text") else None,
            width=34,
            height=28,
            font_size=12,
            font_weight="bold",
        )

        self.btn_list_bullet = self.responsive_format_bar.add_button(
            key="list_bullet",
            symbol_text="•",
            full_label="• Lista com Marcadores",
            command=lambda: self.rich_text.toggle_bullet_list() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=15,
            font_weight="bold",
        )

        self.btn_list_outdent = self.responsive_format_bar.add_button(
            key="list_outdent",
            symbol_text="⇤",
            full_label="⇤ Diminuir Nível da Lista (Shift+Tab)",
            command=lambda: self.rich_text.outdent_list() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
        )

        self.btn_list_indent = self.responsive_format_bar.add_button(
            key="list_indent",
            symbol_text="⇥",
            full_label="⇥ Aumentar Nível da Lista (Tab)",
            command=lambda: self.rich_text.indent_list() if hasattr(self, "rich_text") else None,
            width=32,
            height=28,
            font_size=13,
            font_weight="bold",
        )

        self.responsive_format_bar.add_separator(key="sep_rich", width=10)

        self.btn_uppercase = self.responsive_format_bar.add_button(
            key="uppercase",
            symbol_text="🔠",
            full_label="🔠 Converter para MAIÚSCULO",
            command=self._on_uppercase_clicked,
            width=36,
            height=28,
        )

        self.btn_lowercase = self.responsive_format_bar.add_button(
            key="lowercase",
            symbol_text="🔡",
            full_label="🔡 Converter para minúsculo",
            command=self._on_lowercase_clicked,
            width=36,
            height=28,
        )

        self.responsive_format_bar.add_separator(key="sep2", width=10)

        self.btn_format_xml = self.responsive_format_bar.add_button(
            key="xml",
            symbol_text="</>",
            full_label="</> Formatar e Colorir XML",
            command=self._on_format_xml_clicked,
            width=42,
            height=28,
            hover_color="#0284C7",
        )

        self.btn_format_sql = self.responsive_format_bar.add_button(
            key="sql",
            symbol_text="SQL",
            full_label="🗄️ Formatar e Identar SQL",
            command=self._on_format_sql_clicked,
            width=42,
            height=28,
            hover_color="#BE185D",
        )

        self.btn_clear_colors = self.responsive_format_bar.add_button(
            key="clear_colors",
            symbol_text="🎨",
            full_label="🎨 Limpar Cores de Sintaxe",
            command=self._on_clear_syntax_colors_clicked,
            width=36,
            height=28,
            fg_color="transparent",
        )

        self.responsive_format_bar.add_separator(key="sep_img", width=10)

        self.btn_insert_image = self.responsive_format_bar.add_button(
            key="insert_image",
            symbol_text="🖼️",
            full_label="🖼️ Inserir Imagem na Nota",
            command=self._on_insert_image_clicked,
            width=38,
            height=28,
        )

        self.txt_content = ctk.CTkTextbox(
            self.editor_container,
            wrap="word",
            font=ctk.CTkFont(family="Segoe UI", size=15),
            corner_radius=10,
            border_width=0,
            fg_color="transparent",
            text_color=config.COLORS["text_dark"],
            undo=True,
            autoseparators=True,
            maxundo=-1,
        )
        self.txt_content.pack(fill="both", expand=True, padx=15, pady=(6, 15))
        self.find_bar = InNoteFindBar(
            self.editor_container,
            textbox=self.txt_content,
            pack_before_widget=self.txt_content,
            padx=12,
        )
        self.txt_content.bind("<KeyRelease>", self._on_text_modified)
        self.txt_content._textbox.bind("<<Paste>>", self._on_paste)
        enable_undo_redo(self.txt_content, on_change_callback=self._on_text_modified)

        # Configura sublinhado de erros ortográficos, cores de sintaxe e menu de contexto do botão direito
        self._configure_spellcheck_tags()
        configure_syntax_tags(self.txt_content._textbox)
        self.txt_content._textbox.bind("<Button-3>", self._on_textbox_context_menu)
        self.txt_content._textbox.bind("<Button-2>", self._on_textbox_context_menu)

        # Gerenciador de imagens inline (deve ser acoplado antes de rich_text.load)
        self.image_manager = EditorImageManager(
            self.txt_content,
            image_service=self.image_service,
            on_change_callback=self._on_text_modified,
            read_only=False,
        )

        # Controlador de formatação rica (Fonte, Tamanho, Negrito, Sublinhado e Riscado)
        self.rich_text = RichTextController(
            self.txt_content,
            on_change_callback=self._on_text_modified,
        )
        self.rich_text.attach_toolbar_widgets(
            combo_font=self.combo_font_family,
            combo_size=self.combo_font_size,
            btn_bold=self.btn_bold,
            btn_italic=self.btn_italic,
            btn_underline=self.btn_underline,
            btn_overstrike=self.btn_overstrike,
            btn_list_numbered=self.btn_list_numbered,
            btn_list_bullet=self.btn_list_bullet,
            btn_list_indent=self.btn_list_indent,
            btn_list_outdent=self.btn_list_outdent,
        )

        # Atalhos inteligentes: F5 (data e hora atual) e Ctrl+Space (autocompletar / corrigir ortografia)
        self.editor_assist = EditorAssistController(
            self.txt_content,
            spell_service_getter=lambda: self.spell_service,
            on_change_callback=self._on_text_modified,
            on_after_spell_change=self._run_spellcheck,
        )

        # 4. Barra de Status Inferior
        self.status_bar = ctk.CTkFrame(
            self,
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.status_bar.pack(fill="x", padx=20, pady=(0, 15))

        self.lbl_save_status = ctk.CTkLabel(
            self.status_bar,
            text="🟢 Carregado",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["success"],
        )
        self.lbl_save_status.pack(side="left", padx=15, pady=6)

        # Botão/indicador do Corretor Ortográfico Nativo do Windows
        lang_label = self.spell_service.active_language or "pt-BR"
        initial_spell_text = f"🔤 Ortografia: {lang_label}" if self.spell_service.is_available else "🔤 Ortografia: Indisponível"
        self.btn_spell_status = ctk.CTkButton(
            self.status_bar,
            text=initial_spell_text,
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_muted"],
            command=self._toggle_spellcheck,
        )
        self.btn_spell_status.pack(side="left", padx=10, pady=5)

        self.lbl_word_count = ctk.CTkLabel(
            self.status_bar,
            text="0 palavras | 0 caracteres",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_word_count.pack(side="right", padx=15, pady=6)

    def _update_date_header(self):
        long_date = format_date_long_br(self.current_date_iso)
        self.lbl_current_date.configure(text=long_date)

    def _load_entry_for_current_date(self):
        """Carrega a anotação para a data selecionada no editor com mínima latência."""
        self._update_date_header()

        # Cancela timers pendentes da data anterior e invalida qualquer spellcheck em voo
        self._spellcheck_gen += 1
        if self.autosave_timer_id:
            try:
                self.after_cancel(self.autosave_timer_id)
            except Exception:
                pass
            self.autosave_timer_id = None
        if self.spellcheck_timer_id:
            try:
                self.after_cancel(self.spellcheck_timer_id)
            except Exception:
                pass
            self.spellcheck_timer_id = None
        if self._counts_timer_id:
            try:
                self.after_cancel(self._counts_timer_id)
            except Exception:
                pass
            self._counts_timer_id = None

        self.active_entry = self.diary_service.get_or_create_entry(
            self.target_user.id, self.current_date_iso
        )

        content = self.active_entry.content or ""
        tb = self.txt_content._textbox
        try:
            tb.configure(undo=False)
        except Exception:
            pass
        if hasattr(self, "image_manager"):
            self.image_manager.clear(release_pending=True)
        tb.delete("1.0", "end")
        if content:
            tb.insert("1.0", content)
        clear_syntax_tags(tb, "1.0", "end")
        self._clear_spelling_tags()
        if content:
            auto_highlight_content(self.txt_content, content=content)
        if hasattr(self, "rich_text"):
            self.rich_text.load(getattr(self.active_entry, "formatting_json", ""))
        try:
            tb.configure(undo=True)
        except Exception:
            pass
        reset_undo_stack(self.txt_content)

        self.has_unsaved_changes = False
        self._update_status_indicator(saved=True, timestamp=self.active_entry.updated_at)
        self._update_counts(text=content)
        self._schedule_spellcheck(delay_ms=350)

        # Sincroniza pesquisa local (Ctrl+F) se estiver aberta
        find_has_active_match = False
        if hasattr(self, "find_bar"):
            self.find_bar.on_document_changed()
            find_has_active_match = self.find_bar.is_open and bool(self.find_bar.matches)

        # Quando já há conteúdo registrado e não há busca ativa posicionada, rola para o final
        if content and not find_has_active_match:
            tb.mark_set("insert", "end-1c")
            tb.see("end-1c")
            self.after(40, self._scroll_to_end_on_load)

        self._last_loaded_key = (self.target_user.id, self.current_date_iso)
        self._last_data_fingerprint = get_data_fingerprint(
            self.diary_service.db_path, self.target_user.id, ("diaries",)
        )

    def pause_background_tasks(self):
        """Pausa timers pendentes ao ocultar o Diário em cache (preserva alterações não salvas)."""
        self._spellcheck_gen += 1
        for attr in ("spellcheck_timer_id", "_counts_timer_id", "autosave_timer_id"):
            job = getattr(self, attr, None)
            if job is not None:
                try:
                    self.after_cancel(job)
                except Exception:
                    pass
                setattr(self, attr, None)

    def reload_on_reopen(self):
        """
        Reativa o Diário em cache preservando estado e texto não salvo.
        Só recarrega do SQLite se não houver alterações pendentes E se o banco
        tiver sido modificado externamente (ex.: edição pela Pesquisa ou Calendário).
        Quando já está salvo e inalterado, mantém o conteúdo em memória (0 queries/rebuild)
        e posiciona o cursor no final para facilitar continuar escrevendo.
        """
        if self.has_unsaved_changes:
            return
        curr_key = (self.target_user.id, self.current_date_iso)
        curr_fp = get_data_fingerprint(
            self.diary_service.db_path, self.target_user.id, ("diaries",)
        )
        if curr_key == self._last_loaded_key and curr_fp == self._last_data_fingerprint:
            find_active = hasattr(self, "find_bar") and self.find_bar.is_open and bool(self.find_bar.matches)
            if not find_active:
                try:
                    tb = self.txt_content._textbox
                    if tb.get("1.0", "end-1c"):
                        tb.mark_set("insert", "end-1c")
                        tb.see("end-1c")
                except Exception:
                    pass
            return
        self._load_entry_for_current_date()

    def _scroll_to_end_on_load(self):
        """Posiciona o cursor no final do texto e rola a visão após o carregamento da tela."""
        try:
            if not self.winfo_exists() or not self.txt_content.winfo_exists():
                return
            tb = self.txt_content._textbox
            tb.mark_set("insert", "end-1c")
            tb.see("end-1c")
            tb.focus_set()
        except Exception:
            pass

    def _update_counts(self, text: Optional[str] = None):
        if text is None:
            text = self.txt_content.get("1.0", "end-1c")
        chars = len(text)
        words = len(text.split()) if text.strip() else 0
        img_count = self.image_manager.get_image_count() if hasattr(self, "image_manager") else 0
        if img_count > 0:
            img_word = "imagem" if img_count == 1 else "imagens"
            self.lbl_word_count.configure(
                text=f"{words} palavras | {chars:,} caracteres | 🖼️ {img_count} {img_word}"
            )
        else:
            self.lbl_word_count.configure(text=f"{words} palavras | {chars:,} caracteres")

    def _schedule_counts_update(self):
        if self._counts_timer_id is not None:
            return
        try:
            if self.winfo_exists():
                self._counts_timer_id = self.after(140, self._run_deferred_counts)
        except Exception:
            self._counts_timer_id = None

    def _run_deferred_counts(self):
        self._counts_timer_id = None
        try:
            if self.winfo_exists() and self.txt_content.winfo_exists():
                self._update_counts()
        except Exception:
            pass

    _NAV_ONLY_KEYSYMS = frozenset({
        "Left", "Right", "Up", "Down", "Home", "End", "Prior", "Next",
        "Shift_L", "Shift_R", "Control_L", "Control_R", "Alt_L", "Alt_R",
        "Caps_Lock", "Num_Lock", "Scroll_Lock", "Escape", "Insert",
        "Win_L", "Win_R", "Super_L", "Super_R", "Menu",
        "F1", "F2", "F3", "F4", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
    })

    def _on_text_modified(self, event=None):
        """Detecta digitação e agenda o salvamento automático e corretor sem bloquear a digitação."""
        # Ignora teclas puramente de navegação/modificadores que não alteram o conteúdo
        if event is not None:
            keysym = getattr(event, "keysym", "")
            if keysym in self._NAV_ONLY_KEYSYMS:
                return
            # Ignora combinações com Ctrl (Ctrl+C, Ctrl+A, etc.; Ctrl+V/Z/Y/B/I/U/Space chamam explicitamente)
            if (getattr(event, "state", 0) & 0x4) and keysym not in ("BackSpace", "Delete"):
                return

        self._schedule_spellcheck()
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.refresh_if_open()

        # Caminho rápido durante digitação contínua quando já sabemos que há alterações não salvas
        if event is not None and self.has_unsaved_changes:
            self._schedule_counts_update()
            if self.autosave_enabled.get():
                if self.autosave_timer_id:
                    try:
                        self.after_cancel(self.autosave_timer_id)
                    except Exception:
                        pass
                self.autosave_timer_id = self.after(
                    config.AUTOSAVE_DELAY_SECONDS * 1000, self._handle_autosave
                )
            return

        current_text = self.txt_content.get("1.0", "end-1c")
        self._update_counts(text=current_text)

        original_text = self.active_entry.content if self.active_entry else ""
        changed = (current_text != original_text)
        if not changed and hasattr(self, "rich_text"):
            current_fmt = self.rich_text.serialize()
            original_fmt = (getattr(self.active_entry, "formatting_json", "") or "") if self.active_entry else ""
            changed = (current_fmt != original_fmt)

        if changed:
            if not self.has_unsaved_changes:
                self.has_unsaved_changes = True
                self._update_status_indicator(saved=False)

            # Agenda autosave se habilitado
            if self.autosave_enabled.get():
                if self.autosave_timer_id:
                    try:
                        self.after_cancel(self.autosave_timer_id)
                    except Exception:
                        pass
                self.autosave_timer_id = self.after(
                    config.AUTOSAVE_DELAY_SECONDS * 1000, self._handle_autosave
                )
        else:
            if self.has_unsaved_changes:
                self.has_unsaved_changes = False
                self._update_status_indicator(saved=True, timestamp=self.active_entry.updated_at if self.active_entry else "")

    def _update_status_indicator(self, saved: bool, timestamp: str = ""):
        if saved:
            if timestamp:
                self.lbl_save_status.configure(
                    text=f"🟢 Salvo às {timestamp.split(' ')[-1]}",
                    text_color=config.COLORS["success"],
                )
            else:
                self.lbl_save_status.configure(
                    text="🟢 Salvo",
                    text_color=config.COLORS["success"],
                )
        else:
            self.lbl_save_status.configure(
                text="⚪ Alterações não salvas *",
                text_color=config.COLORS["warning"],
            )

    def _handle_autosave(self):
        """Executa o salvamento automático silencioso."""
        if self.has_unsaved_changes:
            self.save_current_entry(silent=True)

    def save_current_entry(self, silent: bool = False) -> bool:
        """Salva a anotação atual no banco de dados."""
        if self.autosave_timer_id:
            self.after_cancel(self.autosave_timer_id)
            self.autosave_timer_id = None

        content = self.txt_content.get("1.0", "end-1c")
        try:
            if not silent:
                self.lbl_save_status.configure(
                    text="🟡 Salvando...",
                    text_color=config.COLORS["warning"],
                )
                self.update_idletasks()

            fmt_json = self.rich_text.serialize() if hasattr(self, "rich_text") else ""
            saved_entry = self.diary_service.save_entry(
                self.target_user.id,
                self.current_date_iso,
                content,
                formatting_json=fmt_json,
            )
            self.active_entry = saved_entry
            if hasattr(self, "image_manager"):
                self.image_manager.on_document_saved()
            self.has_unsaved_changes = False
            self._update_status_indicator(saved=True, timestamp=saved_entry.updated_at)
            self._last_loaded_key = (self.target_user.id, self.current_date_iso)
            self._last_data_fingerprint = get_data_fingerprint(
                self.diary_service.db_path, self.target_user.id, ("diaries",)
            )

            if not silent:
                # Feedback sutil de sucesso
                self.btn_save.configure(fg_color=config.COLORS["success"])
                self.after(800, lambda: self.btn_save.configure(fg_color=config.COLORS["primary"]))

            return True
        except Exception as e:
            self.lbl_save_status.configure(
                text=f"❌ Erro ao salvar: {str(e)}",
                text_color=config.COLORS["danger"],
            )
            if not silent:
                show_message(self, "Erro", f"Não foi possível salvar a anotação:\n{str(e)}", kind="danger")
            return False

    def confirm_discard_if_unsaved(self) -> bool:
        """
        Verifica se há alterações pendentes antes de mudar de tela ou data.
        Retorna True para prosseguir, False para abortar.
        """
        if not self.has_unsaved_changes:
            return True

        diag = UnsavedChangesDialog(self, format_date_br(self.current_date_iso))
        if diag.result == "save":
            return self.save_current_entry()
        elif diag.result == "discard":
            self.has_unsaved_changes = False
            if hasattr(self, "image_manager"):
                self.image_manager.on_document_discarded()
            return True
        else:
            return False

    def set_date(self, date_iso: str) -> bool:
        """Define a data exibida, verificando alterações pendentes."""
        if not self.confirm_discard_if_unsaved():
            return False
        self.current_date_iso = date_iso
        self._load_entry_for_current_date()
        return True

    def _on_prev_day(self):
        new_date = add_days_to_iso(self.current_date_iso, -1)
        self.set_date(new_date)

    def _on_next_day(self):
        new_date = add_days_to_iso(self.current_date_iso, 1)
        self.set_date(new_date)

    def _on_go_today(self):
        self.set_date(get_today_iso())

    def _on_new_note(self):
        """Prepara uma nova anotação em branco para a data selecionada."""
        if not self.confirm_discard_if_unsaved():
            return
        commit_history_before_action(self.txt_content)
        try:
            self.txt_content._textbox.edit_separator()
        except Exception:
            pass
        self.txt_content.delete("1.0", "end")
        clear_syntax_tags(self.txt_content._textbox)
        if hasattr(self, "rich_text"):
            self.rich_text.reset()
        try:
            self.txt_content._textbox.edit_separator()
        except Exception:
            pass
        record_history_after_action(self.txt_content)
        self.txt_content.focus_set()
        self._on_text_modified()

    def _on_user_changed(self, selected_str: str):
        if not self.confirm_discard_if_unsaved():
            # Restaura seleção anterior no combobox
            current_label = f"{self.target_user.full_name} ({self.target_user.username})"
            self.combo_users.set(current_label)
            return

        for u in self.all_users:
            if f"{u.full_name} ({u.username})" == selected_str:
                self.target_user = u
                break
        self._load_entry_for_current_date()

    def _on_search_clicked(self):
        if not self.confirm_discard_if_unsaved():
            return
        if self.on_navigate_to_search:
            self.on_navigate_to_search()

    def _on_history_clicked(self):
        if not self.confirm_discard_if_unsaved():
            return
        if self.on_navigate_to_history:
            self.on_navigate_to_history(self.current_date_iso)

    def _on_import_clicked(self):
        if not self.confirm_discard_if_unsaved():
            return
        if self.on_navigate_to_import:
            self.on_navigate_to_import()

    def _on_export_clicked(self):
        """Exporta a anotação do dia para um arquivo TXT."""
        date_br = format_date_br(self.current_date_iso).replace("/", " ")
        suggested_name = f"{date_br}.txt"

        file_path = filedialog.asksaveasfilename(
            parent=self,
            title="Exportar Anotação para TXT",
            initialfile=suggested_name,
            defaultextension=".txt",
            filetypes=[("Arquivos de Texto", "*.txt")],
        )
        if file_path:
            # Salva antes de exportar para garantir dados atualizados
            self.save_current_entry(silent=True)
            if self.active_entry:
                ok, msg = self.backup_service.export_entry_to_txt(self.active_entry, file_path)
                if ok:
                    show_message(self, "Sucesso", msg, kind="success")
                else:
                    show_message(self, "Erro", msg, kind="danger")

    # =========================================================================
    # Métodos do Corretor Ortográfico Nativo do Windows
    # =========================================================================

    def _configure_spellcheck_tags(self):
        """Configura a tag visual para realce de palavras com erros ortográficos (com cache de tema)."""
        try:
            mode = ctk.get_appearance_mode()
            if self._spell_tag_mode == mode:
                return
            is_dark = (mode == "Dark")
            danger_color = config.COLORS["danger"][1 if is_dark else 0]
            self.txt_content._textbox.tag_configure(
                "spelling_error",
                underline=True,
                underlinefg=danger_color,
            )
            self._spell_tag_mode = mode
        except Exception:
            pass

    def _schedule_spellcheck(self, delay_ms: int = 550):
        """Agenda verificação ortográfica assíncrona com debounce para não travar a digitação ou colagem."""
        if not self.spellcheck_enabled.get() or not self.spell_service.is_available:
            self._clear_spelling_tags()
            return

        if self.spellcheck_timer_id is not None:
            try:
                self.after_cancel(self.spellcheck_timer_id)
            except Exception:
                pass

        self.spellcheck_timer_id = self.after(delay_ms, self._start_async_spellcheck)

    def _clear_spelling_tags(self):
        """Remove todas as marcações de erros ortográficos da área de texto."""
        try:
            self.txt_content._textbox.tag_remove("spelling_error", "1.0", "end")
        except Exception:
            pass

    def _start_async_spellcheck(self):
        """Envia o texto atual para o worker COM em segundo plano sem bloquear a UI."""
        self.spellcheck_timer_id = None
        try:
            if not self.winfo_exists() or not self.txt_content.winfo_exists():
                return
        except Exception:
            return

        if not self.spellcheck_enabled.get() or not self.spell_service.is_available:
            self._clear_spelling_tags()
            return

        text = self.txt_content.get("1.0", "end-1c")
        self._spellcheck_gen += 1
        gen = self._spellcheck_gen

        if not text or not text.strip():
            self._clear_spelling_tags()
            lang = self.spell_service.active_language or "pt-BR"
            self.btn_spell_status.configure(
                text=f"🔤 Ortografia: {lang}",
                text_color=config.COLORS["text_muted"],
            )
            return

        if hasattr(self.spell_service, "check_text_async"):
            def _on_worker_done(_req_id: int, errors: List[SpellingError]):
                try:
                    if self.winfo_exists():
                        self.after(0, lambda g=gen, t=text, e=errors: self._apply_spellcheck_results(g, t, e))
                except Exception:
                    pass

            self.spell_service.check_text_async(text, _on_worker_done)
        else:
            errors = self.spell_service.check_text(text)
            self._apply_spellcheck_results(gen, text, errors)

    def _apply_spellcheck_results(self, gen: int, checked_text: str, errors: List[SpellingError]):
        """Aplica as marcações ortográficas em lote O(E log L) na thread da UI se o resultado ainda for atual."""
        try:
            if gen != self._spellcheck_gen:
                return
            if not self.winfo_exists() or not self.txt_content.winfo_exists():
                return
            if not self.spellcheck_enabled.get() or not self.spell_service.is_available:
                self._clear_spelling_tags()
                return
        except Exception:
            return

        self._configure_spellcheck_tags()
        tb = self.txt_content._textbox
        self._clear_spelling_tags()

        active_errors_count = 0
        if errors:
            mapper = OffsetMapper(checked_text, base_line=1, base_col=0)

            # Verifica se há tags de sintaxe ativas no editor (evita chamar tag_names por erro quando não há)
            existing_tags = set(tb.tag_names())
            has_syntax_tags = any(t in existing_tags for t in ALL_SYNTAX_TAGS)

            flat_indices: List[str] = []
            for err in errors:
                start_idx = mapper.to_tk(err.start)
                if has_syntax_tags:
                    try:
                        if any(t.startswith("syntax_") for t in tb.tag_names(start_idx)):
                            continue
                    except Exception:
                        pass
                end_idx = mapper.to_tk(err.start + err.length)
                flat_indices.append(start_idx)
                flat_indices.append(end_idx)
                active_errors_count += 1

            if flat_indices:
                _apply_tag_batches(tb, {"spelling_error": flat_indices})

        lang = self.spell_service.active_language or "pt-BR"
        if active_errors_count == 0:
            self.btn_spell_status.configure(
                text=f"🔤 Ortografia: {lang} (OK)",
                text_color=config.COLORS["text_muted"],
            )
        else:
            qtd = active_errors_count
            sufixo = "erro" if qtd == 1 else "erros"
            self.btn_spell_status.configure(
                text=f"🔤 {qtd} {sufixo}",
                text_color=config.COLORS["danger"],
            )

    def _run_spellcheck(self):
        """Executa a verificação ortográfica imediata (usado em ações diretas e testes)."""
        self.spellcheck_timer_id = None
        try:
            if not self.winfo_exists() or not self.txt_content.winfo_exists():
                return
        except Exception:
            return

        if not self.spellcheck_enabled.get() or not self.spell_service.is_available:
            self._clear_spelling_tags()
            return

        text = self.txt_content.get("1.0", "end-1c")
        self._spellcheck_gen += 1
        gen = self._spellcheck_gen
        if not text or not text.strip():
            self._clear_spelling_tags()
            lang = self.spell_service.active_language or "pt-BR"
            self.btn_spell_status.configure(
                text=f"🔤 Ortografia: {lang}",
                text_color=config.COLORS["text_muted"],
            )
            return

        errors = self.spell_service.check_text(text)
        self._apply_spellcheck_results(gen, text, errors)

    def _toggle_spellcheck(self):
        """Alterna a ativação do corretor ortográfico."""
        if not self.spell_service.is_available:
            show_message(
                self,
                "Corretor Ortográfico",
                "A API de correção ortográfica nativa do Windows não está disponível neste sistema.",
                kind="warning",
            )
            return

        new_state = not self.spellcheck_enabled.get()
        self.spellcheck_enabled.set(new_state)

        if new_state:
            lang = self.spell_service.active_language or "pt-BR"
            self.btn_spell_status.configure(
                text=f"🔤 Ortografia: {lang}",
                text_color=config.COLORS["text_muted"],
            )
            self._run_spellcheck()
        else:
            self._clear_spelling_tags()
            self.btn_spell_status.configure(
                text="🔤 Corretor: Desativado",
                text_color=config.COLORS["text_muted"],
            )

    def _on_textbox_context_menu(self, event):
        """Exibe o menu de contexto moderno do botão direito com sugestões ortográficas."""
        text_widget = self.txt_content._textbox
        click_idx = text_widget.index(f"@{event.x},{event.y}")

        # Se não houver seleção de texto ativa, posiciona o cursor onde foi clicado
        if not text_widget.tag_ranges("sel"):
            text_widget.mark_set("insert", click_idx)

        # Detecta se o clique foi sobre uma palavra com erro
        tags_at_click = text_widget.tag_names(click_idx)
        has_spelling_error = "spelling_error" in tags_at_click

        word_range = None
        err_word = ""
        if has_spelling_error:
            # Localiza o range exato da palavra com erro
            r = text_widget.tag_prevrange("spelling_error", click_idx + "+1c")
            if r:
                word_range = r
                err_word = text_widget.get(r[0], r[1]).strip()

        # Configura cores do menu de acordo com o tema
        mode = ctk.get_appearance_mode()
        is_dark = (mode == "Dark")
        menu_bg = config.COLORS["card_dark"][1 if is_dark else 0]
        menu_fg = config.COLORS["text_dark"][1 if is_dark else 0]
        active_bg = config.COLORS["primary"][1 if is_dark else 0]
        active_fg = "#FFFFFF"

        menu = tk.Menu(
            self,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground=active_fg,
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )

        # Se houver erro ortográfico identificado na palavra clicada
        if has_spelling_error and err_word and word_range:
            suggestions = self.spell_service.get_suggestions(err_word, limit=5)
            if suggestions:
                for sug in suggestions:
                    menu.add_command(
                        label=f"✔  {sug}",
                        font=("Segoe UI", 10, "bold"),
                        command=lambda s=sug, st=word_range[0], en=word_range[1]: self._replace_spelling_error(st, en, s),
                    )
            else:
                menu.add_command(label="(Nenhuma sugestão do Windows)", state="disabled")

            menu.add_separator()
            menu.add_command(
                label=f"➕ Adicionar '{err_word}' ao Dicionário",
                command=lambda w=err_word: self._add_to_dict_and_refresh(w),
            )
            menu.add_command(
                label=f"👁️ Ignorar '{err_word}'",
                command=lambda w=err_word: self._ignore_word_and_refresh(w),
            )
            menu.add_separator()

        # Comandos padrão de edição
        has_selection = bool(text_widget.tag_ranges("sel"))
        menu.add_command(
            label="↩️ Desfazer (Ctrl+Z)",
            command=self._on_undo_clicked,
        )
        menu.add_command(
            label="↪️ Refazer (Ctrl+Y)",
            command=self._on_redo_clicked,
        )
        menu.add_separator()
        menu.add_command(
            label="✂ Recortar",
            state="normal" if has_selection else "disabled",
            command=lambda: text_widget.event_generate("<<Cut>>"),
        )
        menu.add_command(
            label="📋 Copiar",
            state="normal" if has_selection else "disabled",
            command=lambda: text_widget.event_generate("<<Copy>>"),
        )
        menu.add_command(
            label="📄 Colar",
            command=self._on_paste,
        )
        menu.add_command(
            label="🖼️ Inserir Imagem...",
            command=self._on_insert_image_clicked,
        )
        menu.add_separator()
        menu.add_command(
            label="🔠 Converter Seleção para MAIÚSCULO",
            state="normal" if has_selection else "disabled",
            command=self._on_uppercase_clicked,
        )
        menu.add_command(
            label="🔡 Converter Seleção para minúsculo",
            state="normal" if has_selection else "disabled",
            command=self._on_lowercase_clicked,
        )
        menu.add_separator()
        menu.add_command(
            label="</> Formatar / Colorir como XML",
            command=self._on_format_xml_clicked,
        )
        menu.add_command(
            label="🗄️ Formatar e Identar SQL",
            command=self._on_format_sql_clicked,
        )
        menu.add_command(
            label="🎨 Limpar Cores de Sintaxe",
            command=self._on_clear_syntax_colors_clicked,
        )
        menu.add_separator()
        menu.add_command(
            label="🔍 Localizar na Nota (Ctrl+F)",
            command=self.open_find_bar,
        )
        menu.add_command(
            label="Selecionar Tudo",
            command=self._select_all_text,
        )

        if self.spell_service.is_available:
            menu.add_separator()
            toggle_text = "🔲 Desativar Corretor Ortográfico" if self.spellcheck_enabled.get() else "☑ Ativar Corretor Ortográfico"
            menu.add_command(label=toggle_text, command=self._toggle_spellcheck)

        try:
            menu.tk_popup(event.x_root, event.y_root)
        finally:
            menu.grab_release()

    def _replace_spelling_error(self, start_idx: str, end_idx: str, replacement: str):
        """Substitui uma palavra com erro pela sugestão escolhida pelo usuário."""
        text_widget = self.txt_content._textbox
        commit_history_before_action(self.txt_content)
        try:
            text_widget.edit_separator()
        except Exception:
            pass
        text_widget.delete(start_idx, end_idx)
        text_widget.insert(start_idx, replacement)
        try:
            text_widget.edit_separator()
        except Exception:
            pass
        record_history_after_action(self.txt_content)
        self._on_text_modified()
        self._run_spellcheck()

    def _on_undo_clicked(self):
        """Desfaz a última ação (digitação, colagem ou formatação)."""
        perform_undo(self.txt_content, on_change_callback=self._on_text_modified)

    def _on_redo_clicked(self):
        """Refaz a última ação desfeita."""
        perform_redo(self.txt_content, on_change_callback=self._on_text_modified)

    def _add_to_dict_and_refresh(self, word: str):
        """Adiciona ao dicionário personalizado do Windows e re-executa checagem."""
        self.spell_service.add_to_dictionary(word)
        self._run_spellcheck()

    def _ignore_word_and_refresh(self, word: str):
        """Ignora a palavra na sessão e remove a marcação de erro."""
        self.spell_service.ignore_word(word)
        self._run_spellcheck()

    def _select_all_text(self):
        """Seleciona todo o texto do diário."""
        text_widget = self.txt_content._textbox
        text_widget.tag_add("sel", "1.0", "end-1c")
        text_widget.mark_set("insert", "1.0")

    def _on_uppercase_clicked(self):
        """Converte o texto selecionado para MAIÚSCULO."""
        ok, msg = convert_selection_case(self.txt_content, uppercase=True)
        if not ok:
            show_message(self, "Converter para MAIÚSCULO", msg, kind="info")
            return
        self._on_text_modified()

    def _on_lowercase_clicked(self):
        """Converte o texto selecionado para minúsculo."""
        ok, msg = convert_selection_case(self.txt_content, uppercase=False)
        if not ok:
            show_message(self, "Converter para minúsculo", msg, kind="info")
            return
        self._on_text_modified()

    def _on_format_xml_clicked(self):
        """Formata e aplica cores de sintaxe XML ao texto selecionado (ou a toda a nota)."""
        if not format_and_highlight_xml(self.txt_content, indent_xml=True):
            show_message(self, "Formatar XML", "Não há texto na anotação para formatar como XML.", kind="info")
            return
        self._on_text_modified()

    def _on_format_sql_clicked(self):
        """Formata, indenta e aplica cores de sintaxe SQL ao trecho selecionado (ou aos blocos SQL da nota)."""
        if not format_and_highlight_sql(self.txt_content, format_keywords=True):
            show_message(
                self,
                "Formatar SQL",
                "Nenhum comando SQL encontrado na anotação. Selecione o trecho SQL ou escreva uma consulta (ex.: SELECT ... FROM ...) para formatar.",
                kind="info",
            )
            return
        self._on_text_modified()

    def _on_clear_syntax_colors_clicked(self):
        """Remove a coloração de sintaxe XML/SQL do trecho selecionado ou de todo o texto."""
        tb = self.txt_content._textbox
        commit_history_before_action(self.txt_content)
        sel = tb.tag_ranges("sel")
        if sel:
            clear_syntax_tags(tb, tb.index("sel.first"), tb.index("sel.last"))
        else:
            clear_syntax_tags(tb, "1.0", "end")
        record_history_after_action(self.txt_content)
        self.txt_content.focus_set()
        self._run_spellcheck()

    def _on_insert_image_clicked(self):
        """Abre o seletor de imagens do computador e insere inline na posição atual do cursor."""
        if hasattr(self, "image_manager"):
            self.image_manager.insert_images_via_dialog(self)

    def refresh_theme(self):
        """Reaplica o tema, cores e fonte padrão das anotações no editor e cards de imagem."""
        if hasattr(self, "txt_content"):
            apply_theme_to_textbox(self.txt_content)
        if hasattr(self, "rich_text"):
            self.rich_text.apply_default_note_font(*get_note_font_defaults())
        if hasattr(self, "image_manager"):
            self.image_manager.apply_theme()

    def _on_paste(self, event=None):
        """
        Trata a colagem de texto e imagens (incluindo trechos mistos texto+imagem copiados via
        Ctrl+C/Ctrl+X, prints da tela e arquivos de imagem) no Diário do Dia com alta performance:
        - Se houver trecho misto (texto + imagem) ou imagem no clipboard, cola preservando posições exatas
        - Se houver apenas texto puro, aplica o caminho rápido O(1) de texto
        - Mantém o cursor no final da cópia e registra separador no histórico de Desfazer (Ctrl+Z).
        """
        text_widget = self.txt_content._textbox
        clipboard_text = ""
        try:
            clipboard_text = self.clipboard_get()
        except tk.TclError:
            clipboard_text = ""

        # Normaliza quebras de linha CRLF/CR do Windows para cálculo exato de linha.coluna
        if "\r" in clipboard_text:
            clipboard_text = clipboard_text.replace("\r\n", "\n").replace("\r", "\n")

        if hasattr(self, "image_manager") and self.image_manager.try_paste_from_clipboard(
            clipboard_text=clipboard_text
        ):
            return "break"

        if not clipboard_text:
            return "break"

        commit_history_before_action(self.txt_content)
        try:
            text_widget.edit_separator()
        except Exception:
            pass

        # Se houver texto selecionado, substitui a seleção
        if text_widget.tag_ranges("sel"):
            text_widget.delete("sel.first", "sel.last")

        # Insere o texto colado na posição atual do cursor e calcula o fim em Python puro
        start_pos = text_widget.index("insert")
        s_line_str, s_col_str = start_pos.split(".")
        s_line, s_col = int(s_line_str), int(s_col_str)

        text_widget.insert(start_pos, clipboard_text)

        nl_count = clipboard_text.count("\n")
        if nl_count == 0:
            end_line = s_line
            end_col = s_col + len(clipboard_text)
        else:
            end_line = s_line + nl_count
            end_col = len(clipboard_text) - clipboard_text.rfind("\n") - 1
        pasted_end = f"{end_line}.{end_col}"

        text_widget.mark_set("insert", pasted_end)

        try:
            text_widget.edit_separator()
        except Exception:
            pass

        # Destaca sintaxe apenas nas linhas afetadas pela colagem (evita travamento em notas longas)
        auto_highlight_range(
            self.txt_content,
            f"{s_line}.0",
            f"{end_line}.end",
        )
        if hasattr(self, "rich_text") and len(clipboard_text) <= 50_000:
            self.rich_text.on_after_paste(renumber=True)
            pasted_end = text_widget.index("insert")
        record_history_after_action(self.txt_content)

        # Garante que o cursor permaneça no final da cópia e visível na tela (sem reflow síncrono pesado)
        text_widget.mark_set("insert", pasted_end)
        text_widget.see(pasted_end)
        text_widget.focus_set()

        self._on_text_modified()
        self.after(15, lambda idx=pasted_end: self._scroll_to_pasted_end(idx))
        return "break"

    def _scroll_to_pasted_end(self, target_index: str):
        """Garante que após o cálculo de quebra de linhas (word wrap) a visão mostre o final da cópia."""
        try:
            if not self.winfo_exists() or not self.txt_content.winfo_exists():
                return
            text_widget = self.txt_content._textbox
            text_widget.mark_set("insert", target_index)
            text_widget.see(target_index)
        except Exception:
            pass

    def _on_cut_clicked(self):
        """Recorta o texto selecionado e registra no histórico de desfazer."""
        try:
            commit_history_before_action(self.txt_content)
            self.txt_content._textbox.event_generate("<<Cut>>")
            record_history_after_action(self.txt_content)
            self._on_text_modified()
        except Exception:
            pass

    def _on_print_clicked(self):
        """Gera visualização de impressão e abre para imprimir."""
        self._print_entry()

    def _print_entry(self):
        """Salva temporariamente e abre a janela nativa de impressão do Windows."""
        try:
            date_br = format_date_br(self.current_date_iso)
            author = self.target_user.full_name or self.target_user.username
            content = self.txt_content.get("1.0", "end-1c")

            import tempfile
            import subprocess
            temp_file = os.path.join(tempfile.gettempdir(), f"diario_{self.current_date_iso}.txt")
            header = f"ANOTAÇÕES INTELIGENTE - {date_br}\nAutor: {author}\n" + ("=" * 50) + "\n\n"
            with open(temp_file, "w", encoding="utf-8") as f:
                f.write(header + content)

            if os.name == "nt":
                # Abre no Notepad para visualização ou impressão direta
                os.startfile(temp_file, "open")
            else:
                subprocess.Popen(["xdg-open", temp_file])
        except Exception as e:
            show_message(self, "Imprimir", f"Não foi possível abrir o arquivo para impressão:\n{e}", kind="warning")

    def destroy(self):
        """Cancela timers pendentes antes de destruir a view."""
        self._spellcheck_gen += 1
        if self.spellcheck_timer_id is not None:
            try:
                self.after_cancel(self.spellcheck_timer_id)
            except Exception:
                pass
            self.spellcheck_timer_id = None

        if self._counts_timer_id is not None:
            try:
                self.after_cancel(self._counts_timer_id)
            except Exception:
                pass
            self._counts_timer_id = None

        if self.autosave_timer_id is not None:
            try:
                self.after_cancel(self.autosave_timer_id)
            except Exception:
                pass
            self.autosave_timer_id = None

        if hasattr(self, "image_manager"):
            self.image_manager.clear(release_pending=True)

        super().destroy()
