import os
import re
import tkinter as tk
from tkinter import filedialog
from typing import Optional, Dict, List, Set, Tuple
import customtkinter as ctk

import config
from database.connection import get_data_fingerprint
from models.user import User
from models.note import NoteFolder, NoteItem
from services.note_service import NoteService
from services.import_service import ImportService, ConflictResolution
from services.image_service import ImageService
from services.spellcheck_service import WindowsSpellCheckService
from views.components.dialogs import UnsavedChangesDialog, show_message, ask_confirmation
from views.components.in_note_find_bar import InNoteFindBar
from views.components.note_images import EditorImageManager
from views.components.responsive_toolbar import ResponsiveToolbar, WidgetTooltip
from utils.window_utils import center_modal_on_parent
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
from utils.theme_manager import (
    apply_global_fonts_to_tree,
    apply_theme_to_textbox,
    get_active_visual_settings,
    get_note_font_defaults,
    get_ui_font,
)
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
    highlight_search_matches,
    focus_search_match,
    clear_search_highlights,
)


class IgnoreSearchScopeDialog(ctk.CTkToplevel):
    """
    Modal exibido ao ativar/desativar 'Ignorar na Pesquisa' em uma pasta que possui subpastas.
    Permite aplicar somente na pasta selecionada (preservando configurações individuais das subpastas)
    ou aplicar também a todas as subpastas descendentes.
    """

    def __init__(
        self,
        parent,
        folder_name: str,
        target_ignore: bool,
        subfolders_count: int,
        auto_wait: bool = True,
    ):
        super().__init__(parent.winfo_toplevel())
        self.choice: Optional[str] = None  # "only_folder" | "with_subfolders" | None

        self.title("Ignorar na Pesquisa")
        dialog_w, dialog_h = 500, 275
        self.geometry(f"{dialog_w}x{dialog_h}")
        self.resizable(False, False)
        self.transient(parent.winfo_toplevel())
        self.grab_set()
        center_modal_on_parent(self, parent.winfo_toplevel(), dialog_w, dialog_h)

        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
        except Exception:
            pass

        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=14, pady=14)

        action_title = (
            "🚫 Ignorar na Pesquisa Avançada"
            if target_ignore
            else "🔍 Voltar a Exibir na Pesquisa Avançada"
        )
        ctk.CTkLabel(
            self.container,
            text=action_title,
            font=get_ui_font(size_delta=2, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=18, pady=(14, 6))

        sub_word = "subpasta" if subfolders_count == 1 else "subpastas"
        if target_ignore:
            desc = (
                f"A pasta '{folder_name}' possui {subfolders_count} {sub_word}.\n\n"
                "Deseja ignorar na Pesquisa Avançada somente esta pasta "
                "(mantendo a configuração individual de cada subpasta) ou aplicar "
                "também a todas as suas subpastas?"
            )
            lbl_only = "📁 Somente esta pasta"
            lbl_all = f"📂 Esta pasta e todas as subpastas ({subfolders_count})"
        else:
            desc = (
                f"A pasta '{folder_name}' possui {subfolders_count} {sub_word}.\n\n"
                "Deseja desativar 'Ignorar na Pesquisa' somente nesta pasta "
                "(mantendo a configuração individual de cada subpasta) ou também "
                "em todas as suas subpastas?"
            )
            lbl_only = "📁 Somente esta pasta"
            lbl_all = f"📂 Esta pasta e todas as subpastas ({subfolders_count})"

        ctk.CTkLabel(
            self.container,
            text=desc,
            font=get_ui_font(size_delta=-1),
            text_color=config.COLORS["text_muted"],
            wraplength=435,
            justify="left",
            anchor="w",
        ).pack(fill="x", padx=18, pady=(0, 14))

        self.btn_only = ctk.CTkButton(
            self.container,
            text=lbl_only,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=lambda: self._select("only_folder"),
        )
        self.btn_only.pack(fill="x", padx=18, pady=(0, 6))

        self.btn_all = ctk.CTkButton(
            self.container,
            text=lbl_all,
            height=34,
            corner_radius=8,
            font=get_ui_font(size_delta=-1, weight="bold"),
            fg_color=config.COLORS["warning"] if target_ignore else config.COLORS["success"],
            hover_color=config.COLORS["warning_hover"] if target_ignore else config.COLORS["success_hover"],
            text_color="#FFFFFF",
            command=lambda: self._select("with_subfolders"),
        )
        self.btn_all.pack(fill="x", padx=18, pady=(0, 6))

        self.btn_cancel = ctk.CTkButton(
            self.container,
            text="Cancelar",
            height=30,
            corner_radius=8,
            font=get_ui_font(size_delta=-1),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self._cancel,
        )
        self.btn_cancel.pack(fill="x", padx=18, pady=(0, 10))

        self.protocol("WM_DELETE_WINDOW", self._cancel)
        self.bind("<Escape>", lambda _e: self._cancel())

        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass

        if auto_wait:
            self.wait_window(self)

    def _select(self, value: str):
        self.choice = value
        self.destroy()

    def _cancel(self):
        self.choice = None
        self.destroy()


class FolderDialog(ctk.CTkToplevel):
    """
    Modal para criar ou editar (renomear / mover) uma Pasta ou Subpasta.
    Identifica todas as pastas estritamente por ID, exibindo o caminho hierárquico
    completo para diferenciar pastas com o mesmo nome.
    """

    def __init__(
        self,
        parent,
        note_service: NoteService,
        user_id: int,
        folder: Optional[NoteFolder] = None,
        default_parent_id: Optional[int] = None,
        auto_wait: bool = True,
    ):
        super().__init__(parent)
        self.note_service = note_service
        self.user_id = user_id
        self.folder = folder
        self.result_folder: Optional[NoteFolder] = None

        is_edit = folder is not None
        self.title("Editar / Mover Pasta" if is_edit else "Nova Pasta / Subpasta")
        dialog_w = 500
        dialog_h = 335 if is_edit else 300
        self.geometry(f"{dialog_w}x{dialog_h}")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.update_idletasks()
        px = parent.winfo_x() + (parent.winfo_width() // 2) - (dialog_w // 2)
        py = parent.winfo_y() + (parent.winfo_height() // 2) - (dialog_h // 2)
        self.geometry(f"+{max(50, px)}+{max(50, py)}")

        self.container = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.container.pack(fill="both", expand=True, padx=15, pady=15)

        header_icon = "✏️" if is_edit else "📁"
        header_text = "Editar / Mover Pasta" if is_edit else "Criar Nova Pasta ou Subpasta"
        self.lbl_title = ctk.CTkLabel(
            self.container,
            text=f"{header_icon} {header_text}",
            font=ctk.CTkFont(size=15, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(14, 6 if is_edit else 12))

        if is_edit:
            path_map = self.note_service.get_folder_path_map(self.user_id)
            current_full_path = path_map.get(folder.id, folder.name)
            self.lbl_current_path = ctk.CTkLabel(
                self.container,
                text=f"📍 Caminho atual: {current_full_path}",
                font=ctk.CTkFont(size=11),
                text_color=config.COLORS["text_muted"],
                anchor="w",
                wraplength=430,
                justify="left",
            )
            self.lbl_current_path.pack(fill="x", padx=20, pady=(0, 10))

        # Campo Nome da Pasta
        lbl_name = ctk.CTkLabel(
            self.container,
            text="Nome da Pasta:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_name.pack(fill="x", padx=20, pady=(0, 4))

        self.entry_name = ctk.CTkEntry(
            self.container,
            height=36,
            placeholder_text="Ex: Banco de Dados, PL/SQL, Senhas...",
            corner_radius=8,
        )
        self.entry_name.pack(fill="x", padx=20, pady=(0, 12))
        if is_edit:
            self.entry_name.insert(0, folder.name)

        # Seletor de Pasta Pai (para criar subpastas ou mover preservando hierarquia)
        lbl_parent = ctk.CTkLabel(
            self.container,
            text="Localização (Pasta Pai):",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_parent.pack(fill="x", padx=20, pady=(0, 4))

        exclude_id = folder.id if is_edit else None
        self.folder_options: List[Tuple[Optional[int], str]] = self.note_service.get_folder_tree_options(
            self.user_id, exclude_folder_id=exclude_id
        )
        self._label_to_id: Dict[str, Optional[int]] = {
            label: fid for fid, label in self.folder_options
        }
        self._id_to_label: Dict[Optional[int], str] = {
            fid: label for fid, label in self.folder_options
        }
        option_labels = [label for _, label in self.folder_options]

        self._selected_parent_id: Optional[int] = None
        self.combo_parent = ctk.CTkComboBox(
            self.container,
            values=option_labels,
            height=34,
            corner_radius=8,
            state="readonly",
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["card_dark_alt"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=self._on_parent_selected,
        )
        self.combo_parent.pack(fill="x", padx=20, pady=(0, 16))

        target_parent_id = folder.parent_id if is_edit else default_parent_id
        if target_parent_id in self._id_to_label:
            self._selected_parent_id = target_parent_id
            selected_label = self._id_to_label[target_parent_id]
        else:
            self._selected_parent_id = None
            selected_label = option_labels[0]
        self.combo_parent.set(selected_label)

        # Botões
        btn_frame = ctk.CTkFrame(self.container, fg_color="transparent")
        btn_frame.pack(fill="x", padx=20, pady=(0, 12))

        self.btn_save = ctk.CTkButton(
            btn_frame,
            text="💾 Salvar",
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_save,
        )
        self.btn_save.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_cancel = ctk.CTkButton(
            btn_frame,
            text="Cancelar",
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_cancel.pack(side="right", fill="x", expand=True, padx=(6, 0))

        self.entry_name.bind("<Return>", lambda e: self._on_save())
        self.after(50, self.entry_name.focus_set)
        if auto_wait:
            self.wait_window(self)

    def _on_parent_selected(self, chosen_label: str):
        if chosen_label in self._label_to_id:
            self._selected_parent_id = self._label_to_id[chosen_label]

    def select_parent_by_id(self, parent_id: Optional[int]):
        """Seleciona explicitamente a pasta pai pelo ID."""
        if parent_id in self._id_to_label:
            self._selected_parent_id = parent_id
            self.combo_parent.set(self._id_to_label[parent_id])

    def _get_selected_parent_id(self) -> Optional[int]:
        chosen = self.combo_parent.get()
        if chosen in self._label_to_id:
            self._selected_parent_id = self._label_to_id[chosen]
            return self._selected_parent_id
        return self._selected_parent_id

    def _on_save(self):
        name = self.entry_name.get().strip()
        if not name:
            show_message(self, "Aviso", "Informe um nome para a pasta.", kind="warning")
            return

        parent_id = self._get_selected_parent_id()
        try:
            if self.folder is None:
                self.result_folder = self.note_service.create_folder(
                    user_id=self.user_id,
                    name=name,
                    parent_id=parent_id,
                )
            else:
                self.result_folder = self.note_service.update_folder(
                    user_id=self.user_id,
                    folder_id=self.folder.id,
                    new_name=name,
                    new_parent_id=parent_id,
                )
            self.destroy()
        except Exception as e:
            show_message(self, "Não foi possível salvar a pasta", str(e), kind="danger")


class MoveNoteDialog(ctk.CTkToplevel):
    """
    Modal dedicado para mover uma nota para outra pasta, subpasta ou para a Raiz.
    Permite também criar uma nova pasta na hora durante a movimentação.
    """

    def __init__(
        self,
        parent,
        note_service: NoteService,
        user_id: int,
        note: NoteItem,
        auto_wait: bool = True,
    ):
        super().__init__(parent)
        self.note_service = note_service
        self.user_id = user_id
        self.note = note
        self.result_note: Optional[NoteItem] = None

        self.title("Mover Nota de Pasta")
        self.geometry("500x300")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.update_idletasks()
        px = parent.winfo_x() + (parent.winfo_width() // 2) - 250
        py = parent.winfo_y() + (parent.winfo_height() // 2) - 150
        self.geometry(f"+{max(50, px)}+{max(50, py)}")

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
            text="📂 Mover Nota de Pasta",
            font=ctk.CTkFont(size=15, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(14, 6))

        path_map = self.note_service.get_folder_path_map(self.user_id)
        current_folder_label = (
            path_map.get(self.note.folder_id, "Raiz (Sem pasta)")
            if self.note.folder_id is not None
            else "Raiz (Sem pasta)"
        )

        self.lbl_note_info = ctk.CTkLabel(
            self.container,
            text=f"📄 Nota: {self.note.title}\n📍 Pasta atual: {current_folder_label}",
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            justify="left",
            anchor="w",
            wraplength=430,
        )
        self.lbl_note_info.pack(fill="x", padx=20, pady=(0, 12))

        lbl_dest = ctk.CTkLabel(
            self.container,
            text="Selecione a pasta de destino:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        lbl_dest.pack(fill="x", padx=20, pady=(0, 4))

        dest_row = ctk.CTkFrame(self.container, fg_color="transparent")
        dest_row.pack(fill="x", padx=20, pady=(0, 18))

        self.folder_options: List[Tuple[Optional[int], str]] = []
        self._label_to_id: Dict[str, Optional[int]] = {}
        self._id_to_label: Dict[Optional[int], str] = {}
        self._selected_folder_id: Optional[int] = self.note.folder_id

        self.combo_dest = ctk.CTkComboBox(
            dest_row,
            values=["📁 Sem pasta (Raiz)"],
            height=34,
            corner_radius=8,
            state="readonly",
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["card_dark_alt"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=self._on_dest_selected,
        )
        self.combo_dest.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_create_folder = ctk.CTkButton(
            dest_row,
            text="📁+ Nova",
            width=80,
            height=34,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_quick_new_folder,
        )
        self.btn_create_folder.pack(side="right")

        self._reload_options(selected_id=self.note.folder_id)

        btn_frame = ctk.CTkFrame(self.container, fg_color="transparent")
        btn_frame.pack(fill="x", padx=20, pady=(0, 12))

        self.btn_move = ctk.CTkButton(
            btn_frame,
            text="📂 Mover Nota",
            height=36,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_confirm_move,
        )
        self.btn_move.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_cancel = ctk.CTkButton(
            btn_frame,
            text="Cancelar",
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_cancel.pack(side="right", fill="x", expand=True, padx=(6, 0))

        if auto_wait:
            self.wait_window(self)

    def _reload_options(self, selected_id: Optional[int] = None):
        self.folder_options = self.note_service.get_folder_tree_options(self.user_id)
        self._label_to_id = {lbl: fid for fid, lbl in self.folder_options}
        self._id_to_label = {fid: lbl for fid, lbl in self.folder_options}
        labels = [lbl for _, lbl in self.folder_options]
        self.combo_dest.configure(values=labels)

        if selected_id in self._id_to_label:
            self._selected_folder_id = selected_id
            chosen = self._id_to_label[selected_id]
        else:
            self._selected_folder_id = None
            chosen = labels[0] if labels else "📁 Sem pasta (Raiz)"
        self.combo_dest.set(chosen)

    def _on_dest_selected(self, chosen_label: str):
        if chosen_label in self._label_to_id:
            self._selected_folder_id = self._label_to_id[chosen_label]

    def _get_selected_folder_id(self) -> Optional[int]:
        chosen = self.combo_dest.get()
        if chosen in self._label_to_id:
            self._selected_folder_id = self._label_to_id[chosen]
            return self._selected_folder_id
        return self._selected_folder_id

    def _on_quick_new_folder(self):
        current_sel = self._get_selected_folder_id()
        diag = FolderDialog(
            self,
            note_service=self.note_service,
            user_id=self.user_id,
            folder=None,
            default_parent_id=current_sel,
        )
        if diag.result_folder:
            self._reload_options(selected_id=diag.result_folder.id)

    def _on_confirm_move(self):
        target_folder_id = self._get_selected_folder_id()
        try:
            self.result_note = self.note_service.move_note(
                user_id=self.user_id,
                note_id=self.note.id,
                target_folder_id=target_folder_id,
            )
            self.destroy()
        except Exception as e:
            show_message(self, "Erro ao Mover Nota", str(e), kind="danger")


class SelectImportFolderDialog(ctk.CTkToplevel):
    """
    Modal que pergunta ao usuário em qual pasta deseja colocar a(s) nota(s) importada(s)
    ou se deseja criar uma nova pasta na hora.
    Não exige formato de data nos nomes dos arquivos.
    """

    def __init__(
        self,
        parent,
        note_service: NoteService,
        user_id: int,
        files_description: str = "",
        default_folder_id: Optional[int] = None,
    ):
        super().__init__(parent)
        self.note_service = note_service
        self.user_id = user_id
        self.confirmed: bool = False
        self.selected_folder_id: Optional[int] = default_folder_id

        self.title("Escolher Pasta para Importar Nota(s)")
        self.geometry("520x390")
        self.resizable(False, False)
        self.transient(parent)
        self.grab_set()

        self.update_idletasks()
        px = parent.winfo_x() + (parent.winfo_width() // 2) - 260
        py = parent.winfo_y() + (parent.winfo_height() // 2) - 195
        self.geometry(f"+{max(50, px)}+{max(50, py)}")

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
            text="📥 Em qual pasta deseja colocar a(s) nota(s)?",
            font=ctk.CTkFont(size=15, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        self.lbl_title.pack(pady=(14, 4))

        desc_text = files_description or "Qualquer arquivo TXT pode ser importado sem necessidade de formato de data."
        self.lbl_desc = ctk.CTkLabel(
            self.container,
            text=desc_text,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_muted"],
            wraplength=430,
            justify="center",
        )
        self.lbl_desc.pack(padx=20, pady=(0, 12))

        # 1. Seleção de Pasta Existente
        lbl_dest = ctk.CTkLabel(
            self.container,
            text="1. Escolha uma pasta existente (ou deixe na Raiz):",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        lbl_dest.pack(fill="x", padx=20, pady=(0, 4))

        dest_row = ctk.CTkFrame(self.container, fg_color="transparent")
        dest_row.pack(fill="x", padx=20, pady=(0, 14))

        self.folder_options: List[Tuple[Optional[int], str]] = []
        self._label_to_id: Dict[str, Optional[int]] = {}
        self._id_to_label: Dict[Optional[int], str] = {}
        self._combo_selected_folder_id: Optional[int] = default_folder_id

        self.combo_dest = ctk.CTkComboBox(
            dest_row,
            values=["📁 Sem pasta (Raiz)"],
            height=34,
            corner_radius=8,
            state="readonly",
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["card_dark_alt"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=self._on_dest_selected,
        )
        self.combo_dest.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_modal_new_folder = ctk.CTkButton(
            dest_row,
            text="📁+ Criar Pasta...",
            width=120,
            height=34,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_open_folder_dialog,
        )
        self.btn_modal_new_folder.pack(side="right")

        self._reload_options(selected_id=default_folder_id)

        # 2. Ou digitar diretamente o nome de uma nova pasta para criar na hora
        new_folder_box = ctk.CTkFrame(
            self.container,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        new_folder_box.pack(fill="x", padx=20, pady=(0, 16))

        lbl_quick_new = ctk.CTkLabel(
            new_folder_box,
            text="➕ Ou precisa criar uma nova pasta agora? Digite o nome abaixo (opcional):",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        lbl_quick_new.pack(fill="x", padx=12, pady=(8, 4))

        self.entry_new_folder = ctk.CTkEntry(
            new_folder_box,
            height=32,
            placeholder_text="Digite o nome da nova pasta se quiser criá-la automaticamente...",
            corner_radius=6,
            font=ctk.CTkFont(size=12),
        )
        self.entry_new_folder.pack(fill="x", padx=12, pady=(0, 6))

        lbl_quick_hint = ctk.CTkLabel(
            new_folder_box,
            text="💡 Se preencher este campo, a nova pasta será criada dentro da localização selecionada acima.",
            font=ctk.CTkFont(size=10),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_quick_hint.pack(fill="x", padx=12, pady=(0, 8))

        # 3. Botões de Ação
        btn_frame = ctk.CTkFrame(self.container, fg_color="transparent")
        btn_frame.pack(fill="x", padx=20, pady=(0, 12))

        self.btn_confirm = ctk.CTkButton(
            btn_frame,
            text="📥 Importar Nota(s) Aqui",
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_confirm,
        )
        self.btn_confirm.pack(side="left", fill="x", expand=True, padx=(0, 6))

        self.btn_cancel = ctk.CTkButton(
            btn_frame,
            text="Cancelar",
            height=38,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        )
        self.btn_cancel.pack(side="right", fill="x", expand=True, padx=(6, 0))

        self.entry_new_folder.bind("<Return>", lambda e: self._on_confirm())
        self.wait_window(self)

    def _reload_options(self, selected_id: Optional[int] = None):
        self.folder_options = self.note_service.get_folder_tree_options(self.user_id)
        self._label_to_id = {lbl: fid for fid, lbl in self.folder_options}
        self._id_to_label = {fid: lbl for fid, lbl in self.folder_options}
        labels = [lbl for _, lbl in self.folder_options]
        self.combo_dest.configure(values=labels)

        if selected_id in self._id_to_label:
            self._combo_selected_folder_id = selected_id
            chosen = self._id_to_label[selected_id]
        else:
            self._combo_selected_folder_id = None
            chosen = labels[0] if labels else "📁 Sem pasta (Raiz)"
        self.combo_dest.set(chosen)

    def _on_dest_selected(self, chosen_label: str):
        if chosen_label in self._label_to_id:
            self._combo_selected_folder_id = self._label_to_id[chosen_label]

    def _get_selected_folder_id(self) -> Optional[int]:
        chosen = self.combo_dest.get()
        if chosen in self._label_to_id:
            self._combo_selected_folder_id = self._label_to_id[chosen]
            return self._combo_selected_folder_id
        return self._combo_selected_folder_id

    def _on_open_folder_dialog(self):
        current_sel = self._get_selected_folder_id()
        diag = FolderDialog(
            self,
            note_service=self.note_service,
            user_id=self.user_id,
            folder=None,
            default_parent_id=current_sel,
        )
        if diag.result_folder:
            self.entry_new_folder.delete(0, "end")
            self._reload_options(selected_id=diag.result_folder.id)

    def _on_confirm(self):
        parent_id = self._get_selected_folder_id()
        new_folder_name = self.entry_new_folder.get().strip()

        if new_folder_name:
            try:
                created_folder = self.note_service.create_folder(
                    user_id=self.user_id,
                    name=new_folder_name,
                    parent_id=parent_id,
                )
                self.selected_folder_id = created_folder.id
            except Exception as e:
                show_message(self, "Não foi possível criar a pasta", str(e), kind="danger")
                return
        else:
            self.selected_folder_id = parent_id

        self.confirmed = True
        self.destroy()


class NotesView(ctk.CTkFrame):
    """
    Tela de Notas Salvas e Organização por Pastas e Subpastas.
    - Independente de datas do diário
    - Não entra na Pesquisa Avançada do diário
    - Possui pesquisa própria instantânea pelo nome da nota salva
    - Permite organizar notas em pastas e subpastas em múltiplos níveis
    - Conta com editor completo, salvamento automático opcional e corretor ortográfico pt-BR
    """

    MAX_SIDEBAR_TITLE_CHARS = 28

    def __init__(
        self,
        master,
        current_user: User,
        note_service: NoteService,
        spell_service: Optional[WindowsSpellCheckService] = None,
        import_service: Optional[ImportService] = None,
        initial_folder_id: Optional[int] = None,
        initial_note_id: Optional[int] = None,
        highlight_query: Optional[str] = None,
    ):
        super().__init__(master, fg_color="transparent")
        self.current_user = current_user
        self.note_service = note_service
        self.spell_service = spell_service or WindowsSpellCheckService()
        self.import_service = import_service or ImportService(
            note_service=self.note_service,
            db_path=self.note_service.db_path,
        )
        self.image_service = ImageService(db_path=self.note_service.db_path)

        # Estado da nota e pasta selecionadas
        self.active_note: Optional[NoteItem] = None
        self.selected_folder_id: Optional[int] = initial_folder_id
        self.expanded_folders: Set[int] = set()
        self._initial_expansion_done = False
        self._tree_tooltips: List[WidgetTooltip] = []
        self._folder_row_widgets: Dict[int, Dict[str, object]] = {}
        self.highlight_query: str = (highlight_query or "").strip()
        self._search_matches: List[Tuple[str, str]] = []
        self._current_match_idx: int = -1

        # Mapeamento do combo de pastas no editor (identificação estritamente por ID)
        self.editor_folder_options: List[Tuple[Optional[int], str]] = []
        self._editor_label_to_id: Dict[str, Optional[int]] = {}
        self._editor_id_to_label: Dict[Optional[int], str] = {}
        self._editor_folder_id: Optional[int] = initial_folder_id

        # Controle de alterações não salvas e autosave
        self.has_unsaved_changes = False
        self.autosave_timer_id = None
        self.autosave_enabled = tk.BooleanVar(value=True)
        self._suppress_change_events = False

        # Controle do corretor ortográfico nativo do Windows (assíncrono)
        self.spellcheck_timer_id = None
        self._spellcheck_gen = 0
        self._spell_tag_mode: Optional[str] = None
        self.spellcheck_enabled = tk.BooleanVar(value=self.spell_service.is_available)
        self._last_data_fingerprint = None

        self._build_ui()

        if initial_note_id is not None:
            self.load_note(initial_note_id, preserve_highlight=bool(self.highlight_query))
        else:
            self._prepare_blank_note(folder_id=initial_folder_id)
            self._refresh_tree()

        # Vincula atalhos Ctrl+S, Ctrl+F, F3 / Shift+F3 e Esc
        self.txt_content.bind("<Control-s>", lambda e: (self.save_current_note(), "break")[1])
        self.txt_content.bind("<Control-S>", lambda e: (self.save_current_note(), "break")[1])
        self.txt_content.bind("<Control-f>", self._on_ctrl_f)
        self.txt_content.bind("<Control-F>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<Control-f>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<Control-F>", self._on_ctrl_f)
        self.txt_content._textbox.bind("<F3>", lambda e: (self._next_search_match(), "break")[1])
        self.txt_content._textbox.bind("<Shift-F3>", lambda e: (self._prev_search_match(), "break")[1])
        self.txt_content._textbox.bind("<Escape>", self._on_escape_key, add="+")
        self.entry_title.bind("<Control-s>", lambda e: (self.save_current_note(), "break")[1])
        self.entry_title.bind("<Control-S>", lambda e: (self.save_current_note(), "break")[1])
        self.entry_title.bind("<Control-f>", self._on_ctrl_f)
        self.entry_title.bind("<Control-F>", self._on_ctrl_f)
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

    def _resolve_color(self, color_val) -> str:
        if isinstance(color_val, (tuple, list)):
            is_dark = ctk.get_appearance_mode() == "Dark"
            return str(color_val[1] if is_dark and len(color_val) > 1 else color_val[0])
        return str(color_val)

    def pause_background_tasks(self):
        """Pausa timers pendentes ao ocultar a tela em cache (preserva edição não salva)."""
        if self.spellcheck_timer_id:
            try:
                self.after_cancel(self.spellcheck_timer_id)
            except Exception:
                pass
            self.spellcheck_timer_id = None
        if self.autosave_timer_id:
            try:
                self.after_cancel(self.autosave_timer_id)
            except Exception:
                pass
            self.autosave_timer_id = None

    def on_view_activated(
        self,
        folder_id: Optional[int] = None,
        note_id: Optional[int] = None,
        highlight_query: Optional[str] = None,
        **_kwargs,
    ):
        """
        Chamado ao reexibir a tela de Notas em cache.
        Preserva integralmente a nota aberta e textos não salvos; só atualiza a árvore
        se notas/pastas tiverem mudado no SQLite ou se uma nota específica foi solicitada.
        """
        if note_id is not None:
            clean_hq = (highlight_query or "").strip()
            same_note = self.active_note is not None and self.active_note.id == note_id
            if not same_note:
                if not self.confirm_discard_if_unsaved():
                    return
                self.highlight_query = clean_hq
                self.load_note(note_id, preserve_highlight=bool(clean_hq))
            else:
                if clean_hq:
                    self.highlight_query = clean_hq
                    self._apply_search_highlights()
            return

        fp = get_data_fingerprint(
            self.note_service.db_path, self.current_user.id, ("notes", "note_folders")
        )
        if fp != self._last_data_fingerprint:
            # Atualiza combo e árvore sem perder o texto/título em edição
            target_folder = (
                self._editor_folder_id
                if self.has_unsaved_changes
                else (self.active_note.folder_id if self.active_note is not None else self._editor_folder_id)
            )
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(target_folder)
            finally:
                self._suppress_change_events = False
            self._refresh_tree()
        elif folder_id is not None and folder_id != self.selected_folder_id:
            self.selected_folder_id = folder_id
            self._expand_folder_and_ancestors(folder_id)
            self._refresh_tree()

    def _on_ctrl_s_global(self):
        try:
            if self.winfo_exists() and self.winfo_ismapped():
                self.save_current_note()
        except Exception:
            pass

    def _on_toplevel_ctrl_s(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped():
                self.save_current_note()
                return "break"
        except Exception:
            pass
        return None

    def open_find_bar(self, initial_query: Optional[str] = None):
        """Abre a barra de pesquisa rápida (Ctrl + F) dentro da nota atualmente aberta."""
        if hasattr(self, "find_bar") and self.find_bar.winfo_exists():
            self.find_bar.open(initial_query=initial_query)

    def close_find_bar(self, restore_focus: bool = True):
        """Fecha a barra de pesquisa rápida dentro da nota."""
        if hasattr(self, "find_bar") and self.find_bar.winfo_exists() and self.find_bar.is_open:
            self.find_bar.close(restore_focus=restore_focus)

    def _on_find_bar_closed(self):
        """Restaura o indicador normal da barra de status se havia destaque anterior."""
        if self.highlight_query:
            self.highlight_query = ""
            self._search_matches = []
            self._current_match_idx = -1
            if self.active_note is not None:
                self._update_status_indicator(
                    saved=not self.has_unsaved_changes,
                    timestamp=self.active_note.updated_at,
                )

    def _on_ctrl_f(self, _event=None):
        self.open_find_bar()
        return "break"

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
            if self.winfo_exists() and self.winfo_ismapped():
                if (hasattr(self, "find_bar") and self.find_bar.is_open) or self.highlight_query:
                    self._next_search_match()
                    return "break"
        except Exception:
            pass
        return None

    def _on_toplevel_f3_prev(self, _event=None):
        try:
            if self.winfo_exists() and self.winfo_ismapped():
                if (hasattr(self, "find_bar") and self.find_bar.is_open) or self.highlight_query:
                    self._prev_search_match()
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

    def _build_ui(self):
        # Layout de 2 colunas: Painel lateral de Pastas/Notas (col 0) | Editor de Nota (col 1)
        self.grid_columnconfigure(0, weight=0)
        self.grid_columnconfigure(1, weight=1)
        self.grid_rowconfigure(0, weight=1)

        # =====================================================================
        # 1. Painel Esquerdo: Pesquisa por Nome + Árvore de Pastas e Notas
        # =====================================================================
        self.left_panel = ctk.CTkFrame(
            self,
            width=310,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.left_panel.grid(row=0, column=0, sticky="nsew", padx=(20, 10), pady=15)
        self.left_panel.grid_propagate(False)

        # Título do Painel Lateral
        header_frame = ctk.CTkFrame(self.left_panel, fg_color="transparent")
        header_frame.pack(fill="x", padx=12, pady=(12, 8))

        lbl_explorer = ctk.CTkLabel(
            header_frame,
            text="🗂️ Notas & Pastas",
            font=ctk.CTkFont(size=15, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        lbl_explorer.pack(side="left")

        self.lbl_total_notes = ctk.CTkLabel(
            header_frame,
            text="",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
        )
        self.lbl_total_notes.pack(side="right")

        # Barra de Pesquisa no próprio menu (pelo nome da nota)
        search_container = ctk.CTkFrame(self.left_panel, fg_color="transparent")
        search_container.pack(fill="x", padx=12, pady=(0, 8))

        self.entry_search = ctk.CTkEntry(
            search_container,
            height=34,
            placeholder_text="🔍 Pesquisar pelo nome da nota...",
            corner_radius=8,
            font=ctk.CTkFont(size=12),
        )
        self.entry_search.pack(side="left", fill="x", expand=True)
        self.entry_search.bind("<KeyRelease>", self._on_search_changed)

        self.btn_clear_search = ctk.CTkButton(
            search_container,
            text="✕",
            width=30,
            height=34,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._clear_search,
        )
        # Só exibe o botão limpar quando houver texto

        # Botões rápidos para Criar Nota / Criar Pasta ou Subpasta
        tree_actions = ctk.CTkFrame(self.left_panel, fg_color="transparent")
        tree_actions.pack(fill="x", padx=12, pady=(0, 8))

        self.btn_tree_new_note = ctk.CTkButton(
            tree_actions,
            text="📄 + Nota",
            height=30,
            corner_radius=7,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_new_note_clicked,
        )
        self.btn_tree_new_note.pack(side="left", fill="x", expand=True, padx=(0, 4))

        self.btn_tree_new_folder = ctk.CTkButton(
            tree_actions,
            text="📁 + Pasta",
            height=30,
            corner_radius=7,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._on_new_folder_clicked,
        )
        self.btn_tree_new_folder.pack(side="left", fill="x", expand=True, padx=4)

        self.btn_tree_root = ctk.CTkButton(
            tree_actions,
            text="🏠 Raiz",
            width=60,
            height=30,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self._select_root_folder,
        )
        self.btn_tree_root.pack(side="right", padx=(4, 0))

        # Indicador de pasta ativa no painel esquerdo
        self.lbl_selected_context = ctk.CTkLabel(
            self.left_panel,
            text="📍 Local ativo: Raiz (Sem pasta)",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        self.lbl_selected_context.pack(fill="x", padx=14, pady=(0, 4))

        # Lista / Árvore Rolável de Pastas, Subpastas e Notas (estilo escuro como no exemplo)
        self.tree_scroll = ctk.CTkScrollableFrame(
            self.left_panel,
            corner_radius=8,
            fg_color=config.COLORS["sidebar"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.tree_scroll.pack(fill="both", expand=True, padx=10, pady=(0, 10))

        # =====================================================================
        # 2. Painel Direito: Editor de Nota Completo
        # =====================================================================
        self.right_panel = ctk.CTkFrame(self, fg_color="transparent")
        self.right_panel.grid(row=0, column=1, sticky="nsew", padx=(0, 20), pady=15)

        # 2.1 Barra Superior: Nome da Nota e Seletor de Pasta
        self.top_bar = ctk.CTkFrame(
            self.right_panel,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.pack(fill="x", pady=(0, 10))

        title_row = ctk.CTkFrame(self.top_bar, fg_color="transparent")
        title_row.pack(fill="x", padx=15, pady=12)

        lbl_note_icon = ctk.CTkLabel(
            title_row,
            text="📄 Nome da Nota:",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_dark"],
        )
        lbl_note_icon.pack(side="left", padx=(0, 8))

        self.entry_title = ctk.CTkEntry(
            title_row,
            height=36,
            placeholder_text="Ex: SENHAS CIS, leiaute plsql, ERRO NO XML DA NOTA...",
            font=ctk.CTkFont(size=14, weight="bold"),
            corner_radius=8,
        )
        self.entry_title.pack(side="left", fill="x", expand=True, padx=(0, 14))
        self.entry_title.bind("<KeyRelease>", self._on_field_modified)

        lbl_folder_sel = ctk.CTkLabel(
            title_row,
            text="📁 Pasta:",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_muted"],
        )
        lbl_folder_sel.pack(side="left", padx=(0, 6))

        self.combo_folder = ctk.CTkComboBox(
            title_row,
            values=["📁 Sem pasta (Raiz)"],
            width=260,
            height=36,
            corner_radius=8,
            state="readonly",
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
            button_color=config.COLORS["card_dark_alt"],
            button_hover_color=config.COLORS["primary"],
            dropdown_fg_color=config.COLORS["card_dark"],
            dropdown_text_color=config.COLORS["text_dark"],
            dropdown_hover_color=config.COLORS["primary"],
            command=self._on_folder_combo_changed,
        )
        self.combo_folder.pack(side="left")

        # 2.2 Barra de Ações do Editor com Suporte a Overflow '»'
        self.action_toolbar = ctk.CTkFrame(
            self.right_panel,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.action_toolbar.pack(fill="x", pady=(0, 10))

        # Switch de Autosave fixado à direita
        self.switch_autosave = ctk.CTkSwitch(
            self.action_toolbar,
            text="Auto-salvar",
            variable=self.autosave_enabled,
            font=ctk.CTkFont(size=12),
            text_color=config.COLORS["text_dark"],
            progress_color=config.COLORS["primary"],
        )
        self.switch_autosave.pack(side="right", padx=12, pady=8)

        # Barra responsiva de botões de ação (esquerda)
        self.responsive_action_bar = ResponsiveToolbar(
            self.action_toolbar,
            height=36,
            item_spacing=4,
        )
        self.responsive_action_bar.pack(side="left", fill="x", expand=True, padx=(8, 6), pady=6)

        self.btn_save = self.responsive_action_bar.add_button(
            key="save",
            symbol_text="💾 Salvar",
            full_label="💾 Salvar Nota (Ctrl+S)",
            command=self.save_current_note,
            width=88,
            height=32,
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
        )

        self.btn_new_note = self.responsive_action_bar.add_button(
            key="new_note",
            symbol_text="➕ Nota",
            full_label="➕ Nova Nota em Branco",
            command=self._on_new_note_clicked,
            width=78,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_new_subfolder = self.responsive_action_bar.add_button(
            key="new_folder",
            symbol_text="📁 Pasta",
            full_label="📁 Nova Pasta / Subpasta",
            command=self._on_new_folder_clicked,
            width=78,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_import_txt = self.responsive_action_bar.add_button(
            key="import",
            symbol_text="📥 Importar",
            full_label="📥 Importar Notas (TXT, DOC, DOCX, XML, BAT, SQL)",
            command=self._on_import_notes_clicked,
            width=88,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_move_note = self.responsive_action_bar.add_button(
            key="move",
            symbol_text="📂 Mover",
            full_label="📂 Mover Nota de Pasta",
            command=self._on_move_current_note_clicked,
            width=78,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_export = self.responsive_action_bar.add_button(
            key="export",
            symbol_text="📤 Exportar",
            full_label="📤 Exportar Nota para TXT",
            command=self._on_export_note_clicked,
            width=84,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_print = self.responsive_action_bar.add_button(
            key="print",
            symbol_text="🖨️ Imprimir",
            full_label="🖨️ Imprimir Nota",
            command=self._on_print_clicked,
            width=84,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
        )

        self.btn_delete = self.responsive_action_bar.add_button(
            key="delete",
            symbol_text="🗑️ Excluir",
            full_label="🗑️ Excluir Nota",
            command=self._on_delete_current_note,
            width=80,
            height=32,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
        )

        # 2.3 Área de Edição de Texto
        self.editor_container = ctk.CTkFrame(
            self.right_panel,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.editor_container.pack(fill="both", expand=True, pady=(0, 10))

        # 2.3.1 Barra de Formatação de Texto Responsiva (Desfazer, Refazer, Recortar, Imprimir, MAIÚSCULO, minúsculo, XML, SQL)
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
            full_label="🖨️ Imprimir Nota",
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
            on_close=self._on_find_bar_closed,
        )
        self.txt_content.bind("<KeyRelease>", self._on_field_modified)
        self.txt_content._textbox.bind("<<Paste>>", self._on_paste)
        enable_undo_redo(self.txt_content, on_change_callback=self._on_field_modified)

        # Configura sublinhado de erros ortográficos, cores de sintaxe e menu de contexto do botão direito
        self._configure_spellcheck_tags()
        configure_syntax_tags(self.txt_content._textbox)
        self.txt_content._textbox.bind("<Button-3>", self._on_textbox_context_menu)
        self.txt_content._textbox.bind("<Button-2>", self._on_textbox_context_menu)

        # Gerenciador de imagens inline (acoplado antes do rich_text para restauração fiel)
        self.image_manager = EditorImageManager(
            self.txt_content,
            image_service=self.image_service,
            on_change_callback=self._on_field_modified,
            read_only=False,
        )

        # Controlador de formatação rica (Fonte, Tamanho, Negrito, Sublinhado e Riscado)
        self.rich_text = RichTextController(
            self.txt_content,
            on_change_callback=self._on_field_modified,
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
            on_change_callback=self._on_field_modified,
            on_after_spell_change=self._run_spellcheck,
        )

        # 2.4 Barra de Status Inferior
        self.status_bar = ctk.CTkFrame(
            self.right_panel,
            height=36,
            corner_radius=8,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.status_bar.pack(fill="x")

        self.lbl_save_status = ctk.CTkLabel(
            self.status_bar,
            text="🟢 Nova nota pronta",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["success"],
        )
        self.lbl_save_status.pack(side="left", padx=15, pady=6)

        lang_label = self.spell_service.active_language or "pt-BR"
        initial_spell_text = (
            f"🔤 Ortografia: {lang_label}" if self.spell_service.is_available else "🔤 Ortografia: Indisponível"
        )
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

    # =========================================================================
    # Utilitários de Formatação e Árvore Lateral
    # =========================================================================

    @classmethod
    def _truncate_label(cls, text: str, max_chars: int = MAX_SIDEBAR_TITLE_CHARS) -> str:
        """
        Trunca nomes longos com '...' para manter o visual limpo na lista lateral
        (ex: 'erro VALOR DA NF DEFERE DO REC...').
        """
        clean = (text or "").strip()
        if len(clean) <= max_chars:
            return clean
        return clean[: max_chars - 3].rstrip() + "..."

    @classmethod
    def _truncate_path_end(cls, text: str, max_chars: int = 34) -> str:
        """Trunca caminhos hierárquicos longos preservando o final (subpasta atual)."""
        clean = (text or "").strip()
        if len(clean) <= max_chars:
            return clean
        return "..." + clean[-(max_chars - 3) :].lstrip()

    def _update_selected_context_label(self):
        if self.selected_folder_id is None:
            self.lbl_selected_context.configure(text="📍 Local ativo: Raiz (Sem pasta)")
        else:
            path_map = self.note_service.get_folder_path_map(self.current_user.id)
            folder_path = path_map.get(self.selected_folder_id, "Raiz (Sem pasta)")
            folder_obj = self.note_service.get_folder(self.current_user.id, self.selected_folder_id)
            if folder_obj is not None and folder_obj.ignore_in_search:
                self.lbl_selected_context.configure(
                    text=f"📍 Pasta: {self._truncate_path_end(folder_path, 24)}  •  🚫 Ignorada na Pesquisa"
                )
            else:
                self.lbl_selected_context.configure(
                    text=f"📍 Pasta: {self._truncate_path_end(folder_path, 34)}"
                )

    def _refresh_folder_combo(self, selected_folder_id: Optional[int] = None):
        """Atualiza o combobox de seleção de pasta no topo do editor, resolvendo sempre pelo ID."""
        self.editor_folder_options = self.note_service.get_folder_tree_options(self.current_user.id)
        self._editor_label_to_id = {lbl: fid for fid, lbl in self.editor_folder_options}
        self._editor_id_to_label = {fid: lbl for fid, lbl in self.editor_folder_options}
        labels = [lbl for _, lbl in self.editor_folder_options]
        self.combo_folder.configure(values=labels)

        if selected_folder_id in self._editor_id_to_label:
            self._editor_folder_id = selected_folder_id
            chosen_label = self._editor_id_to_label[selected_folder_id]
        else:
            self._editor_folder_id = None
            chosen_label = labels[0] if labels else "📁 Sem pasta (Raiz)"
        self.combo_folder.set(chosen_label)

    def _get_editor_selected_folder_id(self) -> Optional[int]:
        current_label = self.combo_folder.get()
        if current_label in self._editor_label_to_id:
            self._editor_folder_id = self._editor_label_to_id[current_label]
            return self._editor_folder_id
        return self._editor_folder_id

    def _refresh_tree(self):
        """
        Renderiza a lista lateral:
        - Se houver texto no campo de busca, pesquisa exclusivamente pelo nome da nota salva
          e exibe as notas correspondentes (estilo '📄 NOME DA NOTA').
        - Se a busca estiver vazia, renderiza a árvore hierárquica de pastas, subpastas e notas.
        """
        self._tree_tooltips.clear()
        self._folder_row_widgets.clear()
        for widget in self.tree_scroll.winfo_children():
            widget.destroy()

        query = self.entry_search.get().strip()
        all_notes = self.note_service.list_notes(self.current_user.id, all_notes=True)
        self.lbl_total_notes.configure(
            text=f"{len(all_notes)} {'nota' if len(all_notes) == 1 else 'notas'}"
        )

        if query:
            if not self.btn_clear_search.winfo_ismapped():
                self.btn_clear_search.pack(side="right", padx=(4, 0))
            self._render_search_results(query)
        else:
            if self.btn_clear_search.winfo_ismapped():
                self.btn_clear_search.pack_forget()
            self._render_hierarchy_tree(all_notes)

        self._update_selected_context_label()
        self._last_data_fingerprint = get_data_fingerprint(
            self.note_service.db_path, self.current_user.id, ("notes", "note_folders")
        )

    def _render_search_results(self, query: str):
        """Exibe os resultados filtrados pelo nome da nota salva."""
        matching_notes = self.note_service.search_notes_by_title(self.current_user.id, query)
        path_map = self.note_service.get_folder_path_map(self.current_user.id)

        lbl_info = ctk.CTkLabel(
            self.tree_scroll,
            text=f"🔍 {len(matching_notes)} resultado(s) para '{self._truncate_label(query, 18)}'",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        )
        lbl_info.pack(fill="x", padx=6, pady=(4, 6))

        if not matching_notes:
            lbl_empty = ctk.CTkLabel(
                self.tree_scroll,
                text="Nenhuma nota encontrada\ncom esse nome.",
                font=ctk.CTkFont(size=12),
                text_color=config.COLORS["text_muted"],
                justify="center",
            )
            lbl_empty.pack(fill="x", padx=10, pady=25)
            return

        for note in matching_notes:
            folder_path = path_map.get(note.folder_id, "") if note.folder_id else ""
            self._create_note_row_widget(
                parent=self.tree_scroll,
                note=note,
                depth=0,
                subtitle_path=folder_path,
            )

    def _expand_folder_and_ancestors(
        self, folder_id: Optional[int], folders: Optional[List[NoteFolder]] = None
    ):
        """Expande uma pasta e todos os seus ancestrais na árvore lateral."""
        if folder_id is None:
            return
        if folders is None:
            folders = self.note_service.list_folders(self.current_user.id)
        folder_map = {f.id: f for f in folders if f.id is not None}
        curr_id: Optional[int] = folder_id
        visited = set()
        while curr_id is not None and curr_id in folder_map and curr_id not in visited:
            visited.add(curr_id)
            self.expanded_folders.add(curr_id)
            curr_id = folder_map[curr_id].parent_id

    def _render_hierarchy_tree(self, all_notes: List[NoteItem]):
        """Exibe a árvore hierárquica de pastas, subpastas e notas."""
        folders = self.note_service.list_folders(self.current_user.id)

        # Na primeira carga, as pastas iniciam minimizadas/fechadas por padrão
        # (são abertas somente quando o usuário clica na pasta)
        if not self._initial_expansion_done:
            self._initial_expansion_done = True
            if self.selected_folder_id is not None and folders:
                self._expand_folder_and_ancestors(self.selected_folder_id, folders)

        children_folders: Dict[Optional[int], List[NoteFolder]] = {}
        for f in folders:
            children_folders.setdefault(f.parent_id, []).append(f)

        notes_by_folder: Dict[Optional[int], List[NoteItem]] = {}
        for n in all_notes:
            notes_by_folder.setdefault(n.folder_id, []).append(n)

        if not folders and not all_notes:
            lbl_empty = ctk.CTkLabel(
                self.tree_scroll,
                text="Nenhuma nota ou pasta criada.\n\nClique em '📄 + Nota' ou '📁 + Pasta'\npara começar a organizar!",
                font=ctk.CTkFont(size=12),
                text_color=config.COLORS["text_muted"],
                justify="center",
            )
            lbl_empty.pack(fill="x", padx=10, pady=30)
            return

        def _render_level(parent_id: Optional[int], depth: int):
            # 1. Renderiza pastas deste nível
            for folder in children_folders.get(parent_id, []):
                is_expanded = folder.id in self.expanded_folders
                self._create_folder_row_widget(
                    parent=self.tree_scroll,
                    folder=folder,
                    depth=depth,
                    is_expanded=is_expanded,
                )
                if is_expanded:
                    _render_level(folder.id, depth + 1)

            # 2. Renderiza notas pertencentes a este nível/pasta
            for note in notes_by_folder.get(parent_id, []):
                self._create_note_row_widget(
                    parent=self.tree_scroll,
                    note=note,
                    depth=depth,
                )

        _render_level(None, 0)

    def _create_folder_row_widget(
        self,
        parent,
        folder: NoteFolder,
        depth: int,
        is_expanded: bool,
    ):
        is_selected_folder = (self.selected_folder_id == folder.id)
        is_ignored = bool(folder.ignore_in_search)

        panel_bg = self._resolve_color(config.COLORS["card_dark"])
        hover_bg = self._resolve_color(config.COLORS["card_dark_alt"])
        txt_normal = self._resolve_color(config.COLORS["text_dark"])
        txt_muted = self._resolve_color(config.COLORS["text_muted"])
        warn_bg = self._resolve_color(config.COLORS["warning"])
        ui_fam = str(get_active_visual_settings().get("fonte_geral") or "Segoe UI")

        row_bg = hover_bg if is_selected_folder else panel_bg
        row_fg = txt_normal if (is_selected_folder or not is_ignored) else txt_muted

        row_frame = tk.Frame(parent, bg=panel_bg, bd=0, highlightthickness=0)
        row_frame.pack(fill="x", padx=(depth * 14, 0), pady=1)

        arrow = "▾" if is_expanded else "▸"
        icon = "📂" if is_expanded else "📁"
        extra_trim = 7 if is_ignored else 4
        max_len = max(12, self.MAX_SIDEBAR_TITLE_CHARS - (depth * 2) - extra_trim)
        display_name = self._truncate_label(folder.name, max_len)

        btn_folder = tk.Button(
            row_frame,
            text=f" {arrow} {icon}  {display_name}",
            anchor="w",
            font=(ui_fam, 10, "bold"),
            bg=row_bg,
            fg=row_fg,
            activebackground=hover_bg,
            activeforeground=txt_normal,
            relief="flat",
            bd=0,
            highlightthickness=0,
            padx=6,
            pady=5,
            cursor="hand2",
            command=lambda fid=folder.id: self._on_folder_row_clicked(fid),
        )
        btn_folder.pack(side="left", fill="x", expand=True)

        if not is_selected_folder:
            btn_folder.bind("<Enter>", lambda _e, b=btn_folder, h=hover_bg: b.configure(bg=h), add="+")
            btn_folder.bind("<Leave>", lambda _e, b=btn_folder, n=row_bg: b.configure(bg=n), add="+")

        # Botão compacto de menu de ações da pasta
        btn_menu = tk.Button(
            row_frame,
            text="⋯",
            width=2,
            font=(ui_fam, 10, "bold"),
            bg=panel_bg,
            fg=txt_muted,
            activebackground=hover_bg,
            activeforeground=txt_normal,
            relief="flat",
            bd=0,
            highlightthickness=0,
            padx=4,
            pady=4,
            cursor="hand2",
            command=lambda f=folder, w=btn_folder: self._show_folder_context_menu_at_widget(f, w),
        )
        btn_menu.pack(side="right", padx=(2, 0))
        btn_menu.bind("<Enter>", lambda _e, b=btn_menu, h=hover_bg: b.configure(bg=h), add="+")
        btn_menu.bind("<Leave>", lambda _e, b=btn_menu, n=panel_bg: b.configure(bg=n), add="+")

        badge_ignored = None
        if is_ignored:
            badge_ignored = tk.Label(
                row_frame,
                text="🚫",
                font=(ui_fam, 9, "bold"),
                bg=warn_bg,
                fg="#FFFFFF",
                padx=4,
                pady=1,
                cursor="hand2",
            )
            badge_ignored.pack(side="right", padx=(2, 0))
            badge_ignored.bind("<Button-1>", lambda _e=None, fid=folder.id: self._on_folder_row_clicked(fid))
            badge_ignored.bind("<Button-3>", lambda e, f=folder: self._show_folder_context_menu(e, f))
            badge_ignored.bind("<Button-2>", lambda e, f=folder: self._show_folder_context_menu(e, f))
            self._tree_tooltips.extend([
                WidgetTooltip(
                    badge_ignored,
                    "Ignorada na Pesquisa Avançada (clique com o botão direito para alterar)",
                ),
                WidgetTooltip(
                    btn_folder,
                    f"{folder.name} — Ignorada na Pesquisa Avançada",
                ),
            ])

        btn_folder.bind("<Button-3>", lambda e, f=folder: self._show_folder_context_menu(e, f))
        btn_folder.bind("<Button-2>", lambda e, f=folder: self._show_folder_context_menu(e, f))

        if folder.id is not None:
            self._folder_row_widgets[folder.id] = {
                "frame": row_frame,
                "button": btn_folder,
                "badge_ignored": badge_ignored,
                "folder": folder,
            }

    def _create_note_row_widget(
        self,
        parent,
        note: NoteItem,
        depth: int,
        subtitle_path: str = "",
    ):
        is_active = (self.active_note is not None and self.active_note.id == note.id)

        panel_bg = self._resolve_color(config.COLORS["card_dark"])
        hover_bg = self._resolve_color(config.COLORS["card_dark_alt"])
        primary_bg = self._resolve_color(config.COLORS["primary"])
        primary_hover = self._resolve_color(config.COLORS["primary_hover"])
        txt_normal = self._resolve_color(config.COLORS["text_dark"])
        txt_muted = self._resolve_color(config.COLORS["text_muted"])
        ui_fam = str(get_active_visual_settings().get("fonte_geral") or "Segoe UI")

        row_frame = tk.Frame(parent, bg=panel_bg, bd=0, highlightthickness=0)
        row_frame.pack(fill="x", padx=(depth * 14, 0), pady=1)

        max_len = max(16, self.MAX_SIDEBAR_TITLE_CHARS - (depth * 2))
        truncated_title = self._truncate_label(note.title, max_len)

        if subtitle_path:
            short_path = self._truncate_label(subtitle_path, 22)
            label_text = f" 📄  {truncated_title}\n       📁 {short_path}"
            pad_y = 4
        else:
            label_text = f" 📄  {truncated_title}"
            pad_y = 5

        base_bg = primary_bg if is_active else panel_bg
        enter_bg = primary_hover if is_active else hover_bg
        base_fg = "#FFFFFF" if is_active else txt_normal

        btn_note = tk.Button(
            row_frame,
            text=label_text,
            anchor="w",
            justify="left",
            font=(ui_fam, 10, "bold" if is_active else "normal"),
            bg=base_bg,
            fg=base_fg,
            activebackground=enter_bg,
            activeforeground=base_fg,
            relief="flat",
            bd=0,
            highlightthickness=0,
            padx=6,
            pady=pad_y,
            cursor="hand2",
            command=lambda n=note: self._on_note_row_clicked(n),
        )
        btn_note.pack(side="left", fill="x", expand=True)
        btn_note.bind("<Enter>", lambda _e, b=btn_note, h=enter_bg: b.configure(bg=h), add="+")
        btn_note.bind("<Leave>", lambda _e, b=btn_note, n=base_bg: b.configure(bg=n), add="+")

        # Botão compacto de menu de ações da nota (incluindo Mover de Pasta)
        btn_note_menu = tk.Button(
            row_frame,
            text="⋯",
            width=2,
            font=(ui_fam, 10, "bold"),
            bg=panel_bg,
            fg=txt_muted,
            activebackground=hover_bg,
            activeforeground=txt_normal,
            relief="flat",
            bd=0,
            highlightthickness=0,
            padx=4,
            pady=4,
            cursor="hand2",
            command=lambda n=note, w=btn_note: self._show_note_context_menu_at_widget(n, w),
        )
        btn_note_menu.pack(side="right", padx=(2, 0))
        btn_note_menu.bind("<Enter>", lambda _e, b=btn_note_menu, h=hover_bg: b.configure(bg=h), add="+")
        btn_note_menu.bind("<Leave>", lambda _e, b=btn_note_menu, n=panel_bg: b.configure(bg=n), add="+")

        btn_note.bind("<Button-3>", lambda e, n=note: self._show_note_context_menu(e, n))
        btn_note.bind("<Button-2>", lambda e, n=note: self._show_note_context_menu(e, n))

    # =========================================================================
    # Interações de Pastas, Subpastas e Pesquisa
    # =========================================================================

    def _on_search_changed(self, event=None):
        self._refresh_tree()

    def _clear_search(self):
        self.entry_search.delete(0, "end")
        self._refresh_tree()

    def _select_root_folder(self):
        self.selected_folder_id = None
        if self.active_note is None:
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(None)
            finally:
                self._suppress_change_events = False
        self._refresh_tree()

    def _on_folder_row_clicked(self, folder_id: int):
        self.selected_folder_id = folder_id
        if folder_id in self.expanded_folders:
            self.expanded_folders.remove(folder_id)
        else:
            self.expanded_folders.add(folder_id)

        # Se estiver criando uma nota nova ainda não salva, já sugere a pasta clicada
        if self.active_note is None:
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(folder_id)
            finally:
                self._suppress_change_events = False

        self._refresh_tree()

    def _on_new_folder_clicked(self, parent_folder_id: Optional[int] = None):
        default_parent = parent_folder_id if parent_folder_id is not None else self.selected_folder_id
        diag = FolderDialog(
            self,
            note_service=self.note_service,
            user_id=self.current_user.id,
            folder=None,
            default_parent_id=default_parent,
        )
        if diag.result_folder:
            new_f = diag.result_folder
            self._expand_folder_and_ancestors(new_f.id)
            self.selected_folder_id = new_f.id

            current_editor_folder = (
                self.active_note.folder_id if self.active_note is not None else new_f.id
            )
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(current_editor_folder)
            finally:
                self._suppress_change_events = False
            self._refresh_tree()

    def _apply_folder_moved_or_updated(self, updated: NoteFolder):
        """
        Atualiza a árvore e os seletores após renomear ou mover uma pasta, preservando
        integralmente o folder_id real da nota ativa sem jamais reinterpretar por nome.
        """
        self._expand_folder_and_ancestors(updated.id)
        self.selected_folder_id = updated.id

        if self.active_note is not None:
            # Atualiza o nome de pasta auxiliar da nota ativa sem perder alterações não salvas
            # e preservando exatamente o folder_id original da nota.
            fresh_note = self.note_service.get_note(self.current_user.id, self.active_note.id)
            if fresh_note is not None:
                self.active_note.folder_id = fresh_note.folder_id
                self.active_note.folder_name = fresh_note.folder_name
            target_editor_folder_id = (
                self.active_note.folder_id
                if not self.has_unsaved_changes
                else self._editor_folder_id
            )
        else:
            target_editor_folder_id = self._editor_folder_id

        self._suppress_change_events = True
        try:
            self._refresh_folder_combo(target_editor_folder_id)
        finally:
            self._suppress_change_events = False
        self._refresh_tree()

    def _on_edit_folder(self, folder: NoteFolder):
        fresh_folder = self.note_service.get_folder(self.current_user.id, folder.id)
        if not fresh_folder:
            self._refresh_tree()
            return
        diag = FolderDialog(
            self,
            note_service=self.note_service,
            user_id=self.current_user.id,
            folder=fresh_folder,
        )
        if diag.result_folder:
            self._apply_folder_moved_or_updated(diag.result_folder)

    def _quick_move_folder(self, folder: NoteFolder, target_parent_id: Optional[int]):
        """Move imediatamente uma pasta para o parent_id informado (identificação por ID)."""
        try:
            updated = self.note_service.move_folder(
                user_id=self.current_user.id,
                folder_id=folder.id,
                new_parent_id=target_parent_id,
            )
            self._apply_folder_moved_or_updated(updated)
        except Exception as e:
            show_message(self, "Não foi possível mover a pasta", str(e), kind="danger")

    def _on_delete_folder(self, folder: NoteFolder):
        confirmed = ask_confirmation(
            self,
            "Excluir Pasta",
            f"Deseja realmente excluir a pasta '{folder.name}'?\n\n"
            "Atenção: Todas as subpastas e notas contidas dentro dela também serão excluídas.",
            kind="danger",
        )
        if not confirmed:
            return

        descendants = self.note_service.get_descendant_folder_ids(self.current_user.id, folder.id)
        affected_folder_ids = {folder.id} | descendants

        self.note_service.delete_folder(self.current_user.id, folder.id)

        if self.selected_folder_id in affected_folder_ids:
            self.selected_folder_id = None

        if self.active_note and self.active_note.folder_id in affected_folder_ids:
            self.has_unsaved_changes = False
            self._prepare_blank_note(folder_id=None)
            target_editor_folder = None
        elif self.active_note is not None:
            target_editor_folder = self.active_note.folder_id
        elif self._editor_folder_id in affected_folder_ids:
            target_editor_folder = None
        else:
            target_editor_folder = self._editor_folder_id

        self._suppress_change_events = True
        try:
            self._refresh_folder_combo(target_editor_folder)
        finally:
            self._suppress_change_events = False
        self._refresh_tree()

    def _show_folder_context_menu_at_widget(self, folder: NoteFolder, widget):
        x = widget.winfo_rootx() + 40
        y = widget.winfo_rooty() + widget.winfo_height()
        self._popup_folder_menu(folder, x, y)

    def _show_folder_context_menu(self, event, folder: NoteFolder):
        self._popup_folder_menu(folder, event.x_root, event.y_root)

    def _on_toggle_folder_ignore_in_search(
        self,
        folder: NoteFolder,
        include_subfolders: Optional[bool] = None,
    ) -> Optional[Tuple[NoteFolder, List[int]]]:
        """
        Ativa ou desativa a opção 'Ignorar na Pesquisa' para a pasta selecionada (por ID).
        Se a pasta possuir subpastas e `include_subfolders` não tiver sido fornecido,
        oferece ao usuário a escolha de aplicar somente a esta pasta ou também a todas as subpastas.
        """
        fresh = self.note_service.get_folder(self.current_user.id, folder.id)
        if fresh is None:
            self._refresh_tree()
            return None

        target_ignore = not fresh.ignore_in_search
        apply_subs = include_subfolders

        if apply_subs is None:
            descendants = self.note_service.get_descendant_folder_ids(
                self.current_user.id, fresh.id
            )
            if descendants:
                dlg = IgnoreSearchScopeDialog(
                    self,
                    folder_name=fresh.name,
                    target_ignore=target_ignore,
                    subfolders_count=len(descendants),
                )
                if dlg.choice is None:
                    return None
                apply_subs = (dlg.choice == "with_subfolders")
            else:
                apply_subs = False

        try:
            updated, affected_ids = self.note_service.set_folder_ignore_in_search(
                user_id=self.current_user.id,
                folder_id=fresh.id,
                ignore=target_ignore,
                include_subfolders=bool(apply_subs),
            )
        except Exception as e:
            show_message(
                self,
                "Erro ao Atualizar Pasta",
                f"Não foi possível salvar a configuração da pasta:\n{e}",
                kind="danger",
            )
            return None

        self._refresh_tree()
        return updated, affected_ids

    def _apply_ignore_to_all_subfolders(self, folder: NoteFolder, ignore: bool):
        """Aplica diretamente o estado 'Ignorar na Pesquisa' à pasta e a todas as suas subpastas."""
        try:
            self.note_service.set_folder_ignore_in_search(
                user_id=self.current_user.id,
                folder_id=folder.id,
                ignore=bool(ignore),
                include_subfolders=True,
            )
        except Exception as e:
            show_message(
                self,
                "Erro ao Atualizar Subpastas",
                f"Não foi possível aplicar a configuração às subpastas:\n{e}",
                kind="danger",
            )
            return
        self._refresh_tree()

    def _build_folder_context_menu(self, folder: NoteFolder) -> tk.Menu:
        fresh_folder = self.note_service.get_folder(self.current_user.id, folder.id) or folder

        mode = ctk.get_appearance_mode()
        is_dark = (mode == "Dark")
        menu_bg = config.COLORS["card_dark"][1 if is_dark else 0]
        menu_fg = config.COLORS["text_dark"][1 if is_dark else 0]
        active_bg = config.COLORS["primary"][1 if is_dark else 0]

        menu = tk.Menu(
            self,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground="#FFFFFF",
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )
        menu.add_command(
            label=f"📄 Nova Nota em '{fresh_folder.name}'",
            command=lambda: self._create_note_in_folder(fresh_folder.id),
        )
        menu.add_command(
            label=f"📁 Nova Subpasta em '{fresh_folder.name}'",
            command=lambda: self._on_new_folder_clicked(parent_folder_id=fresh_folder.id),
        )
        menu.add_command(
            label=f"📥 Importar Arquivos para '{fresh_folder.name}'...",
            command=lambda: self._on_import_notes_clicked(default_folder_id=fresh_folder.id),
        )
        menu.add_separator()

        ignore_label = (
            "✔ Ignorar na Pesquisa"
            if fresh_folder.ignore_in_search
            else "☐ Ignorar na Pesquisa"
        )
        menu.add_command(
            label=ignore_label,
            command=lambda f=fresh_folder: self._on_toggle_folder_ignore_in_search(f),
        )
        if fresh_folder.ignore_in_search:
            all_folders_map = {
                f.id: f
                for f in self.note_service.list_folders(self.current_user.id)
                if f.id is not None
            }
            desc_ids = self.note_service._collect_descendant_ids(
                list(all_folders_map.values()), fresh_folder.id
            )
            if any(
                did in all_folders_map and not all_folders_map[did].ignore_in_search
                for did in desc_ids
            ):
                menu.add_command(
                    label="📂 Aplicar 'Ignorar na Pesquisa' às subpastas",
                    command=lambda f=fresh_folder: self._apply_ignore_to_all_subfolders(f, True),
                )
        menu.add_separator()
        menu.add_command(
            label="✏️ Renomear / Mover Pasta...",
            command=lambda f=fresh_folder: self._on_edit_folder(f),
        )

        # Submenu rápido para mover a pasta diretamente para outro destino (identificado por ID)
        move_folder_submenu = tk.Menu(
            menu,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground="#FFFFFF",
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )
        folder_dest_options = self.note_service.get_folder_tree_options(
            self.current_user.id, exclude_folder_id=fresh_folder.id
        )
        for dest_id, dest_label in folder_dest_options:
            is_current_parent = (dest_id == fresh_folder.parent_id)
            prefix = "✔ " if is_current_parent else "    "
            move_folder_submenu.add_command(
                label=f"{prefix}{dest_label}",
                state="disabled" if is_current_parent else "normal",
                command=lambda target_pid=dest_id, f=fresh_folder: self._quick_move_folder(f, target_pid),
            )
        menu.add_cascade(label="📂 Mover pasta para", menu=move_folder_submenu)

        menu.add_command(
            label="🗑️ Excluir Pasta",
            command=lambda f=fresh_folder: self._on_delete_folder(f),
        )
        return menu

    def _popup_folder_menu(self, folder: NoteFolder, x_root: int, y_root: int):
        menu = self._build_folder_context_menu(folder)
        try:
            menu.tk_popup(x_root, y_root)
        finally:
            menu.grab_release()

    def _show_note_context_menu_at_widget(self, note: NoteItem, widget):
        x = widget.winfo_rootx() + 40
        y = widget.winfo_rooty() + widget.winfo_height()
        self._popup_note_menu(note, x, y)

    def _show_note_context_menu(self, event, note: NoteItem):
        self._popup_note_menu(note, event.x_root, event.y_root)

    def _popup_note_menu(self, note: NoteItem, x_root: int, y_root: int):
        mode = ctk.get_appearance_mode()
        is_dark = (mode == "Dark")
        menu_bg = config.COLORS["card_dark"][1 if is_dark else 0]
        menu_fg = config.COLORS["text_dark"][1 if is_dark else 0]
        active_bg = config.COLORS["primary"][1 if is_dark else 0]

        menu = tk.Menu(
            self,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground="#FFFFFF",
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )
        menu.add_command(
            label=f"📄 Abrir '{self._truncate_label(note.title, 25)}'",
            command=lambda: self._on_note_row_clicked(note),
        )
        menu.add_separator()

        # Opção principal que abre o modal de mover nota
        menu.add_command(
            label="📂 Mover de Pasta...",
            font=("Segoe UI", 10, "bold"),
            command=lambda: self._open_move_note_dialog(note),
        )

        # Submenu rápido com todas as pastas para mover com 1 clique
        move_submenu = tk.Menu(
            menu,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground="#FFFFFF",
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )
        folder_options = self.note_service.get_folder_tree_options(self.current_user.id)
        for fid, flabel in folder_options:
            is_current = (fid == note.folder_id)
            prefix = "✔ " if is_current else "    "
            move_submenu.add_command(
                label=f"{prefix}{flabel}",
                state="disabled" if is_current else "normal",
                command=lambda target_fid=fid, n=note: self._quick_move_note_to_folder(n, target_fid),
            )
        menu.add_cascade(label="📁 Mover direto para", menu=move_submenu)

        menu.add_separator()
        menu.add_command(
            label="📤 Exportar para TXT",
            command=lambda: self._export_specific_note(note),
        )
        menu.add_command(
            label="🗑️ Excluir Nota",
            command=lambda: self._delete_specific_note(note),
        )
        try:
            menu.tk_popup(x_root, y_root)
        finally:
            menu.grab_release()

    def _on_move_current_note_clicked(self):
        """Acionado pelo botão '📂 Mover de Pasta' na barra de ações do editor."""
        if self.active_note is None:
            if self.entry_title.get().strip():
                if not self.save_current_note(silent=True):
                    return
            else:
                show_message(
                    self,
                    "Mover Nota de Pasta",
                    "Selecione uma nota salva na lista à esquerda (ou salve a nota atual) para movê-la de pasta.",
                    kind="info",
                )
                return

        if self.active_note:
            self._open_move_note_dialog(self.active_note)

    def _open_move_note_dialog(self, note: NoteItem):
        """Abre o diálogo modal para escolher a pasta de destino e move a nota."""
        # Se a nota sendo movida for a nota ativa e tiver edições pendentes, salva antes
        if self.active_note and self.active_note.id == note.id and self.has_unsaved_changes:
            if self.entry_title.get().strip():
                self.save_current_note(silent=True)
                note = self.active_note

        diag = MoveNoteDialog(
            self,
            note_service=self.note_service,
            user_id=self.current_user.id,
            note=note,
        )
        if diag.result_note:
            moved = diag.result_note
            self._apply_note_moved(moved)

    def _quick_move_note_to_folder(self, note: NoteItem, target_folder_id: Optional[int]):
        """Move imediatamente uma nota para a pasta escolhida no menu rápido."""
        try:
            if self.active_note and self.active_note.id == note.id and self.has_unsaved_changes:
                if self.entry_title.get().strip():
                    self.save_current_note(silent=True)

            moved = self.note_service.move_note(
                user_id=self.current_user.id,
                note_id=note.id,
                target_folder_id=target_folder_id,
            )
            self._apply_note_moved(moved)
        except Exception as e:
            show_message(self, "Erro ao Mover Nota", str(e), kind="danger")

    def _apply_note_moved(self, moved_note: NoteItem):
        """Atualiza o estado da árvore e do editor após mover uma nota de pasta."""
        if moved_note.folder_id is not None:
            self._expand_folder_and_ancestors(moved_note.folder_id)

        self.selected_folder_id = moved_note.folder_id

        if self.active_note and self.active_note.id == moved_note.id:
            self.active_note = moved_note
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(moved_note.folder_id)
            finally:
                self._suppress_change_events = False
            self._update_status_indicator(saved=True, timestamp=moved_note.updated_at)
        else:
            target_editor_folder = (
                self.active_note.folder_id if self.active_note is not None else self._editor_folder_id
            )
            self._suppress_change_events = True
            try:
                self._refresh_folder_combo(target_editor_folder)
            finally:
                self._suppress_change_events = False

        self._refresh_tree()

    # =========================================================================
    # Carregamento, Criação, Salvamento e Exclusão de Notas
    # =========================================================================

    def _create_note_in_folder(self, folder_id: Optional[int]):
        if not self.confirm_discard_if_unsaved():
            return
        self.selected_folder_id = folder_id
        if folder_id is not None:
            self.expanded_folders.add(folder_id)
        self._prepare_blank_note(folder_id=folder_id)
        self._refresh_tree()
        self.entry_title.focus_set()

    def _on_new_note_clicked(self):
        self._create_note_in_folder(self.selected_folder_id)

    def _prepare_blank_note(self, folder_id: Optional[int] = None):
        """Prepara o editor para uma nova nota em branco."""
        if self.autosave_timer_id:
            self.after_cancel(self.autosave_timer_id)
            self.autosave_timer_id = None

        self._suppress_change_events = True
        try:
            self.active_note = None
            self.entry_title.delete(0, "end")
            if hasattr(self, "image_manager"):
                self.image_manager.clear(release_pending=True)
            self.txt_content.delete("1.0", "end")
            self._refresh_folder_combo(folder_id)
            self.has_unsaved_changes = False
            self.lbl_save_status.configure(
                text="🟢 Nova nota (preencha o nome para salvar)",
                text_color=config.COLORS["text_muted"],
            )
            self._update_counts()
            self._clear_spelling_tags()
            clear_syntax_tags(self.txt_content._textbox)
            if hasattr(self, "rich_text"):
                self.rich_text.reset()
            reset_undo_stack(self.txt_content)
            if hasattr(self, "find_bar"):
                self.find_bar.on_document_changed()
        finally:
            self._suppress_change_events = False

    def _on_note_row_clicked(self, note: NoteItem):
        """Abre a nota clicada na barra lateral."""
        if self.active_note and self.active_note.id == note.id:
            return
        if not self.confirm_discard_if_unsaved():
            return
        self.load_note(note.id)

    def load_note(self, note_id: int, preserve_highlight: bool = False) -> bool:
        """Carrega uma nota salva pelo ID no editor."""
        if not preserve_highlight:
            self.highlight_query = ""
            self._search_matches = []
            self._current_match_idx = -1

        if self.autosave_timer_id:
            self.after_cancel(self.autosave_timer_id)
            self.autosave_timer_id = None

        fresh_note = self.note_service.get_note(self.current_user.id, note_id)
        if not fresh_note:
            show_message(self, "Aviso", "A nota selecionada não foi encontrada.", kind="warning")
            self._refresh_tree()
            return False

        self._suppress_change_events = True
        try:
            self.active_note = fresh_note
            self.selected_folder_id = fresh_note.folder_id
            if fresh_note.folder_id is not None:
                self._expand_folder_and_ancestors(fresh_note.folder_id)

            self.entry_title.delete(0, "end")
            self.entry_title.insert(0, fresh_note.title)

            self._spellcheck_gen += 1
            note_content = fresh_note.content or ""
            tb = self.txt_content._textbox
            try:
                tb.configure(undo=False)
            except Exception:
                pass
            if hasattr(self, "image_manager"):
                self.image_manager.clear(release_pending=True)
            tb.delete("1.0", "end")
            if note_content:
                tb.insert("1.0", note_content)
            clear_syntax_tags(tb, "1.0", "end")
            self._clear_spelling_tags()
            if note_content:
                auto_highlight_content(self.txt_content, content=note_content)
            if hasattr(self, "rich_text"):
                self.rich_text.load(getattr(fresh_note, "formatting_json", ""))
            try:
                tb.configure(undo=True)
            except Exception:
                pass
            reset_undo_stack(self.txt_content)

            self._refresh_folder_combo(fresh_note.folder_id)
            self.has_unsaved_changes = False
            self._update_status_indicator(saved=True, timestamp=fresh_note.updated_at)
            self._update_counts()
            self._schedule_spellcheck()
        finally:
            self._suppress_change_events = False

        self._refresh_tree()
        if preserve_highlight and self.highlight_query:
            if hasattr(self, "find_bar") and self.find_bar.is_open:
                self.find_bar.close(restore_focus=False)
            self._apply_search_highlights()
        elif hasattr(self, "find_bar"):
            self.find_bar.on_document_changed()
        else:
            clear_search_highlights(self.txt_content)
        return True

    def _apply_search_highlights(self):
        if not self.highlight_query:
            return
        self._search_matches = highlight_search_matches(self.txt_content, self.highlight_query)
        if self._search_matches:
            self._current_match_idx = focus_search_match(self.txt_content, self._search_matches, 0)
            self.lbl_save_status.configure(
                text=f"🔍 {self._current_match_idx + 1}/{len(self._search_matches)} (F3: Próxima)",
                text_color=config.COLORS["warning"],
            )
            self.txt_content.focus_set()

    def _next_search_match(self):
        if not self.winfo_exists():
            return
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.next_match()
            return
        if not self.highlight_query:
            return
        self._search_matches = highlight_search_matches(self.txt_content, self.highlight_query)
        if not self._search_matches:
            return
        next_idx = 0 if self._current_match_idx < 0 else (self._current_match_idx + 1) % len(self._search_matches)
        self._current_match_idx = focus_search_match(self.txt_content, self._search_matches, next_idx)
        self.lbl_save_status.configure(
            text=f"🔍 {self._current_match_idx + 1}/{len(self._search_matches)} (F3: Próxima)",
            text_color=config.COLORS["warning"],
        )

    def _prev_search_match(self):
        if not self.winfo_exists():
            return
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.prev_match()
            return
        if not self.highlight_query:
            return
        self._search_matches = highlight_search_matches(self.txt_content, self.highlight_query)
        if not self._search_matches:
            return
        prev_idx = (len(self._search_matches) - 1) if self._current_match_idx <= 0 else (self._current_match_idx - 1)
        self._current_match_idx = focus_search_match(self.txt_content, self._search_matches, prev_idx)
        self.lbl_save_status.configure(
            text=f"🔍 {self._current_match_idx + 1}/{len(self._search_matches)} (F3: Próxima)",
            text_color=config.COLORS["warning"],
        )

    def _on_folder_combo_changed(self, selected_label: str):
        if self._suppress_change_events:
            return
        if selected_label in self._editor_label_to_id:
            self._editor_folder_id = self._editor_label_to_id[selected_label]
        # Se a nota já existe no banco e possui título válido, move imediatamente para a pasta selecionada
        if self.active_note is not None and self.entry_title.get().strip():
            new_folder_id = self._get_editor_selected_folder_id()
            if new_folder_id != self.active_note.folder_id:
                if self.save_current_note(silent=True):
                    self._apply_note_moved(self.active_note)
                    return
        self._on_field_modified()

    def _on_field_modified(self, event=None):
        """Detecta alterações no título, pasta ou conteúdo da nota."""
        if self._suppress_change_events:
            return

        self._update_counts()
        self._schedule_spellcheck()
        if hasattr(self, "find_bar") and self.find_bar.is_open:
            self.find_bar.refresh_if_open()

        curr_title = self.entry_title.get().strip()
        curr_content = self.txt_content.get("1.0", "end-1c")
        curr_folder_id = self._get_editor_selected_folder_id()
        curr_fmt = self.rich_text.serialize() if hasattr(self, "rich_text") else ""

        if self.active_note is None:
            is_dirty = bool(curr_title or curr_content.strip() or curr_fmt)
        else:
            orig_fmt = getattr(self.active_note, "formatting_json", "") or ""
            is_dirty = (
                curr_title != self.active_note.title
                or curr_content != (self.active_note.content or "")
                or curr_folder_id != self.active_note.folder_id
                or curr_fmt != orig_fmt
            )

        if is_dirty:
            if not self.has_unsaved_changes:
                self.has_unsaved_changes = True
                self._update_status_indicator(saved=False)

            # Autosave só dispara automaticamente se a nota já tiver um nome definido
            if self.autosave_enabled.get() and curr_title:
                if self.autosave_timer_id:
                    self.after_cancel(self.autosave_timer_id)
                self.autosave_timer_id = self.after(
                    config.AUTOSAVE_DELAY_SECONDS * 1000, self._handle_autosave
                )
        else:
            if self.has_unsaved_changes:
                self.has_unsaved_changes = False
                ts = self.active_note.updated_at if self.active_note else ""
                self._update_status_indicator(saved=True, timestamp=ts)

    def _update_counts(self):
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
        if self.has_unsaved_changes and self.entry_title.get().strip():
            self.save_current_note(silent=True)

    def save_current_note(self, silent: bool = False) -> bool:
        """Salva ou atualiza a nota atual no banco de dados."""
        if self.autosave_timer_id:
            self.after_cancel(self.autosave_timer_id)
            self.autosave_timer_id = None

        title = self.entry_title.get().strip()
        content = self.txt_content.get("1.0", "end-1c")
        folder_id = self._get_editor_selected_folder_id()

        if not title:
            if not silent:
                show_message(
                    self,
                    "Nome da Nota Obrigatório",
                    "Digite um nome para a nota no campo 'Nome da Nota' antes de salvar.",
                    kind="warning",
                )
                self.entry_title.focus_set()
            return False

        try:
            if not silent:
                self.lbl_save_status.configure(
                    text="🟡 Salvando...",
                    text_color=config.COLORS["warning"],
                )
                self.update_idletasks()

            note_id = self.active_note.id if self.active_note else None
            fmt_json = self.rich_text.serialize() if hasattr(self, "rich_text") else ""
            saved_note = self.note_service.save_note(
                user_id=self.current_user.id,
                title=title,
                content=content,
                folder_id=folder_id,
                note_id=note_id,
                formatting_json=fmt_json,
            )

            self.active_note = saved_note
            if hasattr(self, "image_manager"):
                self.image_manager.on_document_saved()
            self.selected_folder_id = saved_note.folder_id
            self._editor_folder_id = saved_note.folder_id
            if saved_note.folder_id is not None:
                self._expand_folder_and_ancestors(saved_note.folder_id)

            self.has_unsaved_changes = False
            self._update_status_indicator(saved=True, timestamp=saved_note.updated_at)
            self._refresh_tree()

            if not silent:
                self.btn_save.configure(fg_color=config.COLORS["success"])
                self.after(800, lambda: self.btn_save.configure(fg_color=config.COLORS["primary"]))

            return True
        except Exception as e:
            self.lbl_save_status.configure(
                text=f"❌ Erro ao salvar: {str(e)}",
                text_color=config.COLORS["danger"],
            )
            if not silent:
                show_message(self, "Erro ao Salvar Nota", str(e), kind="danger")
            return False

    def confirm_discard_if_unsaved(self) -> bool:
        """
        Verifica se há alterações não salvas antes de mudar de nota, trocar de menu ou fechar o app.
        """
        if not self.has_unsaved_changes:
            return True

        note_title = self.entry_title.get().strip() or (
            self.active_note.title if self.active_note else "Nova Nota"
        )
        custom_msg = (
            f"A nota '{note_title}' possui alterações que ainda não foram salvas no banco de dados.\n\n"
            "O que você deseja fazer?"
        )
        diag = UnsavedChangesDialog(self, note_title, custom_message=custom_msg)
        if diag.result == "save":
            return self.save_current_note()
        elif diag.result == "discard":
            self.has_unsaved_changes = False
            if hasattr(self, "image_manager"):
                self.image_manager.on_document_discarded()
            return True
        else:
            return False

    def _on_delete_current_note(self):
        if self.active_note is None:
            # Apenas limpa os campos se a nota ainda não foi salva
            self._prepare_blank_note(folder_id=self.selected_folder_id)
            return
        self._delete_specific_note(self.active_note)

    def _delete_specific_note(self, note: NoteItem):
        confirmed = ask_confirmation(
            self,
            "Excluir Nota",
            f"Deseja realmente excluir a nota '{note.title}'?",
            kind="danger",
        )
        if not confirmed:
            return

        self.note_service.delete_note(self.current_user.id, note.id)
        if self.active_note and self.active_note.id == note.id:
            self.has_unsaved_changes = False
            self._prepare_blank_note(folder_id=self.selected_folder_id)
        self._refresh_tree()

    def _on_export_note_clicked(self):
        if self.active_note is None and not self.entry_title.get().strip():
            show_message(self, "Aviso", "Selecione ou salve uma nota antes de exportar.", kind="warning")
            return

        if self.has_unsaved_changes and self.entry_title.get().strip():
            if not self.save_current_note(silent=True):
                return

        if self.active_note:
            self._export_specific_note(self.active_note)

    def _export_specific_note(self, note: NoteItem):
        safe_name = re.sub(r'[\\/*?:"<>|]', "_", note.title).strip() or "nota"
        file_path = filedialog.asksaveasfilename(
            parent=self,
            title="Exportar Nota para Arquivo",
            initialfile=f"{safe_name}.txt",
            defaultextension=".txt",
            filetypes=[
                ("Arquivo de Texto (*.txt)", "*.txt"),
                ("Arquivo XML (*.xml)", "*.xml"),
                ("Arquivo Batch (*.bat)", "*.bat"),
                ("Script SQL (*.sql)", "*.sql"),
                ("Todos os Arquivos (*.*)", "*.*"),
            ],
        )
        if file_path:
            path_map = self.note_service.get_folder_path_map(self.current_user.id)
            folder_path = path_map.get(note.folder_id, "Raiz (Sem pasta)") if note.folder_id else "Raiz (Sem pasta)"
            ok, msg = self.note_service.export_note_to_txt(note, file_path, folder_path=folder_path)
            if ok:
                show_message(self, "Sucesso", msg, kind="success")
            else:
                show_message(self, "Erro", msg, kind="danger")

    def _on_import_notes_clicked(self, default_folder_id: Optional[int] = None):
        """
        Permite selecionar um ou vários arquivos (TXT, XML, BAT, SQL) e pergunta em qual pasta
        deseja colocar a(s) nota(s) ou se precisa criar uma nova pasta.
        Não exige formato de data nos nomes dos arquivos.
        """
        if not self.confirm_discard_if_unsaved():
            return

        supported_types = [
            (
                "Formatos Suportados (*.txt;*.doc;*.docx;*.xml;*.bat;*.sql)",
                "*.txt;*.doc;*.docx;*.xml;*.bat;*.sql;*.TXT;*.DOC;*.DOCX;*.XML;*.BAT;*.SQL",
            ),
            ("Documentos do Word (*.doc;*.docx)", "*.doc;*.docx;*.DOC;*.DOCX"),
            ("Arquivos de Texto (*.txt)", "*.txt;*.TXT"),
            ("Arquivos XML (*.xml)", "*.xml;*.XML"),
            ("Arquivos Batch / BAT (*.bat)", "*.bat;*.BAT"),
            ("Scripts SQL (*.sql)", "*.sql;*.SQL"),
            ("Todos os Arquivos (*.*)", "*.*"),
        ]

        file_paths = filedialog.askopenfilenames(
            parent=self,
            title="Selecione o(s) arquivo(s) para importar como Nota(s) (TXT, DOC, DOCX, XML, BAT, SQL)",
            filetypes=supported_types,
        )
        if not file_paths:
            return

        files_list = list(file_paths)
        if len(files_list) == 1:
            desc = f"📄 Arquivo selecionado: {os.path.basename(files_list[0])}"
        else:
            desc = f"📄 {len(files_list)} arquivos selecionados para importação."

        target_default = default_folder_id if default_folder_id is not None else self.selected_folder_id

        diag = SelectImportFolderDialog(
            self,
            note_service=self.note_service,
            user_id=self.current_user.id,
            files_description=desc,
            default_folder_id=target_default,
        )
        if not diag.confirmed:
            return

        target_folder_id = diag.selected_folder_id
        imported_count = 0
        skipped_count = 0
        error_count = 0
        last_imported_note_id: Optional[int] = None

        for fpath in files_list:
            res = self.import_service.import_note_file(
                file_path=fpath,
                user_id=self.current_user.id,
                folder_id=target_folder_id,
                conflict_resolution=ConflictResolution.REPLACE,
            )
            if res["status"] == "imported":
                imported_count += 1
                last_imported_note_id = res.get("note_id") or last_imported_note_id
            elif res["status"] == "skipped":
                skipped_count += 1
            else:
                error_count += 1

        if target_folder_id is not None:
            self._expand_folder_and_ancestors(target_folder_id)
        self.selected_folder_id = target_folder_id
        self._refresh_folder_combo(target_folder_id)
        self._refresh_tree()

        if last_imported_note_id is not None:
            self.load_note(last_imported_note_id)

        path_map = self.note_service.get_folder_path_map(self.current_user.id)
        folder_label = (
            path_map.get(target_folder_id, "Raiz (Sem pasta)")
            if target_folder_id is not None
            else "Raiz (Sem pasta)"
        )
        show_message(
            self,
            "Importação Concluída",
            f"Importação para a pasta '{folder_label}':\n\n"
            f"✅ Importadas: {imported_count}\n"
            f"⚠️ Ignoradas: {skipped_count}\n"
            f"❌ Erros: {error_count}",
            kind="success" if error_count == 0 else "warning",
        )

    # =========================================================================
    # Formatação de Texto (MAIÚSCULO, minúsculo, XML e SQL com cores)
    # =========================================================================

    def _on_uppercase_clicked(self):
        """Converte o texto selecionado no editor (ou no título) para MAIÚSCULO."""
        ok, msg = convert_selection_case(
            self.txt_content,
            uppercase=True,
            fallback_entry=self.entry_title,
        )
        if not ok:
            show_message(self, "Converter para MAIÚSCULO", msg, kind="info")
            return
        self._on_field_modified()

    def _on_lowercase_clicked(self):
        """Converte o texto selecionado no editor (ou no título) para minúsculo."""
        ok, msg = convert_selection_case(
            self.txt_content,
            uppercase=False,
            fallback_entry=self.entry_title,
        )
        if not ok:
            show_message(self, "Converter para minúsculo", msg, kind="info")
            return
        self._on_field_modified()

    def _on_format_xml_clicked(self):
        """Formata e aplica cores de sintaxe XML ao texto selecionado (ou a toda a nota)."""
        if not format_and_highlight_xml(self.txt_content, indent_xml=True):
            show_message(self, "Formatar XML", "Não há texto na nota para formatar como XML.", kind="info")
            return
        self._on_field_modified()

    def _on_format_sql_clicked(self):
        """Formata, indenta e aplica cores de sintaxe SQL ao trecho selecionado (ou aos blocos SQL da nota)."""
        if not format_and_highlight_sql(self.txt_content, format_keywords=True):
            show_message(
                self,
                "Formatar SQL",
                "Nenhum comando SQL encontrado na nota. Selecione o trecho SQL ou escreva uma consulta (ex.: SELECT ... FROM ...) para formatar.",
                kind="info",
            )
            return
        self._on_field_modified()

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

    def _on_undo_clicked(self):
        """Desfaz a última ação (digitação, colagem ou formatação)."""
        perform_undo(self.txt_content, on_change_callback=self._on_field_modified)

    def _on_redo_clicked(self):
        """Refaz a última ação desfeita."""
        perform_redo(self.txt_content, on_change_callback=self._on_field_modified)

    def _on_cut_clicked(self):
        """Recorta o texto selecionado e registra no histórico de desfazer."""
        try:
            commit_history_before_action(self.txt_content)
            self.txt_content._textbox.event_generate("<<Cut>>")
            record_history_after_action(self.txt_content)
            self._on_field_modified()
        except Exception:
            pass

    def _on_print_clicked(self):
        """Salva temporariamente a nota e abre para impressão no Windows."""
        try:
            title = self.entry_title.get().strip() or (self.active_note.title if self.active_note else "Nota")
            content = self.txt_content.get("1.0", "end-1c")

            import tempfile
            import subprocess
            safe_title = re.sub(r'[\\/*?:"<>|]', "_", title).strip() or "nota"
            temp_file = os.path.join(tempfile.gettempdir(), f"{safe_title}.txt")
            header = f"NOTA: {title}\n" + ("=" * 50) + "\n\n"
            with open(temp_file, "w", encoding="utf-8") as f:
                f.write(header + content)

            if os.name == "nt":
                os.startfile(temp_file, "open")
            else:
                subprocess.Popen(["xdg-open", temp_file])
        except Exception as e:
            show_message(self, "Imprimir Nota", f"Não foi possível abrir o arquivo para impressão:\n{e}", kind="warning")

    def _on_insert_image_clicked(self):
        """Abre o seletor de imagens do computador e insere inline na nota."""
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
        Ctrl+C/Ctrl+X, prints e arquivos de imagem) na nota com alta performance.
        """
        text_widget = self.txt_content._textbox
        clipboard_text = ""
        try:
            clipboard_text = self.clipboard_get()
        except tk.TclError:
            clipboard_text = ""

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

        if text_widget.tag_ranges("sel"):
            text_widget.delete("sel.first", "sel.last")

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

        auto_highlight_range(self.txt_content, f"{s_line}.0", f"{end_line}.end")
        if hasattr(self, "rich_text") and len(clipboard_text) <= 50_000:
            self.rich_text.on_after_paste(renumber=True)
            pasted_end = text_widget.index("insert")
        record_history_after_action(self.txt_content)
        text_widget.mark_set("insert", pasted_end)
        text_widget.see(pasted_end)
        text_widget.focus_set()
        self._on_field_modified()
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

    # =========================================================================
    # Corretor Ortográfico Nativo do Windows
    # =========================================================================

    def _configure_spellcheck_tags(self):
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
        try:
            self.txt_content._textbox.tag_remove("spelling_error", "1.0", "end")
        except Exception:
            pass

    def _start_async_spellcheck(self):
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
            def _on_worker_done(_req_id: int, errors):
                try:
                    if self.winfo_exists():
                        self.after(0, lambda g=gen, t=text, e=errors: self._apply_spellcheck_results(g, t, e))
                except Exception:
                    pass

            self.spell_service.check_text_async(text, _on_worker_done)
        else:
            errors = self.spell_service.check_text(text)
            self._apply_spellcheck_results(gen, text, errors)

    def _apply_spellcheck_results(self, gen: int, checked_text: str, errors):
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
        text_widget = self.txt_content._textbox
        click_idx = text_widget.index(f"@{event.x},{event.y}")

        if not text_widget.tag_ranges("sel"):
            text_widget.mark_set("insert", click_idx)

        tags_at_click = text_widget.tag_names(click_idx)
        has_spelling_error = "spelling_error" in tags_at_click

        word_range = None
        err_word = ""
        if has_spelling_error:
            r = text_widget.tag_prevrange("spelling_error", click_idx + "+1c")
            if r:
                word_range = r
                err_word = text_widget.get(r[0], r[1]).strip()

        mode = ctk.get_appearance_mode()
        is_dark = (mode == "Dark")
        menu_bg = config.COLORS["card_dark"][1 if is_dark else 0]
        menu_fg = config.COLORS["text_dark"][1 if is_dark else 0]
        active_bg = config.COLORS["primary"][1 if is_dark else 0]

        menu = tk.Menu(
            self,
            tearoff=0,
            bg=menu_bg,
            fg=menu_fg,
            activebackground=active_bg,
            activeforeground="#FFFFFF",
            font=("Segoe UI", 10),
            relief="flat",
            bd=1,
        )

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
            toggle_text = (
                "🔲 Desativar Corretor Ortográfico"
                if self.spellcheck_enabled.get()
                else "☑ Ativar Corretor Ortográfico"
            )
            menu.add_command(label=toggle_text, command=self._toggle_spellcheck)

        try:
            menu.tk_popup(event.x_root, event.y_root)
        finally:
            menu.grab_release()

    def _replace_spelling_error(self, start_idx: str, end_idx: str, replacement: str):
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
        self._on_field_modified()
        self._run_spellcheck()

    def _add_to_dict_and_refresh(self, word: str):
        self.spell_service.add_to_dictionary(word)
        self._run_spellcheck()

    def _ignore_word_and_refresh(self, word: str):
        self.spell_service.ignore_word(word)
        self._run_spellcheck()

    def _select_all_text(self):
        text_widget = self.txt_content._textbox
        text_widget.tag_add("sel", "1.0", "end-1c")
        text_widget.mark_set("insert", "1.0")
        text_widget.see("insert")

