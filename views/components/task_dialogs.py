"""
Diálogo modal para Cadastro e Edição de Tarefas com suporte completo a:
- Título, descrição inicial, data de início, data prevista, horário opcional
- Prioridade (Baixa, Média, Alta, Urgente), Status (Pendente, Em andamento, Concluída, Cancelada)
- Categoria opcional com sugestões
- Configuração completa de lembretes/notificações (data/horário personalizados,
  aviso no dia do vencimento, aviso antecipado e lembrete de tarefa atrasada).
"""

import datetime
import math
import os
import tkinter as tk
from typing import Any, Callable, Dict, List, Optional
import customtkinter as ctk

import config
from models.task import (
    ADVANCE_PRESETS,
    PRIORITY_LABELS,
    REPEAT_LABELS,
    STATUS_LABELS,
    Task,
    format_iso_date_br,
    normalize_status,
)
from utils.date_utils import get_today_iso, parse_date_input
from utils.input_masks import (
    DATE_MASK_PLACEHOLDER,
    TIME_MASK_PLACEHOLDER,
    attach_date_mask,
    attach_time_mask,
    validate_br_date_strict,
    validate_hm_time_strict,
)
from utils.notification_utils import send_windows_notification
from utils.theme_manager import apply_global_fonts_to_tree
from utils.window_utils import center_modal_on_parent
from views.components.dialogs import ask_confirmation, show_message


DEFAULT_CATEGORIES = ["Trabalho", "Suporte", "Financeiro", "Projetos", "Pessoal", "Estudos"]

TASK_PRIORITY_COLORS = {
    "baixa": ("#64748B", "#94A3B8"),
    "media": ("#2563EB", "#3B82F6"),
    "alta": ("#EA580C", "#F97316"),
    "urgente": ("#DC2626", "#EF4444"),
}

TASK_PRIORITY_ICONS = {
    "baixa": "⚪",
    "media": "🔵",
    "alta": "🟠",
    "urgente": "🔴",
}

TASK_STATUS_COLORS = {
    "pendente": ("#2563EB", "#3B82F6"),
    "em_andamento": ("#7C3AED", "#8B5CF6"),
    "concluida": ("#059669", "#10B981"),
    "cancelada": ("#64748B", "#64748B"),
}

TASK_STATUS_ICONS = {
    "pendente": "⏳",
    "em_andamento": "🚀",
    "concluida": "✅",
    "cancelada": "🚫",
}


def _resolve_color(token, is_dark: bool) -> str:
    if isinstance(token, (tuple, list)):
        return token[1 if is_dark else 0]
    return str(token)


class SelectableAutoHeightText(tk.Frame):
    """
    Campo de texto somente leitura que:
    - Adapta automaticamente sua altura ao tamanho real do texto e à largura atual
      do container (quebra automática por palavra sem cortar linhas nem exigir scroll interno);
    - Permite selecionar qualquer trecho com o mouse, Ctrl+A, Ctrl+C e menu de botão direito
      para copiar o conteúdo;
    - Nunca permite edição/alteração do conteúdo (state='disabled');
    - Encaminha rolagem do mouse (<MouseWheel>) para o CTkScrollableFrame ancestral.
    """

    def __init__(
        self,
        master,
        text: str = "",
        bg_token=None,
        fg_token=None,
        font_family: str = "Segoe UI",
        font_size: int = 11,
        font_weight: str = "normal",
        font_slant: str = "roman",
        min_lines: int = 1,
        max_lines: Optional[int] = None,
    ):
        self._bg_token = bg_token if bg_token is not None else config.COLORS["card_dark"]
        self._fg_token = fg_token if fg_token is not None else config.COLORS["text_dark"]
        self._font_family = font_family
        self._font_size = font_size
        self._font_weight = font_weight
        self._font_slant = font_slant
        self._min_lines = max(1, min_lines)
        self._max_lines = max_lines
        self._raw_text = text or ""
        self._resize_job: Optional[str] = None
        self._last_width: int = -1

        is_dark = ctk.get_appearance_mode() == "Dark"
        bg_col = _resolve_color(self._bg_token, is_dark)
        fg_col = _resolve_color(self._fg_token, is_dark)
        sel_bg = _resolve_color(config.COLORS["primary"], is_dark)

        super().__init__(master, bg=bg_col, bd=0, highlightthickness=0)

        font_spec = (font_family, font_size)
        if font_weight == "bold" and font_slant == "italic":
            font_spec = (font_family, font_size, "bold italic")
        elif font_weight == "bold":
            font_spec = (font_family, font_size, "bold")
        elif font_slant == "italic":
            font_spec = (font_family, font_size, "italic")

        est_lines = self._estimate_lines(self._raw_text, chars_per_line=72)
        self.text = tk.Text(
            self,
            wrap="word",
            height=est_lines,
            width=1,
            font=font_spec,
            bg=bg_col,
            fg=fg_col,
            insertbackground=fg_col,
            selectbackground=sel_bg,
            selectforeground="#FFFFFF",
            relief="flat",
            bd=0,
            highlightthickness=0,
            padx=2,
            pady=2,
            cursor="xterm",
            exportselection=True,
        )
        self.text.insert("1.0", self._raw_text)
        self.text.configure(state="disabled")
        self.text.pack(fill="x", expand=True)

        # Interações de seleção/cópia sem permitir edição
        self.text.bind("<Button-1>", self._on_left_click, add="+")
        self.text.bind("<Control-c>", self._copy_selection)
        self.text.bind("<Control-C>", self._copy_selection)
        self.text.bind("<Control-a>", self._select_all)
        self.text.bind("<Control-A>", self._select_all)
        self.text.bind("<Button-3>", self._show_context_menu)
        self.text.bind("<Button-2>", self._show_context_menu)
        self.text.bind("<MouseWheel>", self._forward_mousewheel)
        self.text.bind("<Configure>", self._on_configure, add="+")
        self.text.bind("<Map>", self._on_map, add="+")

    @property
    def content(self) -> str:
        return self._raw_text

    def _estimate_lines(self, raw: str, chars_per_line: int = 72) -> int:
        if not raw:
            return self._min_lines
        cpl = max(18, chars_per_line)
        total = 0
        for line in raw.split("\n"):
            total += max(1, math.ceil(len(line) / cpl)) if line else 1
        if self._max_lines is not None:
            total = min(total, self._max_lines)
        return max(self._min_lines, total)

    def _on_left_click(self, _event=None):
        try:
            self.text.focus_set()
        except Exception:
            pass

    def _select_all(self, _event=None):
        try:
            self.text.focus_set()
            self.text.tag_add("sel", "1.0", "end-1c")
        except Exception:
            pass
        return "break"

    def copy_all(self):
        """Copia todo o conteúdo do texto para a área de transferência."""
        try:
            self.clipboard_clear()
            self.clipboard_append(self._raw_text)
        except Exception:
            pass

    def _copy_selection(self, _event=None):
        """Copia o trecho selecionado (ou nada se não houver seleção)."""
        try:
            sel = self.text.tag_ranges("sel")
            if sel:
                selected_txt = self.text.get(sel[0], sel[1])
                self.clipboard_clear()
                self.clipboard_append(selected_txt)
        except Exception:
            pass
        return "break"

    def _show_context_menu(self, event):
        try:
            self.text.focus_set()
            is_dark = ctk.get_appearance_mode() == "Dark"
            menu_bg = _resolve_color(config.COLORS["card_dark"], is_dark)
            menu_fg = _resolve_color(config.COLORS["text_dark"], is_dark)
            active_bg = _resolve_color(config.COLORS["primary"], is_dark)
            has_sel = bool(self.text.tag_ranges("sel"))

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
                label="📋 Copiar Seleção (Ctrl+C)",
                state="normal" if has_sel else "disabled",
                command=self._copy_selection,
            )
            menu.add_command(
                label="📄 Copiar Tudo",
                command=self.copy_all,
            )
            menu.add_separator()
            menu.add_command(
                label="Selecionar Tudo (Ctrl+A)",
                command=self._select_all,
            )
            try:
                menu.tk_popup(event.x_root, event.y_root)
            finally:
                menu.grab_release()
        except Exception:
            pass
        return "break"

    def _forward_mousewheel(self, event):
        """Encaminha a rodinha do mouse para o CTkScrollableFrame pai para rolagem fluida."""
        parent = self.master
        while parent is not None:
            canvas = getattr(parent, "_parent_canvas", None)
            if canvas is not None:
                try:
                    delta = int(-1 * (event.delta / 120)) if event.delta else 0
                    if delta != 0:
                        canvas.yview_scroll(delta * 3, "units")
                    return "break"
                except Exception:
                    break
            parent = getattr(parent, "master", None)
        return None

    def _on_map(self, _event=None):
        self._schedule_height_adjust()

    def _on_configure(self, event):
        w = getattr(event, "width", 0)
        if w > 10 and w != self._last_width:
            self._last_width = w
            self._schedule_height_adjust()

    def _schedule_height_adjust(self):
        if self._resize_job is not None:
            try:
                self.after_cancel(self._resize_job)
            except Exception:
                pass
        try:
            if self.winfo_exists():
                self._resize_job = self.after_idle(self.adjust_height)
        except Exception:
            self._resize_job = None

    def adjust_height(self):
        """Recalcula a altura exata em linhas visuais com base na largura atual do widget."""
        self._resize_job = None
        try:
            if not self.winfo_exists() or not self.text.winfo_exists():
                return
            w = self.text.winfo_width()
            if w > 24:
                res = self.text.count("1.0", "end", "displaylines")
                if isinstance(res, (tuple, list)) and res:
                    lines = int(res[0])
                elif isinstance(res, int):
                    lines = res
                else:
                    lines = self._estimate_lines(self._raw_text, chars_per_line=max(20, w // 8))
            else:
                lines = self._estimate_lines(self._raw_text, chars_per_line=72)

            if self._max_lines is not None:
                lines = min(lines, self._max_lines)
            lines = max(self._min_lines, lines)
            if int(self.text.cget("height")) != lines:
                self.text.configure(height=lines)
        except Exception:
            pass

    def apply_theme(self):
        try:
            if not self.winfo_exists():
                return
            is_dark = ctk.get_appearance_mode() == "Dark"
            bg_col = _resolve_color(self._bg_token, is_dark)
            fg_col = _resolve_color(self._fg_token, is_dark)
            sel_bg = _resolve_color(config.COLORS["primary"], is_dark)
            self.configure(bg=bg_col)
            self.text.configure(bg=bg_col, fg=fg_col, selectbackground=sel_bg)
        except Exception:
            pass


class TaskFormDialog(ctk.CTkToplevel):
    """Modal completo para criar ou editar uma tarefa e seus lembretes."""

    def __init__(
        self,
        parent,
        title_window: str,
        task: Optional[Task] = None,
        categories: Optional[List[str]] = None,
        initial_due_date: Optional[str] = None,
        initial_reminder_enabled: bool = False,
    ):
        super().__init__(parent)
        self.title(title_window)
        self.geometry("620x720")
        self.minsize(560, 600)
        self.transient(parent)
        self.grab_set()

        self.task = task
        self.initial_due_date = (initial_due_date or "").strip()
        self.initial_reminder_enabled = bool(initial_reminder_enabled)
        self.result: Optional[Dict[str, Any]] = None
        center_modal_on_parent(self, parent, 620, 720)
        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
        except Exception:
            pass

        # Mapas amigáveis de rótulo <-> chave
        self._prio_label_to_key = {v: k for k, v in PRIORITY_LABELS.items()}
        self._status_label_to_key = {v: k for k, v in STATUS_LABELS.items()}
        self._repeat_label_to_key = {v: k for k, v in REPEAT_LABELS.items()}
        self._advance_label_to_mins = {lbl: mins for mins, lbl in ADVANCE_PRESETS}

        # Container principal
        self.outer = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.outer.pack(fill="both", expand=True, padx=14, pady=14)

        # Cabeçalho fixo do modal
        header = ctk.CTkFrame(self.outer, fg_color="transparent")
        header.pack(fill="x", padx=18, pady=(14, 6))

        icon_hdr = "✏️" if task else "➕"
        ctk.CTkLabel(
            header,
            text=f"{icon_hdr} {title_window}",
            font=ctk.CTkFont(size=17, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(side="left")

        if task and task.created_at_br:
            ctk.CTkLabel(
                header,
                text=f"Cadastrada em {task.created_at_br}",
                font=ctk.CTkFont(size=11),
                text_color=config.COLORS["text_muted"],
            ).pack(side="right")

        # Área rolável do formulário
        self.scroll = ctk.CTkScrollableFrame(
            self.outer,
            fg_color="transparent",
            corner_radius=0,
        )
        self.scroll.pack(fill="both", expand=True, padx=10, pady=(4, 6))

        # --- 1. TÍTULO ---
        self._section_label(self.scroll, "Título da Tarefa *")
        self.entry_title = ctk.CTkEntry(
            self.scroll,
            height=38,
            placeholder_text="Ex: Corrigir problema na emissão de notas fiscais",
            corner_radius=8,
        )
        self.entry_title.pack(fill="x", padx=8, pady=(0, 10))

        # --- 2. DESCRIÇÃO INICIAL ---
        self._section_label(self.scroll, "Descrição Inicial")
        self.txt_description = ctk.CTkTextbox(
            self.scroll,
            height=96,
            corner_radius=8,
            border_width=1,
            border_color=config.COLORS["border_dark"],
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
        )
        self.txt_description.pack(fill="x", padx=8, pady=(0, 12))

        # --- 3. DATAS E HORÁRIO ---
        dates_row = ctk.CTkFrame(self.scroll, fg_color="transparent")
        dates_row.pack(fill="x", padx=8, pady=(0, 6))
        dates_row.grid_columnconfigure(0, weight=1)
        dates_row.grid_columnconfigure(1, weight=1)
        dates_row.grid_columnconfigure(2, weight=1)

        # Data de início
        col_start = ctk.CTkFrame(dates_row, fg_color="transparent")
        col_start.grid(row=0, column=0, sticky="ew", padx=(0, 6))
        ctk.CTkLabel(
            col_start,
            text="Data de Início",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.entry_start_date = ctk.CTkEntry(
            col_start, height=34, placeholder_text=DATE_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_start_date.pack(fill="x")
        attach_date_mask(self.entry_start_date, allow_empty=True)

        # Data prevista de conclusão
        col_due = ctk.CTkFrame(dates_row, fg_color="transparent")
        col_due.grid(row=0, column=1, sticky="ew", padx=3)
        ctk.CTkLabel(
            col_due,
            text="Data Prevista",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.entry_due_date = ctk.CTkEntry(
            col_due, height=34, placeholder_text=DATE_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_due_date.pack(fill="x")
        attach_date_mask(self.entry_due_date, allow_empty=True)

        # Horário opcional
        col_time = ctk.CTkFrame(dates_row, fg_color="transparent")
        col_time.grid(row=0, column=2, sticky="ew", padx=(6, 0))
        ctk.CTkLabel(
            col_time,
            text="Horário (opcional)",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.entry_due_time = ctk.CTkEntry(
            col_time, height=34, placeholder_text=TIME_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_due_time.pack(fill="x")
        attach_time_mask(self.entry_due_time, allow_empty=True)

        # Atalhos rápidos para Data Prevista
        quick_row = ctk.CTkFrame(self.scroll, fg_color="transparent")
        quick_row.pack(fill="x", padx=8, pady=(0, 12))
        ctk.CTkLabel(
            quick_row,
            text="Prazo rápido:",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left", padx=(0, 6))

        for label_q, delta_d in [("Hoje", 0), ("Amanhã", 1), ("+3 dias", 3), ("+7 dias", 7)]:
            ctk.CTkButton(
                quick_row,
                text=label_q,
                width=64,
                height=24,
                corner_radius=6,
                font=ctk.CTkFont(size=11),
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["primary"],
                text_color=config.COLORS["button_text"],
                command=lambda d=delta_d: self._set_quick_due_date(d),
            ).pack(side="left", padx=(0, 4))

        ctk.CTkButton(
            quick_row,
            text="Sem prazo",
            width=72,
            height=24,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["text_muted"],
            command=self._clear_due_date,
        ).pack(side="left")

        # --- 4. PRIORIDADE, STATUS E CATEGORIA ---
        meta_row = ctk.CTkFrame(self.scroll, fg_color="transparent")
        meta_row.pack(fill="x", padx=8, pady=(0, 12))
        meta_row.grid_columnconfigure(0, weight=1)
        meta_row.grid_columnconfigure(1, weight=1)
        meta_row.grid_columnconfigure(2, weight=1)

        col_prio = ctk.CTkFrame(meta_row, fg_color="transparent")
        col_prio.grid(row=0, column=0, sticky="ew", padx=(0, 6))
        ctk.CTkLabel(
            col_prio,
            text="Prioridade",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.opt_priority = ctk.CTkOptionMenu(
            col_prio,
            values=list(PRIORITY_LABELS.values()),
            height=34,
            corner_radius=6,
        )
        self.opt_priority.pack(fill="x")

        col_status = ctk.CTkFrame(meta_row, fg_color="transparent")
        col_status.grid(row=0, column=1, sticky="ew", padx=3)
        ctk.CTkLabel(
            col_status,
            text="Status",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))
        self.opt_status = ctk.CTkOptionMenu(
            col_status,
            values=list(STATUS_LABELS.values()),
            height=34,
            corner_radius=6,
        )
        self.opt_status.pack(fill="x")

        col_cat = ctk.CTkFrame(meta_row, fg_color="transparent")
        col_cat.grid(row=0, column=2, sticky="ew", padx=(6, 0))
        ctk.CTkLabel(
            col_cat,
            text="Categoria (opcional)",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", pady=(0, 3))

        merged_cats: List[str] = []
        for c in (categories or []) + DEFAULT_CATEGORIES:
            c_clean = (c or "").strip()
            if c_clean and c_clean not in merged_cats:
                merged_cats.append(c_clean)

        self.combo_category = ctk.CTkComboBox(
            col_cat,
            values=merged_cats,
            height=34,
            corner_radius=6,
        )
        self.combo_category.set("")
        self.combo_category.pack(fill="x")

        # --- 5. NOTIFICAÇÕES E LEMBRETES ---
        self.rem_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=10,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.rem_card.pack(fill="x", padx=8, pady=(2, 10))

        rem_hdr = ctk.CTkFrame(self.rem_card, fg_color="transparent")
        rem_hdr.pack(fill="x", padx=12, pady=(10, 6))

        ctk.CTkLabel(
            rem_hdr,
            text="🔔 Notificações e Lembretes",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left")

        self.var_rem_enabled = ctk.BooleanVar(value=False)
        self.switch_rem_enabled = ctk.CTkSwitch(
            rem_hdr,
            text="Ativar avisos",
            variable=self.var_rem_enabled,
            font=ctk.CTkFont(size=12, weight="bold"),
            command=self._toggle_reminders_panel,
        )
        self.switch_rem_enabled.pack(side="right")

        self.rem_options_frame = ctk.CTkFrame(self.rem_card, fg_color="transparent")
        self.rem_options_frame.pack(fill="x", padx=12, pady=(0, 10))

        # 5.1 Lembrete em data/horário específico
        self.var_rem_custom = ctk.BooleanVar(value=False)
        ctk.CTkCheckBox(
            self.rem_options_frame,
            text="Lembrete em data e horário específicos",
            variable=self.var_rem_custom,
            font=ctk.CTkFont(size=12, weight="bold"),
            checkbox_width=18,
            checkbox_height=18,
        ).pack(anchor="w", pady=(2, 4))

        custom_row = ctk.CTkFrame(self.rem_options_frame, fg_color="transparent")
        custom_row.pack(fill="x", padx=(24, 0), pady=(0, 8))

        self.entry_rem_date = ctk.CTkEntry(
            custom_row, width=116, height=30, placeholder_text=DATE_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_rem_date.pack(side="left", padx=(0, 6))
        attach_date_mask(self.entry_rem_date, allow_empty=True)

        self.entry_rem_time = ctk.CTkEntry(
            custom_row, width=82, height=30, placeholder_text=TIME_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_rem_time.pack(side="left", padx=(0, 6))
        attach_time_mask(self.entry_rem_time, allow_empty=True)

        self.opt_rem_repeat = ctk.CTkOptionMenu(
            custom_row,
            values=list(REPEAT_LABELS.values()),
            width=148,
            height=30,
            corner_radius=6,
        )
        self.opt_rem_repeat.set(REPEAT_LABELS["none"])
        self.opt_rem_repeat.pack(side="left")

        # 5.2 Aviso no dia do vencimento
        due_day_row = ctk.CTkFrame(self.rem_options_frame, fg_color="transparent")
        due_day_row.pack(fill="x", pady=(0, 6))
        self.var_rem_due_day = ctk.BooleanVar(value=False)
        ctk.CTkCheckBox(
            due_day_row,
            text="Aviso no dia do vencimento às:",
            variable=self.var_rem_due_day,
            font=ctk.CTkFont(size=12),
            checkbox_width=18,
            checkbox_height=18,
        ).pack(side="left")
        self.entry_due_day_time = ctk.CTkEntry(
            due_day_row, width=78, height=28, placeholder_text=TIME_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_due_day_time.insert(0, "09:00")
        self.entry_due_day_time.pack(side="left", padx=(8, 0))
        attach_time_mask(self.entry_due_day_time, allow_empty=False)

        # 5.3 Aviso antecipado
        adv_row = ctk.CTkFrame(self.rem_options_frame, fg_color="transparent")
        adv_row.pack(fill="x", pady=(0, 6))
        self.var_rem_advance = ctk.BooleanVar(value=False)
        ctk.CTkCheckBox(
            adv_row,
            text="Aviso antecipado:",
            variable=self.var_rem_advance,
            font=ctk.CTkFont(size=12),
            checkbox_width=18,
            checkbox_height=18,
        ).pack(side="left")
        self.opt_advance = ctk.CTkOptionMenu(
            adv_row,
            values=[lbl for _m, lbl in ADVANCE_PRESETS],
            width=165,
            height=28,
            corner_radius=6,
        )
        self.opt_advance.set("1 dia antes")
        self.opt_advance.pack(side="left", padx=(8, 0))

        # 5.4 Lembrete de tarefa atrasada
        overdue_row = ctk.CTkFrame(self.rem_options_frame, fg_color="transparent")
        overdue_row.pack(fill="x", pady=(0, 2))
        self.var_rem_overdue = ctk.BooleanVar(value=False)
        ctk.CTkCheckBox(
            overdue_row,
            text="Lembrete diário se ficar atrasada às:",
            variable=self.var_rem_overdue,
            font=ctk.CTkFont(size=12),
            checkbox_width=18,
            checkbox_height=18,
        ).pack(side="left")
        self.entry_overdue_time = ctk.CTkEntry(
            overdue_row, width=78, height=28, placeholder_text=TIME_MASK_PLACEHOLDER, corner_radius=6
        )
        self.entry_overdue_time.insert(0, "09:00")
        self.entry_overdue_time.pack(side="left", padx=(8, 0))
        attach_time_mask(self.entry_overdue_time, allow_empty=False)

        # --- RODAPÉ DE AÇÕES ---
        btn_row = ctk.CTkFrame(self.outer, fg_color="transparent")
        btn_row.pack(fill="x", padx=18, pady=(6, 14))

        ctk.CTkButton(
            btn_row,
            text="Cancelar",
            width=110,
            height=38,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        ).pack(side="right", padx=(8, 0))

        ctk.CTkButton(
            btn_row,
            text="💾 Salvar Tarefa",
            height=38,
            corner_radius=8,
            font=ctk.CTkFont(size=13, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._on_save,
        ).pack(side="right", fill="x", expand=True)

        # Preenche valores iniciais (edição ou nova tarefa)
        self._populate_initial_values()
        self._toggle_reminders_panel()
        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass

        self.after(80, lambda: self.entry_title.focus_set() if self.winfo_exists() else None)
        self.wait_window(self)

    @staticmethod
    def _section_label(parent, text: str):
        ctk.CTkLabel(
            parent,
            text=text,
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        ).pack(fill="x", padx=8, pady=(0, 3))

    def _set_quick_due_date(self, delta_days: int):
        target = datetime.date.today() + datetime.timedelta(days=delta_days)
        br = target.strftime("%d/%m/%Y")
        self.entry_due_date.delete(0, "end")
        self.entry_due_date.insert(0, br)
        if hasattr(self.entry_due_date, "_input_mask"):
            self.entry_due_date._input_mask.set_error_state(False)
        if not self.entry_rem_date.get().strip():
            self.entry_rem_date.insert(0, br)
            if hasattr(self.entry_rem_date, "_input_mask"):
                self.entry_rem_date._input_mask.set_error_state(False)

    def _clear_due_date(self):
        self.entry_due_date.delete(0, "end")
        if hasattr(self.entry_due_date, "_input_mask"):
            self.entry_due_date._input_mask.set_error_state(False)

    def _populate_initial_values(self):
        today_br = format_iso_date_br(get_today_iso())

        if self.task is not None:
            t = self.task
            self.entry_title.insert(0, t.title)
            if t.description:
                self.txt_description.insert("1.0", t.description)
            if t.start_date:
                self.entry_start_date.insert(0, format_iso_date_br(t.start_date))
            if t.due_date:
                self.entry_due_date.insert(0, format_iso_date_br(t.due_date))
            if t.due_time:
                self.entry_due_time.insert(0, t.due_time)

            self.opt_priority.set(PRIORITY_LABELS.get(t.priority, "Média"))
            self.opt_status.set(STATUS_LABELS.get(t.status, "Pendente"))
            self.combo_category.set(t.category or "")

            self.var_rem_enabled.set(bool(t.reminder_enabled or t.reminders))
            for rem in t.reminders:
                if rem.reminder_type == "custom":
                    self.var_rem_custom.set(True)
                    self.entry_rem_date.delete(0, "end")
                    if rem.remind_date:
                        self.entry_rem_date.insert(0, format_iso_date_br(rem.remind_date))
                    self.entry_rem_time.delete(0, "end")
                    self.entry_rem_time.insert(0, rem.remind_time or "09:00")
                    self.opt_rem_repeat.set(REPEAT_LABELS.get(rem.repeat_interval, "Sem repetição"))
                elif rem.reminder_type == "due_day":
                    self.var_rem_due_day.set(True)
                    self.entry_due_day_time.delete(0, "end")
                    self.entry_due_day_time.insert(0, rem.remind_time or "09:00")
                elif rem.reminder_type == "advance":
                    self.var_rem_advance.set(True)
                    matched_lbl = next(
                        (lbl for mins, lbl in ADVANCE_PRESETS if mins == rem.advance_minutes),
                        "1 dia antes",
                    )
                    self.opt_advance.set(matched_lbl)
                elif rem.reminder_type == "overdue":
                    self.var_rem_overdue.set(True)
                    self.entry_overdue_time.delete(0, "end")
                    self.entry_overdue_time.insert(0, rem.remind_time or "09:00")
        else:
            default_due_br = (
                format_iso_date_br(self.initial_due_date)
                if self.initial_due_date
                else today_br
            )
            self.entry_start_date.insert(0, today_br)
            self.entry_due_date.insert(0, default_due_br)
            self.opt_priority.set(PRIORITY_LABELS["media"])
            self.opt_status.set(STATUS_LABELS["pendente"])
            self.combo_category.set("")
            self.entry_rem_date.insert(0, default_due_br)
            next_hour = (datetime.datetime.now() + datetime.timedelta(hours=1)).strftime("%H:00")
            self.entry_rem_time.insert(0, next_hour)
            self.var_rem_enabled.set(self.initial_reminder_enabled)

    def _toggle_reminders_panel(self):
        if self.var_rem_enabled.get():
            self.rem_options_frame.pack(fill="x", padx=12, pady=(0, 10))
            # Se acabou de ligar e nenhum checkbox está marcado, pré-marca "No dia do vencimento" ou "Custom"
            if not any(
                (
                    self.var_rem_custom.get(),
                    self.var_rem_due_day.get(),
                    self.var_rem_advance.get(),
                    self.var_rem_overdue.get(),
                )
            ):
                if self.entry_due_date.get().strip():
                    self.var_rem_due_day.set(True)
                    self.var_rem_overdue.set(True)
                else:
                    self.var_rem_custom.set(True)
        else:
            self.rem_options_frame.pack_forget()

    def _parse_optional_br_date(
        self, raw: str, field_name: str, entry: Optional[ctk.CTkEntry] = None
    ) -> Optional[str]:
        ok, iso, err = validate_br_date_strict(raw, allow_empty=True, field_name=field_name)
        if entry is not None and hasattr(entry, "_input_mask"):
            entry._input_mask.set_error_state(not ok)
        if not ok:
            show_message(self, "Data Inválida", err, kind="warning")
            if entry is not None and entry.winfo_exists():
                entry.focus_set()
            return None
        return iso

    def _validate_hm(
        self,
        raw: str,
        field_name: str,
        allow_empty: bool = False,
        entry: Optional[ctk.CTkEntry] = None,
    ) -> Optional[str]:
        ok, hhmm, err = validate_hm_time_strict(raw, allow_empty=allow_empty, field_name=field_name)
        if entry is not None and hasattr(entry, "_input_mask"):
            entry._input_mask.set_error_state(not ok)
        if not ok:
            show_message(self, "Horário Inválido", err, kind="warning")
            if entry is not None and entry.winfo_exists():
                entry.focus_set()
            return None
        return hhmm

    def _on_save(self):
        title = self.entry_title.get().strip()
        if not title:
            show_message(self, "Campo Obrigatório", "Informe um título para a tarefa.", kind="warning")
            self.entry_title.focus_set()
            return

        start_iso = self._parse_optional_br_date(
            self.entry_start_date.get(), "Data de início", entry=self.entry_start_date
        )
        if start_iso is None:
            return

        due_iso = self._parse_optional_br_date(
            self.entry_due_date.get(), "Data prevista", entry=self.entry_due_date
        )
        if due_iso is None:
            return

        due_time = self._validate_hm(
            self.entry_due_time.get(), "Horário previsto", allow_empty=True, entry=self.entry_due_time
        )
        if due_time is None:
            return

        description = self.txt_description.get("1.0", "end-1c").strip()
        priority = self._prio_label_to_key.get(self.opt_priority.get(), "media")
        status = self._status_label_to_key.get(self.opt_status.get(), "pendente")
        category = self.combo_category.get().strip()

        reminder_enabled = bool(self.var_rem_enabled.get())
        reminders: List[Dict[str, Any]] = []

        if reminder_enabled:
            if self.var_rem_custom.get():
                rem_date_iso = self._parse_optional_br_date(
                    self.entry_rem_date.get(), "Data do lembrete", entry=self.entry_rem_date
                )
                if not rem_date_iso:
                    if rem_date_iso == "":
                        if hasattr(self.entry_rem_date, "_input_mask"):
                            self.entry_rem_date._input_mask.set_error_state(True)
                        show_message(
                            self,
                            "Lembrete Incompleto",
                            "Informe a data do lembrete específico (DD/MM/AAAA).",
                            kind="warning",
                        )
                        self.entry_rem_date.focus_set()
                    return
                rem_time = self._validate_hm(
                    self.entry_rem_time.get(),
                    "Horário do lembrete",
                    allow_empty=False,
                    entry=self.entry_rem_time,
                )
                if rem_time is None:
                    return
                rep_key = self._repeat_label_to_key.get(self.opt_rem_repeat.get(), "none")
                reminders.append(
                    {
                        "reminder_type": "custom",
                        "remind_date": rem_date_iso,
                        "remind_time": rem_time,
                        "advance_minutes": 0,
                        "repeat_interval": rep_key,
                        "is_active": True,
                    }
                )

            if self.var_rem_due_day.get():
                if not due_iso:
                    show_message(
                        self,
                        "Prazo Necessário",
                        "Para ativar o 'Aviso no dia do vencimento', preencha a Data Prevista da tarefa.",
                        kind="warning",
                    )
                    return
                dd_time = self._validate_hm(
                    self.entry_due_day_time.get(),
                    "Horário do aviso de vencimento",
                    allow_empty=False,
                    entry=self.entry_due_day_time,
                )
                if dd_time is None:
                    return
                reminders.append(
                    {
                        "reminder_type": "due_day",
                        "remind_date": "",
                        "remind_time": dd_time,
                        "advance_minutes": 0,
                        "repeat_interval": "none",
                        "is_active": True,
                    }
                )

            if self.var_rem_advance.get():
                if not due_iso:
                    show_message(
                        self,
                        "Prazo Necessário",
                        "Para ativar o 'Aviso antecipado', preencha a Data Prevista da tarefa.",
                        kind="warning",
                    )
                    return
                adv_mins = self._advance_label_to_mins.get(self.opt_advance.get(), 1440)
                reminders.append(
                    {
                        "reminder_type": "advance",
                        "remind_date": "",
                        "remind_time": due_time or "09:00",
                        "advance_minutes": adv_mins,
                        "repeat_interval": "none",
                        "is_active": True,
                    }
                )

            if self.var_rem_overdue.get():
                if not due_iso:
                    show_message(
                        self,
                        "Prazo Necessário",
                        "Para ativar o 'Lembrete de tarefa atrasada', preencha a Data Prevista da tarefa.",
                        kind="warning",
                    )
                    return
                ov_time = self._validate_hm(
                    self.entry_overdue_time.get(),
                    "Horário do lembrete de atraso",
                    allow_empty=False,
                    entry=self.entry_overdue_time,
                )
                if ov_time is None:
                    return
                reminders.append(
                    {
                        "reminder_type": "overdue",
                        "remind_date": "",
                        "remind_time": ov_time,
                        "advance_minutes": 0,
                        "repeat_interval": "none",
                        "is_active": True,
                    }
                )

            if not reminders:
                reminder_enabled = False

        self.result = {
            "title": title,
            "description": description,
            "start_date": start_iso,
            "due_date": due_iso,
            "due_time": due_time,
            "priority": priority,
            "status": status,
            "category": category,
            "reminder_enabled": reminder_enabled,
            "reminders": reminders,
        }
        self.destroy()


class TaskDetailDialog(ctk.CTkToplevel):
    """
    Nova janela dedicada de Detalhes da Tarefa (aberta ao clicar em uma tarefa no grid):
    - Informações Gerais: exibidas estritamente em modo somente visualização (sem edição nessa área),
      permitindo selecionar e copiar título/descrição.
    - Opções de Edição e Ações: alterar status, concluir/reabrir, editar tarefa (via TaskFormDialog),
      enviar notificação, abrir no Diário e excluir.
    - Histórico e Andamento: formulário para novas atualizações + grid do histórico com altura
      adaptada dinamicamente ao conteúdo e suporte completo a seleção e cópia das anotações.
    """

    def __init__(
        self,
        parent,
        task_service,
        user_id: int,
        task_id: int,
        on_task_changed: Optional[Callable[[], None]] = None,
        on_open_diary_date: Optional[Callable[[str, int], None]] = None,
        history_descending: bool = False,
    ):
        super().__init__(parent.winfo_toplevel())
        self.task_service = task_service
        self.user_id = user_id
        self.task_id = task_id
        self.on_task_changed = on_task_changed
        self.on_open_diary_date = on_open_diary_date
        self.history_descending = history_descending

        self._status_label_to_key = {v: k for k, v in STATUS_LABELS.items()}
        self._updating_controls = False
        self._selectable_widgets: List[SelectableAutoHeightText] = []
        self.history_text_widgets: List[SelectableAutoHeightText] = []
        self.description_widget: Optional[SelectableAutoHeightText] = None
        self.title_widget: Optional[SelectableAutoHeightText] = None
        self.task: Optional[Task] = None

        self.title(f"Detalhes da Tarefa #{task_id}")
        self.geometry("940x700")
        self.minsize(720, 540)
        self.transient(parent.winfo_toplevel())

        self._icon_photo = None
        self._apply_icon()
        self.after(220, self._apply_icon)

        center_modal_on_parent(self, parent.winfo_toplevel(), 940, 700)

        self.protocol("WM_DELETE_WINDOW", self.destroy)
        self.bind("<Escape>", lambda _e: self.destroy())

        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)

        # Barra de cabeçalho da janela
        self.top_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.grid(row=0, column=0, sticky="ew", padx=16, pady=(14, 8))

        self.lbl_win_header = ctk.CTkLabel(
            self.top_bar,
            text=f"📌 Detalhes da Tarefa #{task_id}",
            font=ctk.CTkFont(size=17, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_win_header.pack(side="left", padx=14, pady=10, fill="x", expand=True)

        ctk.CTkButton(
            self.top_bar,
            text="Fechar",
            width=92,
            height=32,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        ).pack(side="right", padx=12, pady=8)

        # Conteúdo rolável principal
        self.scroll = ctk.CTkScrollableFrame(
            self,
            fg_color="transparent",
            corner_radius=0,
        )
        self.scroll.grid(row=1, column=0, sticky="nsew", padx=12, pady=(0, 12))

        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
        except Exception:
            pass
        self.reload()
        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass
        self.lift()
        self.focus_force()

    def _apply_icon(self):
        try:
            if not self.winfo_exists():
                return
            if os.path.isfile(config.ICON_ICO_PATH):
                self.iconbitmap(config.ICON_ICO_PATH)
            if os.path.isfile(config.ICON_PNG_PATH):
                self._icon_photo = tk.PhotoImage(file=config.ICON_PNG_PATH)
                self.wm_iconphoto(False, self._icon_photo)
        except Exception:
            pass

    @staticmethod
    def _make_pill(parent, text: str, fg_color):
        pill = ctk.CTkLabel(
            parent,
            text=text,
            font=ctk.CTkFont(size=10, weight="bold"),
            fg_color=fg_color,
            text_color="#FFFFFF",
            corner_radius=6,
            padx=8,
            pady=2,
        )
        pill.pack(side="left", padx=(0, 6))
        return pill

    def _notify_parent_changed(self):
        if self.on_task_changed is not None:
            try:
                self.on_task_changed()
            except Exception:
                pass

    def reload(self):
        """Recarrega a tarefa completa do banco e re-renderiza todas as seções."""
        if not self.winfo_exists():
            return

        self.task = self.task_service.get_task_by_id(
            self.task_id, self.user_id, include_details=True
        )
        for child in self.scroll.winfo_children():
            child.destroy()
        self._selectable_widgets.clear()
        self.history_text_widgets.clear()
        self.description_widget = None
        self.title_widget = None

        if self.task is None:
            ctk.CTkLabel(
                self.scroll,
                text="Esta tarefa não foi encontrada ou já foi excluída.",
                font=ctk.CTkFont(size=14, weight="bold"),
                text_color=config.COLORS["text_muted"],
            ).pack(pady=40)
            return

        task = self.task
        self.title(f"Tarefa #{task.id} — {task.title}")
        self.lbl_win_header.configure(text=f"📌 Tarefa #{task.id}")

        # ======================================================================
        # SEÇÃO 1: INFORMAÇÕES GERAIS (ESTRICTA SOMENTE VISUALIZAÇÃO)
        # ======================================================================
        self.info_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.info_card.pack(fill="x", padx=4, pady=(2, 10))

        info_hdr = ctk.CTkFrame(self.info_card, fg_color="transparent")
        info_hdr.pack(fill="x", padx=14, pady=(12, 4))

        ctk.CTkLabel(
            info_hdr,
            text="📋 Informações Gerais",
            font=ctk.CTkFont(size=13, weight="bold"),
            text_color=config.COLORS["text_muted"],
        ).pack(side="left")

        self.lbl_readonly_badge = ctk.CTkLabel(
            info_hdr,
            text="🔒 Somente visualização",
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_muted"],
            corner_radius=6,
            padx=8,
            pady=2,
        )
        self.lbl_readonly_badge.pack(side="right")

        # Título (somente visualização, adaptativo e copiável)
        title_box = ctk.CTkFrame(self.info_card, fg_color="transparent")
        title_box.pack(fill="x", padx=12, pady=(2, 6))
        self.title_widget = SelectableAutoHeightText(
            title_box,
            text=task.title,
            bg_token=config.COLORS["card_dark"],
            fg_token=config.COLORS["text_dark"],
            font_size=13,
            font_weight="bold",
            min_lines=1,
        )
        self.title_widget.pack(fill="x", expand=True)
        self._selectable_widgets.append(self.title_widget)

        # Badges de estado e prioridade (somente visualização)
        det_badges = ctk.CTkFrame(self.info_card, fg_color="transparent")
        det_badges.pack(fill="x", padx=14, pady=(0, 10))

        self._make_pill(
            det_badges,
            f"{TASK_STATUS_ICONS.get(task.status, '•')} {task.status_label}",
            TASK_STATUS_COLORS.get(task.status, ("#2563EB", "#3B82F6")),
        )
        self._make_pill(
            det_badges,
            f"{TASK_PRIORITY_ICONS.get(task.priority, '🔵')} Prioridade {task.priority_label}",
            TASK_PRIORITY_COLORS.get(task.priority, ("#2563EB", "#3B82F6")),
        )
        if task.is_overdue():
            self._make_pill(det_badges, "⚠️ Atrasada", ("#DC2626", "#EF4444"))
        elif task.is_due_today():
            self._make_pill(det_badges, "☀️ Vence Hoje", ("#D97706", "#F59E0B"))
        if task.category:
            self._make_pill(det_badges, f"🏷️ {task.category}", ("#475569", "#475569"))

        # Descrição inicial (somente visualização, altura adaptada e selecionável/copiável)
        desc_box = ctk.CTkFrame(
            self.info_card,
            corner_radius=8,
            fg_color=config.COLORS["card_dark_alt"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        desc_box.pack(fill="x", padx=14, pady=(0, 10))

        desc_hdr = ctk.CTkFrame(desc_box, fg_color="transparent")
        desc_hdr.pack(fill="x", padx=10, pady=(6, 0))
        ctk.CTkLabel(
            desc_hdr,
            text="Descrição inicial:",
            font=ctk.CTkFont(size=11, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(side="left")

        desc_text = task.description if task.description else "Sem descrição inicial informada."
        self.description_widget = SelectableAutoHeightText(
            desc_box,
            text=desc_text,
            bg_token=config.COLORS["card_dark_alt"],
            fg_token=config.COLORS["text_dark"] if task.description else config.COLORS["text_muted"],
            font_size=10,
            font_slant="roman" if task.description else "italic",
            min_lines=1,
        )
        self.description_widget.pack(fill="x", expand=True, padx=8, pady=(2, 8))
        self._selectable_widgets.append(self.description_widget)

        # Grade de datas e metadados (somente visualização)
        meta_grid = ctk.CTkFrame(self.info_card, fg_color="transparent")
        meta_grid.pack(fill="x", padx=14, pady=(0, 10))
        for col_i in range(4):
            meta_grid.grid_columnconfigure(col_i, weight=1)

        meta_items = [
            ("📅 Cadastro:", task.created_at_br or "-"),
            ("🚀 Início:", task.start_date_br or "-"),
            ("🎯 Data prevista:", task.due_display),
            (
                "✅ Concluída em:" if task.completed_at else "🕒 Última atualização:",
                task.completed_at_br if task.completed_at else (task.last_update_br or "-"),
            ),
        ]
        for idx, (lbl_k, lbl_v) in enumerate(meta_items):
            cell = ctk.CTkFrame(meta_grid, fg_color="transparent")
            cell.grid(row=0, column=idx, sticky="ew", padx=(0, 8), pady=2)
            ctk.CTkLabel(
                cell,
                text=lbl_k,
                font=ctk.CTkFont(size=11, weight="bold"),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            ).pack(anchor="w")
            ctk.CTkLabel(
                cell,
                text=lbl_v,
                font=ctk.CTkFont(size=11),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            ).pack(anchor="w")

        # Lembretes vinculados (somente visualização)
        if task.reminders:
            rem_box = ctk.CTkFrame(
                self.info_card,
                corner_radius=8,
                fg_color=config.COLORS["card_dark_alt"],
            )
            rem_box.pack(fill="x", padx=14, pady=(0, 12))

            ctk.CTkLabel(
                rem_box,
                text="🔔 Lembretes configurados:",
                font=ctk.CTkFont(size=11, weight="bold"),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            ).pack(fill="x", padx=10, pady=(6, 2))

            for rem in task.reminders:
                status_rem = " (enviado)" if rem.is_sent else (" (pausado)" if not rem.is_active else " (ativo)")
                ctk.CTkLabel(
                    rem_box,
                    text=f"• {rem.summary_text}{status_rem}",
                    font=ctk.CTkFont(size=11),
                    text_color=config.COLORS["text_muted"],
                    anchor="w",
                ).pack(fill="x", padx=14, pady=(0, 4))

        # ======================================================================
        # SEÇÃO 2: OPÇÕES DE EDIÇÃO E AÇÕES
        # ======================================================================
        actions_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        actions_card.pack(fill="x", padx=4, pady=(0, 10))

        ctk.CTkLabel(
            actions_card,
            text="⚡ Opções de Edição e Ações",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(10, 6))

        act_row = ctk.CTkFrame(actions_card, fg_color="transparent")
        act_row.pack(fill="x", padx=14, pady=(0, 12))

        ctk.CTkLabel(
            act_row,
            text="Status:",
            font=ctk.CTkFont(size=12, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left", padx=(0, 6))

        self.detail_status_menu = ctk.CTkOptionMenu(
            act_row,
            values=list(STATUS_LABELS.values()),
            width=142,
            height=32,
            corner_radius=7,
            command=self._handle_status_change,
        )
        self._updating_controls = True
        self.detail_status_menu.set(task.status_label)
        self._updating_controls = False
        self.detail_status_menu.pack(side="left", padx=(0, 8))

        if task.is_open:
            ctk.CTkButton(
                act_row,
                text="✅ Concluir Tarefa",
                width=146,
                height=32,
                corner_radius=7,
                font=ctk.CTkFont(size=12, weight="bold"),
                fg_color=("#059669", "#10B981"),
                hover_color=("#047857", "#059669"),
                text_color="#FFFFFF",
                command=self._handle_complete_task,
            ).pack(side="left", padx=(0, 8))
        else:
            ctk.CTkButton(
                act_row,
                text="🔄 Reabrir Tarefa",
                width=146,
                height=32,
                corner_radius=7,
                font=ctk.CTkFont(size=12, weight="bold"),
                fg_color=config.COLORS["primary"],
                hover_color=config.COLORS["primary_hover"],
                text_color="#FFFFFF",
                command=self._handle_reopen_task,
            ).pack(side="left", padx=(0, 8))

        ctk.CTkButton(
            act_row,
            text="✏️ Editar Tarefa",
            width=126,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._handle_edit_task,
        ).pack(side="left", padx=(0, 6))

        ctk.CTkButton(
            act_row,
            text="🔔 Notificar",
            width=98,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self._handle_manual_notify,
        ).pack(side="left", padx=(0, 6))

        if task.due_date and self.on_open_diary_date:
            ctk.CTkButton(
                act_row,
                text="📓 Diário",
                width=86,
                height=32,
                corner_radius=7,
                font=ctk.CTkFont(size=11),
                fg_color=config.COLORS["card_dark_alt"],
                hover_color=config.COLORS["primary"],
                text_color=config.COLORS["button_text"],
                command=self._handle_open_diary,
            ).pack(side="left", padx=(0, 6))

        ctk.CTkButton(
            act_row,
            text="🗑️ Excluir",
            width=92,
            height=32,
            corner_radius=7,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self._handle_delete_task,
        ).pack(side="right")

        # ======================================================================
        # SEÇÃO 3: HISTÓRICO E ANDAMENTO (GRID ADAPTATIVO + SELECIONÁVEL/COPIÁVEL)
        # ======================================================================
        progress_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        progress_card.pack(fill="x", padx=4, pady=(0, 8))

        prog_hdr = ctk.CTkFrame(progress_card, fg_color="transparent")
        prog_hdr.pack(fill="x", padx=14, pady=(12, 4))

        ctk.CTkLabel(
            prog_hdr,
            text=f"📝 Histórico e Andamento ({len(task.history)})",
            font=ctk.CTkFont(size=14, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left")

        order_lbl = "Mais recentes ↓" if self.history_descending else "Cronológico ↑"
        ctk.CTkButton(
            prog_hdr,
            text=order_lbl,
            width=118,
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["text_muted"],
            command=self._toggle_history_order,
        ).pack(side="right")

        ctk.CTkLabel(
            progress_card,
            text="Adicionar nova informação ou atualização (Ctrl+Enter para registrar):",
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(2, 4))

        self.txt_new_update = ctk.CTkTextbox(
            progress_card,
            height=82,
            corner_radius=8,
            border_width=1,
            border_color=config.COLORS["border_dark"],
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_dark"],
        )
        self.txt_new_update.pack(fill="x", padx=14, pady=(0, 6))
        self.txt_new_update.bind(
            "<Control-Return>", lambda _e: self._handle_add_progress_update()
        )

        add_bar = ctk.CTkFrame(progress_card, fg_color="transparent")
        add_bar.pack(fill="x", padx=14, pady=(0, 12))

        self.opt_update_status = ctk.CTkOptionMenu(
            add_bar,
            values=["Manter status atual"] + list(STATUS_LABELS.values()),
            width=168,
            height=34,
            corner_radius=7,
            font=ctk.CTkFont(size=11),
        )
        self.opt_update_status.set("Manter status atual")
        self.opt_update_status.pack(side="left", padx=(0, 8))

        ctk.CTkButton(
            add_bar,
            text="➕ Registrar Atualização",
            height=34,
            corner_radius=7,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["primary"],
            hover_color=config.COLORS["primary_hover"],
            text_color="#FFFFFF",
            command=self._handle_add_progress_update,
        ).pack(side="left", fill="x", expand=True)

        # Grid cronológico do histórico (adaptativo ao tamanho do texto + selecionável/copiável)
        hist_entries = list(reversed(task.history)) if self.history_descending else list(task.history)

        if not hist_entries:
            ctk.CTkLabel(
                progress_card,
                text="Nenhuma atualização registrada ainda.",
                font=ctk.CTkFont(size=12, slant="italic"),
                text_color=config.COLORS["text_muted"],
            ).pack(padx=14, pady=(4, 14))
        else:
            timeline = ctk.CTkFrame(progress_card, fg_color="transparent")
            timeline.pack(fill="x", padx=14, pady=(0, 14))
            timeline.grid_columnconfigure(0, weight=1)

            for row_idx, entry in enumerate(hist_entries):
                st_key = normalize_status(entry.status_at_time)
                st_color = TASK_STATUS_COLORS.get(st_key, ("#2563EB", "#3B82F6"))

                item_card = ctk.CTkFrame(
                    timeline,
                    corner_radius=9,
                    fg_color=config.COLORS["card_dark_alt"],
                    border_width=1,
                    border_color=config.COLORS["border_dark"],
                )
                item_card.grid(row=row_idx, column=0, sticky="ew", pady=4)

                dot_bar = ctk.CTkFrame(item_card, width=4, corner_radius=2, fg_color=st_color)
                dot_bar.pack(side="left", fill="y", padx=(7, 9), pady=8)

                item_body = ctk.CTkFrame(item_card, fg_color="transparent")
                item_body.pack(side="left", fill="both", expand=True, padx=(0, 10), pady=8)

                item_top = ctk.CTkFrame(item_body, fg_color="transparent")
                item_top.pack(fill="x", pady=(0, 4))

                ctk.CTkLabel(
                    item_top,
                    text=f"🕒 {entry.created_at_br}",
                    font=ctk.CTkFont(size=11, weight="bold"),
                    text_color=config.COLORS["text_muted"],
                ).pack(side="left")

                note_view = SelectableAutoHeightText(
                    item_body,
                    text=entry.note,
                    bg_token=config.COLORS["card_dark_alt"],
                    fg_token=config.COLORS["text_dark"],
                    font_size=10,
                    min_lines=1,
                )

                btn_copy = ctk.CTkButton(
                    item_top,
                    text="📋 Copiar",
                    width=78,
                    height=22,
                    corner_radius=5,
                    font=ctk.CTkFont(size=10, weight="bold"),
                    fg_color=config.COLORS["card_dark"],
                    hover_color=config.COLORS["primary"],
                    text_color=config.COLORS["button_text"],
                )
                btn_copy.configure(command=lambda nv=note_view, b=btn_copy: self._copy_history_widget(nv, b))
                btn_copy.pack(side="right", padx=(6, 0))

                ctk.CTkLabel(
                    item_top,
                    text=entry.status_label,
                    font=ctk.CTkFont(size=10, weight="bold"),
                    fg_color=st_color,
                    text_color="#FFFFFF",
                    corner_radius=5,
                    padx=7,
                    pady=1,
                ).pack(side="right")

                note_view.pack(fill="x", expand=True, pady=(2, 0))
                self._selectable_widgets.append(note_view)
                self.history_text_widgets.append(note_view)

        self.after(30, self._adjust_all_text_heights)

    def _adjust_all_text_heights(self):
        for widget in self._selectable_widgets:
            widget.adjust_height()

    def _copy_history_widget(self, widget: SelectableAutoHeightText, button=None):
        widget.copy_all()
        if button is not None:
            try:
                if button.winfo_exists():
                    button.configure(text="✅ Copiado")
                    self.after(
                        1200,
                        lambda b=button: b.configure(text="📋 Copiar") if b.winfo_exists() else None,
                    )
            except Exception:
                pass

    def _toggle_history_order(self):
        self.history_descending = not self.history_descending
        self.reload()

    def _handle_status_change(self, status_label: str):
        if self._updating_controls or self.task is None:
            return
        new_status = self._status_label_to_key.get(status_label, "pendente")
        ok, msg = self.task_service.change_status(self.task.id, self.user_id, new_status)
        if ok:
            self.reload()
            self._notify_parent_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_complete_task(self):
        if self.task is None:
            return
        ok, msg = self.task_service.complete_task(self.task.id, self.user_id)
        if ok:
            self.reload()
            self._notify_parent_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_reopen_task(self):
        if self.task is None:
            return
        ok, msg = self.task_service.reopen_task(self.task.id, self.user_id, target_status="em_andamento")
        if ok:
            self.reload()
            self._notify_parent_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_edit_task(self):
        if self.task is None:
            return
        fresh = self.task_service.get_task_by_id(self.task.id, self.user_id, include_details=True) or self.task
        cats = self.task_service.list_categories(self.user_id)
        diag = TaskFormDialog(self, f"Editar Tarefa #{fresh.id}", task=fresh, categories=cats)
        if not diag.result:
            return
        res = diag.result
        ok, msg = self.task_service.update_task(
            task_id=fresh.id,
            user_id=self.user_id,
            title=res["title"],
            description=res["description"],
            start_date=res["start_date"],
            due_date=res["due_date"],
            due_time=res["due_time"],
            priority=res["priority"],
            status=res["status"],
            category=res["category"],
            reminder_enabled=res["reminder_enabled"],
            reminders=res["reminders"],
        )
        if ok:
            self.reload()
            self._notify_parent_changed()
            show_message(self, "Sucesso", msg, kind="success")
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_delete_task(self):
        if self.task is None:
            return
        confirmed = ask_confirmation(
            self,
            "Excluir Tarefa",
            f"Deseja realmente excluir a tarefa '{self.task.title}'?\n"
            "Todo o histórico e lembretes desta tarefa serão removidos.",
            kind="danger",
        )
        if not confirmed:
            return
        ok, msg = self.task_service.delete_task(self.task.id, self.user_id)
        if ok:
            self._notify_parent_changed()
            self.destroy()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_add_progress_update(self):
        if self.task is None or not hasattr(self, "txt_new_update") or not self.txt_new_update.winfo_exists():
            return
        note_text = self.txt_new_update.get("1.0", "end-1c").strip()
        if not note_text:
            show_message(
                self,
                "Campo Vazio",
                "Digite uma informação ou observação de andamento antes de registrar.",
                kind="warning",
            )
            return

        chosen_status_lbl = self.opt_update_status.get()
        new_status = (
            None
            if chosen_status_lbl == "Manter status atual"
            else self._status_label_to_key.get(chosen_status_lbl)
        )

        entry, msg = self.task_service.add_progress_update(
            task_id=self.task.id,
            user_id=self.user_id,
            note=note_text,
            new_status=new_status,
        )
        if entry:
            self.reload()
            self._notify_parent_changed()
        else:
            show_message(self, "Erro", msg, kind="danger")

    def _handle_manual_notify(self):
        if self.task is None:
            return
        preview = self.task.description[:120].replace("\n", " ") if self.task.description else ""
        msg = f"Prazo: {self.task.due_display} | Prioridade: {self.task.priority_label}"
        if preview:
            msg += f"\n{preview}"
        send_windows_notification(
            title=f"⏰ Tarefa - {config.APP_NAME}: {self.task.title}",
            message=msg,
            play_sound=True,
            task_id=self.task.id,
        )
        show_message(
            self,
            "Notificação Enviada",
            "A notificação vinculada à tarefa foi disparada para a Central de Ações do Windows!",
            kind="info",
        )

    def _handle_open_diary(self):
        if self.task is None or not self.task.due_date or self.on_open_diary_date is None:
            return
        due_date = self.task.due_date
        uid = self.user_id
        cb = self.on_open_diary_date
        self.destroy()
        cb(due_date, uid)

    def refresh_theme(self):
        if not self.winfo_exists():
            return
        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
            if hasattr(self, "top_bar") and self.top_bar.winfo_exists():
                self.top_bar.configure(
                    fg_color=config.COLORS["card_dark"],
                    border_color=config.COLORS["border_dark"],
                )
            if hasattr(self, "lbl_win_header") and self.lbl_win_header.winfo_exists():
                self.lbl_win_header.configure(text_color=config.COLORS["text_dark"])
        except Exception:
            pass
        self.reload()
        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass


class TaskHistoryDialog(ctk.CTkToplevel):
    """
    Janela dedicada e estritamente somente visualização para consultar o histórico
    completo de alterações e anotações de uma tarefa em ordem cronológica.

    - Exibe todos os registros anteriores em ordem cronológica (mais antigo -> mais recente)
    - Não oferece nenhuma opção para editar, incluir, alterar ou excluir registros
    - Adapta a altura de cada anotação ao tamanho do texto e permite selecionar/copiar.
    """

    def __init__(
        self,
        parent,
        task_service,
        user_id: int,
        task_id: int,
        history_descending: bool = False,
    ):
        super().__init__(parent.winfo_toplevel())
        self.task_service = task_service
        self.user_id = user_id
        self.task_id = task_id
        self.history_descending = bool(history_descending)

        self._selectable_widgets: List[SelectableAutoHeightText] = []
        self.history_text_widgets: List[SelectableAutoHeightText] = []
        self.history_entries_displayed = []
        self.title_widget: Optional[SelectableAutoHeightText] = None
        self.description_widget: Optional[SelectableAutoHeightText] = None
        self.task: Optional[Task] = None

        self.title(f"Histórico da Tarefa #{task_id}")
        self.geometry("860x660")
        self.minsize(680, 500)
        self.transient(parent.winfo_toplevel())

        self._icon_photo = None
        self._apply_icon()
        self.after(220, self._apply_icon)

        center_modal_on_parent(self, parent.winfo_toplevel(), 860, 660)

        self.protocol("WM_DELETE_WINDOW", self.destroy)
        self.bind("<Escape>", lambda _e: self.destroy())

        self.grid_columnconfigure(0, weight=1)
        self.grid_rowconfigure(0, weight=0)
        self.grid_rowconfigure(1, weight=1)

        # Barra de cabeçalho fixa
        self.top_bar = ctk.CTkFrame(
            self,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.top_bar.grid(row=0, column=0, sticky="ew", padx=16, pady=(14, 8))

        self.lbl_win_header = ctk.CTkLabel(
            self.top_bar,
            text=f"📜 Histórico da Tarefa #{task_id}",
            font=ctk.CTkFont(size=17, weight="bold"),
            text_color=config.COLORS["text_dark"],
            anchor="w",
        )
        self.lbl_win_header.pack(side="left", padx=(14, 8), pady=10, fill="x", expand=True)

        self.lbl_readonly_badge = ctk.CTkLabel(
            self.top_bar,
            text="🔒 Somente visualização",
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            text_color=config.COLORS["text_muted"],
            corner_radius=6,
            padx=10,
            pady=4,
        )
        self.lbl_readonly_badge.pack(side="right", padx=(0, 8), pady=8)

        ctk.CTkButton(
            self.top_bar,
            text="Fechar",
            width=92,
            height=32,
            corner_radius=8,
            font=ctk.CTkFont(size=12, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["danger"],
            text_color=config.COLORS["button_text"],
            command=self.destroy,
        ).pack(side="right", padx=(0, 12), pady=8)

        # Conteúdo rolável somente visualização
        self.scroll = ctk.CTkScrollableFrame(
            self,
            fg_color="transparent",
            corner_radius=0,
        )
        self.scroll.grid(row=1, column=0, sticky="nsew", padx=12, pady=(0, 12))

        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
        except Exception:
            pass
        self.reload()
        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass
        self.lift()
        self.focus_force()

    def _apply_icon(self):
        try:
            if not self.winfo_exists():
                return
            if os.path.isfile(config.ICON_ICO_PATH):
                self.iconbitmap(config.ICON_ICO_PATH)
            if os.path.isfile(config.ICON_PNG_PATH):
                self._icon_photo = tk.PhotoImage(file=config.ICON_PNG_PATH)
                self.wm_iconphoto(False, self._icon_photo)
        except Exception:
            pass

    @staticmethod
    def _make_pill(parent, text: str, fg_color):
        pill = ctk.CTkLabel(
            parent,
            text=text,
            font=ctk.CTkFont(size=10, weight="bold"),
            fg_color=fg_color,
            text_color="#FFFFFF",
            corner_radius=6,
            padx=8,
            pady=2,
        )
        pill.pack(side="left", padx=(0, 6))
        return pill

    def reload(self):
        """Recarrega o histórico completo da tarefa em modo estritamente somente visualização."""
        if not self.winfo_exists():
            return

        self.task = self.task_service.get_task_by_id(
            self.task_id, self.user_id, include_details=True
        )
        for child in self.scroll.winfo_children():
            child.destroy()
        self._selectable_widgets.clear()
        self.history_text_widgets.clear()
        self.history_entries_displayed = []
        self.title_widget = None
        self.description_widget = None

        if self.task is None:
            ctk.CTkLabel(
                self.scroll,
                text="Esta tarefa não foi encontrada ou já foi excluída.",
                font=ctk.CTkFont(size=14, weight="bold"),
                text_color=config.COLORS["text_muted"],
            ).pack(pady=40)
            return

        task = self.task
        self.title(f"Histórico da Tarefa #{task.id} — {task.title}")
        self.lbl_win_header.configure(text=f"📜 Histórico da Tarefa #{task.id}")

        # --- RESUMO DA TAREFA (SOMENTE VISUALIZAÇÃO) ---
        self.summary_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.summary_card.pack(fill="x", padx=4, pady=(2, 10))

        title_box = ctk.CTkFrame(self.summary_card, fg_color="transparent")
        title_box.pack(fill="x", padx=12, pady=(10, 6))
        self.title_widget = SelectableAutoHeightText(
            title_box,
            text=task.title,
            bg_token=config.COLORS["card_dark"],
            fg_token=config.COLORS["text_dark"],
            font_size=13,
            font_weight="bold",
            min_lines=1,
        )
        self.title_widget.pack(fill="x", expand=True)
        self._selectable_widgets.append(self.title_widget)

        badges_row = ctk.CTkFrame(self.summary_card, fg_color="transparent")
        badges_row.pack(fill="x", padx=14, pady=(0, 8))

        self._make_pill(
            badges_row,
            f"{TASK_STATUS_ICONS.get(task.status, '•')} {task.status_label}",
            TASK_STATUS_COLORS.get(task.status, ("#2563EB", "#3B82F6")),
        )
        self._make_pill(
            badges_row,
            f"{TASK_PRIORITY_ICONS.get(task.priority, '🔵')} Prioridade {task.priority_label}",
            TASK_PRIORITY_COLORS.get(task.priority, ("#2563EB", "#3B82F6")),
        )
        if task.category:
            self._make_pill(badges_row, f"🏷️ {task.category}", ("#475569", "#475569"))

        total_reg = len(task.history)
        reg_lbl = "registro" if total_reg == 1 else "registros"
        self._make_pill(badges_row, f"📝 {total_reg} {reg_lbl}", ("#0284C7", "#0EA5E9"))

        meta_grid = ctk.CTkFrame(self.summary_card, fg_color="transparent")
        meta_grid.pack(fill="x", padx=14, pady=(0, 10))
        for col_i in range(4):
            meta_grid.grid_columnconfigure(col_i, weight=1)

        meta_items = [
            ("📅 Cadastro:", task.created_at_br or "-"),
            ("🚀 Início:", task.start_date_br or "-"),
            ("🎯 Data prevista:", task.due_display),
            (
                "✅ Concluída em:" if task.completed_at else "🕒 Última atualização:",
                task.completed_at_br if task.completed_at else (task.last_update_br or "-"),
            ),
        ]
        for idx, (lbl_k, lbl_v) in enumerate(meta_items):
            cell = ctk.CTkFrame(meta_grid, fg_color="transparent")
            cell.grid(row=0, column=idx, sticky="ew", padx=(0, 8), pady=2)
            ctk.CTkLabel(
                cell,
                text=lbl_k,
                font=ctk.CTkFont(size=10, weight="bold"),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            ).pack(anchor="w")
            ctk.CTkLabel(
                cell,
                text=lbl_v,
                font=ctk.CTkFont(size=11),
                text_color=config.COLORS["text_dark"],
                anchor="w",
            ).pack(anchor="w")

        if task.description:
            desc_box = ctk.CTkFrame(
                self.summary_card,
                corner_radius=8,
                fg_color=config.COLORS["card_dark_alt"],
                border_width=1,
                border_color=config.COLORS["border_dark"],
            )
            desc_box.pack(fill="x", padx=14, pady=(0, 12))
            ctk.CTkLabel(
                desc_box,
                text="Descrição inicial:",
                font=ctk.CTkFont(size=10, weight="bold"),
                text_color=config.COLORS["text_muted"],
                anchor="w",
            ).pack(fill="x", padx=10, pady=(6, 0))
            self.description_widget = SelectableAutoHeightText(
                desc_box,
                text=task.description,
                bg_token=config.COLORS["card_dark_alt"],
                fg_token=config.COLORS["text_dark"],
                font_size=10,
                min_lines=1,
            )
            self.description_widget.pack(fill="x", expand=True, padx=8, pady=(2, 8))
            self._selectable_widgets.append(self.description_widget)

        # --- LINHA DO TEMPO CRONOLÓGICA (SOMENTE VISUALIZAÇÃO) ---
        self.history_card = ctk.CTkFrame(
            self.scroll,
            corner_radius=12,
            fg_color=config.COLORS["card_dark"],
            border_width=1,
            border_color=config.COLORS["border_dark"],
        )
        self.history_card.pack(fill="x", padx=4, pady=(0, 8))

        hist_hdr = ctk.CTkFrame(self.history_card, fg_color="transparent")
        hist_hdr.pack(fill="x", padx=14, pady=(12, 4))

        ctk.CTkLabel(
            hist_hdr,
            text=f"🕒 Linha do Tempo de Alterações e Anotações ({total_reg})",
            font=ctk.CTkFont(size=14, weight="bold"),
            text_color=config.COLORS["text_dark"],
        ).pack(side="left")

        order_lbl = "Mais recentes ↓" if self.history_descending else "Cronológico ↑"
        self.btn_order = ctk.CTkButton(
            hist_hdr,
            text=order_lbl,
            width=124,
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["border_dark"],
            text_color=config.COLORS["text_muted"],
            command=self._toggle_history_order,
        )
        self.btn_order.pack(side="right")

        self.btn_copy_all = ctk.CTkButton(
            hist_hdr,
            text="📋 Copiar Tudo",
            width=108,
            height=26,
            corner_radius=6,
            font=ctk.CTkFont(size=11, weight="bold"),
            fg_color=config.COLORS["card_dark_alt"],
            hover_color=config.COLORS["primary"],
            text_color=config.COLORS["button_text"],
            command=self.copy_full_history,
        )
        self.btn_copy_all.pack(side="right", padx=(0, 6))

        ctk.CTkLabel(
            self.history_card,
            text=(
                "Visualização integral em modo somente leitura: não é possível editar, "
                "alterar ou excluir registros. Selecione qualquer trecho ou use Copiar."
            ),
            font=ctk.CTkFont(size=11),
            text_color=config.COLORS["text_muted"],
            anchor="w",
        ).pack(fill="x", padx=14, pady=(0, 8))

        indexed_entries = list(enumerate(task.history, start=1))
        if self.history_descending:
            indexed_entries.reverse()
        self.history_entries_displayed = [entry for _, entry in indexed_entries]

        if not indexed_entries:
            ctk.CTkLabel(
                self.history_card,
                text="Nenhum registro encontrado no histórico desta tarefa.",
                font=ctk.CTkFont(size=12, slant="italic"),
                text_color=config.COLORS["text_muted"],
            ).pack(padx=14, pady=(8, 18))
        else:
            timeline = ctk.CTkFrame(self.history_card, fg_color="transparent")
            timeline.pack(fill="x", padx=14, pady=(0, 14))
            timeline.grid_columnconfigure(0, weight=1)

            for row_idx, (seq_num, entry) in enumerate(indexed_entries):
                st_key = normalize_status(entry.status_at_time)
                st_color = TASK_STATUS_COLORS.get(st_key, ("#2563EB", "#3B82F6"))

                item_card = ctk.CTkFrame(
                    timeline,
                    corner_radius=9,
                    fg_color=config.COLORS["card_dark_alt"],
                    border_width=1,
                    border_color=config.COLORS["border_dark"],
                )
                item_card.grid(row=row_idx, column=0, sticky="ew", pady=4)

                dot_bar = ctk.CTkFrame(item_card, width=4, corner_radius=2, fg_color=st_color)
                dot_bar.pack(side="left", fill="y", padx=(7, 9), pady=8)

                item_body = ctk.CTkFrame(item_card, fg_color="transparent")
                item_body.pack(side="left", fill="both", expand=True, padx=(0, 10), pady=8)

                item_top = ctk.CTkFrame(item_body, fg_color="transparent")
                item_top.pack(fill="x", pady=(0, 4))

                ctk.CTkLabel(
                    item_top,
                    text=f"#{seq_num}",
                    font=ctk.CTkFont(size=10, weight="bold"),
                    fg_color=config.COLORS["card_dark"],
                    text_color=config.COLORS["text_muted"],
                    corner_radius=5,
                    padx=6,
                    pady=1,
                ).pack(side="left", padx=(0, 6))

                ctk.CTkLabel(
                    item_top,
                    text=f"🕒 {entry.created_at_br}",
                    font=ctk.CTkFont(size=11, weight="bold"),
                    text_color=config.COLORS["text_muted"],
                ).pack(side="left")

                note_view = SelectableAutoHeightText(
                    item_body,
                    text=entry.note,
                    bg_token=config.COLORS["card_dark_alt"],
                    fg_token=config.COLORS["text_dark"],
                    font_size=10,
                    min_lines=1,
                )

                btn_copy = ctk.CTkButton(
                    item_top,
                    text="📋 Copiar",
                    width=78,
                    height=22,
                    corner_radius=5,
                    font=ctk.CTkFont(size=10, weight="bold"),
                    fg_color=config.COLORS["card_dark"],
                    hover_color=config.COLORS["primary"],
                    text_color=config.COLORS["button_text"],
                )
                btn_copy.configure(
                    command=lambda nv=note_view, b=btn_copy: self._copy_history_widget(nv, b)
                )
                btn_copy.pack(side="right", padx=(6, 0))

                ctk.CTkLabel(
                    item_top,
                    text=entry.status_label,
                    font=ctk.CTkFont(size=10, weight="bold"),
                    fg_color=st_color,
                    text_color="#FFFFFF",
                    corner_radius=5,
                    padx=7,
                    pady=1,
                ).pack(side="right")

                note_view.pack(fill="x", expand=True, pady=(2, 0))
                self._selectable_widgets.append(note_view)
                self.history_text_widgets.append(note_view)

        self.after(30, self._adjust_all_text_heights)

    def _adjust_all_text_heights(self):
        for widget in self._selectable_widgets:
            widget.adjust_height()

    def _toggle_history_order(self):
        self.history_descending = not self.history_descending
        self.reload()

    def _copy_history_widget(self, widget: SelectableAutoHeightText, button=None):
        widget.copy_all()
        if button is not None:
            try:
                if button.winfo_exists():
                    button.configure(text="✅ Copiado")
                    self.after(
                        1200,
                        lambda b=button: b.configure(text="📋 Copiar") if b.winfo_exists() else None,
                    )
            except Exception:
                pass

    def copy_full_history(self):
        """Copia todo o histórico exibido (somente leitura) formatado para a área de transferência."""
        if self.task is None:
            return
        lines = [f"Tarefa #{self.task.id}: {self.task.title}", ""]
        indexed = list(enumerate(self.task.history, start=1))
        if self.history_descending:
            indexed.reverse()
        for seq_num, entry in indexed:
            lines.append(f"#{seq_num} [{entry.created_at_br}] ({entry.status_label})")
            lines.append(entry.note)
            lines.append("")
        full_text = "\n".join(lines).strip()
        try:
            self.clipboard_clear()
            self.clipboard_append(full_text)
        except Exception:
            pass
        if hasattr(self, "btn_copy_all") and self.btn_copy_all.winfo_exists():
            try:
                self.btn_copy_all.configure(text="✅ Copiado")
                self.after(
                    1200,
                    lambda: (
                        self.btn_copy_all.configure(text="📋 Copiar Tudo")
                        if hasattr(self, "btn_copy_all") and self.btn_copy_all.winfo_exists()
                        else None
                    ),
                )
            except Exception:
                pass

    def refresh_theme(self):
        if not self.winfo_exists():
            return
        try:
            self.configure(fg_color=config.COLORS["bg_dark"])
            if hasattr(self, "top_bar") and self.top_bar.winfo_exists():
                self.top_bar.configure(
                    fg_color=config.COLORS["card_dark"],
                    border_color=config.COLORS["border_dark"],
                )
            if hasattr(self, "lbl_win_header") and self.lbl_win_header.winfo_exists():
                self.lbl_win_header.configure(text_color=config.COLORS["text_dark"])
        except Exception:
            pass
        self.reload()
        try:
            apply_global_fonts_to_tree(self)
        except Exception:
            pass
