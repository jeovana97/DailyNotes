"""
Tela Central de Configurações do Anotações Inteligente.

Organizada em 6 categorias intuitivas com separadores:
  PERSONALIZAÇÃO:
    1. Aparência e temas (11 temas + pré-visualização ao vivo)
    2. Cores personalizadas (7 cores individuais com seletor nativo e HEX)
    3. Fontes e textos (fontes do Windows, tamanhos e normal/negrito)
    4. Foto de perfil (JPG/JPEG/PNG com prévia circular, substituir e remover)
  SISTEMA & DADOS:
    5. Backup e restauração (Backup manual, automático, restauração e exportação TXT)
    6. Outras configurações (Dicionário ortográfico, CPF, senha, atalhos, atualizações)

Controles de ação:
  - Pré-visualizar (aplica temporariamente antes de salvar)
  - Aplicar (aplica imediatamente em todas as telas do aplicativo)
  - Salvar configurações (aplica e persiste na tabela SQLite CONFIGURACOES)
  - Restaurar padrão (restaura somente configurações visuais sem apagar dados)
  - Cancelar (descarta alterações não salvas e reverte pré-visualizações)
"""

import os
import tkinter as tk
from tkinter import colorchooser, filedialog
from typing import Any, Callable, Dict, List, Optional, Set, Tuple

import customtkinter as ctk

import config
from models.user import User
from services.backup_service import BackupService
from services.diary_service import DiaryService
from services.settings_service import AppSettings, SettingsService
from services.spellcheck_service import WindowsSpellCheckService
from utils.theme_manager import (
    DEFAULT_VISUAL_SETTINGS,
    THEME_KEYS_ORDER,
    THEME_LABEL_TO_KEY,
    THEME_PRESETS,
    blend_colors,
    contrast_text_color,
    get_menu_font,
    get_system_font_families,
    get_theme_preset,
    get_ui_font,
    is_dark_color,
    is_valid_hex_color,
    load_profile_avatar_ctk_image,
    normalize_hex_color,
    normalize_theme_key,
    sanitize_visual_settings,
    shift_color,
    validate_profile_photo_path,
)
from views.backup_view import BackupView
from views.components.dialogs import ask_confirmation, show_message


# Metadados das 7 cores personalizáveis individualmente
COLOR_FIELD_SPECS: List[Tuple[str, str, str]] = [
    ("cor_fundo", "Cor de fundo da janela", "Plano de fundo geral das telas e áreas externas"),
    ("cor_painel", "Cor dos painéis", "Fundo de cartões, caixas de texto e áreas de conteúdo"),
    ("cor_menu", "Cor dos menus", "Fundo da barra lateral e menus de navegação"),
    ("cor_botao", "Cor dos botões", "Cor base de botões secundários e controles neutros"),
    ("cor_texto", "Cor dos textos", "Cor principal de títulos, rótulos e textos das notas"),
    ("cor_destaque", "Cor de destaque e seleção", "Botões principais, aba ativa e seleção de texto"),
    ("cor_borda", "Cor das bordas e divisórias", "Contornos de painéis, entradas e linhas separadoras"),
]


class SettingsView(ctk.CTkFrame):
    """Tela unificada de Configurações (Personalização, Backup e Outras Configurações)."""

    CATEGORIES: List[Tuple[str, str, str]] = [
        ("appearance", "🎨 Aparência e Temas", "personalizacao"),
        ("colors", "🖌️ Cores Personalizadas", "personalizacao"),
        ("fonts", "🔤 Fontes e Textos", "personalizacao"),
        ("profile", "🖼️ Foto de Perfil", "personalizacao"),
        ("backup", "💾 Backup e Restauração", "sistema"),
        ("other", "⚙️ Outras Configurações", "sistema"),
    ]

    def __init__(
        self,
        master,
        current_user: User,
        settings_service: SettingsService,
        backup_service: BackupService,
        diary_service: DiaryService,
        spell_service: Optional[WindowsSpellCheckService] = None,
        on_apply_settings: Optional[Callable[[Dict[str, Any], bool], None]] = None,
        on_data_restored: Optional[Callable[[], None]] = None,
        on_open_change_password: Optional[Callable[[], None]] = None,
        on_open_register_cpf: Optional[Callable[[], None]] = None,
        on_open_shortcuts: Optional[Callable[[], None]] = None,
        on_open_whats_new: Optional[Callable[[], None]] = None,
        on_check_updates: Optional[Callable[[], None]] = None,
        initial_section: str = "appearance",
        draft_override: Optional[Dict[str, Any]] = None,
        saved_snapshot_override: Optional[Dict[str, Any]] = None,
        preview_active: bool = False,
    ):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.settings_service = settings_service
        self.backup_service = backup_service
        self.diary_service = diary_service
        self.spell_service = spell_service or WindowsSpellCheckService(db_path=self.backup_service.db_path)
        self.on_apply_settings = on_apply_settings
        self.on_data_restored = on_data_restored
        self.on_open_change_password = on_open_change_password
        self.on_open_register_cpf = on_open_register_cpf
        self.on_open_shortcuts = on_open_shortcuts
        self.on_open_whats_new = on_open_whats_new
        self.on_check_updates = on_check_updates

        # Estado persistido no SQLite vs rascunho em edição
        persisted = self.settings_service.get_settings(
            self.current_user.id,
            fallback_theme_preference=getattr(self.current_user, "theme_preference", None),
        ).to_dict()
        self._saved_snapshot: Dict[str, Any] = sanitize_visual_settings(
            saved_snapshot_override if saved_snapshot_override is not None else persisted
        )
        self.draft_settings: Dict[str, Any] = sanitize_visual_settings(
            draft_override if draft_override is not None else self._saved_snapshot
        )
        self._preview_applied_to_window: bool = bool(preview_active)
        self._suppress_events: bool = False

        self.active_section: str = (
            initial_section
            if any(k == initial_section for k, _, _ in self.CATEGORIES)
            else "appearance"
        )

        # Referências de widgets por categoria
        self._cat_buttons: Dict[str, ctk.CTkButton] = {}
        self._section_frames: Dict[str, ctk.CTkFrame] = {}
        self._built_sections: Set[str] = set()
        self._theme_cards: Dict[str, ctk.CTkFrame] = {}
        self._color_entries: Dict[str, ctk.CTkEntry] = {}
        self._color_swatches: Dict[str, ctk.CTkButton] = {}
        self._preview_avatar_img: Optional[ctk.CTkImage] = None
        self._profile_avatar_img: Optional[ctk.CTkImage] = None
        self._system_fonts: Optional[List[str]] = None

        self.backup_panel: Optional[BackupView] = None
        self.dictionary_panel: Optional[BackupView] = None

        self._build_ui()
        self.select_section(self.active_section)

    def _get_system_fonts(self) -> List[str]:
        """Carrega a lista de fontes do Windows sob demanda (somente na aba Fontes)."""
        if self._system_fonts is None:
            self._system_fonts = get_system_font_families(self)
        return self._system_fonts

    def on_view_activated(self, section: Optional[str] = None, **_kwargs):
        """Chamado ao reexibir a tela em cache (sem reconstruir widgets)."""
        target = section if (section and section in self._section_frames) else self.active_section
        if target != self.active_section or target not in self._built_sections:
            self.select_section(target)
        elif target == "backup" and self.backup_panel is not None:
            self.backup_panel.refresh_auto_backup_status()

    # =========================================================================
    # Retrocompatibilidade direta com BackupView (usada por timers e testes)
    # =========================================================================

    @property
    def entry_auto_date(self):
        self._ensure_section_built("backup")
        return self.backup_panel.entry_auto_date if self.backup_panel is not None else None

    @property
    def entry_auto_time(self):
        self._ensure_section_built("backup")
        return self.backup_panel.entry_auto_time if self.backup_panel is not None else None

    def _handle_save_auto_backup_settings(self):
        self._ensure_section_built("backup")
        if self.backup_panel is not None:
            return self.backup_panel._handle_save_auto_backup_settings()
        return None

    def refresh_auto_backup_status(self):
        if self.backup_panel is not None:
            self.backup_panel.refresh_auto_backup_status()

    # =========================================================================
    # Estado de alterações não salvas (proteção ao navegar/fechar)
    # =========================================================================

    def has_unsaved_visual_changes(self) -> bool:
        return sanitize_visual_settings(self.draft_settings) != sanitize_visual_settings(
            self._saved_snapshot
        )

    def confirm_discard_if_unsaved(self) -> bool:
        """
        Se o usuário aplicou ou editou personalizações sem salvar, permite salvar,
        descartar (revertendo a aparência para o último estado salvo) ou permanecer na tela.
        """
        if not self.has_unsaved_visual_changes() and not self._preview_applied_to_window:
            return True

        discard = ask_confirmation(
            self,
            "Alterações Visuais Não Salvas",
            "Existem alterações de personalização ainda não salvas.\n\n"
            "Deseja sair e descartar essas alterações (mantendo as configurações salvas anteriormente)?",
            kind="warning",
        )
        if not discard:
            return False

        # Reverte a janela para o último estado efetivamente salvo
        self.draft_settings = dict(self._saved_snapshot)
        if self._preview_applied_to_window:
            self._preview_applied_to_window = False
            if self.on_apply_settings:
                self.on_apply_settings(dict(self._saved_snapshot), False)
        return True

    # =========================================================================
    # Construção da Interface
    # =========================================================================

    def _build_ui(self):
        # 1. Cabeçalho superior
        self.header_card = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.header_card.pack(fill="x", padx=20, pady=(15, 10))

        header_left = ctk.CTkFrame(self.header_card, fg_color="transparent")
        header_left.pack(side="left", fill="x", expand=True, padx=16, pady=10)

        self.lbl_title = ctk.CTkLabel(
            header_left,
            text="⚙️ Configurações",
            font=get_ui_font(size_delta=5, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_title.pack(anchor="w")

        self.lbl_subtitle = ctk.CTkLabel(
            header_left,
            text="Personalize temas, cores, fontes e foto de perfil ou gerencie backups, dicionário e opções do sistema.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        self.lbl_subtitle.pack(anchor="w", pady=(2, 0))

        self.lbl_dirty_badge = ctk.CTkLabel(
            self.header_card,
            text="",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["warning"],
            anchor="e",
        )
        self.lbl_dirty_badge.pack(side="right", padx=16, pady=10)

        # 2. Área principal em 2 colunas (Menu de Categorias | Conteúdo)
        body = ctk.CTkFrame(self, fg_color="transparent")
        body.pack(fill="both", expand=True, padx=20, pady=(0, 8))
        body.grid_columnconfigure(0, weight=0)
        body.grid_columnconfigure(1, weight=1)
        body.grid_rowconfigure(0, weight=1)

        # 2.1 Barra lateral de categorias
        self.cat_sidebar = ctk.CTkFrame(
            body,
            width=235,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.cat_sidebar.grid(row=0, column=0, sticky="nsew", padx=(0, 14))
        self.cat_sidebar.grid_propagate(False)

        self._build_category_menu()

        # 2.2 Painel direito (rolável) contendo o Preview (nas abas de Personalização) + Conteúdo da Categoria
        self.right_scroll = ctk.CTkScrollableFrame(
            body,
            corner_radius=12,
            fg_color="transparent",
        )
        self.right_scroll.grid(row=0, column=1, sticky="nsew")

        # Painel de Pré-visualização Instantânea (exibido nas 4 categorias de Personalização)
        self._build_live_preview_card()

        # Cria os 6 containers vazios das categorias (conteúdo populado sob demanda via lazy loading)
        for key, _label, _grp in self.CATEGORIES:
            self._section_frames[key] = ctk.CTkFrame(self.right_scroll, fg_color="transparent")

        # 3. Barra inferior fixa com botões de ação
        self._build_footer_bar()

    def _ensure_section_built(self, section_key: str):
        """Constrói os widgets de uma categoria somente na primeira vez em que ela é exibida."""
        if section_key in self._built_sections:
            return
        self._built_sections.add(section_key)
        builders = {
            "appearance": self._build_section_appearance,
            "colors": self._build_section_colors,
            "fonts": self._build_section_fonts,
            "profile": self._build_section_profile,
            "backup": self._build_section_backup,
            "other": self._build_section_other,
        }
        builder = builders.get(section_key)
        if builder is not None:
            builder()
            if section_key in ("appearance", "colors", "fonts", "profile"):
                self._sync_controls_from_draft()

    def _build_category_menu(self):
        # Grupo 1: Personalização
        lbl_grp1 = ctk.CTkLabel(
            self.cat_sidebar,
            text="PERSONALIZAÇÃO",
            font=get_ui_font(size_delta=-2, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_grp1.pack(fill="x", padx=14, pady=(14, 6))

        for key, label, grp in self.CATEGORIES:
            if grp != "personalizacao":
                continue
            self._add_category_button(key, label)

        # Separador visual entre Personalização e Sistema & Dados
        sep = ctk.CTkFrame(
            self.cat_sidebar,
            height=1,
            fg_color=config.COLORS["border_dark"],
        )
        sep.pack(fill="x", padx=14, pady=12)

        # Grupo 2: Sistema & Dados
        lbl_grp2 = ctk.CTkLabel(
            self.cat_sidebar,
            text="SISTEMA & DADOS",
            font=get_ui_font(size_delta=-2, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_grp2.pack(fill="x", padx=14, pady=(0, 6))

        for key, label, grp in self.CATEGORIES:
            if grp != "sistema":
                continue
            self._add_category_button(key, label)

    def _add_category_button(self, key: str, label: str):
        btn = ctk.CTkButton(
            self.cat_sidebar,
            text=label,
            height=38,
            corner_radius=8,
            anchor="w",
            font=get_menu_font(),
            fg_color="transparent",
            hover_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            command=lambda k=key: self.select_section(k),
        )
        btn.pack(fill="x", padx=10, pady=2)
        self._cat_buttons[key] = btn

    # =========================================================================
    # Painel de Pré-visualização Instantânea (Live Mockup)
    # =========================================================================

    def _build_live_preview_card(self):
        self.preview_card = ctk.CTkFrame(
            self.right_scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.preview_card._skip_global_font = True
        # Empacotado dinamicamente em select_section apenas para abas de Personalização

        top_row = ctk.CTkFrame(self.preview_card, fg_color="transparent")
        top_row.pack(fill="x", padx=16, pady=(12, 8))

        self.lbl_preview_title = ctk.CTkLabel(
            top_row,
            text="👁️ Pré-visualização da Aparência",
            font=get_ui_font(size_delta=1, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_preview_title.pack(side="left")

        self.lbl_preview_hint = ctk.CTkLabel(
            top_row,
            text="Atualiza instantaneamente antes de aplicar ou salvar",
            font=get_ui_font(size_delta=-2),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_preview_hint.pack(side="right")

        # Mini janela simulada (fundo, menu lateral, painel, botões, borda, texto e nota)
        self.pv_window = ctk.CTkFrame(self.preview_card, corner_radius=10, border_width=1)
        self.pv_window.pack(fill="x", padx=16, pady=(0, 14))
        self.pv_window.grid_columnconfigure(0, weight=0)
        self.pv_window.grid_columnconfigure(1, weight=1)

        # Mini menu lateral
        self.pv_menu = ctk.CTkFrame(self.pv_window, width=165, corner_radius=8, border_width=1)
        self.pv_menu.grid(row=0, column=0, sticky="nsew", padx=(8, 6), pady=8)
        self.pv_menu.grid_propagate(False)

        pv_user_row = ctk.CTkFrame(self.pv_menu, fg_color="transparent")
        pv_user_row.pack(fill="x", padx=8, pady=(8, 6))

        self.pv_avatar_lbl = ctk.CTkLabel(pv_user_row, text="")
        self.pv_avatar_lbl.pack(side="left", padx=(0, 6))

        self.pv_user_lbl = ctk.CTkLabel(
            pv_user_row,
            text=self.current_user.full_name[:16],
            anchor="w",
        )
        self.pv_user_lbl.pack(side="left", fill="x", expand=True)

        self.pv_nav_active = ctk.CTkLabel(
            self.pv_menu,
            text="📝 Diário do Dia",
            corner_radius=6,
            height=28,
            anchor="w",
            padx=8,
        )
        self.pv_nav_active.pack(fill="x", padx=8, pady=(2, 4))

        self.pv_nav_inactive = ctk.CTkLabel(
            self.pv_menu,
            text="⚙️ Configurações",
            corner_radius=6,
            height=26,
            anchor="w",
            padx=8,
            fg_color="transparent",
        )
        self.pv_nav_inactive.pack(fill="x", padx=8, pady=(0, 8))

        # Mini painel de conteúdo e anotação
        self.pv_panel = ctk.CTkFrame(self.pv_window, corner_radius=8, border_width=1)
        self.pv_panel.grid(row=0, column=1, sticky="nsew", padx=(0, 8), pady=8)

        pv_header = ctk.CTkFrame(self.pv_panel, fg_color="transparent")
        pv_header.pack(fill="x", padx=12, pady=(10, 4))

        self.pv_heading = ctk.CTkLabel(
            pv_header,
            text="Exemplo de Painel e Botões",
            anchor="w",
        )
        self.pv_heading.pack(side="left")

        self.pv_btn_primary = ctk.CTkLabel(
            pv_header,
            text="Salvar",
            corner_radius=6,
            padx=10,
            pady=4,
        )
        self.pv_btn_primary.pack(side="right", padx=(6, 0))

        self.pv_btn_secondary = ctk.CTkLabel(
            pv_header,
            text="Ação",
            corner_radius=6,
            padx=10,
            pady=4,
        )
        self.pv_btn_secondary.pack(side="right")

        self.pv_divider = ctk.CTkFrame(self.pv_panel, height=1)
        self.pv_divider.pack(fill="x", padx=12, pady=(4, 6))

        pv_note_row = ctk.CTkFrame(self.pv_panel, fg_color="transparent")
        pv_note_row.pack(fill="x", padx=12, pady=(0, 10))

        self.pv_note_text = ctk.CTkLabel(
            pv_note_row,
            text="Anotação de exemplo com a fonte escolhida  ",
            anchor="w",
        )
        self.pv_note_text.pack(side="left")

        self.pv_selection_sample = ctk.CTkLabel(
            pv_note_row,
            text=" texto selecionado ",
            corner_radius=4,
            padx=4,
        )
        self.pv_selection_sample.pack(side="left")

    def _update_live_preview(self):
        """Atualiza todas as cores, fontes e avatar do painel de pré-visualização instantânea."""
        d = sanitize_visual_settings(self.draft_settings)
        bg = d["cor_fundo"]
        panel = d["cor_painel"]
        menu = d["cor_menu"]
        btn_bg = d["cor_botao"]
        txt = d["cor_texto"]
        accent = d["cor_destaque"]
        border = d["cor_borda"]

        accent_fg = contrast_text_color(accent)
        btn_fg = contrast_text_color(btn_bg)
        menu_fg = contrast_text_color(menu)

        ui_fam = d["fonte_geral"]
        ui_sz = int(d["tamanho_fonte"])
        ui_wt = d["estilo_fonte_geral"]
        menu_sz = int(d["tamanho_fonte_menu"])
        note_fam = d["fonte_anotacao"]
        note_sz = int(d["tamanho_fonte_anotacao"])
        note_wt = d["estilo_fonte_anotacao"]

        try:
            self.pv_window.configure(fg_color=bg, border_color=border)
            self.pv_menu.configure(fg_color=menu, border_color=border)
            self.pv_panel.configure(fg_color=panel, border_color=border)
            self.pv_divider.configure(fg_color=border)

            self.pv_user_lbl.configure(
                text_color=menu_fg,
                font=ctk.CTkFont(family=ui_fam, size=max(10, ui_sz - 1), weight="bold"),
            )
            self.pv_nav_active.configure(
                fg_color=accent,
                text_color=accent_fg,
                font=ctk.CTkFont(family=ui_fam, size=min(16, menu_sz), weight="bold"),
            )
            self.pv_nav_inactive.configure(
                text_color=menu_fg,
                font=ctk.CTkFont(family=ui_fam, size=min(16, menu_sz), weight=ui_wt),
            )

            self.pv_heading.configure(
                text_color=txt,
                font=ctk.CTkFont(family=ui_fam, size=min(20, ui_sz + 1), weight="bold"),
            )
            self.pv_btn_primary.configure(
                fg_color=accent,
                text_color=accent_fg,
                font=ctk.CTkFont(family=ui_fam, size=min(16, menu_sz), weight="bold"),
            )
            self.pv_btn_secondary.configure(
                fg_color=btn_bg,
                text_color=btn_fg,
                font=ctk.CTkFont(family=ui_fam, size=min(16, menu_sz), weight=ui_wt),
            )
            self.pv_note_text.configure(
                text_color=txt,
                font=ctk.CTkFont(family=note_fam, size=min(22, note_sz), weight=note_wt),
            )
            self.pv_selection_sample.configure(
                fg_color=accent,
                text_color=accent_fg,
                font=ctk.CTkFont(family=note_fam, size=min(22, note_sz), weight=note_wt),
            )

            # Mini avatar na prévia
            avatar_img, _ = load_profile_avatar_ctk_image(
                d["foto_perfil"],
                full_name=self.current_user.full_name,
                size=30,
                accent_hex=accent,
            )
            self._preview_avatar_img = avatar_img
            self.pv_avatar_lbl.configure(image=avatar_img, text="")
        except Exception:
            pass

        self._update_dirty_indicator()

    def _update_dirty_indicator(self):
        try:
            if self._preview_applied_to_window and self.has_unsaved_visual_changes():
                self.lbl_dirty_badge.configure(
                    text="👁️ Pré-visualização ativa — clique em Salvar ou Cancelar",
                    text_color=config.COLORS["warning"],
                )
            elif self.has_unsaved_visual_changes():
                self.lbl_dirty_badge.configure(
                    text="● Alterações não salvas",
                    text_color=config.COLORS["warning"],
                )
            else:
                self.lbl_dirty_badge.configure(text="")
        except Exception:
            pass

    # =========================================================================
    # Categoria 1: Aparência e Temas (11 temas)
    # =========================================================================

    def _build_section_appearance(self):
        frame = self._section_frames["appearance"]

        card = ctk.CTkFrame(
            frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", pady=(0, 12))

        top = ctk.CTkFrame(card, fg_color="transparent")
        top.pack(fill="x", padx=18, pady=(14, 8))

        ctk.CTkLabel(
            top,
            text="🎨 Aparência e Temas",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left")

        theme_labels = [THEME_PRESETS[k]["label"] for k in THEME_KEYS_ORDER]
        self.combo_theme = ctk.CTkOptionMenu(
            top,
            values=theme_labels,
            width=195,
            height=34,
            corner_radius=8,
            font=get_ui_font(weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            button_color=config.COLORS["primary"],
            button_hover_color=config.COLORS["primary_hover"],
            text_color=config.COLORS["button_text"],
            command=self._on_theme_dropdown_selected,
        )
        self.combo_theme.pack(side="right")

        ctk.CTkLabel(
            card,
            text="Escolha um dos 11 temas disponíveis. Ao selecionar um tema pronto, todas as cores são harmonizadas automaticamente — você também pode ajustá-las livremente na aba 'Cores Personalizadas'.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=720,
            justify="left",
        ).pack(anchor="w", padx=18, pady=(0, 12))

        grid_box = ctk.CTkFrame(card, fg_color="transparent")
        grid_box.pack(fill="x", padx=14, pady=(0, 16))
        cols = 3
        for c in range(cols):
            grid_box.grid_columnconfigure(c, weight=1)

        for idx, key in enumerate(THEME_KEYS_ORDER):
            meta = THEME_PRESETS[key]
            r, c = divmod(idx, cols)

            tcard = ctk.CTkFrame(
                grid_box,
                corner_radius=10,
                fg_color=config.COLORS["sidebar"],
                border_width=2,
                border_color=config.COLORS["border_dark"],
                cursor="hand2",
            )
            tcard.grid(row=r, column=c, sticky="nsew", padx=5, pady=5)
            self._theme_cards[key] = tcard

            # Mini barra de amostras da paleta (tk.Frame leve para evitar 55 Canvas CustomTkinter extras)
            swatch_row = ctk.CTkFrame(tcard, fg_color="transparent")
            swatch_row.pack(fill="x", padx=10, pady=(10, 6))
            for col_key in ("cor_fundo", "cor_menu", "cor_painel", "cor_botao", "cor_destaque"):
                sw = tk.Frame(
                    swatch_row,
                    width=24,
                    height=18,
                    bg=meta[col_key],
                    highlightthickness=1,
                    highlightbackground=meta["cor_borda"],
                    bd=0,
                    cursor="hand2",
                )
                sw.pack_propagate(False)
                sw.pack(side="left", padx=2)
                sw.bind("<Button-1>", lambda _e, k=key: self.select_theme(k))

            lbl_name = ctk.CTkLabel(
                tcard,
                text=meta["label"],
                font=get_ui_font(weight="bold"),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            )
            lbl_name.pack(fill="x", padx=12, pady=(0, 10))

            for w in (tcard, swatch_row, lbl_name):
                w.bind("<Button-1>", lambda _e, k=key: self.select_theme(k))

    def _on_theme_dropdown_selected(self, label_text: str):
        if self._suppress_events:
            return
        key = THEME_LABEL_TO_KEY.get(label_text, normalize_theme_key(label_text))
        self.select_theme(key)

    def select_theme(self, theme_key: str):
        """Seleciona um tema (carregando sua paleta quando não for 'personalizado')."""
        key = normalize_theme_key(theme_key)
        self.draft_settings["tema"] = key
        if key != "personalizado":
            preset = get_theme_preset(key)
            for col_key, _, _ in COLOR_FIELD_SPECS:
                self.draft_settings[col_key] = preset[col_key]
        self._sync_controls_from_draft()

    # =========================================================================
    # Categoria 2: Cores Personalizadas (7 cores individuais)
    # =========================================================================

    def _build_section_colors(self):
        frame = self._section_frames["colors"]

        card = ctk.CTkFrame(
            frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", pady=(0, 12))

        ctk.CTkLabel(
            card,
            text="🖌️ Cores Personalizadas",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(anchor="w", padx=18, pady=(14, 4))

        ctk.CTkLabel(
            card,
            text="Personalize individualmente cada elemento da interface usando o seletor de cores ou digitando o código hexadecimal (#RRGGBB). Qualquer ajuste manual ativa automaticamente o tema 'Personalizado'.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=720,
            justify="left",
        ).pack(anchor="w", padx=18, pady=(0, 12))

        for field_key, title, desc in COLOR_FIELD_SPECS:
            row = ctk.CTkFrame(
                card,
                corner_radius=8,
                fg_color=config.COLORS["sidebar"],
                border_width=1,
                border_color=config.COLORS["border_dark"],
            )
            row.pack(fill="x", padx=16, pady=4)

            info = ctk.CTkFrame(row, fg_color="transparent")
            info.pack(side="left", fill="x", expand=True, padx=12, pady=8)

            ctk.CTkLabel(
                info,
                text=title,
                font=get_ui_font(weight="bold"),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            ).pack(anchor="w")

            ctk.CTkLabel(
                info,
                text=desc,
                font=get_ui_font(size_delta=-2),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            ).pack(anchor="w")

            controls = ctk.CTkFrame(row, fg_color="transparent")
            controls.pack(side="right", padx=12, pady=8)

            swatch = ctk.CTkButton(
                controls,
                text="",
                width=36,
                height=32,
                corner_radius=6,
                border_width=1,
                border_color=config.COLORS["border_dark"],
                fg_color=self.draft_settings[field_key],
                hover_color=self.draft_settings[field_key],
                command=lambda fk=field_key, ttl=title: self._pick_color(fk, ttl),
            )
            swatch.pack(side="left", padx=(0, 8))
            self._color_swatches[field_key] = swatch

            entry = ctk.CTkEntry(
                controls,
                width=96,
                height=32,
                corner_radius=6,
                font=ctk.CTkFont(family="Consolas", size=12, weight="bold"),
            )
            entry.pack(side="left", padx=(0, 8))
            entry.bind("<FocusOut>", lambda _e, fk=field_key: self._on_color_entry_commit(fk))
            entry.bind("<Return>", lambda _e, fk=field_key: self._on_color_entry_commit(fk))
            self._color_entries[field_key] = entry

            btn_pick = ctk.CTkButton(
                controls,
                text="🎨 Escolher",
                width=96,
                height=32,
                corner_radius=6,
                font=get_ui_font(size_delta=-1, weight="bold"),
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["primary"],
                text_color=config.COLORS["button_text"],
                command=lambda fk=field_key, ttl=title: self._pick_color(fk, ttl),
            )
            btn_pick.pack(side="left")

        self.lbl_contrast_warning = ctk.CTkLabel(
            card,
            text="",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["warning"],
            anchor="w",
        )
        self.lbl_contrast_warning.pack(fill="x", padx=18, pady=(8, 12))

    def _pick_color(self, field_key: str, title: str):
        initial = self.draft_settings.get(field_key, "#FFFFFF")
        try:
            _, hex_val = colorchooser.askcolor(color=initial, title=f"Escolher {title}", parent=self)
        except Exception:
            hex_val = None
        if hex_val:
            self.set_custom_color(field_key, hex_val)

    def _on_color_entry_commit(self, field_key: str):
        if self._suppress_events:
            return
        entry = self._color_entries.get(field_key)
        if entry is None:
            return
        raw = entry.get().strip()
        if not raw.startswith("#") and len(raw) == 6:
            raw = "#" + raw
        if is_valid_hex_color(raw):
            self.set_custom_color(field_key, raw)
        else:
            # Restaura o valor válido anterior no campo sem quebrar
            self._suppress_events = True
            try:
                entry.delete(0, "end")
                entry.insert(0, self.draft_settings[field_key])
            finally:
                self._suppress_events = False

    def set_custom_color(self, field_key: str, hex_value: str):
        """Atualiza uma cor individual e marca o tema como 'personalizado'."""
        norm = normalize_hex_color(hex_value, self.draft_settings.get(field_key, "#FFFFFF"))
        self.draft_settings[field_key] = norm
        self.draft_settings["tema"] = "personalizado"
        self._sync_controls_from_draft()

    def _check_contrast_hint(self):
        try:
            panel = self.draft_settings["cor_painel"]
            text = self.draft_settings["cor_texto"]
            if is_dark_color(panel) == is_dark_color(text):
                self.lbl_contrast_warning.configure(
                    text="⚠️ Dica de legibilidade: a cor dos textos está muito próxima da cor dos painéis. Ajuste uma delas para melhor contraste."
                )
            else:
                self.lbl_contrast_warning.configure(text="")
        except Exception:
            pass

    # =========================================================================
    # Categoria 3: Fontes e Textos
    # =========================================================================

    def _build_section_fonts(self):
        frame = self._section_frames["fonts"]
        sys_fonts = self._get_system_fonts()

        card = ctk.CTkFrame(
            frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", pady=(0, 12))

        ctk.CTkLabel(
            card,
            text="🔤 Fontes e Textos",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(anchor="w", padx=18, pady=(14, 4))

        ctk.CTkLabel(
            card,
            text=f"Selecione entre as {len(sys_fonts)} fontes instaladas no Windows. As alterações podem ser pré-visualizadas acima e aplicadas imediatamente com o botão 'Aplicar'.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=720,
            justify="left",
        ).pack(anchor="w", padx=18, pady=(0, 12))

        # Filtro rápido de fontes instaladas
        filter_row = ctk.CTkFrame(card, fg_color="transparent")
        filter_row.pack(fill="x", padx=18, pady=(0, 10))
        ctk.CTkLabel(
            filter_row,
            text="🔍 Filtrar fontes do computador:",
            font=get_ui_font(size_delta=-1, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left", padx=(0, 8))

        self.entry_font_filter = ctk.CTkEntry(
            filter_row,
            width=240,
            height=32,
            corner_radius=8,
            placeholder_text="Ex: Segoe, Arial, Calibri, Verdana...",
            font=get_ui_font(size_delta=-1),
        )
        self.entry_font_filter.pack(side="left")
        self.entry_font_filter.bind("<KeyRelease>", lambda _e: self._filter_font_combos())

        # --- Bloco 1: Fonte Geral do Aplicativo ---
        box_ui = ctk.CTkFrame(
            card,
            corner_radius=10,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        box_ui.pack(fill="x", padx=16, pady=(0, 10))

        ctk.CTkLabel(
            box_ui,
            text="🖥️ Fonte Geral do Aplicativo",
            font=get_ui_font(weight="bold"),
            text_color=config.COLORS["primary"],
        ).pack(anchor="w", padx=14, pady=(10, 6))

        ui_row = ctk.CTkFrame(box_ui, fg_color="transparent")
        ui_row.pack(fill="x", padx=14, pady=(0, 12))

        ctk.CTkLabel(ui_row, text="Família:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.combo_ui_font = ctk.CTkComboBox(
            ui_row,
            values=sys_fonts,
            width=220,
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed("fonte_geral", val),
        )
        self.combo_ui_font.pack(side="left", padx=(0, 14))

        ctk.CTkLabel(ui_row, text="Tamanho:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.combo_ui_size = ctk.CTkOptionMenu(
            ui_row,
            values=[str(s) for s in range(9, 23)],
            width=72,
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed("tamanho_fonte", int(val)),
        )
        self.combo_ui_size.pack(side="left", padx=(0, 14))

        ctk.CTkLabel(ui_row, text="Estilo:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.seg_ui_style = ctk.CTkSegmentedButton(
            ui_row,
            values=["Normal", "Negrito"],
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed(
                "estilo_fonte_geral", "bold" if val == "Negrito" else "normal"
            ),
        )
        self.seg_ui_style.pack(side="left")

        # --- Bloco 2: Fonte da Área de Anotações ---
        box_note = ctk.CTkFrame(
            card,
            corner_radius=10,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        box_note.pack(fill="x", padx=16, pady=(0, 10))

        ctk.CTkLabel(
            box_note,
            text="📝 Fonte da Área de Anotações",
            font=get_ui_font(weight="bold"),
            text_color=config.COLORS["primary"],
        ).pack(anchor="w", padx=14, pady=(10, 6))

        note_row = ctk.CTkFrame(box_note, fg_color="transparent")
        note_row.pack(fill="x", padx=14, pady=(0, 12))

        ctk.CTkLabel(note_row, text="Família:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.combo_note_font = ctk.CTkComboBox(
            note_row,
            values=sys_fonts,
            width=220,
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed("fonte_anotacao", val),
        )
        self.combo_note_font.pack(side="left", padx=(0, 14))

        ctk.CTkLabel(note_row, text="Tamanho:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.combo_note_size = ctk.CTkOptionMenu(
            note_row,
            values=[str(s) for s in [10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32]],
            width=72,
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed("tamanho_fonte_anotacao", int(val)),
        )
        self.combo_note_size.pack(side="left", padx=(0, 14))

        ctk.CTkLabel(note_row, text="Estilo:", font=get_ui_font(size_delta=-1), text_color=config.COLORS["text_dark"]).pack(side="left", padx=(0, 6))
        self.seg_note_style = ctk.CTkSegmentedButton(
            note_row,
            values=["Normal", "Negrito"],
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed(
                "estilo_fonte_anotacao", "bold" if val == "Negrito" else "normal"
            ),
        )
        self.seg_note_style.pack(side="left")

        # --- Bloco 3: Tamanho dos Menus e Botões ---
        box_menu = ctk.CTkFrame(
            card,
            corner_radius=10,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        box_menu.pack(fill="x", padx=16, pady=(0, 16))

        menu_row = ctk.CTkFrame(box_menu, fg_color="transparent")
        menu_row.pack(fill="x", padx=14, pady=12)

        ctk.CTkLabel(
            menu_row,
            text="🧭 Tamanho dos Menus e Botões:",
            font=get_ui_font(weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left", padx=(0, 10))

        self.combo_menu_size = ctk.CTkOptionMenu(
            menu_row,
            values=[str(s) for s in range(10, 21)],
            width=78,
            height=32,
            corner_radius=8,
            command=lambda val: self._on_font_field_changed("tamanho_fonte_menu", int(val)),
        )
        self.combo_menu_size.pack(side="left", padx=(0, 12))

        ctk.CTkLabel(
            menu_row,
            text="Ajusta o tamanho da tipografia dos itens da barra lateral e botões de navegação.",
            font=get_ui_font(size_delta=-2),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left")

    def _filter_font_combos(self):
        sys_fonts = self._get_system_fonts()
        query = self.entry_font_filter.get().strip().lower()
        filtered = (
            [f for f in sys_fonts if query in f.lower()]
            if query
            else list(sys_fonts)
        )
        if not filtered:
            filtered = ["Segoe UI"]
        for combo, key in ((self.combo_ui_font, "fonte_geral"), (self.combo_note_font, "fonte_anotacao")):
            cur = self.draft_settings.get(key, "Segoe UI")
            vals = filtered if cur in filtered else [cur] + filtered
            combo.configure(values=vals)
            combo.set(cur)

    def _on_font_field_changed(self, key: str, value: Any):
        if self._suppress_events:
            return
        self.draft_settings[key] = value
        # Mantém os seletores sincronizados caso o valor seja alterado programaticamente
        self._suppress_events = True
        try:
            if key == "fonte_geral" and hasattr(self, "combo_ui_font"):
                if self.combo_ui_font.get() != str(value):
                    self.combo_ui_font.set(str(value))
            elif key == "fonte_anotacao" and hasattr(self, "combo_note_font"):
                if self.combo_note_font.get() != str(value):
                    self.combo_note_font.set(str(value))
            elif key == "tamanho_fonte" and hasattr(self, "combo_ui_size"):
                self.combo_ui_size.set(str(value))
            elif key == "tamanho_fonte_anotacao" and hasattr(self, "combo_note_size"):
                self.combo_note_size.set(str(value))
            elif key == "tamanho_fonte_menu" and hasattr(self, "combo_menu_size"):
                self.combo_menu_size.set(str(value))
            elif key == "estilo_fonte_geral" and hasattr(self, "seg_ui_style"):
                self.seg_ui_style.set("Negrito" if value == "bold" else "Normal")
            elif key == "estilo_fonte_anotacao" and hasattr(self, "seg_note_style"):
                self.seg_note_style.set("Negrito" if value == "bold" else "Normal")
        finally:
            self._suppress_events = False
        self._update_live_preview()

    # =========================================================================
    # Categoria 4: Foto de Perfil
    # =========================================================================

    def _build_section_profile(self):
        frame = self._section_frames["profile"]

        card = ctk.CTkFrame(
            frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card.pack(fill="x", pady=(0, 12))

        ctk.CTkLabel(
            card,
            text="🖼️ Foto de Perfil",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(anchor="w", padx=18, pady=(14, 4))

        ctk.CTkLabel(
            card,
            text="Adicione ou substitua sua foto de perfil exibida na área de identificação do usuário. "
                 "Formatos aceitos: JPG, JPEG e PNG. O sistema armazena apenas o caminho da imagem, evitando duplicação de arquivos.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=720,
            justify="left",
        ).pack(anchor="w", padx=18, pady=(0, 14))

        content_row = ctk.CTkFrame(
            card,
            corner_radius=10,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        content_row.pack(fill="x", padx=18, pady=(0, 18))

        self.lbl_profile_preview = ctk.CTkLabel(content_row, text="")
        self.lbl_profile_preview.pack(side="left", padx=20, pady=18)

        right_info = ctk.CTkFrame(content_row, fg_color="transparent")
        right_info.pack(side="left", fill="both", expand=True, padx=(4, 18), pady=18)

        self.lbl_profile_user = ctk.CTkLabel(
            right_info,
            text=f"{self.current_user.full_name} (@{self.current_user.username})",
            font=get_ui_font(size_delta=2, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_profile_user.pack(anchor="w", pady=(0, 4))

        self.lbl_profile_path = ctk.CTkLabel(
            right_info,
            text="Avatar padrão ativo (nenhuma foto selecionada)",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=460,
            justify="left",
            anchor="w",
        )
        self.lbl_profile_path.pack(anchor="w", pady=(0, 12))

        btns = ctk.CTkFrame(right_info, fg_color="transparent")
        btns.pack(anchor="w")

        self.btn_choose_photo = ctk.CTkButton(
            btns,
            text="📷 Selecionar / Substituir Foto...",
            height=36,
            corner_radius=8,
            font=get_ui_font(weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_select_profile_photo,
        )
        self.btn_choose_photo.pack(side="left", padx=(0, 10))

        self.btn_remove_photo = ctk.CTkButton(
            btns,
            text="🗑️ Remover Foto (Avatar Padrão)",
            height=36,
            corner_radius=8,
            font=get_ui_font(weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._handle_remove_profile_photo,
        )
        self.btn_remove_photo.pack(side="left")

    def _handle_select_profile_photo(self):
        chosen = filedialog.askopenfilename(
            parent=self,
            title="Selecionar Foto de Perfil",
            filetypes=[
                ("Imagens suportadas (JPG, JPEG, PNG)", "*.jpg;*.jpeg;*.png"),
                ("JPEG", "*.jpg;*.jpeg"),
                ("PNG", "*.png"),
            ],
        )
        if not chosen:
            return
        self.set_profile_photo_path(chosen)

    def set_profile_photo_path(self, file_path: str) -> Tuple[bool, str]:
        """Valida e define uma nova foto de perfil no rascunho atual, atualizando as prévias."""
        ok, err = validate_profile_photo_path(file_path)
        if not ok:
            show_message(self, "Imagem Inválida", err, kind="warning")
            return False, err
        self.draft_settings["foto_perfil"] = os.path.normpath(file_path) if file_path else ""
        self._sync_profile_preview()
        self._update_live_preview()
        return True, ""

    def _handle_remove_profile_photo(self):
        self.draft_settings["foto_perfil"] = ""
        self._sync_profile_preview()
        self._update_live_preview()

    def _sync_profile_preview(self):
        if not hasattr(self, "lbl_profile_preview"):
            return
        photo_path = self.draft_settings.get("foto_perfil", "")
        accent = self.draft_settings.get("cor_destaque", "#2563EB")
        avatar_img, from_photo = load_profile_avatar_ctk_image(
            photo_path,
            full_name=self.current_user.full_name,
            size=116,
            accent_hex=accent,
        )
        self._profile_avatar_img = avatar_img
        self.lbl_profile_preview.configure(image=avatar_img, text="")

        if photo_path and from_photo:
            self.lbl_profile_path.configure(
                text=f"📁 Arquivo vinculado: {photo_path}",
                text_color=config.COLORS["text_muted"],
            )
            self.btn_remove_photo.configure(state="normal")
        elif photo_path and not from_photo:
            self.lbl_profile_path.configure(
                text=f"⚠️ Arquivo não encontrado ou inválido: {photo_path}\nExibindo avatar padrão automaticamente.",
                text_color=config.COLORS["warning"],
            )
            self.btn_remove_photo.configure(state="normal")
        else:
            self.lbl_profile_path.configure(
                text="Avatar padrão ativo (nenhuma foto personalizada selecionada).",
                text_color=config.COLORS["text_muted"],
            )
            self.btn_remove_photo.configure(state="disabled")

    # =========================================================================
    # Categoria 5: Backup e Restauração (reutiliza BackupView sem duplicação)
    # =========================================================================

    def _build_section_backup(self):
        frame = self._section_frames["backup"]

        self.backup_panel = BackupView(
            frame,
            current_user=self.current_user,
            backup_service=self.backup_service,
            diary_service=self.diary_service,
            spell_service=self.spell_service,
            on_data_restored=self.on_data_restored,
            embedded=True,
            sections=("backup", "restore", "export"),
        )
        self.backup_panel.pack(fill="both", expand=True)

    # =========================================================================
    # Categoria 6: Outras Configurações já existentes
    # =========================================================================

    def _build_section_other(self):
        frame = self._section_frames["other"]

        # Dicionário Personalizado do Corretor Ortográfico (reutiliza BackupView)
        self.dictionary_panel = BackupView(
            frame,
            current_user=self.current_user,
            backup_service=self.backup_service,
            diary_service=self.diary_service,
            spell_service=self.spell_service,
            on_data_restored=self.on_data_restored,
            embedded=True,
            sections=("dictionary",),
        )
        self.dictionary_panel.pack(fill="x")

        # Card de Conta, Segurança e Recursos do Sistema
        card_sys = ctk.CTkFrame(
            frame,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        card_sys.pack(fill="x", pady=(0, 15))

        ctk.CTkLabel(
            card_sys,
            text="🔐 Conta, Segurança e Sistema",
            font=get_ui_font(size_delta=3, weight="bold"),
            text_color=config.COLORS["primary"],
        ).pack(anchor="w", padx=20, pady=(15, 6))

        ctk.CTkLabel(
            card_sys,
            text="Acesse rapidamente as demais configurações de conta, atalhos de teclado, histórico de novidades e verificação de atualizações do aplicativo.",
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=720,
            justify="left",
        ).pack(anchor="w", padx=20, pady=(0, 12))

        actions = ctk.CTkFrame(card_sys, fg_color="transparent")
        actions.pack(fill="x", padx=20, pady=(0, 14))

        shortcuts_specs = [
            ("🔑 Alterar Minha Senha", self.on_open_change_password),
            ("🪪 Cadastrar / Gerenciar CPF", self.on_open_register_cpf),
            ("⌨ Atalhos do Sistema", self.on_open_shortcuts),
            ("✨ Novidades da Versão", self.on_open_whats_new),
            ("🔄 Verificar Atualizações", self.on_check_updates),
        ]
        for idx, (lbl, cb) in enumerate(shortcuts_specs):
            btn = ctk.CTkButton(
                actions,
                text=lbl,
                height=34,
                corner_radius=8,
                font=get_ui_font(size_delta=-1, weight="bold"),
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["primary"],
                text_color=config.COLORS["button_text"],
                state="normal" if cb is not None else "disabled",
                command=cb if cb is not None else (lambda: None),
            )
            r, c = divmod(idx, 3)
            btn.grid(row=r, column=c, sticky="ew", padx=4, pady=4)
        for c in range(3):
            actions.grid_columnconfigure(c, weight=1)

        info_box = ctk.CTkFrame(
            card_sys,
            corner_radius=8,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        info_box.pack(fill="x", padx=20, pady=(0, 18))

        ctk.CTkLabel(
            info_box,
            text=(
                f"Aplicativo: {config.APP_NAME} v{config.APP_VERSION}\n"
                f"Banco de dados SQLite: {self.settings_service.db_path}"
            ),
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            justify="left",
            anchor="w",
        ).pack(fill="x", padx=12, pady=10)

    # =========================================================================
    # Barra Inferior de Botões (Pré-visualizar, Aplicar, Salvar, Restaurar, Cancelar)
    # =========================================================================

    def _build_footer_bar(self):
        self.footer_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.footer_bar.pack(fill="x", padx=20, pady=(0, 14))

        self.btn_restore_defaults = ctk.CTkButton(
            self.footer_bar,
            text="↩️ Restaurar Padrão",
            height=36,
            corner_radius=8,
            font=get_menu_font(size_delta=-1),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["warning"],
            text_color=config.COLORS["button_text"],
            command=self._handle_restore_defaults,
        )
        self.btn_restore_defaults.pack(side="left", padx=(14, 8), pady=10)

        self.btn_preview = ctk.CTkButton(
            self.footer_bar,
            text="👁️ Pré-visualizar",
            height=36,
            corner_radius=8,
            font=get_menu_font(size_delta=-1),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._handle_preview,
        )
        self.btn_preview.pack(side="left", padx=(0, 8), pady=10)

        self.btn_save = ctk.CTkButton(
            self.footer_bar,
            text="💾 Salvar Configurações",
            height=36,
            corner_radius=8,
            font=get_menu_font(size_delta=-1),
            fg_color=config.COLORS["success"],
            hover_color=config.COLORS["success_hover"],
            text_color="#FFFFFF",
            command=self._handle_save,
        )
        self.btn_save.pack(side="right", padx=(8, 14), pady=10)

        self.btn_apply = ctk.CTkButton(
            self.footer_bar,
            text="✅ Aplicar",
            height=36,
            corner_radius=8,
            font=get_menu_font(size_delta=-1),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_apply,
        )
        self.btn_apply.pack(side="right", padx=(8, 0), pady=10)

        self.btn_cancel = ctk.CTkButton(
            self.footer_bar,
            text="✖️ Cancelar",
            height=36,
            corner_radius=8,
            font=get_menu_font(size_delta=-1),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._handle_cancel,
        )
        self.btn_cancel.pack(side="right", padx=(8, 0), pady=10)

    # =========================================================================
    # Sincronização de Controles e Navegação entre Categorias
    # =========================================================================

    def select_section(self, section_key: str):
        if section_key not in self._section_frames:
            section_key = "appearance"
        self.active_section = section_key
        self._ensure_section_built(section_key)

        # Destaca categoria ativa no menu lateral
        for k, btn in self._cat_buttons.items():
            if k == section_key:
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

        # Exibe preview nas 4 categorias de personalização
        self.preview_card.pack_forget()
        for fr in self._section_frames.values():
            fr.pack_forget()

        is_personalization = section_key in ("appearance", "colors", "fonts", "profile")
        if is_personalization:
            self.preview_card.pack(fill="x", pady=(0, 12))
            self._update_live_preview()

        self._section_frames[section_key].pack(fill="both", expand=True)

        # Rola para o topo do painel direito ao trocar de categoria
        try:
            self.right_scroll._parent_canvas.yview_moveto(0.0)
        except Exception:
            pass

    def _sync_controls_from_draft(self):
        self._suppress_events = True
        try:
            d = sanitize_visual_settings(self.draft_settings)
            self.draft_settings = d
            tema_key = d["tema"]
            tema_label = THEME_PRESETS.get(tema_key, THEME_PRESETS["claro"])["label"]

            if hasattr(self, "combo_theme"):
                self.combo_theme.set(tema_label)

            # Destaca o card do tema selecionado
            for k, tcard in self._theme_cards.items():
                if k == tema_key:
                    tcard.configure(border_color=config.COLORS["primary"], border_width=3)
                else:
                    tcard.configure(border_color=config.COLORS["border_dark"], border_width=1)

            # Atualiza swatches e entradas hexadecimais das 7 cores
            for field_key, _, _ in COLOR_FIELD_SPECS:
                hex_c = d[field_key]
                sw = self._color_swatches.get(field_key)
                if sw is not None:
                    sw.configure(fg_color=hex_c, hover_color=shift_color(hex_c, -0.08))
                ent = self._color_entries.get(field_key)
                if ent is not None:
                    ent.delete(0, "end")
                    ent.insert(0, hex_c)

            self._check_contrast_hint()

            # Atualiza seletores de fonte (se a seção já estiver construída)
            if hasattr(self, "combo_ui_font"):
                sys_fonts = self._get_system_fonts()
                if d["fonte_geral"] not in sys_fonts:
                    sys_fonts.insert(0, d["fonte_geral"])
                    self.combo_ui_font.configure(values=sys_fonts)
                self.combo_ui_font.set(d["fonte_geral"])
            if hasattr(self, "combo_ui_size"):
                self.combo_ui_size.set(str(d["tamanho_fonte"]))
            if hasattr(self, "seg_ui_style"):
                self.seg_ui_style.set("Negrito" if d["estilo_fonte_geral"] == "bold" else "Normal")

            if hasattr(self, "combo_note_font"):
                sys_fonts = self._get_system_fonts()
                if d["fonte_anotacao"] not in sys_fonts:
                    sys_fonts.insert(0, d["fonte_anotacao"])
                    self.combo_note_font.configure(values=sys_fonts)
                self.combo_note_font.set(d["fonte_anotacao"])
            if hasattr(self, "combo_note_size"):
                self.combo_note_size.set(str(d["tamanho_fonte_anotacao"]))
            if hasattr(self, "seg_note_style"):
                self.seg_note_style.set("Negrito" if d["estilo_fonte_anotacao"] == "bold" else "Normal")

            if hasattr(self, "combo_menu_size"):
                self.combo_menu_size.set(str(d["tamanho_fonte_menu"]))

            self._sync_profile_preview()
        finally:
            self._suppress_events = False

        self._update_live_preview()

    def _collect_current_draft(self) -> Dict[str, Any]:
        """Coleta os valores atuais dos controles (inclusive edições manuais de HEX/fontes)."""
        for field_key, _, _ in COLOR_FIELD_SPECS:
            ent = self._color_entries.get(field_key)
            if ent is not None:
                raw = ent.get().strip()
                if not raw.startswith("#") and len(raw) == 6:
                    raw = "#" + raw
                if is_valid_hex_color(raw):
                    self.draft_settings[field_key] = raw.upper()

        if hasattr(self, "combo_ui_font"):
            f_ui = self.combo_ui_font.get().strip()
            if f_ui:
                self.draft_settings["fonte_geral"] = f_ui
        if hasattr(self, "combo_note_font"):
            f_note = self.combo_note_font.get().strip()
            if f_note:
                self.draft_settings["fonte_anotacao"] = f_note
        return sanitize_visual_settings(self.draft_settings)

    # =========================================================================
    # Ações dos Botões: Pré-visualizar, Aplicar, Salvar, Restaurar Padrão, Cancelar
    # =========================================================================

    def _handle_preview(self):
        """Aplica as configurações visualmente na janela inteira para pré-visualização sem gravar."""
        draft = self._collect_current_draft()
        if draft["foto_perfil"]:
            ok_p, err_p = validate_profile_photo_path(draft["foto_perfil"])
            if not ok_p:
                show_message(self, "Imagem Inválida", err_p, kind="warning")
                return
        self.draft_settings = draft
        self._preview_applied_to_window = True
        if self.on_apply_settings:
            self.on_apply_settings(dict(draft), False)

    def _handle_apply(self):
        """Aplica imediatamente tema, cores, fontes e foto em todas as telas do aplicativo."""
        draft = self._collect_current_draft()
        if draft["foto_perfil"]:
            ok_p, err_p = validate_profile_photo_path(draft["foto_perfil"])
            if not ok_p:
                show_message(self, "Imagem Inválida", err_p, kind="warning")
                return
        self.draft_settings = draft
        self._preview_applied_to_window = True
        if self.on_apply_settings:
            self.on_apply_settings(dict(draft), False)

    def _handle_save(self, silent: bool = False) -> bool:
        """Aplica imediatamente e salva permanentemente na tabela CONFIGURACOES do SQLite."""
        draft = self._collect_current_draft()
        ok, msg, saved = self.settings_service.save_settings(
            self.current_user.id,
            draft,
            validate_photo=True,
        )
        if not ok or saved is None:
            if not silent:
                show_message(self, "Erro ao Salvar Configurações", msg, kind="danger")
            return False

        saved_dict = sanitize_visual_settings(saved.to_dict())
        self._saved_snapshot = dict(saved_dict)
        self.draft_settings = dict(saved_dict)
        self._preview_applied_to_window = False

        if self.on_apply_settings:
            self.on_apply_settings(dict(saved_dict), True)

        if not silent:
            show_message(
                self,
                "Configurações Salvas",
                "Suas preferências de aparência, fontes e foto de perfil foram salvas com sucesso!",
                kind="success",
            )
        return True

    def _handle_restore_defaults(self, skip_confirm: bool = False) -> bool:
        """
        Restaura SOMENTE as configurações visuais para o padrão (Tema Claro, fontes padrão,
        avatar padrão), preservando 100% das anotações, pastas, tarefas, dicionário e backups.
        """
        if not skip_confirm:
            confirmed = ask_confirmation(
                self,
                "Restaurar Padrão Visual",
                "Deseja restaurar as configurações visuais (tema, cores, fontes e foto de perfil) para o padrão?\n\n"
                "Suas anotações, pastas, tarefas, dicionário e backups NÃO serão alterados ou apagados.",
                kind="warning",
            )
            if not confirmed:
                return False

        ok, msg, saved = self.settings_service.reset_to_defaults(
            self.current_user.id,
            keep_profile_photo=False,
        )
        if not ok or saved is None:
            show_message(self, "Erro", msg, kind="danger")
            return False

        saved_dict = sanitize_visual_settings(saved.to_dict())
        self._saved_snapshot = dict(saved_dict)
        self.draft_settings = dict(saved_dict)
        self._preview_applied_to_window = False
        self._sync_controls_from_draft()

        if self.on_apply_settings:
            self.on_apply_settings(dict(saved_dict), True)

        if not skip_confirm:
            show_message(
                self,
                "Padrão Restaurado",
                "As configurações visuais foram restauradas para o padrão com sucesso.\n"
                "Todas as suas anotações e dados permanecem intactos.",
                kind="success",
            )
        return True

    def _handle_cancel(self):
        """Descarta alterações não salvas e reverte qualquer pré-visualização aplicada."""
        was_preview = self._preview_applied_to_window
        self.draft_settings = dict(self._saved_snapshot)
        self._preview_applied_to_window = False
        self._sync_controls_from_draft()
        if was_preview and self.on_apply_settings:
            self.on_apply_settings(dict(self._saved_snapshot), False)
